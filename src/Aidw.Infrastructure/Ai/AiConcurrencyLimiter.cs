using Aidw.Domain.Capacity;
using Aidw.Domain.Projects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Aidw.Infrastructure.Ai;

public sealed class CapacityOptions
{
    public const string Section = "Capacity";
    public int MaxActiveWorkflows { get; set; } = PlatformLimits.Default.MaxActiveWorkflows;
    public int MaxConcurrentAiCalls { get; set; } = PlatformLimits.Default.MaxConcurrentAiCalls;
    public int MaxConcurrentSandboxes { get; set; } = PlatformLimits.Default.MaxConcurrentSandboxes;
    public int AcquireTimeoutSeconds { get; set; } = 600;

    public PlatformLimits ToLimits() => new(MaxActiveWorkflows, MaxConcurrentAiCalls, MaxConcurrentSandboxes);
}

/// <summary>
/// Limits concurrent AI calls platform-wide and per project, across every worker process,
/// with PostgreSQL advisory locks: N slots = N lock keys; holding a key means holding a slot.
/// Uses the platform pool: these connections never carry a project and never read project tables.
/// </summary>
public sealed class AiConcurrencyLimiter(
    [FromKeyedServices(PlatformDataSources.PlatformKey)] NpgsqlDataSource dataSource,
    IOptions<CapacityOptions> options)
{
    private const int PlatformAiKey = 0x41494131; // "AIA1"

    public async Task<IAsyncDisposable> AcquireAsync(ProjectId project, int projectMax, CancellationToken ct)
    {
        var opts = options.Value;
        var conn = await dataSource.OpenConnectionAsync(ct);
        try
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(opts.AcquireTimeoutSeconds);
            var projectKey = project.Value.GetHashCode();
            while (true)
            {
                if (await TryTakeSlotAsync(conn, PlatformAiKey, opts.MaxConcurrentAiCalls, ct) is { } platformSlot)
                {
                    if (await TryTakeSlotAsync(conn, projectKey, Math.Max(1, projectMax), ct) is not null)
                        return new Lease(conn);
                    await UnlockAsync(conn, PlatformAiKey, platformSlot, ct);
                }
                if (DateTimeOffset.UtcNow > deadline)
                    throw new TimeoutException("No AI call slot became free in time.");
                await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            }
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    private static async Task<int?> TryTakeSlotAsync(NpgsqlConnection conn, int key, int slots, CancellationToken ct)
    {
        for (var i = 0; i < slots; i++)
        {
            await using var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(@k, @s)", conn);
            cmd.Parameters.AddWithValue("k", key);
            cmd.Parameters.AddWithValue("s", i);
            if (await cmd.ExecuteScalarAsync(ct) is true) return i;
        }
        return null;
    }

    private static async Task UnlockAsync(NpgsqlConnection conn, int key, int slot, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock(@k, @s)", conn);
        cmd.Parameters.AddWithValue("k", key);
        cmd.Parameters.AddWithValue("s", slot);
        await cmd.ExecuteScalarAsync(ct);
    }

    private sealed class Lease(NpgsqlConnection conn) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock_all()", conn);
                await cmd.ExecuteNonQueryAsync();
            }
            catch
            {
                // Could not release the locks: never return this connection to the pool.
                NpgsqlConnection.ClearPool(conn);
                throw;
            }
            finally
            {
                await conn.DisposeAsync();
            }
        }
    }
}
