using FluentAssertions;
using MailInsights.Core.Categories;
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
        var original = AgentInstructions.Classifier(DemoCategories.Set);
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
        var hashes = PromptHash.ForAgents(DemoCategories.Set);

        hashes.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [ClassifierAgent.Name] = PromptHash.Of(AgentInstructions.Classifier(DemoCategories.Set)),
            ["categories"] = PromptHash.Of(PromptHash.CategoryDefinitions(DemoCategories.Set)),
            [ExtractorAgent.PurchaseName] = PromptHash.Of(AgentInstructions.PurchaseExtractor),
            [ExtractorAgent.StatementName] = PromptHash.Of(AgentInstructions.StatementExtractor),
        });
        hashes.Values.Should().OnlyHaveUniqueItems();
    }

    private static CategorySet With(Func<CategoryDefinition, CategoryDefinition> change) =>
        new(DemoCategories.Set.Active.Select(change));

    [Fact]
    public void Pipeline_version_is_stable_for_the_same_categories()
    {
        var copy = With(c => c with { });

        PromptHash.PipelineVersion(copy).Should().Be(PromptHash.PipelineVersion(DemoCategories.Set)).And.HaveLength(12);
    }

    [Fact]
    public void Pipeline_version_changes_when_a_category_description_changes()
    {
        var edited = With(c => c.Id == DemoCategories.PurchasesId ? c with { Description = c.Description + " Gift cards too." } : c);

        PromptHash.PipelineVersion(edited).Should().NotBe(PromptHash.PipelineVersion(DemoCategories.Set));
        PromptHash.ForAgents(edited)["categories"].Should().NotBe(PromptHash.ForAgents(DemoCategories.Set)["categories"]);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("extraction")]
    [InlineData("order")]
    [InlineData("archived")]
    public void Pipeline_version_changes_when_categories_change(string change)
    {
        var changed = change switch
        {
            "name" => With(c => c.Id == DemoCategories.EducationId ? c with { Name = "Courses" } : c),
            "extraction" => With(c => c.Id == DemoCategories.EducationId ? c with { ExtractionType = ExtractionType.Purchase } : c),
            "order" => With(c => c.Id == DemoCategories.EducationId ? c with { SortOrder = 99 } : c),
            _ => new CategorySet(DemoCategories.Set.Active.Where(c => c.Id != DemoCategories.EducationId)),
        };

        PromptHash.PipelineVersion(changed).Should().NotBe(PromptHash.PipelineVersion(DemoCategories.Set));
    }
}
