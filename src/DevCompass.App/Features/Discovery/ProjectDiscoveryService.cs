using System.Text.Json;
using System.Text.RegularExpressions;
using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Storage;

namespace DevCompass.App.Features.Discovery;

public sealed record DiscoveredProject(
    string Kind,
    string Name,
    string FilePath,
    string DirectoryPath,
    string? PackageManager,
    IReadOnlyList<string> Scripts,
    bool CanRun,
    string? Note);

public sealed record RepositoryScanResult(
    string RootPath,
    IReadOnlyList<DiscoveredProject> Projects,
    GlobalJsonCheckResult DotNetCheck,
    ToolInfo NodeTool);

public sealed record MasterFolderScanResult(
    string MasterFolderPath,
    string SuggestedAppName,
    string BackendPath,
    string FrontendPath,
    string SqlPath,
    IReadOnlyList<DiscoveredProject> Projects);

public sealed partial class ProjectDiscoveryService
{
    public const int MaxScanDepth = 4;

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", "bin", "obj", "node_modules", "dist", "packages"
    };

    private readonly ToolDetector _toolDetector;

    public ProjectDiscoveryService(ToolDetector toolDetector)
    {
        _toolDetector = toolDetector;
    }

    public async Task<RepositoryScanResult> ScanDirectoryAsync(
        string rootPath,
        UserState state,
        CancellationToken cancellationToken = default)
    {
        var fullRoot = Path.GetFullPath(rootPath.Trim().Trim('"'));
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"Directory does not exist: '{fullRoot}'.");
        }

        var projects = await Task.Run(
            () => ScanRecursive(fullRoot, fullRoot, depth: 0, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        var dotNetCheck = await _toolDetector.CheckGlobalJsonAndDotNetAsync(fullRoot, fullRoot, state, cancellationToken)
            .ConfigureAwait(false);
        var nodeTool = await _toolDetector.DetectSingleAsync("node", state, cancellationToken)
            .ConfigureAwait(false);

        return new RepositoryScanResult(fullRoot, projects, dotNetCheck, nodeTool);
    }

    public async Task<MasterFolderScanResult> ScanMasterFolderAsync(
        string masterFolderPath,
        UserState state,
        CancellationToken cancellationToken = default)
    {
        var scan = await ScanDirectoryAsync(masterFolderPath, state, cancellationToken).ConfigureAwait(false);

        var backendProj = scan.Projects.FirstOrDefault(p => p.Kind is "solution")
            ?? scan.Projects.FirstOrDefault(p => p.Kind is "aspnetCore" or "aspnetCoreMvc" or "dotnetFrameworkMvc" or "dotnetProject");

        var frontendProj = scan.Projects.FirstOrDefault(p => p.Kind is "packageJson");
        var sqlProj = scan.Projects.FirstOrDefault(p => p.Kind is "sqlProject");

        var suggestedName = new DirectoryInfo(scan.RootPath).Name;

        return new MasterFolderScanResult(
            MasterFolderPath: scan.RootPath,
            SuggestedAppName: suggestedName,
            BackendPath: backendProj?.DirectoryPath ?? string.Empty,
            FrontendPath: frontendProj?.DirectoryPath ?? string.Empty,
            SqlPath: sqlProj?.DirectoryPath ?? string.Empty,
            Projects: scan.Projects);
    }

    internal static List<DiscoveredProject> ScanRecursive(
        string rootPath,
        string currentDir,
        int depth,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var results = new List<DiscoveredProject>();

        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = new DirectoryInfo(currentDir).EnumerateFileSystemInfos();
        }
        catch (UnauthorizedAccessException)
        {
            return results;
        }
        catch (IOException)
        {
            return results;
        }

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            if (entry is DirectoryInfo subDir)
            {
                if (depth < MaxScanDepth && !SkippedDirectories.Contains(subDir.Name))
                {
                    results.AddRange(ScanRecursive(rootPath, subDir.FullName, depth + 1, cancellationToken));
                }
                continue;
            }

            if (entry is not FileInfo file)
            {
                continue;
            }

            var ext = file.Extension;
            if (ext.Equals(".sln", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new DiscoveredProject(
                    Kind: "solution",
                    Name: file.Name,
                    FilePath: file.FullName,
                    DirectoryPath: file.DirectoryName ?? currentDir,
                    PackageManager: null,
                    Scripts: [],
                    CanRun: false,
                    Note: "Open in Visual Studio"));
            }
            else if (ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                results.Add(InspectCsproj(file));
            }
            else if (file.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase))
            {
                results.Add(InspectPackageJson(file, rootPath));
            }
            else if (ext.Equals(".sqlproj", StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new DiscoveredProject(
                    Kind: "sqlProject",
                    Name: file.Name,
                    FilePath: file.FullName,
                    DirectoryPath: file.DirectoryName ?? currentDir,
                    PackageManager: null,
                    Scripts: [],
                    CanRun: false,
                    Note: "SQL Database project"));
            }
        }

        return results;
    }

    private static DiscoveredProject InspectCsproj(FileInfo file)
    {
        var dir = file.DirectoryName ?? string.Empty;
        string raw;
        try
        {
            raw = File.ReadAllText(file.FullName);
        }
        catch
        {
            return new DiscoveredProject("dotnetProject", file.Name, file.FullName, dir, null, [], false, "Could not read project file.");
        }

        if (raw.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase))
        {
            var isMvc = Directory.Exists(Path.Combine(dir, "Views"));
            return new DiscoveredProject(
                Kind: isMvc ? "aspnetCoreMvc" : "aspnetCore",
                Name: file.Name,
                FilePath: file.FullName,
                DirectoryPath: dir,
                PackageManager: null,
                Scripts: [],
                CanRun: true,
                Note: isMvc ? "ASP.NET Core MVC" : "ASP.NET Core");
        }

        if (raw.Contains("System.Web.Mvc", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("Microsoft.AspNet.Mvc", StringComparison.OrdinalIgnoreCase))
        {
            return new DiscoveredProject(
                Kind: "dotnetFrameworkMvc",
                Name: file.Name,
                FilePath: file.FullName,
                DirectoryPath: dir,
                PackageManager: null,
                Scripts: [],
                CanRun: false,
                Note: "Legacy .NET Framework MVC — open in Visual Studio and press F5.");
        }

        return new DiscoveredProject(
            Kind: "dotnetProject",
            Name: file.Name,
            FilePath: file.FullName,
            DirectoryPath: dir,
            PackageManager: null,
            Scripts: [],
            CanRun: false,
            Note: ".NET project (open in Visual Studio)");
    }

    private static DiscoveredProject InspectPackageJson(FileInfo file, string rootPath)
    {
        var dir = file.DirectoryName ?? string.Empty;
        var pm = DetectPackageManager(dir, rootPath);
        var scripts = new List<string>();
        string? note = null;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file.FullName));
            if (doc.RootElement.TryGetProperty("scripts", out var scriptsEl) &&
                scriptsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in scriptsEl.EnumerateObject())
                {
                    if (SafeScriptNameRegex().IsMatch(prop.Name))
                    {
                        scripts.Add(prop.Name);
                    }
                }
            }
        }
        catch (JsonException)
        {
            note = "Could not parse package.json.";
        }

        // Order dev / start first if present.
        var ordered = scripts
            .OrderBy(s => s.Equals("dev", StringComparison.OrdinalIgnoreCase) ? 0
                : s.Equals("start", StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new DiscoveredProject(
            Kind: "packageJson",
            Name: file.Name,
            FilePath: file.FullName,
            DirectoryPath: dir,
            PackageManager: pm,
            Scripts: ordered,
            CanRun: ordered.Count > 0,
            Note: note ?? (ordered.Count == 0 ? "No runnable scripts found in package.json." : null));
    }

    internal static string DetectPackageManager(string projectDir, string rootPath)
    {
        foreach (var dir in new[] { projectDir, rootPath }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            if (File.Exists(Path.Combine(dir, "pnpm-lock.yaml"))) return "pnpm";
            if (File.Exists(Path.Combine(dir, "yarn.lock"))) return "yarn";
        }
        return "npm";
    }

    [GeneratedRegex(@"^[A-Za-z0-9:_.-]+$")]
    public static partial Regex SafeScriptNameRegex();
}
