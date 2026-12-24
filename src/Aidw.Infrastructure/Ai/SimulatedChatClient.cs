using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Aidw.Infrastructure.Ai;

/// <summary>
/// Phase 1 stand-in for a real model. Returns a short deterministic answer and realistic token counts,
/// so budgets, concurrency limits, usage and audit can be tested end to end without API keys.
/// Replaced by the Anthropic and OpenAI clients in Phase 3.
/// </summary>
public sealed class SimulatedChatClient : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var input = list.Sum(m => m.Text.Length) / 4 + 1;
        var text = $"[simulated] {list.LastOrDefault()?.Text.Split('\n').FirstOrDefault()}";
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, text))
        {
            ModelId = options?.ModelId ?? "simulated",
            Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = 400, TotalTokenCount = input + 400 },
        };
        return Task.FromResult(response);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}
