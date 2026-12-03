using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Agents;
using MailInsights.Api.Categories;
using MailInsights.Api.Pipeline;
using MailInsights.Api.Rules;

namespace MailInsights.Tests.Integration.Api;

/// <summary>
/// Category names and rule values are personal: a category named PRIVACY-MARKER-CAT and a rule whose value is
/// PRIVACY-MARKER-RULE go through every feature (CRUD, a run that the rule decides, a run the model decides, the
/// preview, stats, a review correction with its suggestion, export and import) and never reach a log, a span or a metric.
/// </summary>
[Trait("Category", "Integration")]
public sealed class RulesPrivacyTests : IDisposable
{
    private const string CategoryMarker = "PRIVACY-MARKER-CAT";
    private const string RuleMarker = "PRIVACY-MARKER-RULE";
    private static readonly DateTimeOffset Initial = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly ApiFactory _factory = new() { InitialSince = Initial };
    private readonly FakeChatClient _classifier = new();
    private readonly FakeChatClient _extractor = new();

    public RulesPrivacyTests()
    {
        var llm = new LlmOptions { Endpoint = "https://example.openai.azure.com/", ClassifierDeployment = "small", ExtractorDeployment = "medium", RetryDelayMilliseconds = 0 };
        _factory.Agents = new AgentClients(_classifier, _extractor, llm, modelConfigured: true);
    }

    public void Dispose()
    {
        _classifier.Dispose();
        _extractor.Dispose();
        _factory.Dispose();
    }

    private static Uri U(string path) => new(path, UriKind.Relative);

    [Fact]
    public async Task Category_names_and_rule_values_never_reach_logs_spans_or_metrics()
    {
        // One email the marker rule decides (its subject holds the rule value), one the model puts in the marker category.
        TestEmails.Write(_factory.EmailsFolder, "ruled", Initial.AddDays(1), "Hola.", "privacy-marker-rule", "a@personal.example");
        TestEmails.Write(_factory.EmailsFolder, "modeled", Initial.AddDays(2), "Hola.", "Algo distinto", "b@other.example");
        using var client = _factory.CreateClient();

        var created = await client.PostAsJsonAsync(U("/api/categories"), new { name = CategoryMarker, description = "PRIVACY-MARKER-DESC: mail that matters only to me." }, ApiFactory.Json);
        var category = (await created.Content.ReadFromJsonAsync<CategoryDto>(ApiFactory.Json))!;
        var rule = (await (await client.PostAsJsonAsync(U($"/api/categories/{category.Id}/rules"), new { type = "SubjectContains", value = RuleMarker, weight = 5, note = "PRIVACY-MARKER-NOTE" }, ApiFactory.Json))
            .Content.ReadFromJsonAsync<RuleDto>(ApiFactory.Json))!;
        await client.PutAsJsonAsync(U($"/api/categories/{category.Id}/rules/{rule.Id}"), new { weight = 6 }, ApiFactory.Json);
        await client.PostAsJsonAsync(U("/api/trusted-senders"), new { domain = "marker.example", organizationName = "PRIVACY-MARKER-ORG", kind = "Bank" }, ApiFactory.Json);
        await client.PostAsJsonAsync(U($"/api/categories/{category.Id}/rules"), new { type = "SubjectRegex", value = "^(a+)+$", weight = 1 }, ApiFactory.Json);

        _classifier.ReturnsJson(new { categoryId = category.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), confidence = 0.5, reason = "Unsure.", injectionDetected = false });
        var run = await _factory.RunAndWaitAsync(client);
        run.ByRules.Should().Be(1);
        run.ByLlm.Should().Be(1);

        (await client.PostAsync(U("/api/rules/preview"), null)).EnsureSuccessStatusCode();
        (await client.GetAsync(U("/api/rules/stats"))).EnsureSuccessStatusCode();
        await client.PatchAsJsonAsync(U("/api/review-queue/modeled"), new { action = "Correct", categoryId = Core.Categories.DemoCategories.AdvertisingId }, ApiFactory.Json);
        await client.GetAsync(U("/api/review-queue/modeled/rule-suggestion"));
        var export = await client.GetStringAsync(U("/api/config/export"));
        (await client.PostAsync(U("/api/config/import?mode=merge"), new StringContent(export, System.Text.Encoding.UTF8, "application/json"))).EnsureSuccessStatusCode();
        await client.PostAsync(U($"/api/categories/{category.Id}/archive"), null);
        await client.DeleteAsync(U($"/api/categories/{category.Id}/rules/{rule.Id}"));
        _factory.FlushMetrics();

        export.Should().Contain(RuleMarker, "precondition: the features really handled the markers");
        var texts = _factory.Telemetry.Logs().SelectMany(l => l.AllText())
            .Concat(_factory.Telemetry.Spans().SelectMany(s => s.TagObjects.Select(t => $"{t.Key}={t.Value}").Append(s.DisplayName).Concat(s.Events.Select(e => e.Name))))
            .Concat(_factory.Telemetry.MetricPoints().Select(p => p.Metric + " " + string.Join(",", p.Tags)))
            .ToList();
        texts.Should().NotBeEmpty();
        texts.Should().NotContain(t => t.Contains("PRIVACY-MARKER", StringComparison.OrdinalIgnoreCase));
        _factory.Telemetry.Logs().Should().Contain(l => l.AllText().Any(t => t.Contains($"Rule {rule.Id} of category {category.Id} created", StringComparison.Ordinal)));
    }
}
