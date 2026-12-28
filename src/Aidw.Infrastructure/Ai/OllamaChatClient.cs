using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Aidw.Infrastructure.Ai;

/// <summary>A minimal client for a model served by Ollama on this machine (POST /api/chat). No key and no extra package.</summary>
public sealed class OllamaChatClient(Uri url, string model) : IChatClient
{
    /// <summary>Small limits: the target machine has no GPU and 8 GB of memory.</summary>
    private const int ContextWindow = 8192;
    private const int MaxAnswerTokens = 1200;

    // The caller's cancellation token sets the time limit; HttpClient's default of 100 seconds is too short here.
    private readonly HttpClient _http = new() { BaseAddress = url, Timeout = Timeout.InfiniteTimeSpan };
    private readonly ChatClientMetadata _metadata = new("ollama", url, model);

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var request = new Dictionary<string, object>
        {
            ["model"] = model,
            ["stream"] = false,
            ["messages"] = messages.Select(m => new { role = m.Role.Value, content = m.Text }).ToArray(),
            ["options"] = new { temperature = 0, num_ctx = ContextWindow, num_predict = Math.Min(options?.MaxOutputTokens ?? MaxAnswerTokens, MaxAnswerTokens) },
        };
        if (options?.ResponseFormat is ChatResponseFormatJson) request["format"] = "json";

        using var reply = await _http.PostAsJsonAsync("/api/chat", request, cancellationToken);
        if (!reply.IsSuccessStatusCode)
            throw new InvalidOperationException($"Ollama answered {(int)reply.StatusCode}. Is the model '{model}' pulled?");

        using var document = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(cancellationToken));
        var root = document.RootElement;
        var text = root.GetProperty("message").GetProperty("content").GetString() ?? "";
        long? input = root.TryGetProperty("prompt_eval_count", out var i) ? i.GetInt64() : null;
        long? output = root.TryGetProperty("eval_count", out var o) ? o.GetInt64() : null;

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, text))
        {
            ModelId = model,
            Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = output, TotalTokenCount = input + output },
        };
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is not null ? null
        : serviceType == typeof(ChatClientMetadata) ? _metadata
        : serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() => _http.Dispose();
}
