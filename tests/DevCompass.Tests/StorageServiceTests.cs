using System.Text.Json;
using DevCompass.App.Features.Storage;
using DevCompass.App.Host;
using Xunit;

namespace DevCompass.Tests;

public sealed class StorageServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "DevCompassStorageTests", Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;

    public StorageServiceTests()
    {
        _paths = new AppPaths(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
                // Ignore cleanup contention.
            }
        }
    }

    [Fact]
    public async Task ApplicationCrud_SurvivesServiceRestart()
    {
        using (var storage = new StorageService(_paths))
        {
            var initial = await storage.GetConfigAsync();
            Assert.NotNull(initial.Config);
            var app = BuildSampleApp("Premier");

            var saved = await storage.CreateApplicationAsync(initial.Config.Revision, app);
            Assert.Equal(2, saved.Revision);
            Assert.Single(saved.Applications);
        }

        // Simulate restart with a fresh StorageService instance on the same directory.
        using (var reopened = new StorageService(_paths))
        {
            var loaded = await reopened.GetConfigAsync();
            Assert.False(loaded.IsCorrupt);
            Assert.NotNull(loaded.Config);
            Assert.Equal(2, loaded.Config.Revision);
            var app = Assert.Single(loaded.Config.Applications);
            Assert.Equal("Premier", app.Name);
            Assert.Equal(3, app.Repositories.Count);
            Assert.Equal(2, app.Environments.Count);
        }
    }

    [Fact]
    public async Task Backups_KeepAtMostTenLatestFiles()
    {
        using var storage = new StorageService(_paths);
        var config = (await storage.GetConfigAsync()).Config!;
        var app = BuildSampleApp("App1");
        config = await storage.CreateApplicationAsync(config.Revision, app);

        for (var i = 0; i < 14; i++)
        {
            app.Description = $"Iteration {i}";
            config = await storage.UpdateApplicationAsync(app.Id, config.Revision, app);
            await Task.Delay(5);
        }

        var backups = await storage.GetBackupsAsync();
        Assert.Equal(StorageService.MaxConfigBackups, backups.Count);
    }

    [Fact]
    public async Task CorruptConfig_IsPreservedAndRecoveredFromBackup()
    {
        using var storage = new StorageService(_paths);
        var initial = (await storage.GetConfigAsync()).Config!;
        var first = await storage.CreateApplicationAsync(initial.Revision, BuildSampleApp("Alpha"));
        var second = await storage.CreateApplicationAsync(first.Revision, BuildSampleApp("Beta"));
        Assert.Equal(2, second.Applications.Count);

        // Corrupt config.json on disk.
        const string badContent = "{ \"schemaVersion\": 1, \"broken\": ";
        await File.WriteAllTextAsync(_paths.ConfigFilePath, badContent);

        var corruptLoad = await storage.GetConfigAsync();
        Assert.True(corruptLoad.IsCorrupt);
        Assert.Null(corruptLoad.Config);
        Assert.NotEmpty(corruptLoad.Backups);
        Assert.Equal(badContent, await File.ReadAllTextAsync(_paths.ConfigFilePath));

        // Writes must be blocked while corrupt.
        await Assert.ThrowsAsync<StorageConflictException>(() =>
            storage.CreateApplicationAsync(second.Revision, BuildSampleApp("Gamma")));
        Assert.Equal(badContent, await File.ReadAllTextAsync(_paths.ConfigFilePath));

        // Recovering preserves corrupt file as config.corrupt.*.json and restores latest backup.
        var recovered = await storage.RecoverFromBackupAsync(corruptLoad.Backups[0].FileName);
        Assert.Single(recovered.Applications);
        Assert.Equal("Alpha", recovered.Applications[0].Name);

        var quarantinedFiles = Directory.GetFiles(_paths.DataDirectory, "config.corrupt.*.json");
        Assert.Single(quarantinedFiles);
        Assert.Equal(badContent, await File.ReadAllTextAsync(quarantinedFiles[0]));
    }

    [Fact]
    public async Task StaleRevision_ThrowsConflict_WithoutOverwritingData()
    {
        using var storage = new StorageService(_paths);
        var initial = (await storage.GetConfigAsync()).Config!;
        var updated = await storage.CreateApplicationAsync(initial.Revision, BuildSampleApp("Sample"));

        await Assert.ThrowsAsync<StorageConflictException>(() =>
            storage.CreateApplicationAsync(initial.Revision, BuildSampleApp("Stale")));

        var current = (await storage.GetConfigAsync()).Config!;
        Assert.Equal(updated.Revision, current.Revision);
        Assert.Single(current.Applications);
    }

    [Fact]
    public async Task Validation_RejectsSecretFieldNamesAndUnsafeUrls()
    {
        using var storage = new StorageService(_paths);
        var initial = (await storage.GetConfigAsync()).Config!;
        var badApp = BuildSampleApp("BadApp");
        badApp.Environments[0].Resources.Add(new ResourceRecord
        {
            Id = Guid.NewGuid().ToString("D"),
            Kind = "url",
            Label = "Bad Link",
            Fields = new Dictionary<string, string>
            {
                ["url"] = "javascript:alert(1)",
                ["password"] = "do-not-store"
            }
        });

        var ex = await Assert.ThrowsAsync<StorageValidationException>(() =>
            storage.CreateApplicationAsync(initial.Revision, badApp));

        Assert.Contains(ex.Errors, e => e.Contains("secret field 'password'", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(ex.Errors, e => e.Contains("http or https", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ApplyImport_ClearsAllCommandApprovals()
    {
        using var storage = new StorageService(_paths);
        await storage.SaveStateAsync(new UserState
        {
            Theme = "dark",
            CommandApprovals = new Dictionary<string, string> { ["cmd-1"] = "hash-abc" }
        });

        var importConfig = new AppConfig
        {
            SchemaVersion = 1,
            Revision = 1,
            Applications = [BuildSampleApp("ImportedApp")]
        };
        var rawJson = JsonSerializer.Serialize(importConfig, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var preview = await storage.PreviewImportAsync(rawJson);
        Assert.True(preview.IsValid);
        Assert.Equal(["ImportedApp"], preview.AddedApplications);

        var applied = await storage.ApplyImportAsync(rawJson, expectedRevision: 1);
        Assert.Single(applied.Applications);

        var stateAfter = await storage.GetStateAsync();
        Assert.Empty(stateAfter.CommandApprovals);
        Assert.Equal("dark", stateAfter.Theme);
    }

    private static ApplicationRecord BuildSampleApp(string name)
    {
        return new ApplicationRecord
        {
            Id = Guid.NewGuid().ToString("D"),
            Name = name,
            Description = "Synthetic test app",
            Tags = ["test"],
            RootPath = @"C:\src",
            Repositories =
            [
                new RepositoryRecord { Id = Guid.NewGuid().ToString("D"), Name = "Backend", Type = "backend", LocalPath = @"C:\src\api" },
                new RepositoryRecord { Id = Guid.NewGuid().ToString("D"), Name = "Frontend", Type = "frontend", LocalPath = @"C:\src\ui" },
                new RepositoryRecord { Id = Guid.NewGuid().ToString("D"), Name = "SQL", Type = "sql", LocalPath = @"C:\src\sql" }
            ],
            Environments =
            [
                new EnvironmentRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "DEV",
                    Order = 1,
                    IsProduction = false,
                    Resources =
                    [
                        new ResourceRecord
                        {
                            Id = Guid.NewGuid().ToString("D"),
                            Kind = "sql",
                            Label = "Main DB",
                            Fields = new Dictionary<string, string> { ["server"] = "DEVSQL01", ["database"] = "SampleDb", ["auth"] = "windows" }
                        }
                    ]
                },
                new EnvironmentRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "PROD",
                    Order = 2,
                    IsProduction = true,
                    Resources =
                    [
                        new ResourceRecord
                        {
                            Id = Guid.NewGuid().ToString("D"),
                            Kind = "other",
                            Label = "Custom Ops",
                            Fields = new Dictionary<string, string> { ["channel"] = "#ops" }
                        }
                    ]
                }
            ]
        };
    }
}
