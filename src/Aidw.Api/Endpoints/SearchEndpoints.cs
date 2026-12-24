using Aidw.Domain.Search;
using Aidw.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aidw.Api.Endpoints;

public sealed record SearchHitDto(string FilePath, int StartLine, int EndLine, string? Symbol, string Content);
public sealed record SearchResultDto(int Files, bool Truncated, int ContextTokens, int ContextBudget, IReadOnlyList<SearchHitDto> Hits);

public static class SearchEndpoints
{
    /// <summary>
    /// Code search over the project's local folder. The folder comes only from server configuration
    /// (Search:Folders:{project key}), never from a request. Nothing is stored or sent anywhere.
    /// </summary>
    public static void MapSearchEndpoints(this RouteGroupBuilder p)
    {
        p.MapGet("/search", async (string? q, HttpContext http, AidwDbContext db, IConfiguration config, ILoggerFactory logs, CancellationToken ct) =>
        {
            var access = ProjectAccess.From(http);
            if (string.IsNullOrWhiteSpace(q) || q.Length > 200)
                return Results.Problem(statusCode: 400, title: "Search text needed", detail: "Type up to 200 characters to search for.");

            var key = await db.Projects.AsNoTracking().Where(x => x.Id == access.ProjectId).Select(x => x.Key).SingleAsync(ct);
            var folders = config.GetSection("Search:Folders").GetChildren()
                .Where(c => !string.IsNullOrWhiteSpace(c.Value))
                .ToDictionary(c => c.Key, c => c.Value!, StringComparer.OrdinalIgnoreCase);

            if (!folders.TryGetValue(key, out var folder) || !Path.IsPathFullyQualified(folder))
                return Problem($"Search is not set up for this project. Set Search:Folders:{key} to the full path of its code.");

            // Two projects must never read the same files.
            if (folders.Any(f => !f.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && CodeFolder.Overlaps(folder, f.Value)))
                return Problem("This project's code folder overlaps another project's folder. Each project needs its own.");

            try
            {
                var index = CodeFolder.Read(folder, access.ProjectId.Value);
                var ranked = KeywordSearch.Rank(index.Chunks, q);
                var pack = ContextPackBuilder.Build(access.ProjectId.Value, index.SnapshotId, ranked);
                return Results.Ok(new SearchResultDto(index.Files, index.Truncated, pack.Tokens, pack.TokenBudget,
                    pack.Chunks.Select(c => new SearchHitDto(c.FilePath, c.StartLine, c.EndLine, c.Symbol, c.Content)).ToList()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // The message can contain server paths, so it goes to the log and not to the caller.
                logs.CreateLogger("Search").LogWarning(e, "Could not read the code folder of project {ProjectId}.", access.ProjectId);
                return Problem("The code folder could not be read. Check the Api log.");
            }
        });
    }

    private static IResult Problem(string detail) => Results.Problem(statusCode: 409, title: "Search unavailable", detail: detail);
}
