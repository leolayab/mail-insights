using Microsoft.Extensions.AI;

namespace MailInsights.Api.Pipeline;

/// <summary>
/// Stand-in model client when no Llm settings are configured (rules-only mode). Every call fails, so the pipeline
/// sends the email to review with ModelError instead of guessing.
/// </summary>
internal sealed class UnavailableChatClient : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("No model configured (rules-only mode).");

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("No model configured (rules-only mode).");

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
