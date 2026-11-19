using FluentAssertions;
using MailInsights.Agents;
using MailInsights.Agents.Providers;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;

namespace MailInsights.Tests.Unit.Agents.Providers;

public class LlmProviderStrategyTests
{
    private static LlmOptions Azure() => new()
    {
        Provider = LlmProvider.AzureOpenAI,
        Endpoint = "https://example.openai.azure.com/",
        ClassifierDeployment = "small",
        ExtractorDeployment = "medium",
        ApiKey = "test-key",
    };

    private static LlmOptions Claude() => new()
    {
        Provider = LlmProvider.Anthropic,
        ClassifierDeployment = "claude-haiku-5-5",
        ExtractorDeployment = "claude-sonnet-5-5",
        ApiKey = "test-key",
    };

    [Fact]
    public void Every_provider_has_exactly_one_strategy()
    {
        LlmProviders.All.Should().BeEquivalentTo(Enum.GetValues<LlmProvider>());
        foreach (var provider in Enum.GetValues<LlmProvider>())
        {
            LlmProviders.For(provider).Provider.Should().Be(provider);
        }
    }

    [Fact]
    public void Azure_OpenAI_is_the_default_provider() =>
        new LlmOptions().Provider.Should().Be(LlmProvider.AzureOpenAI);

    [Fact]
    public void Azure_requires_endpoint_and_both_deployments()
    {
        new LlmOptions().MissingSettings().Should()
            .Equal("Llm:Endpoint", "Llm:ClassifierDeployment", "Llm:ExtractorDeployment");
        Azure().MissingSettings().Should().BeEmpty();
    }

    [Fact]
    public void Anthropic_requires_both_models_and_a_key_but_no_endpoint()
    {
        Claude().MissingSettings().Should().BeEmpty();
        Claude().Invoking(o => o.Validate()).Should().NotThrow();

        var noModels = Claude();
        noModels.ClassifierDeployment = null;
        noModels.ExtractorDeployment = " ";
        noModels.MissingSettings().Should().Equal("Llm:ClassifierDeployment", "Llm:ExtractorDeployment");
    }

    [Fact]
    public void Anthropic_key_can_come_from_ANTHROPIC_API_KEY()
    {
        var options = Claude();
        options.ApiKey = null;
        var fromEnvironment = Environment.GetEnvironmentVariable(AnthropicStrategy.ApiKeyEnvironmentVariable);

        if (string.IsNullOrWhiteSpace(fromEnvironment))
        {
            options.MissingSettings().Should().Equal("Llm:ApiKey");
        }
        else
        {
            options.MissingSettings().Should().BeEmpty();
        }
    }

    [Theory]
    [InlineData(LlmProvider.AzureOpenAI, "http://insecure.example/")]
    [InlineData(LlmProvider.AzureOpenAI, "not a url")]
    [InlineData(LlmProvider.Anthropic, "http://insecure.example/")]
    public void Endpoints_must_be_https(LlmProvider provider, string endpoint)
    {
        var options = provider == LlmProvider.Anthropic ? Claude() : Azure();
        options.Endpoint = endpoint;

        options.Invoking(o => o.Validate()).Should().Throw<InvalidOperationException>().WithMessage("*https*");
    }

    [Theory]
    [InlineData("https://your-resource.openai.azure.com/")]
    [InlineData("https://myco.openai.azure.com/")]
    [InlineData("https://myco.cognitiveservices.azure.com/")]
    public void Anthropic_rejects_an_azure_endpoint_with_a_clear_message(string endpoint)
    {
        var options = Claude();
        options.Endpoint = endpoint;

        options.Invoking(o => o.Validate()).Should().Throw<InvalidOperationException>()
            .WithMessage("*Azure OpenAI URL*leave it empty for Anthropic*");
    }

    [Fact]
    public void Anthropic_accepts_a_custom_base_url()
    {
        var options = Claude();
        options.Endpoint = "https://llm-gateway.example.com/";

        options.Invoking(o => o.Validate()).Should().NotThrow();
    }

    [Theory]
    [InlineData(LlmProvider.AzureOpenAI, "Endpoint", "https://your-resource.openai.azure.com/")]
    [InlineData(LlmProvider.AzureOpenAI, "ClassifierDeployment", "your-small-model-deployment")]
    [InlineData(LlmProvider.AzureOpenAI, "ExtractorDeployment", "your-medium-model-deployment")]
    [InlineData(LlmProvider.Anthropic, "ClassifierDeployment", "your-small-model-deployment")]
    public void Unedited_env_example_placeholders_are_rejected(LlmProvider provider, string setting, string value)
    {
        var options = provider == LlmProvider.Anthropic ? Claude() : Azure();
        typeof(LlmOptions).GetProperty(setting)!.SetValue(options, value);

        options.Invoking(o => o.Validate()).Should().Throw<InvalidOperationException>()
            .WithMessage($"*Llm:{setting}*placeholder*");
    }

    [Fact]
    public void Non_positive_limits_are_rejected()
    {
        var options = Azure();
        options.MaxOutputTokens = 0;

        options.Invoking(o => o.Validate()).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Max_output_tokens_default_depends_on_the_provider()
    {
        Azure().EffectiveMaxOutputTokens.Should().Be(800);
        Claude().EffectiveMaxOutputTokens.Should().Be(2_000, "adaptive thinking shares the output budget");

        var explicitLimit = Claude();
        explicitLimit.MaxOutputTokens = 1_234;
        explicitLimit.EffectiveMaxOutputTokens.Should().Be(1_234);
    }

    [Fact]
    public void Azure_sends_temperature_zero_and_no_reasoning()
    {
        var chat = new ChatOptions();

        LlmProviders.For(LlmProvider.AzureOpenAI).ConfigureChatOptions(chat, Azure());

        chat.Temperature.Should().Be(0f);
        chat.Reasoning.Should().BeNull();
    }

    [Fact]
    public void Anthropic_sends_no_temperature_and_low_effort_thinking_by_default()
    {
        var chat = new ChatOptions { Temperature = 0.5f };

        LlmProviders.For(LlmProvider.Anthropic).ConfigureChatOptions(chat, Claude());

        chat.Temperature.Should().BeNull("current Claude models reject sampling settings");
        chat.Reasoning!.Effort.Should().Be(ReasoningEffort.Low);
    }

    [Fact]
    public void Anthropic_reasoning_effort_is_configurable()
    {
        var options = Claude();
        options.ReasoningEffort = ReasoningEffort.None;
        var chat = new ChatOptions();

        LlmProviders.For(LlmProvider.Anthropic).ConfigureChatOptions(chat, options);

        chat.Reasoning!.Effort.Should().Be(ReasoningEffort.None);
    }

    [Fact]
    public void Settings_bind_from_configuration_case_insensitively()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Llm:Provider"] = "anthropic",
                ["Llm:ReasoningEffort"] = "None",
                ["Llm:MaxOutputTokens"] = string.Empty,
                ["Llm:ClassifierDeployment"] = "claude-haiku-5-5",
            })
            .Build();
        var options = new LlmOptions();

        configuration.GetSection(LlmOptions.SectionName).Bind(options);

        options.Provider.Should().Be(LlmProvider.Anthropic);
        options.ReasoningEffort.Should().Be(ReasoningEffort.None);
        options.MaxOutputTokens.Should().BeNull("an empty value (docker compose default) means the provider default");
        options.ClassifierDeployment.Should().Be("claude-haiku-5-5");
    }

    [Fact]
    public void Generic_network_failures_are_transient_for_every_provider()
    {
        foreach (var provider in Enum.GetValues<LlmProvider>())
        {
            var strategy = LlmProviders.For(provider);
            ResilientAgentCall.IsTransient(new TimeoutException(), strategy).Should().BeTrue();
            ResilientAgentCall.IsTransient(new HttpRequestException("down"), strategy).Should().BeTrue();
            ResilientAgentCall.IsTransient(new HttpRequestException("no", null, System.Net.HttpStatusCode.Unauthorized), strategy).Should().BeFalse();
            ResilientAgentCall.IsTransient(new InvalidOperationException(), strategy).Should().BeFalse();
        }
    }
}
