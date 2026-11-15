using System.Net;
using System.Text;

namespace MailInsights.Tests.Support;

/// <summary>One HTTP request as the SDK sent it.</summary>
internal sealed record CapturedRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, string Body);

/// <summary>
/// Fake HTTP endpoint for provider SDKs: records each request and answers from a queue of (status, JSON body).
/// Lets tests check the exact wire format each provider strategy produces, with no network and no key.
/// </summary>
internal sealed class CapturingHttpHandler : HttpMessageHandler
{
    private readonly Queue<(HttpStatusCode Status, string Body)> _responses = new();
    private readonly List<CapturedRequest> _requests = [];

    public IReadOnlyList<CapturedRequest> Requests => _requests;

    public CapturingHttpHandler Respond(HttpStatusCode status, string json)
    {
        _responses.Enqueue((status, json));
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .GroupBy(h => h.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => string.Join(",", g.SelectMany(h => h.Value)), StringComparer.OrdinalIgnoreCase);
        _requests.Add(new CapturedRequest(request.Method, request.RequestUri!, headers, body));

        if (!_responses.TryDequeue(out var response))
        {
            throw new InvalidOperationException($"CapturingHttpHandler: unexpected request #{_requests.Count}.");
        }

        return new HttpResponseMessage(response.Status)
        {
            Content = new StringContent(response.Body, Encoding.UTF8, "application/json"),
            RequestMessage = request,
        };
    }
}
