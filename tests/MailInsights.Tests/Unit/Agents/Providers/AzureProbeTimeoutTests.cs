using System.Diagnostics;
using Azure.Core;
using FluentAssertions;
using MailInsights.Agents;
using MailInsights.Agents.Providers;

namespace MailInsights.Tests.Unit.Agents.Providers;

/// <summary>The Azure OpenAI health probe: the timeout also covers getting a keyless (Entra ID) token.</summary>
public class AzureProbeTimeoutTests
{
    [Fact]
    public async Task A_stalled_keyless_credential_is_stopped_by_the_probe_timeout()
    {
        var strategy = new AzureOpenAIStrategy(new HangingCredential());
        var options = new LlmOptions
        {
            Provider = LlmProvider.AzureOpenAI,
            Endpoint = "https://example.openai.azure.com/",
            ClassifierDeployment = "small",
            ExtractorDeployment = "medium",
            TimeoutSeconds = 1,
        };
        using var http = new HttpClient(new CapturingHttpHandler());
        var watch = Stopwatch.StartNew();

        var probe = () => strategy.ProbeAsync(options, http, CancellationToken.None);

        await probe.Should().ThrowAsync<OperationCanceledException>();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "the 1 s timeout must cover the token request");
    }

    private sealed class HangingCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public override async ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }
}
