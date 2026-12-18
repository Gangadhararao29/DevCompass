using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DevCompass.App.Features.Discovery;
using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Runs;
using DevCompass.App.Features.Storage;
using DevCompass.App.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DevCompass.Tests;

public sealed class ProjectRootContainmentAndMigrationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "DevCompassR1Tests", Guid.NewGuid().ToString("N"));

    public ProjectRootContainmentAndMigrationTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ConfigValidator_AllowsOptionalRepoFields_AndEnforcesRootContainment()
    {
        var projectRoot = Directory.CreateDirectory(Path.Combine(_tempDir, "CompanyProject")).FullName;
        var insideUi = Directory.CreateDirectory(Path.Combine(projectRoot, "UI")).FullName;
        var outsideRepo = Directory.CreateDirectory(Path.Combine(_tempDir, "OutsideRepo")).FullName;

        // Valid minimal repository without GitHub URL, type, IDE, or commands
        var validApp = new ApplicationRecord
        {
            Id = Guid.NewGuid().ToString("D"),
            Name = "CompanyProject",
            RootPath = projectRoot,
            Repositories =
            [
                new RepositoryRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "UI",
                    LocalPath = "UI"
                },
                new RepositoryRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "Shared",
                    Type = "shared-library",
                    LocalPath = insideUi
                }
            ]
        };

        var validErrors = ConfigValidator.NormalizeAndValidateApplication(validApp);
        Assert.Empty(validErrors);

        // Escaping via '..'
        var traversalApp = new ApplicationRecord
        {
            Name = "TraversalApp",
            RootPath = projectRoot,
            Repositories = [new RepositoryRecord { Name = "Escape", LocalPath = @"..\OutsideRepo" }]
        };
        Assert.NotEmpty(ConfigValidator.NormalizeAndValidateApplication(traversalApp));

        // Escaping via outside absolute path
        var outsideApp = new ApplicationRecord
        {
            Name = "OutsideApp",
            RootPath = projectRoot,
            Repositories = [new RepositoryRecord { Name = "Outside", LocalPath = outsideRepo }]
        };
        Assert.NotEmpty(ConfigValidator.NormalizeAndValidateApplication(outsideApp));

        // Working directory escaping repository root
        var badWdApp = new ApplicationRecord
        {
            Name = "BadWdApp",
            RootPath = projectRoot,
            Repositories =
            [
                new RepositoryRecord
                {
                    Name = "UI",
                    LocalPath = insideUi,
                    Commands =
                    [
                        new CommandRecord
                        {
                            Label = "BadCmd",
                            Executable = "cmd.exe",
                            WorkingDirectory = @"..\OutsideRepo"
                        }
                    ]
                }
            ]
        };
        Assert.NotEmpty(ConfigValidator.NormalizeAndValidateApplication(badWdApp));
    }

    [Fact]
    public void PathGuard_RejectsEscapingSymbolicLink_WhenSymlinksSupported()
    {
        var projectRoot = Directory.CreateDirectory(Path.Combine(_tempDir, "ProjRoot")).FullName;
        var outsideDir = Directory.CreateDirectory(Path.Combine(_tempDir, "SecretOutside")).FullName;
        var linkPath = Path.Combine(projectRoot, "LinkedOut");

        bool created;
        try
        {
            Directory.CreateSymbolicLink(linkPath, outsideDir);
            created = true;
        }
        catch
        {
            created = false;
        }

        if (!created)
        {
            // Symlink creation requires elevated/Developer Mode privileges on some Windows hosts.
            return;
        }

        Assert.False(PathGuard.TryResolveInsideRoot(projectRoot, linkPath, out _, out var err));
        Assert.Contains("symbolic link", err, StringComparison.OrdinalIgnoreCase);

        // Even nested non-existent child beneath escaping symlink must fail.
        Assert.False(PathGuard.TryResolveInsideRoot(projectRoot, Path.Combine(linkPath, "SubFolder"), out _, out _));
    }

    [Fact]
    public async Task LegacyConfig_WithEmptyPlaceholderRepos_MigratesSafelyWithoutDataLoss()
    {
        var dataDir = Path.Combine(_tempDir, "legacy-data");
        var paths = new AppPaths(dataDir);
        paths.EnsureCreated();

        var projectRoot = Directory.CreateDirectory(Path.Combine(_tempDir, "LegacyProject")).FullName;
        var backendPath = Directory.CreateDirectory(Path.Combine(projectRoot, "api")).FullName;

        // Simulate a pre-Release-1 config.json created by old MasterFolderScan
        var legacyJson = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            revision = 3,
            applications = new[]
            {
                new
                {
                    id = "app-legacy",
                    name = "LegacyProject",
                    description = $"Auto-discovered from {projectRoot}",
                    tags = new[] { "legacy" },
                    notes = "Keep me",
                    repositories = new object[]
                    {
                        new { id = "r1", name = "Backend", type = "backend", gitHubUrl = "", defaultBranch = "main", localPath = backendPath, ide = "visualStudio", commands = Array.Empty<object>() },
                        new { id = "r2", name = "Frontend", type = "frontend", gitHubUrl = "", defaultBranch = "main", localPath = "", ide = "vsCode", commands = Array.Empty<object>() },
                        new { id = "r3", name = "SQL", type = "sql", gitHubUrl = "", defaultBranch = "main", localPath = "", ide = "ssms", commands = Array.Empty<object>() }
                    },
                    environments = new[]
                    {
                        new { id = "e1", name = "DEV", order = 1, isProduction = false, resources = Array.Empty<object>() }
                    }
                }
            }
        });

        await File.WriteAllTextAsync(paths.ConfigFilePath, legacyJson);

        using var storage = new StorageService(paths);
        var loaded = await storage.GetConfigAsync();
        Assert.False(loaded.IsCorrupt);
        Assert.NotNull(loaded.Config);

        var app = Assert.Single(loaded.Config.Applications);
        Assert.Equal(projectRoot, app.RootPath);
        Assert.Equal("Keep me", app.Notes);
        var keptRepo = Assert.Single(app.Repositories);
        Assert.Equal("Backend", keptRepo.Name);
        Assert.Equal(backendPath, keptRepo.LocalPath);
        Assert.Single(app.Environments);

        // Updating and importing the migrated config succeeds cleanly.
        var preview = await storage.PreviewImportAsync(legacyJson);
        Assert.True(preview.IsValid);
    }

    [Fact]
    public async Task RunCommandBuilder_And_DiscoveryEndpoints_EnforceRootRestrictionsAndSupportRediscovery()
    {
        var projectRoot = Directory.CreateDirectory(Path.Combine(_tempDir, "EndpointProj")).FullName;
        var uiDir = Directory.CreateDirectory(Path.Combine(projectRoot, "UI")).FullName;
        Directory.CreateDirectory(Path.Combine(uiDir, ".git"));
        await File.WriteAllTextAsync(Path.Combine(uiDir, "package.json"), """{"name":"ui","scripts":{"dev":"vite"}}""");

        var docsDir = Directory.CreateDirectory(Path.Combine(projectRoot, "Documentation")).FullName;
        await File.WriteAllTextAsync(Path.Combine(docsDir, "guide.md"), "# Guide");

        await using var host = AppHostBuilder.BuildWebApplication(new DevCompassServerOptions
        {
            DataDirectory = Path.Combine(_tempDir, "host-data"),
            UseKestrelLoopbackZero = true,
            UseEmbeddedUi = false
        });
        await host.StartAsync();

        var port = AppHostBuilder.GetRequiredBoundPort(host);
        var token = host.Services.GetRequiredService<SessionTokenProvider>().Token;
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        client.DefaultRequestHeaders.Add(RequestSecurityMiddleware.TokenHeaderName, token);

        // Discover and create project via /api/discovery/project-root
        var createResp = await client.PostAsJsonAsync("/api/discovery/project-root", new
        {
            rootPath = projectRoot,
            createApplication = true,
            includeFolders = true,
            expectedRevision = 1
        });
        Assert.Equal(HttpStatusCode.OK, createResp.StatusCode);

        using var createDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
        var createdApp = createDoc.RootElement.GetProperty("application");
        var appId = createdApp.GetProperty("id").GetString()!;
        var repoId = createdApp.GetProperty("repositories")[0].GetProperty("id").GetString()!;
        Assert.Equal(projectRoot, createdApp.GetProperty("rootPath").GetString());
        Assert.Equal(1, createdApp.GetProperty("repositories").GetArrayLength());
        Assert.Equal(1, createdApp.GetProperty("folders").GetArrayLength());

        // Add a second repo and rediscover
        var apiDir = Directory.CreateDirectory(Path.Combine(projectRoot, "API")).FullName;
        Directory.CreateDirectory(Path.Combine(apiDir, ".git"));
        await File.WriteAllTextAsync(Path.Combine(apiDir, "Api.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");

        var rediscoverResp = await client.PostAsync($"/api/applications/{appId}/rediscover", null);
        Assert.Equal(HttpStatusCode.OK, rediscoverResp.StatusCode);
        var rediscovered = await rediscoverResp.Content.ReadFromJsonAsync<ProjectDiscoveryResult>();
        Assert.NotNull(rediscovered);
        Assert.Equal(2, rediscovered.Repositories.Count);

        // Override repo path to outside root -> RunCommandBuilder & LaunchService must block it
        var storage = host.Services.GetRequiredService<StorageService>();
        var outsideDir = Directory.CreateDirectory(Path.Combine(_tempDir, "Outside")).FullName;
        await storage.SaveStateAsync(new UserState
        {
            LocalRepositoryPathOverrides = new Dictionary<string, string> { [repoId] = outsideDir }
        });

        var launchService = host.Services.GetRequiredService<LaunchService>();
        await Assert.ThrowsAsync<ActionValidationException>(() =>
            launchService.ExecuteAsync("folder", new LaunchActionRequest(appId, RepositoryId: repoId)));

        var cmdBuilder = host.Services.GetRequiredService<RunCommandBuilder>();
        await Assert.ThrowsAsync<RunPreconditionException>(() =>
            cmdBuilder.ResolveAndAuthorizeAsync(new StartRunRequest(appId, repoId, ProjectPath: Path.Combine(uiDir, "package.json"), ScriptName: "dev", Approve: true)));
    }
}
