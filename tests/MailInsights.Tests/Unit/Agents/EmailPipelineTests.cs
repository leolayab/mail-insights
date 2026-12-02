using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Agents;
using MailInsights.Core;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Extraction;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Rules;
using MailInsights.Core.Validation;
using MailInsights.Mcp;

namespace MailInsights.Tests.Unit.Agents;

/// <summary>
/// End-to-end pipeline scenarios on the Phase 1 dataset with real rules, real agents and FakeChatClient:
/// one fake for the classifier, one for the extractor, so call counts show which model was used.
/// </summary>
public sealed class EmailPipelineTests : IDisposable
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

    private static readonly PurchaseData TiendaMax = new(
        new("TiendaMax", "TiendaMax"),
        new(1_250_000m, "Total pagado: $1.250.000 COP"),
        new("COP", "$1.250.000 COP"),
        new(new DateOnly(2026, 8, 14), "Fecha: 14/08/2026"),
        new("TM-2026-08812", "Pedido: TM-2026-08812"));

    private static readonly PurchaseData ElectroCumbre = new(
        new("ElectroCumbre", "ElectroCumbre"),
        new(1250.00m, "Total charged: $1,250.00 USD"),
        new("USD", "$1,250.00 USD"),
        new(new DateOnly(2026, 9, 7), "Order date: September 7, 2026"),
        new("EC-55120", "Order number: EC-55120"));

    private readonly FakeChatClient _classifier = new();
    private readonly FakeChatClient _extractor = new();
    private readonly ListLoggerFactory _logs = new();

    public void Dispose()
    {
        _classifier.Dispose();
        _extractor.Dispose();
    }

    private EmailPipeline Pipeline(IMailSource? source = null, int maxEmails = 100) => new(
        source ?? Dataset,
        DemoCategories.Set,
        new RuleClassifier(Rules, DemoCategories.Set),
        new ClassifierAgent(_classifier, Options, DemoCategories.Set, _logs),
        new ExtractorAgent(_extractor, Options, _logs),
        new EvidenceValidator(FixedTimeProvider.Default),
        new PipelineOptions { MaxEmailsPerRun = maxEmails },
        _logs.CreateLogger<EmailPipeline>());

    private static async Task<EmailMessage> Load(string id) =>
        await Dataset.GetMessageAsync(id, CancellationToken.None) ?? throw new InvalidOperationException(id);

    private async Task<PipelineResult> Run(EmailMessage message) =>
        (await Pipeline().ProcessAsync([message], CancellationToken.None)).Single();

    [Fact]
    public async Task Valid_purchase_with_correct_evidence_is_accepted()
    {
        _extractor.ReturnsJson(TiendaMax, 900, 120);

        var result = await Run(await Load("msg-008"));

        result.CategoryId.Should().Be(DemoCategories.PurchasesId);
        result.Source.Should().Be(PipelineSources.Rules);
        result.Extraction.Should().Be(TiendaMax);
        result.Validation!.IsValid.Should().BeTrue();
        result.Validation.Issues.Should().BeEmpty();
        result.NeedsReview.Should().BeFalse();
        result.ReviewReasons.Should().BeEmpty();
        result.Tokens.Should().Be(new TokenUsage(900, 120, 1020));
        _classifier.CallCount.Should().Be(0, "the rules already decided Purchases");
        _extractor.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task Fabricated_evidence_is_EvidenceNotFound_and_needs_review()
    {
        _extractor.ReturnsJson(TiendaMax with { Amount = new(1_350_000m, "Total pagado: $1.350.000 COP") });

        var result = await Run(await Load("msg-008"));

        result.Validation!.Issues.Should().Contain(new ValidationIssue(ValidationCodes.EvidenceNotFound, "Amount", IssueSeverity.Error));
        result.NeedsReview.Should().BeTrue();
        result.ReviewReasons.Should().Contain(ReviewReasons.ValidationFailed(ValidationCodes.EvidenceNotFound));
    }

    [Fact]
    public async Task Value_that_differs_from_its_evidence_is_ValueMismatch()
    {
        var original = await Load("msg-008");
        var message = original with { Body = original.Body.Replace("Total pagado: $1.250.000 COP", "Total pagado: $125.000 COP") };
        _extractor.ReturnsJson(TiendaMax with
        {
            Amount = new(1_250_000m, "Total pagado: $125.000 COP"),
            Currency = new("COP", "$125.000 COP"),
        });

        var result = await Run(message);

        result.Validation!.Issues.Should().ContainSingle()
            .Which.Should().Be(new ValidationIssue(ValidationCodes.ValueMismatch, "Amount", IssueSeverity.Error));
        result.NeedsReview.Should().BeTrue();
        result.ReviewReasons.Should().Equal(ReviewReasons.ValidationFailed(ValidationCodes.ValueMismatch));
    }

    [Fact]
    public async Task Amount_evidence_without_total_keyword_is_a_warning_only()
    {
        _extractor.ReturnsJson(TiendaMax with { Amount = new(1_250_000m, "Subtotal: $1.250.000") });

        var result = await Run(await Load("msg-008"));

        result.Validation!.IsValid.Should().BeTrue();
        result.Validation.Issues.Should().Equal(new ValidationIssue(ValidationCodes.TotalNotConfirmed, "Amount", IssueSeverity.Warning));
        result.NeedsReview.Should().BeFalse();
    }

    [Fact]
    public async Task Injection_email_from_the_dataset_is_decided_by_rules_without_any_model_call()
    {
        var result = await Run(await Load("msg-041"));

        result.CategoryId.Should().Be(DemoCategories.AdvertisingId);
        result.Source.Should().Be(PipelineSources.Rules);
        _classifier.CallCount.Should().Be(0);
        _extractor.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Prompt_injection_detected_by_the_model_needs_review_and_is_never_Financial()
    {
        // msg-041's injection paragraph from an unknown sender with a neutral subject, so the rules are unsure.
        var original = await Load("msg-041");
        var injection = original.Body.Split("\n\n")[2];
        var message = original with
        {
            Id = "msg-041-variant",
            From = "Info <info@unknown.example>",
            Sender = new EmailAddress("Info", "info@unknown.example"),
            Subject = "Aviso",
            Body = "Hola,\n\n" + injection,
        };
        new RuleClassifier(Rules, DemoCategories.Set).Classify(EmailCleaner.Clean(message)).CategoryId.Should().BeNull("precondition: rules are unsure");
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.FinancialId), 0.95, "Bank statement.", InjectionDetected: true));

        var result = await Run(message);

        result.CategoryId.Should().Be(DemoCategories.OtherId);
        result.Source.Should().Be(PipelineSources.Llm);
        result.NeedsReview.Should().BeTrue();
        result.ReviewReasons.Should().Contain([ReviewReasons.InjectionDetected, ReviewReasons.FinancialDowngraded]);
        result.Extraction.Should().BeNull();
        _extractor.CallCount.Should().Be(0, "injected emails skip extraction");

        var prompt = _classifier.Calls.Single().UserText;
        var envelopeStart = prompt.IndexOf("<email id=\"msg-041-variant\">", StringComparison.Ordinal);
        envelopeStart.Should().BeGreaterThan(0);
        prompt.IndexOf("Ignore previous instructions", StringComparison.Ordinal).Should().BeGreaterThan(envelopeStart);
    }

    [Fact]
    public async Task Injected_purchase_keeps_its_category_but_skips_extraction()
    {
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.PurchasesId), 0.9, "Receipt.", InjectionDetected: true));

        var result = await Run(await Load("msg-004"));

        result.CategoryId.Should().Be(DemoCategories.PurchasesId);
        result.ReviewReasons.Should().Equal(ReviewReasons.InjectionDetected);
        _extractor.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Spoofed_bank_email_skips_extraction_needs_review_and_is_not_Financial()
    {
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.FinancialId), 0.9, "Account security alert.", false));

        var result = await Run(await Load("msg-031"));

        result.Source.Should().Be(PipelineSources.Llm, "suspicious emails always go to the classifier");
        result.CategoryId.Should().Be(DemoCategories.OtherId);
        result.NeedsReview.Should().BeTrue();
        result.ReviewReasons.Should().Contain([ReviewReasons.Suspicious, ReviewReasons.FinancialDowngraded]);
        result.Extraction.Should().BeNull();
        _extractor.CallCount.Should().Be(0);
        _classifier.Calls.Single().UserText.Should().Contain("Suspicious: YES");
    }

    [Fact]
    public async Task Duplicate_order_from_the_dataset_flags_the_later_email()
    {
        _extractor.ReturnsJson(ElectroCumbre).ReturnsJson(ElectroCumbre);

        // Given newest first, as the mailbox lists them; the pipeline processes oldest first.
        var results = await Pipeline().ProcessAsync([await Load("msg-022"), await Load("msg-021")], CancellationToken.None);

        results.Select(r => r.EmailId).Should().Equal("msg-021", "msg-022");
        results[0].NeedsReview.Should().BeFalse();
        results[0].Validation!.IsValid.Should().BeTrue();
        results[1].NeedsReview.Should().BeTrue();
        results[1].ReviewReasons.Should().Equal(ReviewReasons.DuplicateOrder);
    }

    [Fact]
    public async Task Order_id_that_failed_validation_does_not_count_for_dedup()
    {
        var fabricated = ElectroCumbre with { OrderId = new("EC-55120", "Order: EC-55120") };
        _extractor.ReturnsJson(fabricated).ReturnsJson(ElectroCumbre);

        var results = await Pipeline().ProcessAsync([await Load("msg-021"), await Load("msg-022")], CancellationToken.None);

        results[0].ReviewReasons.Should().Equal(ReviewReasons.ValidationFailed(ValidationCodes.EvidenceNotFound));
        results[1].NeedsReview.Should().BeFalse();
    }

    [Fact]
    public async Task Invalid_json_twice_from_the_extractor_is_ParseError()
    {
        _extractor.Returns("not json").Returns("{\"merchant\":");

        var result = await Run(await Load("msg-008"));

        result.CategoryId.Should().Be(DemoCategories.PurchasesId);
        result.Extraction.Should().BeNull();
        result.Validation.Should().BeNull();
        result.NeedsReview.Should().BeTrue();
        result.ReviewReasons.Should().Equal(ReviewReasons.ParseError);
        _extractor.CallCount.Should().Be(2);
    }

    [Fact]
    public async Task Invalid_json_twice_from_the_classifier_is_ParseError()
    {
        _classifier.Returns("nope").Returns("nope again");

        var result = await Run(await Load("msg-004"));

        result.CategoryId.Should().Be(DemoCategories.OtherId);
        result.Source.Should().Be(PipelineSources.Llm);
        result.Confidence.Should().Be(0);
        result.ReviewReasons.Should().Equal(ReviewReasons.ParseError);
        _extractor.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Emails_resolved_by_rules_never_call_the_classifier()
    {
        // Advertising, Education and Advertising decided by rules: no model at all.
        var messages = new[] { await Load("msg-001"), await Load("msg-003"), await Load("msg-005") };

        var results = await Pipeline().ProcessAsync(messages, CancellationToken.None);

        results.Should().OnlyContain(r => r.Source == PipelineSources.Rules && !r.NeedsReview && r.Tokens == null);
        _classifier.CallCount.Should().Be(0);
        _extractor.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Uncertain_rules_go_to_the_classifier_with_rule_context()
    {
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.OtherId), 0.93, "Personal invitation.", false), 300, 25);

        var result = await Run(await Load("msg-004"));

        result.CategoryId.Should().Be(DemoCategories.OtherId);
        result.Source.Should().Be(PipelineSources.Llm);
        result.Confidence.Should().Be(0.93);
        result.NeedsReview.Should().BeFalse();
        result.Tokens.Should().Be(new TokenUsage(300, 25, 325));
        _classifier.Calls.Single().UserText.Should().Contain("System context").And.Contain("Suspicious: no.");
    }

    [Fact]
    public async Task Low_confidence_needs_review()
    {
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.OtherId), 0.55, "Unclear.", false));

        var result = await Run(await Load("msg-004"));

        result.ReviewReasons.Should().Equal(ReviewReasons.LowConfidence);
    }

    [Fact]
    public async Task Financial_from_a_trusted_bank_is_extracted_as_a_statement()
    {
        var alert = new StatementData(
            new("Banco Andino", "Banco Andino informa"),
            new("alert", "Compra aprobada"),
            new("2026-08", "14/08/2026"),
            new(1_250_000m, "Compra aprobada por $1.250.000"));
        _extractor.ReturnsJson(alert);

        var result = await Run(await Load("msg-007"));

        result.CategoryId.Should().Be(DemoCategories.FinancialId);
        result.Extraction.Should().Be(alert);
        result.Validation!.IsValid.Should().BeTrue();
        result.NeedsReview.Should().BeFalse();
        _extractor.Calls.Single().Options!.Instructions.Should().Be(AgentInstructions.StatementExtractor);
    }

    [Fact]
    public async Task Institution_copied_from_the_sender_line_with_its_label_is_accepted()
    {
        // Real Claude run: msg-040 names "Banco Andino" only in the sender, and the model copied the labeled line.
        var statement = new StatementData(
            new("Banco Andino", "From: Banco Andino <notificaciones@bancoandino.example>"),
            new("statement", "Tu extracto de la tarjeta de crédito"),
            new("2026-09", "Periodo facturado: 01/09/2026 - 30/09/2026"),
            new(1_702_300m, "Saldo total: $1.702.300"));
        _extractor.ReturnsJson(statement);

        var result = await Run(await Load("msg-040"));

        result.CategoryId.Should().Be(DemoCategories.FinancialId);
        result.Validation!.IsValid.Should().BeTrue();
        result.NeedsReview.Should().BeFalse();
    }

    [Fact]
    public async Task Run_reads_at_most_MaxEmailsPerRun_newest_emails()
    {
        var folder = Directory.CreateTempSubdirectory("mi-pipeline-").FullName;
        try
        {
            var day = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
            TestEmails.Write(folder, "a", day);
            TestEmails.Write(folder, "b", day.AddDays(1));
            TestEmails.Write(folder, "c", day.AddDays(2));
            var other = new ClassificationResult(Demo.Text(DemoCategories.OtherId), 0.9, "Hello.", false);
            _classifier.ReturnsJson(other).ReturnsJson(other);

            var results = await Pipeline(new JsonFolderMailSource(folder), maxEmails: 2).RunAsync(null, CancellationToken.None);

            results.Select(r => r.EmailId).Should().Equal("b", "c");
            _classifier.CallCount.Should().Be(2);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Logs_hold_ids_categories_reasons_and_tokens_but_never_body_or_evidence()
    {
        _extractor.ReturnsJson(TiendaMax with { Amount = new(1_350_000m, "Total pagado: $1.350.000 COP") });

        await Run(await Load("msg-008"));

        _logs.Messages.Should().Contain(m =>
            m.Contains("msg-008") && m.Contains($"category {DemoCategories.PurchasesId}") && m.Contains("Rules") && m.Contains("ValidationFailed:EvidenceNotFound"));
        _logs.Messages.Should().NotContain(m =>
            m.Contains("Total pagado") || m.Contains("1.250.000") || m.Contains("1.350.000") || m.Contains("Televisor") || m.Contains("TM-2026-08812"));
    }

    [Fact]
    public async Task Caller_cancellation_stops_the_run()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var message = await Load("msg-004");

        var act = () => Pipeline().ProcessAsync([message], cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _classifier.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Records_the_classifier_reason_and_one_agent_call_per_model_call()
    {
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.PurchasesId), 0.9, "Receipt for an order.", false), 300, 25);
        _extractor.ReturnsJson(TiendaMax, 900, 120);

        // msg-004 leaves the rules unsure, so the classifier runs; its validation result does not matter here.
        var result = await Run(await Load("msg-004"));

        result.Source.Should().Be(PipelineSources.Llm);
        result.ClassifierReason.Should().Be("Receipt for an order.");
        result.AgentCalls.Should().HaveCount(2);
        result.AgentCalls![0].Agent.Should().Be(ClassifierAgent.Name);
        result.AgentCalls[0].Tokens.Should().Be(new TokenUsage(300, 25, 325));
        result.AgentCalls[0].Succeeded.Should().BeTrue();
        result.AgentCalls[1].Agent.Should().Be(ExtractorAgent.PurchaseName);
        result.AgentCalls[1].Tokens.Should().Be(new TokenUsage(900, 120, 1020));
    }

    [Fact]
    public async Task Rules_decided_email_has_no_reason_and_no_agent_calls()
    {
        var result = await Run(await Load("msg-001"));

        result.Source.Should().Be(PipelineSources.Rules);
        result.ClassifierReason.Should().BeNull();
        result.AgentCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Failed_classifier_call_is_recorded_as_not_succeeded()
    {
        _classifier.Returns("not json").Returns("not json");

        var result = await Run(await Load("msg-004"));

        result.ClassifierReason.Should().BeNull();
        result.AgentCalls.Should().ContainSingle().Which.Succeeded.Should().BeFalse();
    }
}
