using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;

namespace MailInsights.Tests.Support;

/// <summary>One request the fake received: the messages and options exactly as the agent sent them.</summary>
internal sealed record FakeChatCall(IReadOnlyList<ChatMessage> Messages, ChatOptions? Options)
{
    public string UserText => string.Join("\n", Messages.Where(m => m.Role == ChatRole.User).Select(m => m.Text));
}

/// <summary>
/// IChatClient that answers from a queue of canned responses, so tests and CI never need a real model or key.
/// An unexpected call (empty queue) throws, which makes "the model was never called" easy to assert.
/// </summary>
internal sealed class FakeChatClient : IChatClient
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Queue<Func<FakeChatCall, CancellationToken, Task<ChatResponse>>> _responses = new();
    private readonly List<FakeChatCall> _calls = [];
    private Action<FakeChatCall>? _onCall;

    public IReadOnlyList<FakeChatCall> Calls => _calls;

    public int CallCount => _calls.Count;

    /// <summary>Replies with this raw text (valid JSON or not).</summary>
    public FakeChatClient Returns(string text, int inputTokens = 100, int outputTokens = 20)
    {
        _responses.Enqueue((_, _) => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text))
        {
            Usage = new UsageDetails
            {
                InputTokenCount = inputTokens,
                OutputTokenCount = outputTokens,
                TotalTokenCount = inputTokens + outputTokens,
            },
        }));
        return this;
    }

    /// <summary>Replies with <paramref name="value"/> serialized as camelCase JSON with string enums.</summary>
    public FakeChatClient ReturnsJson(object value, int inputTokens = 100, int outputTokens = 20) =>
        Returns(JsonSerializer.Serialize(value, Json), inputTokens, outputTokens);

    /// <summary>Runs <paramref name="onCall"/> on every call before answering (for example to advance a clock).</summary>
    public FakeChatClient OnEachCall(Action<FakeChatCall> onCall)
    {
        _onCall = onCall;
        return this;
    }

    public FakeChatClient Throws(Exception exception)
    {
        _responses.Enqueue((_, _) => Task.FromException<ChatResponse>(exception));
        return this;
    }

    /// <summary>Never answers; only the cancellation token ends the call (to test timeouts).</summary>
    public FakeChatClient Hangs()
    {
        _responses.Enqueue(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        });
        return this;
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var call = new FakeChatCall(messages.ToList(), options);
        _calls.Add(call);
        _onCall?.Invoke(call);
        if (!_responses.TryDequeue(out var respond))
        {
            throw new InvalidOperationException($"FakeChatClient: unexpected call #{_calls.Count} (no canned response left).");
        }

        return respond(call, cancellationToken);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The agents use non-streaming structured output.");

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
}
