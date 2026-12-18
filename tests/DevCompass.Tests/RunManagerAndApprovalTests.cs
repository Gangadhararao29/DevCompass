using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DevCompass.App.Features.Runs;
using DevCompass.App.Features.Storage;
using DevCompass.App.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DevCompass.Tests;

public sealed class RunManagerAndApprovalTests : IAsyncLifetime
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "DevCompassRunsTests", Guid.NewGuid().ToString("N"));
    private string _repoDir = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _token = null!;

    public async Task InitializeAsync()
    {
        _repoDir = Directory.CreateDirectory(Path.Combine(_tempDir, "repo")).FullName;

        _app = AppHostBuilder.BuildWebApplication(new DevCompassServerOptions
        {
            DataDirectory = Path.Combine(_tempDir, "data"),
            UseKestrelLoopbackZero = true,
            UseEmbeddedUi = false
        });

        await _app.StartAsync();
        var port = AppHostBuilder.GetRequiredBoundPort(_app);
        _token = _app.Services.GetRequiredService<SessionTokenProvider>().Token;
        _client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        _client.DefaultRequestHeaders.Add(RequestSecurityMiddleware.TokenHeaderName, _token);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task StartRun_RequiresApprovalHash_StreamsOutput_AndKillsChildTreeOnStop()
    {
        var psExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var cmdId = Guid.NewGuid().ToString("D");
        var repoId = Guid.NewGuid().ToString("D");
        var appId = Guid.NewGuid().ToString("D");

        // Spawn a grandchild powershell process, print its PID, and sleep so Stop must kill the entire Job Object tree.
        var script = "$c = Start-Process powershell.exe -ArgumentList '-NoProfile','-Command','Start-Sleep -Seconds 60' -PassThru -WindowStyle Hidden; Write-Output ('CHILD_PID:' + $c.Id); Start-Sleep -Seconds 60";

        var appRecord = new ApplicationRecord
        {
            Id = appId,
            Name = "JobTreeTestApp",
            RootPath = _tempDir,
            Repositories =
            [
                new RepositoryRecord
                {
                    Id = repoId,
                    Name = "Backend",
                    Type = "backend",
                    LocalPath = _repoDir,
                    Commands =
                    [
                        new CommandRecord
                        {
                            Id = cmdId,
                            Label = "Long Tree",
                            Executable = psExe,
                            Arguments = ["-NoProfile", "-Command", script],
                            WorkingDirectory = _repoDir
                        }
                    ]
                }
            ]
        };

        var createResp = await _client.PostAsJsonAsync("/api/applications", new { expectedRevision = 1, application = appRecord });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);

        // Unapproved run returns 409 requiring approval.
        var unapprovedResp = await _client.PostAsJsonAsync("/api/runs", new
        {
            applicationId = appId,
            repositoryId = repoId,
            commandId = cmdId,
            approve = false
        });
        Assert.Equal(HttpStatusCode.Conflict, unapprovedResp.StatusCode);
        using var unapprovedJson = JsonDocument.Parse(await unapprovedResp.Content.ReadAsStringAsync());
        Assert.True(unapprovedJson.RootElement.GetProperty("requiresApproval").GetBoolean());

        // Approved run starts and streams output via SSE with X-DevCompass-Token.
        var approvedResp = await _client.PostAsJsonAsync("/api/runs", new
        {
            applicationId = appId,
            repositoryId = repoId,
            commandId = cmdId,
            approve = true
        });
        Assert.Equal(HttpStatusCode.Created, approvedResp.StatusCode);
        var summary = await approvedResp.Content.ReadFromJsonAsync<RunSummary>();
        Assert.NotNull(summary);
        Assert.Equal("running", summary.Status);

        int? childPid = null;
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        {
            using var streamReq = new HttpRequestMessage(HttpMethod.Get, $"/api/runs/{summary.Id}/output");
            using var streamResp = await _client.SendAsync(streamReq, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            Assert.Equal(HttpStatusCode.OK, streamResp.StatusCode);

            using var reader = new StreamReader(await streamResp.Content.ReadAsStreamAsync(cts.Token));
            while (!cts.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cts.Token);
                if (line is null) break;
                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    var payload = line[5..].Trim();
                    if (payload.Contains("CHILD_PID:", StringComparison.Ordinal))
                    {
                        using var lineDoc = JsonDocument.Parse(payload);
                        var stream = lineDoc.RootElement.TryGetProperty("stream", out var streamEl) ? streamEl.GetString() : null;
                        var text = lineDoc.RootElement.TryGetProperty("text", out var textEl) ? textEl.GetString() ?? "" : "";
                        if (stream == "stdout" && text.StartsWith("CHILD_PID:", StringComparison.Ordinal) &&
                            int.TryParse(text["CHILD_PID:".Length..].Trim(), out var parsedPid))
                        {
                            childPid = parsedPid;
                            break;
                        }
                    }
                }
            }
        }

        Assert.NotNull(childPid);

        // Stop run and verify grandchild PID is terminated (no orphan processes!).
        var stopResp = await _client.DeleteAsync($"/api/runs/{summary.Id}");
        Assert.Equal(HttpStatusCode.OK, stopResp.StatusCode);
        var stoppedSummary = await stopResp.Content.ReadFromJsonAsync<RunSummary>();
        Assert.NotNull(stoppedSummary);
        Assert.Equal("stopped", stoppedSummary.Status);

        await Task.Delay(300);
        var childAlive = true;
        try
        {
            using var proc = Process.GetProcessById(childPid.Value);
            childAlive = !proc.HasExited;
        }
        catch (ArgumentException)
        {
            childAlive = false;
        }
        Assert.False(childAlive);
    }

    [Fact]
    public async Task StartRun_WithMissingDotNetOrNode_ExplainsWhatIsMissing()
    {
        var storage = _app.Services.GetRequiredService<StorageService>();
        await storage.SaveStateAsync(new UserState
        {
            ToolPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dotnet"] = @"C:\nonexistent-tools\dotnet.exe",
                ["node"] = @"C:\nonexistent-tools\node.exe"
            }
        });

        await File.WriteAllTextAsync(Path.Combine(_repoDir, "package.json"), """{"name":"ui","scripts":{"dev":"vite"}}""");
        var repoId = Guid.NewGuid().ToString("D");
        var appId = Guid.NewGuid().ToString("D");
        var cmdId = Guid.NewGuid().ToString("D");

        var currentRev = (await storage.GetConfigAsync()).Config!.Revision;
        await storage.CreateApplicationAsync(currentRev, new ApplicationRecord
        {
            Id = appId,
            Name = "MissingToolsApp",
            RootPath = _tempDir,
            Repositories =
            [
                new RepositoryRecord
                {
                    Id = repoId,
                    Name = "Frontend",
                    Type = "frontend",
                    LocalPath = _repoDir,
                    Commands =
                    [
                        new CommandRecord
                        {
                            Id = cmdId,
                            Label = "Run DotNet",
                            Executable = "dotnet",
                            Arguments = ["run"]
                        }
                    ]
                }
            ]
        });

        var dotnetResp = await _client.PostAsJsonAsync("/api/runs", new
        {
            applicationId = appId,
            repositoryId = repoId,
            commandId = cmdId,
            approve = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, dotnetResp.StatusCode);
        var dotnetBody = await dotnetResp.Content.ReadAsStringAsync();
        Assert.Contains(".NET SDK", dotnetBody, StringComparison.OrdinalIgnoreCase);

        var nodeResp = await _client.PostAsJsonAsync("/api/runs", new
        {
            applicationId = appId,
            repositoryId = repoId,
            projectPath = Path.Combine(_repoDir, "package.json"),
            scriptName = "dev",
            approve = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, nodeResp.StatusCode);
        var nodeBody = await nodeResp.Content.ReadAsStringAsync();
        Assert.Contains("Node.js", nodeBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateCmdArguments_RejectsShellMetacharacters()
    {
        Assert.Throws<RunPreconditionException>(() => RunCommandBuilder.ValidateCmdArguments(["run", "dev&calc"]));
        Assert.Throws<RunPreconditionException>(() => RunCommandBuilder.ValidateCmdArguments(["run", "dev|whoami"]));
        Assert.Throws<RunPreconditionException>(() => RunCommandBuilder.ValidateCmdArguments(["run", "dev>out.txt"]));
        RunCommandBuilder.ValidateCmdArguments(["run", "build:prod"]);
    }
}
