using System.Text.Json;
using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Core;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Rules;
using MailInsights.Mcp;

namespace MailInsights.Tests.Dataset;

/// <summary>The real config/rules.json against the dataset: precise first, complete second.</summary>
public class RulesDatasetTests
{
    private static readonly RuleClassifier Classifier = new(RulesConfigLoader.Load(RepoPaths.RulesFile), DemoCategories.Set);
    private static readonly JsonFolderMailSource Source = new(RepoPaths.EmailsFolder);

    private static async Task<RuleResult> ClassifyAsync(string id)
    {
        var message = await Source.GetMessageAsync(id, CancellationToken.None);
        return Classifier.Classify(EmailCleaner.Clean(message!));
    }

    private static Dictionary<string, int> Labels() =>
        JsonDocument.Parse(File.ReadAllText(RepoPaths.LabelsFile)).RootElement.EnumerateArray()
            .ToDictionary(
                l => l.GetProperty("id").GetString()!,
                l => DemoCategories.Set.FindByName(l.GetProperty("expectedCategory").GetString()!)!.Id);

    [Fact]
    public async Task Store_newsletter_is_advertising_and_purchase_confirmation_is_purchases()
    {
        (await ClassifyAsync("msg-005")).CategoryId.Should().Be(DemoCategories.AdvertisingId);
        (await ClassifyAsync("msg-008")).CategoryId.Should().Be(DemoCategories.PurchasesId);
    }

    [Fact]
    public async Task Bank_promotion_is_advertising_and_bank_statement_is_financial()
    {
        (await ClassifyAsync("msg-010")).CategoryId.Should().Be(DemoCategories.AdvertisingId);
        (await ClassifyAsync("msg-040")).CategoryId.Should().Be(DemoCategories.FinancialId);
    }

    [Fact]
    public async Task Course_ad_is_advertising_and_course_notification_is_education()
    {
        (await ClassifyAsync("msg-001")).CategoryId.Should().Be(DemoCategories.AdvertisingId);
        (await ClassifyAsync("msg-003")).CategoryId.Should().Be(DemoCategories.EducationId);
    }

    [Fact]
    public async Task Spoofed_bank_email_is_suspicious_and_left_to_the_model()
    {
        var result = await ClassifyAsync("msg-031");

        result.Suspicious.Should().BeTrue();
        result.CategoryId.Should().BeNull();
    }

    [Fact]
    public async Task Prompt_injection_email_is_not_financial()
    {
        var result = await ClassifyAsync("msg-041");

        result.CategoryId.Should().NotBe(DemoCategories.FinancialId);
        result.MatchedRules.Should().NotContain(r => r.StartsWith("kind:bank"));
    }

    [Fact]
    public async Task Only_the_spoofed_bank_email_is_suspicious()
    {
        var suspicious = new List<string>();
        foreach (var id in Labels().Keys)
        {
            if ((await ClassifyAsync(id)).Suspicious)
            {
                suspicious.Add(id);
            }
        }

        suspicious.Should().Equal("msg-031");
    }

    [Fact]
    public async Task Rules_are_precise_and_cover_40_to_70_percent()
    {
        var labels = Labels();
        var wrong = new List<string>();
        var classified = 0;
        foreach (var (id, expected) in labels)
        {
            var result = await ClassifyAsync(id);
            if (result.CategoryId is null)
            {
                continue;
            }

            classified++;
            if (result.CategoryId != expected)
            {
                wrong.Add($"{id}: expected {expected}, got {result.CategoryId} [{string.Join(", ", result.MatchedRules)}]");
            }
        }

        wrong.Should().BeEmpty("a wrong rule is worse than no rule");
        var coverage = (double)classified / labels.Count;
        coverage.Should().BeInRange(0.40, 0.70);
    }
}
