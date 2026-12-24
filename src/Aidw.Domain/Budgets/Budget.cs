namespace Aidw.Domain.Budgets;

/// <summary>Token and cost limits of one task. Defaults are from "Reliability controls" in the v2.0 specification.</summary>
public sealed record BudgetLimits(long MaxTokens, decimal MaxCostUsd, int MaxOutputTokensPerCall, TimeSpan MaxActiveTime)
{
    public static readonly BudgetLimits Default = new(600_000, 3.00m, 16_000, TimeSpan.FromMinutes(90));
}

public sealed record BudgetUsage(long Tokens, decimal CostUsd, TimeSpan ActiveTime);

/// <summary>Price of one model, in US dollars per million tokens.</summary>
public sealed record ModelPrice(string Model, decimal InputPerMillion, decimal OutputPerMillion)
{
    public decimal Cost(long inputTokens, long outputTokens) =>
        (inputTokens * InputPerMillion + outputTokens * OutputPerMillion) / 1_000_000m;
}

public enum BudgetCheck
{
    Ok,
    TokensExceeded,
    CostExceeded,
    TimeExceeded,
    ProjectMonthlyCostExceeded,
}

/// <summary>A project's AI spending in the current month, from ProjectUsage.</summary>
public sealed record ProjectMonthUsage(decimal CostUsd, decimal MonthlyBudgetUsd);

public static class BudgetGuard
{
    /// <summary>
    /// Checks a model call before it is made, using its worst case: all input tokens plus the maximum output tokens.
    /// This way no call can push a task past its budget.
    /// </summary>
    public static BudgetCheck CanCall(BudgetLimits limits, BudgetUsage used, ModelPrice price, long inputTokens)
    {
        if (used.ActiveTime >= limits.MaxActiveTime) return BudgetCheck.TimeExceeded;
        var worstTokens = inputTokens + limits.MaxOutputTokensPerCall;
        if (used.Tokens + worstTokens > limits.MaxTokens) return BudgetCheck.TokensExceeded;
        if (used.CostUsd + price.Cost(inputTokens, limits.MaxOutputTokensPerCall) > limits.MaxCostUsd) return BudgetCheck.CostExceeded;
        return BudgetCheck.Ok;
    }

    /// <summary>Checks both the task budget and the project's monthly budget, using the call's worst-case cost.</summary>
    public static BudgetCheck CanCall(BudgetLimits limits, BudgetUsage used, ProjectMonthUsage project, ModelPrice price, long inputTokens)
    {
        var task = CanCall(limits, used, price, inputTokens);
        if (task != BudgetCheck.Ok) return task;
        var worst = price.Cost(inputTokens, limits.MaxOutputTokensPerCall);
        return project.CostUsd + worst > project.MonthlyBudgetUsd ? BudgetCheck.ProjectMonthlyCostExceeded : BudgetCheck.Ok;
    }

    public static BudgetCheck AfterUsage(BudgetLimits limits, BudgetUsage used)
    {
        if (used.ActiveTime >= limits.MaxActiveTime) return BudgetCheck.TimeExceeded;
        if (used.Tokens > limits.MaxTokens) return BudgetCheck.TokensExceeded;
        if (used.CostUsd > limits.MaxCostUsd) return BudgetCheck.CostExceeded;
        return BudgetCheck.Ok;
    }

    /// <summary>Rough input token estimate (4 characters per token) used only for the pre-call check.</summary>
    public static long EstimateTokens(string text) => (text.Length + 3) / 4;
}
