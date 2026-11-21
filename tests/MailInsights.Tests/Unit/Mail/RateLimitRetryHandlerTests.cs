using System.Net;
using System.Text;
using FluentAssertions;
using MailInsights.Mail;
using MailInsights.Mail.Gmail;

namespace MailInsights.Tests.Unit.Mail;

public class RateLimitRetryHandlerTests
{
    private const string RateLimitBody = """{"error":{"code":403,"errors":[{"reason":"userRateLimitExceeded"}]}}""";

    [Fact]
    public async Task Retries_429_with_exponential_backoff_and_jitter_until_success()
    {
        var inner = new ScriptedHandler(HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
        var delays = new List<TimeSpan>();
        using var client = Client(inner, delays, random: 0.0);

        using var response = await client.GetAsync(new Uri("https://gmail.googleapis.com/gmail/v1/users/me/messages"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Calls.Should().Be(3);
        delays.Should().Equal([TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1000)], "base 1s doubled each retry, jitter factor 0.5");
    }

    [Theory]
    [InlineData("""{"error":{"code":403,"errors":[{"reason":"rateLimitExceeded"}]}}""", true)]
    [InlineData(RateLimitBody, true)]
    [InlineData("""{"error":{"code":403,"errors":[{"reason":"insufficientPermissions"}]}}""", false)]
    public async Task Retries_403_only_for_rate_limit_reasons(string body, bool retried)
    {
        var inner = new ScriptedHandler((HttpStatusCode.Forbidden, body), (HttpStatusCode.OK, "{}"));
        using var client = Client(inner, []);

        using var response = await client.GetAsync(new Uri("https://gmail.googleapis.com/gmail/v1/users/me/messages"));

        inner.Calls.Should().Be(retried ? 2 : 1);
        response.StatusCode.Should().Be(retried ? HttpStatusCode.OK : HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Gives_up_after_max_attempts_and_returns_the_last_response()
    {
        var inner = new ScriptedHandler(Enumerable.Repeat(HttpStatusCode.TooManyRequests, 10).ToArray());
        using var client = Client(inner, [], policy: new RetryPolicy { MaxAttempts = 3 });

        using var response = await client.GetAsync(new Uri("https://gmail.googleapis.com/gmail/v1/users/me/messages"));

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        inner.Calls.Should().Be(3);
    }

    [Fact]
    public async Task Honours_retry_after_capped_at_the_max_delay()
    {
        var inner = new ScriptedHandler(HttpStatusCode.TooManyRequests, HttpStatusCode.OK) { RetryAfterSeconds = 600 };
        var delays = new List<TimeSpan>();
        using var client = Client(inner, delays, policy: new RetryPolicy { MaxDelay = TimeSpan.FromSeconds(20) });

        await client.GetAsync(new Uri("https://gmail.googleapis.com/gmail/v1/users/me/messages"));

        delays.Should().Equal(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Cancellation_stops_the_wait()
    {
        var inner = new ScriptedHandler(HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
        using var cts = new CancellationTokenSource();
        using var handler = new RateLimitRetryHandler("gmail", GmailRateLimit.OperationOf, GmailRateLimit.IsRateLimited, delay: (_, ct) =>
        {
            cts.Cancel();
            return Task.Delay(Timeout.Infinite, ct);
        })
        { InnerHandler = inner };
        using var client = new HttpClient(handler);

        var act = () => client.GetAsync(new Uri("https://gmail.googleapis.com/gmail/v1/users/me/messages"), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        inner.Calls.Should().Be(1);
    }

    [Theory]
    [InlineData(1, 0.0, 500)]
    [InlineData(1, 1.0, 1000)]
    [InlineData(3, 0.0, 2000)]
    [InlineData(10, 1.0, 32000)]
    public void Delay_is_exponential_capped_and_jittered(int retry, double random, int expectedMs)
    {
        RetryPolicy.Default.DelayFor(retry, random).Should().Be(TimeSpan.FromMilliseconds(expectedMs));
    }

    [Theory]
    [InlineData("https://gmail.googleapis.com/gmail/v1/users/me/messages?q=x", "list")]
    [InlineData("https://gmail.googleapis.com/gmail/v1/users/me/messages/abc?format=full", "get")]
    [InlineData("https://gmail.googleapis.com/batch/gmail/v1", "get_batch")]
    [InlineData("https://gmail.googleapis.com/gmail/v1/users/me/profile", "profile")]
    public void Operation_comes_from_the_path_only(string url, string operation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        GmailRateLimit.OperationOf(request).Should().Be(operation);
    }

    private static HttpClient Client(HttpMessageHandler inner, List<TimeSpan> delays, double random = 0.5, RetryPolicy? policy = null) =>
        new(new RateLimitRetryHandler(
            "gmail",
            GmailRateLimit.OperationOf,
            GmailRateLimit.IsRateLimited,
            policy,
            (d, _) =>
            {
                delays.Add(d);
                return Task.CompletedTask;
            },
            () => random)
        { InnerHandler = inner });

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _responses;

        public ScriptedHandler(params HttpStatusCode[] statuses)
            : this(statuses.Select(s => (s, s == HttpStatusCode.OK ? "{}" : """{"error":{"code":429}}""")).ToArray())
        {
        }

        public ScriptedHandler(params (HttpStatusCode Status, string Body)[] responses) => _responses = new(responses);

        public int Calls { get; private set; }

        public int? RetryAfterSeconds { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var (status, body) = _responses.Dequeue();
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (RetryAfterSeconds is { } seconds && status == HttpStatusCode.TooManyRequests)
            {
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            }

            return Task.FromResult(response);
        }
    }
}
