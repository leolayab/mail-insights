using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Core;
using MailInsights.Core.Rules;
using MailInsights.Evals;

namespace MailInsights.Tests.Unit.Evals;

public class RulesEvalTests
{
    private static readonly RulesConfig Config = RulesConfigLoader.Parse("""
        {
          "minEvidence": 3.0,
          "trustedSenders": {},
          "kindWeights": {},
          "keywords": { "Advertising": { "subject": [ { "term": "descuento", "weight": 3.0 } ], "body": [] } }
        }
        """);

    [Fact]
    public async Task Evaluates_every_labeled_email_not_just_the_newest_page()
    {
        // 250 emails; the list endpoint only returns the newest 200. The oldest one is misclassified.
        var source = new FakeMailSource(250);
        var labels = source.Ids.ToDictionary(id => id, _ => "Other");
        labels["m000"] = "Purchases";

        var report = await RulesEval.EvaluateAsync(source, Config, DemoCategories.Set, labels, CancellationToken.None);

        report.Total.Should().Be(250);
        report.Results.Select(r => r.Id).Should().Equal(labels.Keys.Order(StringComparer.Ordinal));
        report.Misclassified.Should().ContainSingle(r => r.Id == "m000");
        report.Precision.Should().BeLessThan(1.0);
    }

    [Fact]
    public async Task A_labeled_email_missing_from_the_mailbox_fails_the_run()
    {
        var source = new FakeMailSource(3);
        var labels = new Dictionary<string, string>
        {
            ["m000"] = "Other",
            ["m999"] = "Other",
        };

        var act = () => RulesEval.EvaluateAsync(source, Config, DemoCategories.Set, labels, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage("*m999*");
    }

    private sealed class FakeMailSource(int count) : IMailSource
    {
        private readonly Dictionary<string, EmailMessage> _messages = Enumerable.Range(0, count)
            .Select(i => new EmailMessage(
                $"m{i:000}",
                "Tienda <x@tienda.example>",
                i == 0 ? "Gran descuento" : "Hola",
                "Texto",
                DateTimeOffset.UnixEpoch.AddDays(i)))
            .ToDictionary(m => m.Id, StringComparer.Ordinal);

        public IEnumerable<string> Ids => _messages.Keys;

        public Task<IReadOnlyList<EmailSummary>> ListMessagesAsync(DateTimeOffset? since, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<EmailSummary>>(_messages.Values
                .OrderByDescending(m => m.ReceivedAt)
                .Take(MailLimits.ClampListLimit(limit))
                .Select(m => new EmailSummary(m.Id, new EmailAddress("Tienda", "x@tienda.example"), m.Subject, m.ReceivedAt, m.Body))
                .ToList());

        public Task<IReadOnlyList<EmailSummary>> ListMessagesAfterAsync(DateTimeOffset? since, MailCursor? after, int limit, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<EmailMessage?> GetMessageAsync(string id, CancellationToken ct) =>
            Task.FromResult(_messages.GetValueOrDefault(id));
    }
}
