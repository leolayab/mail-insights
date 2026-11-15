using FluentAssertions;
using MailInsights.Agents;

namespace MailInsights.Tests.Unit.Agents;

public class LlmOptionsTests
{
    [Fact]
    public void Empty_options_list_every_required_setting()
    {
        new LlmOptions().MissingSettings().Should()
            .Equal("Llm:Endpoint", "Llm:ClassifierDeployment", "Llm:ExtractorDeployment");
    }

    [Fact]
    public void Complete_options_validate()
    {
        var options = new LlmOptions { Endpoint = "https://x.openai.azure.com/", ClassifierDeployment = "a", ExtractorDeployment = "b" };

        options.MissingSettings().Should().BeEmpty();
        options.Invoking(o => o.Validate()).Should().NotThrow();
    }

    [Theory]
    [InlineData("http://x.openai.azure.com/")]
    [InlineData("not a url")]
    public void Endpoint_must_be_https(string endpoint)
    {
        var options = new LlmOptions { Endpoint = endpoint, ClassifierDeployment = "a", ExtractorDeployment = "b" };

        options.Invoking(o => o.Validate()).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Non_positive_timeout_is_rejected()
    {
        var options = new LlmOptions { Endpoint = "https://x/", ClassifierDeployment = "a", ExtractorDeployment = "b", TimeoutSeconds = 0 };

        options.Invoking(o => o.Validate()).Should().Throw<InvalidOperationException>();
    }
}
