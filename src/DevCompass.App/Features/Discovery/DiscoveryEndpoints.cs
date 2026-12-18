using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Storage;

namespace DevCompass.App.Features.Discovery;

public sealed record MasterFolderScanRequest(
    string MasterFolderPath,
    string? AppName = null,
    bool CreateApplication = false,
    int? ExpectedRevision = null);

public static class DiscoveryEndpoints
{
    public static void MapDiscoveryEndpoints(this WebApplication app)
    {
        app.MapPost("/api/repositories/{id}/scan", async (
            string id,
            StorageService storage,
            ProjectDiscoveryService discovery,
            CancellationToken ct) =>
        {
            var configResult = await storage.GetConfigAsync(ct).ConfigureAwait(false);
            if (configResult.IsCorrupt || configResult.Config is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Configuration is corrupt",
                    detail: "Restore config.json from backup before scanning repositories.");
            }

            var repo = configResult.Config.Applications
                .SelectMany(a => a.Repositories)
                .FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));

            if (repo is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Repository not found",
                    detail: $"Repository '{id}' was not found.");
            }

            var state = await storage.GetStateAsync(ct).ConfigureAwait(false);
            var effectivePath = LaunchService.ResolveRepositoryPath(repo, state);
            if (string.IsNullOrWhiteSpace(effectivePath) || !Directory.Exists(effectivePath))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Repository folder missing",
                    detail: string.IsNullOrWhiteSpace(effectivePath)
                        ? $"Repository '{repo.Name}' has no local folder configured."
                        : $"Repository folder does not exist: '{effectivePath}'.");
            }

            var scan = await discovery.ScanDirectoryAsync(effectivePath, state, ct).ConfigureAwait(false);
            return Results.Ok(scan);
        });

        app.MapPost("/api/discovery/master-folder", async (
            MasterFolderScanRequest request,
            StorageService storage,
            ProjectDiscoveryService discovery,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.MasterFolderPath))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Master folder required",
                    detail: "Specify a master folder path to scan.");
            }

            var state = await storage.GetStateAsync(ct).ConfigureAwait(false);
            MasterFolderScanResult scan;
            try
            {
                scan = await discovery.ScanMasterFolderAsync(request.MasterFolderPath, state, ct).ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Master folder not found",
                    detail: ex.Message);
            }

            if (!request.CreateApplication)
            {
                return Results.Ok(new { scan, createdConfig = (AppConfig?)null });
            }

            var configResult = await storage.GetConfigAsync(ct).ConfigureAwait(false);
            if (configResult.IsCorrupt || configResult.Config is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Configuration is corrupt",
                    detail: "Restore config.json before creating an application.");
            }

            var appName = string.IsNullOrWhiteSpace(request.AppName)
                ? scan.SuggestedAppName
                : request.AppName.Trim();

            var newApp = new ApplicationRecord
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = appName,
                Description = $"Auto-discovered from {scan.MasterFolderPath}",
                Repositories =
                [
                    new RepositoryRecord
                    {
                        Id = Guid.NewGuid().ToString("D"),
                        Name = "Backend",
                        Type = "backend",
                        LocalPath = scan.BackendPath,
                        Ide = "visualStudio"
                    },
                    new RepositoryRecord
                    {
                        Id = Guid.NewGuid().ToString("D"),
                        Name = "Frontend",
                        Type = "frontend",
                        LocalPath = scan.FrontendPath,
                        Ide = "vsCode"
                    },
                    new RepositoryRecord
                    {
                        Id = Guid.NewGuid().ToString("D"),
                        Name = "SQL",
                        Type = "sql",
                        LocalPath = scan.SqlPath,
                        Ide = "ssms"
                    }
                ],
                Environments =
                [
                    new EnvironmentRecord { Id = Guid.NewGuid().ToString("D"), Name = "DEV", Order = 1, IsProduction = false },
                    new EnvironmentRecord { Id = Guid.NewGuid().ToString("D"), Name = "QA", Order = 2, IsProduction = false },
                    new EnvironmentRecord { Id = Guid.NewGuid().ToString("D"), Name = "PROD", Order = 3, IsProduction = true }
                ]
            };

            try
            {
                var updated = await storage.CreateApplicationAsync(
                    request.ExpectedRevision ?? configResult.Config.Revision,
                    newApp,
                    ct).ConfigureAwait(false);
                return Results.Ok(new { scan, createdConfig = updated, application = newApp });
            }
            catch (StorageConflictException ex)
            {
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Revision conflict", detail: ex.Message);
            }
            catch (StorageValidationException ex)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Validation failed", detail: ex.Message);
            }
        });
    }
}
