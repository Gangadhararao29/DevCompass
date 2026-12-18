using DevCompass.App.Features.Discovery;
using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Storage;
using Xunit;

namespace DevCompass.Tests;

public sealed class ProjectDiscoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "DevCompassDiscoveryTests", Guid.NewGuid().ToString("N"));

    public ProjectDiscoveryTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ScanDirectory_DetectsLegacyMvcPackageManagersAndSkipsIgnoredFolders()
    {
        // Depth 1: Legacy MVC + solution
        var backendDir = Directory.CreateDirectory(Path.Combine(_root, "backend"));
        await File.WriteAllTextAsync(Path.Combine(backendDir.FullName, "Legacy.sln"), "");
        await File.WriteAllTextAsync(Path.Combine(backendDir.FullName, "LegacyWeb.csproj"),
            "<Project><ItemGroup><Reference Include=\"System.Web.Mvc\" /></ItemGroup></Project>");

        // Depth 2: ASP.NET Core MVC
        var apiDir = Directory.CreateDirectory(Path.Combine(backendDir.FullName, "ModernApi"));
        Directory.CreateDirectory(Path.Combine(apiDir.FullName, "Views"));
        await File.WriteAllTextAsync(Path.Combine(apiDir.FullName, "ModernApi.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");

        // Depth 1: package.json with pnpm-lock.yaml and unsafe script name filtered out
        var uiDir = Directory.CreateDirectory(Path.Combine(_root, "frontend"));
        await File.WriteAllTextAsync(Path.Combine(uiDir.FullName, "pnpm-lock.yaml"), "lockfileVersion: '9.0'");
        await File.WriteAllTextAsync(Path.Combine(uiDir.FullName, "package.json"),
            """
            {
              "name": "sample-ui",
              "scripts": {
                "dev": "vite",
                "build:prod": "vite build",
                "bad;calc": "echo nope"
              }
            }
            """);

        // Ignored node_modules should be skipped
        var ignoredDir = Directory.CreateDirectory(Path.Combine(uiDir.FullName, "node_modules", "pkg"));
        await File.WriteAllTextAsync(Path.Combine(ignoredDir.FullName, "package.json"), """{"name":"ignored","scripts":{"start":"x"}}""");

        // Depth 5 should be skipped (0=root, 1=d1, 2=d2, 3=d3, 4=d4, 5=d5)
        var d5 = Directory.CreateDirectory(Path.Combine(_root, "d1", "d2", "d3", "d4", "d5"));
        await File.WriteAllTextAsync(Path.Combine(d5.FullName, "TooDeep.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");

        var service = new ProjectDiscoveryService(new ToolDetector());
        var result = await service.ScanDirectoryAsync(_root, new UserState());

        Assert.Contains(result.Projects, p => p.Kind == "solution" && p.Name == "Legacy.sln");
        Assert.Contains(result.Projects, p => p.Kind == "dotnetFrameworkMvc" && p.Name == "LegacyWeb.csproj" && !p.CanRun);
        Assert.Contains(result.Projects, p => p.Kind == "aspnetCoreMvc" && p.Name == "ModernApi.csproj" && p.CanRun);

        var pkg = Assert.Single(result.Projects, p => p.Kind == "packageJson");
        Assert.Equal("pnpm", pkg.PackageManager);
        Assert.Equal(["dev", "build:prod"], pkg.Scripts);
        Assert.DoesNotContain("bad;calc", pkg.Scripts);
        Assert.DoesNotContain(result.Projects, p => p.Name == "TooDeep.csproj");
    }

    [Fact]
    public async Task ScanMasterFolder_LeavesFrontendEmptyWhenPackageJsonMissing()
    {
        var apiDir = Directory.CreateDirectory(Path.Combine(_root, "SampleApp", "api"));
        await File.WriteAllTextAsync(Path.Combine(apiDir.FullName, "Sample.sln"), "");

        var service = new ProjectDiscoveryService(new ToolDetector());
        var master = await service.ScanMasterFolderAsync(Path.Combine(_root, "SampleApp"), new UserState());

        Assert.Equal(apiDir.FullName, master.BackendPath);
        Assert.Equal(string.Empty, master.FrontendPath);
        Assert.Equal(string.Empty, master.SqlPath);
    }
}
