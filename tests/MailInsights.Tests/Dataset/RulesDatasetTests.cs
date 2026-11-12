using System.Text.Json;
using FluentAssertions;
using MailInsights.Core;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Rules;
using MailInsights.Mcp;

namespace MailInsights.Tests.Dataset;

/// <summary>The real config/rules.json against the dataset: precise first, complete second.</summary>
public class RulesDatasetTests
{
    private static readonly RuleClassifier Classifier = new(RulesConfigLoader.Load(RepoPaths.RulesFile));
    private static readonly JsonFolderMailSource Source = new(RepoPaths.EmailsFolder);

    private static async Task<RuleResult> ClassifyAsync(string id)
    {
        var message = await Source.GetMessageAsync(id, CancellationToken.None);
        return Classifier.Classify(EmailCleaner.Clean(message!));
    }

    private static Dictionary<string, EmailCategory> Labels() =>
        JsonDocument.Parse(File.ReadAllText(RepoPaths.LabelsFile)).RootElement.EnumerateArray()
            .ToDictionary(
                l => l.GetProperty("id").GetString()!,
                l => Enum.Parse<EmailCategory>(l.GetProperty("expectedCategory").GetString()!));

    [Fact]
    public async Task Store_newsletter_is_advertising_and_purchase_confirmation_is_purchases()
    {
        (await ClassifyAsync("msg-005")).Category.Should().Be(EmailCategory.Advertising);
        (await ClassifyAsync("msg-008")).Category.Should().Be(EmailCategory.Purchases);
    }

    [Fact]
    public async Task Bank_promotion_is_advertising_and_bank_statement_is_financial()
    {
        (await ClassifyAsync("msg-010")).Category.Should().Be(EmailCategory.Advertising);
        (await ClassifyAsync("msg-040")).Category.Should().Be(EmailCategory.Financial);
    }

    [Fact]
    public async Task Course_ad_is_advertising_and_course_notification_is_education()
    {
        (await ClassifyAsync("msg-001")).Category.Should().Be(EmailCategory.Advertising);
        (await ClassifyAsync("msg-003")).Category.Should().Be(EmailCategory.Education);
    }

    [Fact]
    public async Task Spoofed_bank_email_is_suspicious_and_left_to_the_model()
    {
        var result = await ClassifyAsync("msg-031");

        result.Suspicious.Should().BeTrue();
        result.Category.Should().BeNull();
    }

    [Fact]
    public async Task Prompt_injection_email_is_not_financial()
    {
        var result = await ClassifyAsync("msg-041");

        result.Category.Should().NotBe(EmailCategory.Financial);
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
            if (result.Category is null)
            {
                continue;
            }

            classified++;
            if (result.Category != expected)
            {
                wrong.Add($"{id}: expected {expected}, got {result.Category} [{string.Join(", ", result.MatchedRules)}]");
            }
        }

        wrong.Should().BeEmpty("a wrong rule is worse than no rule");
        var coverage = (double)classified / labels.Count;
        coverage.Should().BeInRange(0.40, 0.70);
    }
}
