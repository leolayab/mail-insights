using FluentAssertions;
using MailInsights.Agents;
using MailInsights.Core;
using MailInsights.Core.Categories;
using MailInsights.Core.Extraction;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Rules;
using MailInsights.Core.Validation;
using MailInsights.Mcp;

namespace MailInsights.Tests.Unit.Agents;

/// <summary>
/// The pipeline with user-defined categories: the model's id is checked in code, and extraction follows the category's
/// extraction type, never its name.
/// </summary>
public sealed class DynamicCategoryPipelineTests : IDisposable
{
    private static readonly JsonFolderMailSource Dataset = new(RepoPaths.EmailsFolder);
    private static readonly RulesConfig Rules = RulesConfigLoader.Load(RepoPaths.RulesFile);

    private static readonly LlmOptions Options = new()
    {
        Endpoint = "https://example.openai.azure.com/",
        ClassifierDeployment = "small",
        ExtractorDeployment = "medium",
        RetryDelayMilliseconds = 0,
    };

    private readonly FakeChatClient _classifier = new();
    private readonly FakeChatClient _extractor = new();
    private readonly ListLoggerFactory _logs = new();

    public void Dispose()
    {
        _classifier.Dispose();
        _extractor.Dispose();
    }

    private EmailPipeline Pipeline(CategorySet categories) => new(
        Dataset,
        categories,
        new RuleClassifier(Rules, categories),
        new ClassifierAgent(_classifier, Options, categories, _logs),
        new ExtractorAgent(_extractor, Options, _logs),
        new EvidenceValidator(FixedTimeProvider.Default),
        new PipelineOptions(),
        _logs.CreateLogger<EmailPipeline>());

    /// <summary>msg-004: a purchase the rules leave to the model.</summary>
    private async Task<PipelineResult> RunUnsure(CategorySet categories)
    {
        var message = await Dataset.GetMessageAsync("msg-004", CancellationToken.None) ?? throw new InvalidOperationException();
        return (await Pipeline(categories).ProcessAsync([message], CancellationToken.None)).Single();
    }

    private static CategorySet Without(int id) => new(DemoCategories.Set.Active.Where(c => c.Id != id));

    [Theory]
    [InlineData("99")]
    [InlineData("Purchases")]
    [InlineData("")]
    [InlineData("4.0")]
    public async Task Unknown_id_from_the_model_ends_as_Other_with_review(string modelId)
    {
        _classifier.ReturnsJson(new ClassificationResult(modelId, 0.95, "Receipt.", false));

        var result = await RunUnsure(DemoCategories.Set);

        result.CategoryId.Should().Be(DemoCategories.OtherId);
        result.NeedsReview.Should().BeTrue();
        result.ReviewReasons.Should().Contain(ReviewReasons.UnknownCategory);
        _classifier.CallCount.Should().Be(1, "an unknown id is not a parse error and is never retried into a guess");
        _extractor.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Inactive_category_id_from_the_model_ends_as_Other_with_review()
    {
        // Purchases archived: the model answering its id is never accepted, and nothing is extracted.
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.PurchasesId), 0.95, "Receipt.", false));

        var result = await RunUnsure(Without(DemoCategories.PurchasesId));

        result.CategoryId.Should().Be(DemoCategories.OtherId);
        result.ReviewReasons.Should().Contain(ReviewReasons.UnknownCategory);
        _extractor.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Prompt_and_schema_offer_only_the_active_categories()
    {
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.OtherId), 0.9, "Other.", false));

        await RunUnsure(Without(DemoCategories.EducationId));

        var call = _classifier.Calls.Single();
        call.Options!.Instructions.Should().NotContain("\"Education\"").And.Contain("\"Purchases\"");
        var schema = call.Options.ResponseFormat.Should().BeOfType<Microsoft.Extensions.AI.ChatResponseFormatJson>().Subject.Schema.ToString();
        schema.Should().Contain("\"enum\":[\"2\",\"4\",\"5\",\"1\"]");
    }

    [Fact]
    public async Task Extraction_follows_the_extraction_type_not_the_name()
    {
        // Purchases renamed and given another id: still extracted, because its extraction type is Purchase.
        var renamed = new CategorySet(DemoCategories.Set.Active.Select(c =>
            c.Id == DemoCategories.PurchasesId ? c with { Id = 42, Name = "Compras personales" } : c));
        _classifier.ReturnsJson(new ClassificationResult("42", 0.95, "Receipt.", false));
        _extractor.ReturnsJson(new PurchaseData(new("TiendaMax", "TiendaMax"), null, null, null, null));

        var result = await RunUnsure(renamed);

        result.CategoryId.Should().Be(42);
        _extractor.CallCount.Should().Be(1);
        result.Extraction.Should().BeOfType<PurchaseData>();
    }

    [Fact]
    public async Task A_category_without_extraction_is_never_extracted_whatever_its_name()
    {
        // A category literally named "Purchases" but with no extraction: only counted.
        var noExtraction = new CategorySet(DemoCategories.Set.Active.Select(c =>
            c.Id == DemoCategories.PurchasesId ? c with { ExtractionType = ExtractionType.None } : c));
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.PurchasesId), 0.95, "Receipt.", false));

        var result = await RunUnsure(noExtraction);

        result.CategoryId.Should().Be(DemoCategories.PurchasesId);
        _extractor.CallCount.Should().Be(0);
        result.Extraction.Should().BeNull();
    }

    [Fact]
    public async Task Logs_name_categories_by_id_only()
    {
        var marked = new CategorySet(DemoCategories.Set.Active.Select(c =>
            c.Id == DemoCategories.PurchasesId ? c with { Name = "PRIVACY-MARKER-CAT", Description = "PRIVACY-MARKER-DESC purchases and receipts." } : c));
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.PurchasesId), 0.95, "Receipt.", false));
        _extractor.ReturnsJson(new PurchaseData(new("TiendaMax", "TiendaMax"), null, null, null, null));

        await RunUnsure(marked);

        _logs.Messages.Should().Contain(m => m.Contains($"category {DemoCategories.PurchasesId}", StringComparison.Ordinal));
        _logs.Messages.Should().NotContain(m => m.Contains("PRIVACY-MARKER", StringComparison.Ordinal));
    }
}
