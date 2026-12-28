using Aidw.Domain.Budgets;
using Aidw.Domain.Policy;
using Aidw.Domain.Projects;
using Aidw.Infrastructure.Persistence;
using Aidw.Infrastructure.Workflow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace Aidw.Infrastructure.Ai;

public sealed class AiOptions
{
    public const string Section = "Ai";
    /// <summary>Prices per model, in US dollars per million tokens. Unknown models use <see cref="DefaultPrice"/>.</summary>
    public Dictionary<string, PriceOptions> Prices { get; set; } = new();
    public PriceOptions DefaultPrice { get; set; } = new() { InputPerMillion = 3m, OutputPerMillion = 15m };
    public int MaxOutputTokensPerCall { get; set; } = 16_000;
    public int CallTimeoutSeconds { get; set; } = 180;
}

public sealed class PriceOptions
{
    public decimal InputPerMillion { get; set; }
    public decimal OutputPerMillion { get; set; }
}

public sealed class BudgetExceededException(BudgetCheck check) : Exception($"Budget check failed: {check}.")
{
    public BudgetCheck Check { get; } = check;
}

public sealed record AgentCallResult(string Text, Guid AgentRunId, long TokensIn, long TokensOut, decimal CostUsd);

public interface IModelGateway
{
    /// <summary>
    /// Calls the project's model for one agent. Checks the task and project budgets first (worst case),
    /// limits concurrency per platform and project, and records usage, cost and audit in one transaction.
    /// </summary>
    Task<AgentCallResult> CompleteAsync(DevTask task, ActorKind agent, string systemPrompt, string userPrompt, CancellationToken ct);
}

public sealed class ModelGateway(
    AidwDbContext db,
    IChatClient chat,
    AiConcurrencyLimiter limiter,
    AuditWriter audit,
    IOptions<AiOptions> options,
    TimeProvider clock) : IModelGateway
{
    private static readonly SimulatedChatClient StandIn = new();

    public async Task<AgentCallResult> CompleteAsync(DevTask task, ActorKind agent, string systemPrompt, string userPrompt, CancellationToken ct)
    {
        db.Scope.EnsureOwned(task);
        var opts = options.Value;
        var settings = (await db.ProjectSettingRows.AsNoTracking().SingleAsync(ct)).Settings;
        // A local model replaces the project's model: record its real name, and it costs nothing.
        var local = chat.GetService(typeof(ChatClientMetadata)) as ChatClientMetadata;
        // Only the Planner and the Coder use the local model. The other agents' answers are not used yet, so they stay simulated.
        var standIn = local is not null && agent is not (ActorKind.Planner or ActorKind.Coder);
        var client = standIn ? StandIn : chat;
        var modelName = standIn ? "simulated" : local?.DefaultModelId ?? settings.Model;
        var priceOpt = local is not null ? new PriceOptions()
            : opts.Prices.TryGetValue(modelName, out var p) ? p : opts.DefaultPrice;
        var price = new ModelPrice(modelName, priceOpt.InputPerMillion, priceOpt.OutputPerMillion);

        // Fresh usage numbers: other steps of this task may have spent since it was loaded.
        var used = await db.Tasks.AsNoTracking().Where(t => t.Id == task.Id)
            .Select(t => new { t.TokensUsed, t.CostUsedUsd, t.ActiveSeconds, t.TokenBudget, t.CostBudgetUsd })
            .SingleAsync(ct);
        var month = MonthOf(clock.GetUtcNow());
        var projectSpent = await db.ProjectUsage.AsNoTracking().Where(u => u.Month == month).Select(u => (decimal?)u.CostUsd).SingleOrDefaultAsync(ct) ?? 0m;

        var limits = new BudgetLimits(used.TokenBudget, used.CostBudgetUsd, opts.MaxOutputTokensPerCall, BudgetLimits.Default.MaxActiveTime);
        var check = BudgetGuard.CanCall(
            limits,
            new BudgetUsage(used.TokensUsed, used.CostUsedUsd, TimeSpan.FromSeconds(used.ActiveSeconds)),
            new ProjectMonthUsage(projectSpent, settings.MonthlyCostBudgetUsd),
            price,
            BudgetGuard.EstimateTokens(systemPrompt) + BudgetGuard.EstimateTokens(userPrompt));
        if (check != BudgetCheck.Ok) throw new BudgetExceededException(check);

        await using var slot = await limiter.AcquireAsync(task.ProjectId, settings.MaxConcurrentAiCalls, ct);

        var started = clock.GetUtcNow();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // A model on a small machine without a GPU needs minutes, not seconds.
        timeout.CancelAfter(TimeSpan.FromSeconds(local is null ? opts.CallTimeoutSeconds : Math.Max(opts.CallTimeoutSeconds, 900)));
        var response = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.System, systemPrompt), new ChatMessage(ChatRole.User, userPrompt)],
            new ChatOptions { ModelId = modelName, MaxOutputTokens = opts.MaxOutputTokensPerCall, Temperature = 0f, ResponseFormat = local is null || standIn ? null : ChatResponseFormat.Json },
            timeout.Token);

        var tokensIn = response.Usage?.InputTokenCount ?? BudgetGuard.EstimateTokens(systemPrompt + userPrompt);
        var tokensOut = response.Usage?.OutputTokenCount ?? BudgetGuard.EstimateTokens(response.Text);
        var cost = price.Cost(tokensIn, tokensOut);
        var ended = clock.GetUtcNow();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var run = new AgentRun
        {
            ProjectId = task.ProjectId,
            TaskId = task.Id,
            Agent = agent,
            Attempt = task.Attempt,
            Model = modelName,
            PromptVersionHash = Domain.Common.Hashing.Sha256(systemPrompt),
            Status = AgentRunStatus.Succeeded,
            TokensIn = tokensIn,
            TokensOut = tokensOut,
            CostUsd = cost,
            StartedAt = started,
            EndedAt = ended,
        };
        db.AgentRuns.Add(run);
        await db.Tasks.Where(t => t.Id == task.Id).ExecuteUpdateAsync(s => s
            .SetProperty(t => t.TokensUsed, t => t.TokensUsed + tokensIn + tokensOut)
            .SetProperty(t => t.CostUsedUsd, t => t.CostUsedUsd + cost), ct);
        var projectGuid = task.ProjectId.Value;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO aidw.project_usage ("ProjectId", "Month", "TokensIn", "TokensOut", "CostUsd")
            VALUES ({projectGuid}, {month}, {tokensIn}, {tokensOut}, {cost})
            ON CONFLICT ("ProjectId", "Month") DO UPDATE SET
                "TokensIn" = project_usage."TokensIn" + EXCLUDED."TokensIn",
                "TokensOut" = project_usage."TokensOut" + EXCLUDED."TokensOut",
                "CostUsd" = project_usage."CostUsd" + EXCLUDED."CostUsd"
            """, ct);
        await audit.AppendAsync(new AuditEntry("Agent", agent.ToString(), "agent.call", $"task:{task.Id}",
            Detail: $"model={modelName} in={tokensIn} out={tokensOut} cost={cost:0.000000}"), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new AgentCallResult(response.Text, run.Id, tokensIn, tokensOut, cost);
    }

    public static DateOnly MonthOf(DateTimeOffset t) => new(t.UtcDateTime.Year, t.UtcDateTime.Month, 1);
}
