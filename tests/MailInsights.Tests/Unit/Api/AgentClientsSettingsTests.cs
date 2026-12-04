using FluentAssertions;
using MailInsights.Api.Pipeline;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailInsights.Tests.Unit.Api;

/// <summary>Rules-only on purpose (nothing set) versus incomplete model settings (some set, some missing).</summary>
public class AgentClientsSettingsTests
{
    [Fact]
    public void No_model_settings_is_intentionally_rules_only()
    {
        using var clients = Build(new() { ["Llm:Provider"] = "AzureOpenAI", ["Llm:ReasoningEffort"] = "Low", ["Llm:TimeoutSeconds"] = "30" });

        clients.ModelConfigured.Should().BeFalse();
        clients.IncompleteSettings.Should().BeEmpty();
        clients.ConfigurationError.Should().BeNull();
    }

    [Fact]
    public void Model_ids_without_a_key_are_incomplete_and_name_only_the_missing_setting()
    {
        using var clients = Build(new()
        {
            ["Llm:Provider"] = "Anthropic",
            ["Llm:ClassifierDeployment"] = "claude-haiku-5-5",
            ["Llm:ExtractorDeployment"] = "claude-sonnet-5-5",
        });

        clients.ModelConfigured.Should().BeFalse("runs stay rules-only as before");
        clients.IncompleteSettings.Should().Equal("Llm:ApiKey");
    }

    private static AgentClients Build(Dictionary<string, string?> settings) => AgentClients.FromConfiguration(
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
        NullLogger.Instance);
}
