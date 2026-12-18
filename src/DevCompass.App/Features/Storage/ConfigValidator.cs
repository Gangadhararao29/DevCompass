namespace DevCompass.App.Features.Storage;

public static class ConfigValidator
{
    private static readonly HashSet<string> AllowedRepoTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "ui", "api", "database", "worker", "shared-library", "shared", "other",
        "backend", "frontend", "sql"
    };

    private static readonly HashSet<string> AllowedIdeValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "visualStudio", "vsCode", "ssms", "none"
    };

    private static readonly HashSet<string> AllowedFolderKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "folder", "docs", "scripts", "config", "other"
    };

    private static readonly HashSet<string> AllowedResourceKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "url", "sql", "server", "folder", "cloud", "other"
    };

    private static readonly HashSet<string> ForbiddenSecretFieldNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "pwd", "pass", "secret", "token", "apikey", "api_key", "clientsecret"
    };

    public static IReadOnlyList<string> NormalizeAndValidateConfig(AppConfig config)
    {
        var errors = new List<string>();

        if (config.SchemaVersion != 1)
        {
            errors.Add($"Unsupported schemaVersion '{config.SchemaVersion}'. Expected 1.");
        }

        if (config.Revision < 1)
        {
            config.Revision = 1;
        }

        config.Applications ??= [];

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < config.Applications.Count; i++)
        {
            var app = config.Applications[i];
            var appErrors = NormalizeAndValidateApplication(app, $"applications[{i}]");
            errors.AddRange(appErrors);

            if (!string.IsNullOrEmpty(app.Id) && !seenIds.Add(app.Id))
            {
                errors.Add($"Duplicate application id '{app.Id}'.");
            }

            if (!string.IsNullOrWhiteSpace(app.Name) && !seenNames.Add(app.Name.Trim()))
            {
                errors.Add($"Duplicate application name '{app.Name.Trim()}'.");
            }
        }

        return errors;
    }

    public static IReadOnlyList<string> NormalizeAndValidateApplication(
        ApplicationRecord app,
        string prefix = "application",
        bool requireRootPath = false)
    {
        var errors = new List<string>();

        app.Id = string.IsNullOrWhiteSpace(app.Id) ? Guid.NewGuid().ToString("D") : app.Id.Trim();
        app.Name = app.Name?.Trim() ?? string.Empty;
        app.Description = app.Description?.Trim() ?? string.Empty;
        app.Notes = app.Notes?.Trim() ?? string.Empty;
        app.RootPath = app.RootPath?.Trim().Trim('"') ?? string.Empty;
        app.Tags = (app.Tags ?? [])
            .Select(t => t?.Trim() ?? string.Empty)
            .Where(t => !string.IsNullOrEmpty(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        app.Repositories ??= [];
        app.Folders ??= [];
        app.Environments ??= [];

        if (string.IsNullOrWhiteSpace(app.Name))
        {
            errors.Add($"{prefix}: Application name is required.");
        }

        string? validRootPath = null;
        if (string.IsNullOrWhiteSpace(app.RootPath))
        {
            if (requireRootPath)
            {
                errors.Add($"{prefix}: Project root folder is required.");
            }
        }
        else if (PathGuard.TryNormalizeRootPath(app.RootPath, out var normalizedRoot, out var rootError))
        {
            app.RootPath = normalizedRoot;
            validRootPath = normalizedRoot;
        }
        else
        {
            errors.Add($"{prefix}: {rootError}");
        }

        foreach (var repo in app.Repositories)
        {
            repo.Id = string.IsNullOrWhiteSpace(repo.Id) ? Guid.NewGuid().ToString("D") : repo.Id.Trim();
            repo.Name = repo.Name?.Trim() ?? string.Empty;
            repo.Type = NormalizeRepoType(repo.Type);
            repo.GitHubUrl = repo.GitHubUrl?.Trim() ?? string.Empty;
            repo.DefaultBranch = repo.DefaultBranch?.Trim() ?? string.Empty;
            repo.LocalPath = repo.LocalPath?.Trim().Trim('"') ?? string.Empty;
            repo.Ide = repo.Ide?.Trim() ?? string.Empty;
            repo.Commands ??= [];

            if (string.IsNullOrWhiteSpace(repo.Name))
            {
                errors.Add($"{prefix}: Repository name is required.");
            }

            if (!AllowedRepoTypes.Contains(repo.Type))
            {
                errors.Add($"{prefix}: Repository '{repo.Name}' has unsupported type '{repo.Type}'.");
            }

            if (!AllowedIdeValues.Contains(repo.Ide))
            {
                errors.Add($"{prefix}: Repository '{repo.Name}' has unsupported IDE '{repo.Ide}'.");
            }

            if (!string.IsNullOrEmpty(repo.GitHubUrl) && !IsHttpOrHttpsUrl(repo.GitHubUrl))
            {
                errors.Add($"{prefix}: Repository '{repo.Name}' gitHubUrl must use http or https.");
            }

            string? resolvedRepoRoot = null;
            if (string.IsNullOrWhiteSpace(repo.LocalPath))
            {
                errors.Add($"{prefix}: Repository '{repo.Name}' local folder path is required.");
            }
            else if (validRootPath is not null)
            {
                if (PathGuard.TryResolveInsideRoot(validRootPath, repo.LocalPath, out var resolvedRepoPath, out var pathError))
                {
                    resolvedRepoRoot = resolvedRepoPath;
                    if (Path.IsPathFullyQualified(repo.LocalPath))
                    {
                        repo.LocalPath = resolvedRepoPath;
                    }
                }
                else
                {
                    errors.Add($"{prefix}: Repository '{repo.Name}': {pathError}");
                }
            }
            else if (!Path.IsPathFullyQualified(repo.LocalPath))
            {
                errors.Add($"{prefix}: Repository '{repo.Name}' local folder path '{repo.LocalPath}' must be a fully qualified path when project root folder is not set.");
            }
            else if (PathGuard.TryNormalizeRootPath(repo.LocalPath, out var normalizedRepoPath, out var repoPathError))
            {
                repo.LocalPath = normalizedRepoPath;
                resolvedRepoRoot = normalizedRepoPath;
            }
            else
            {
                errors.Add($"{prefix}: Repository '{repo.Name}': {repoPathError}");
            }

            foreach (var cmd in repo.Commands)
            {
                cmd.Id = string.IsNullOrWhiteSpace(cmd.Id) ? Guid.NewGuid().ToString("D") : cmd.Id.Trim();
                cmd.Label = cmd.Label?.Trim() ?? string.Empty;
                cmd.Executable = cmd.Executable?.Trim() ?? string.Empty;
                cmd.WorkingDirectory = cmd.WorkingDirectory?.Trim().Trim('"') ?? string.Empty;
                cmd.Arguments = (cmd.Arguments ?? [])
                    .Select(a => a ?? string.Empty)
                    .ToList();

                if (string.IsNullOrWhiteSpace(cmd.Label))
                {
                    errors.Add($"{prefix}: Command label in repository '{repo.Name}' is required.");
                }

                if (!string.IsNullOrWhiteSpace(cmd.WorkingDirectory))
                {
                    var allowedWdBase = resolvedRepoRoot ?? validRootPath;
                    if (allowedWdBase is not null)
                    {
                        if (!PathGuard.TryResolveInsideRoot(allowedWdBase, cmd.WorkingDirectory, out _, out var wdError))
                        {
                            errors.Add($"{prefix}: Command '{cmd.Label}' in repository '{repo.Name}': {wdError}");
                        }
                    }
                    else if (Path.IsPathRooted(cmd.WorkingDirectory) && !Path.IsPathFullyQualified(cmd.WorkingDirectory))
                    {
                        errors.Add($"{prefix}: Command '{cmd.Label}' working directory '{cmd.WorkingDirectory}' is invalid.");
                    }
                }
            }
        }

        foreach (var folder in app.Folders)
        {
            folder.Id = string.IsNullOrWhiteSpace(folder.Id) ? Guid.NewGuid().ToString("D") : folder.Id.Trim();
            folder.Name = folder.Name?.Trim() ?? string.Empty;
            folder.LocalPath = folder.LocalPath?.Trim().Trim('"') ?? string.Empty;
            folder.Kind = string.IsNullOrWhiteSpace(folder.Kind) ? "folder" : folder.Kind.Trim().ToLowerInvariant();
            folder.Notes = folder.Notes?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(folder.Name))
            {
                errors.Add($"{prefix}: Project folder name is required.");
            }

            if (!AllowedFolderKinds.Contains(folder.Kind))
            {
                errors.Add($"{prefix}: Project folder '{folder.Name}' has unsupported kind '{folder.Kind}'.");
            }

            if (string.IsNullOrWhiteSpace(folder.LocalPath))
            {
                errors.Add($"{prefix}: Project folder '{folder.Name}' local folder path is required.");
            }
            else if (validRootPath is not null)
            {
                if (PathGuard.TryResolveInsideRoot(validRootPath, folder.LocalPath, out var resolvedFolderPath, out var folderError))
                {
                    if (Path.IsPathFullyQualified(folder.LocalPath))
                    {
                        folder.LocalPath = resolvedFolderPath;
                    }
                }
                else
                {
                    errors.Add($"{prefix}: Project folder '{folder.Name}': {folderError}");
                }
            }
            else if (!Path.IsPathFullyQualified(folder.LocalPath))
            {
                errors.Add($"{prefix}: Project folder '{folder.Name}' local folder path '{folder.LocalPath}' must be a fully qualified path when project root folder is not set.");
            }
            else if (PathGuard.TryNormalizeRootPath(folder.LocalPath, out var normalizedFolderPath, out var folderPathError))
            {
                folder.LocalPath = normalizedFolderPath;
            }
            else
            {
                errors.Add($"{prefix}: Project folder '{folder.Name}': {folderPathError}");
            }
        }

        var envNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < app.Environments.Count; i++)
        {
            var env = app.Environments[i];
            env.Id = string.IsNullOrWhiteSpace(env.Id) ? Guid.NewGuid().ToString("D") : env.Id.Trim();
            env.Name = env.Name?.Trim() ?? string.Empty;
            if (env.Order == 0)
            {
                env.Order = i + 1;
            }
            env.Resources ??= [];

            if (string.IsNullOrWhiteSpace(env.Name))
            {
                errors.Add($"{prefix}: Environment name is required.");
            }
            else if (!envNames.Add(env.Name))
            {
                errors.Add($"{prefix}: Duplicate environment name '{env.Name}'.");
            }

            foreach (var res in env.Resources)
            {
                res.Id = string.IsNullOrWhiteSpace(res.Id) ? Guid.NewGuid().ToString("D") : res.Id.Trim();
                res.Kind = string.IsNullOrWhiteSpace(res.Kind) ? "other" : res.Kind.Trim().ToLowerInvariant();
                res.Label = res.Label?.Trim() ?? string.Empty;
                res.Notes = res.Notes?.Trim() ?? string.Empty;

                var normalizedFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (res.Fields is not null)
                {
                    foreach (var kvp in res.Fields)
                    {
                        var key = kvp.Key?.Trim() ?? string.Empty;
                        if (string.IsNullOrEmpty(key))
                        {
                            continue;
                        }

                        if (ForbiddenSecretFieldNames.Contains(key))
                        {
                            errors.Add($"{prefix}: Resource '{res.Label}' cannot store secret field '{key}' in config.json.");
                            continue;
                        }

                        normalizedFields[key] = kvp.Value?.Trim() ?? string.Empty;
                    }
                }
                res.Fields = normalizedFields;

                if (string.IsNullOrWhiteSpace(res.Label))
                {
                    errors.Add($"{prefix}: Resource label in environment '{env.Name}' is required.");
                }

                if (!AllowedResourceKinds.Contains(res.Kind))
                {
                    errors.Add($"{prefix}: Resource '{res.Label}' has unsupported kind '{res.Kind}'.");
                }

                if (string.Equals(res.Kind, "url", StringComparison.OrdinalIgnoreCase) &&
                    res.Fields.TryGetValue("url", out var urlValue) &&
                    !string.IsNullOrEmpty(urlValue) &&
                    !IsHttpOrHttpsUrl(urlValue))
                {
                    errors.Add($"{prefix}: Resource '{res.Label}' url must use http or https.");
                }

                if (string.Equals(res.Kind, "cloud", StringComparison.OrdinalIgnoreCase) &&
                    res.Fields.TryGetValue("portalUrl", out var portalUrl) &&
                    !string.IsNullOrEmpty(portalUrl) &&
                    !IsHttpOrHttpsUrl(portalUrl))
                {
                    errors.Add($"{prefix}: Resource '{res.Label}' portalUrl must use http or https.");
                }
            }
        }

        return errors;
    }

    public static bool IsHttpOrHttpsUrl(string value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
               (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeRepoType(string? rawType)
    {
        var trimmed = rawType?.Trim().ToLowerInvariant() ?? string.Empty;
        return trimmed switch
        {
            "shared library" or "shared_library" => "shared-library",
            "db" => "database",
            _ => trimmed
        };
    }
}
