using FluentAssertions;
using MailInsights.Agents;
using MailInsights.Evals;

namespace MailInsights.Tests.Unit.Evals;

public class PromptHashTests
{
    [Fact]
    public void Hash_is_a_lowercase_sha256_hex_string()
    {
        PromptHash.Of("abc").Should().Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    }

    [Fact]
    public void Hash_changes_when_the_instructions_text_changes()
    {
        var original = AgentInstructions.Classifier;
        var edited = original.Replace("below 0.7", "below 0.6", StringComparison.Ordinal);

        edited.Should().NotBe(original, "precondition: the edit changes the text");
        PromptHash.Of(edited).Should().NotBe(PromptHash.Of(original));
        PromptHash.Of(original + " ").Should().NotBe(PromptHash.Of(original));
    }

    [Fact]
    public void Hash_ignores_line_ending_style_so_windows_and_linux_checkouts_agree()
    {
        PromptHash.Of("line one\r\nline two\r\n").Should().Be(PromptHash.Of("line one\nline two\n"));
    }

    [Fact]
    public void Every_agent_has_the_hash_of_its_own_instructions()
    {
        var hashes = PromptHash.ForAgents();

        hashes.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [ClassifierAgent.Name] = PromptHash.Of(AgentInstructions.Classifier),
            [ExtractorAgent.PurchaseName] = PromptHash.Of(AgentInstructions.PurchaseExtractor),
            [ExtractorAgent.StatementName] = PromptHash.Of(AgentInstructions.StatementExtractor),
        });
        hashes.Values.Should().OnlyHaveUniqueItems();
    }
}
