using Aidw.Domain.Search;
using Aidw.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Aidw.Infrastructure.Jobs;

/// <summary>The code of a task's project, read from the one folder configured for it.</summary>
internal static class ProjectCode
{
    /// <summary>Null when no folder is set up or it cannot be read.</summary>
    public static async Task<FolderIndex?> ReadAsync(AidwDbContext db, IConfiguration config, ILogger log, DevTask task, CancellationToken ct)
    {
        var key = await db.Projects.AsNoTracking().Where(p => p.Id == task.ProjectId).Select(p => p.Key).SingleAsync(ct);
        var configured = config.GetSection("Search:Folders").GetChildren().Select(c => KeyValuePair.Create(c.Key, c.Value));
        if (CodeFolder.ForProject(configured, key, out var problem) is not { } folder)
        {
            log.LogInformation("Working without code: {Problem}", problem);
            return null;
        }
        try
        {
            return CodeFolder.Read(folder, task.ProjectId.Value);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            log.LogWarning(e, "The code folder of project {ProjectId} could not be read.", task.ProjectId);
            return null;
        }
    }
}
