using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Agents;
using MailInsights.Api.Pipeline;
using MailInsights.Api.Rules;
using MailInsights.Core.Categories;
using MailInsights.Core.Pipeline;
using MailInsights.Data;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Tests.Integration.Api;

/// <summary>"Test rules": the current rules over the latest run's emails, read again; no model and no writes.</summary>
[Trait("Category", "Integration")]
public sealed class RulePreviewTests : IDisposable
{
    private static readonly DateTimeOffset Initial = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly ApiFactory _factory = new() { InitialSince = Initial };
    private readonly FakeChatClient _classifier = new();
    private readonly FakeChatClient _extractor = new();

    public RulePreviewTests()
    {
        var llm = new LlmOptions { Endpoint = "https://example.openai.azure.com/", ClassifierDeployment = "small", ExtractorDeployment = "medium", RetryDelayMilliseconds = 0 };
        _factory.Agents = new AgentClients(_classifier, _extractor, llm, modelConfigured: true);

        // Decided by the demo rules (Advertising): subject keyword plus two body keywords.
        TestEmails.Write(_factory.EmailsFolder, "promo", Initial.AddDays(1), "Cancela tu suscripción. Cupos limitados.", "Gran descuento", "news@otra.example");

        // Left to the model.
        TestEmails.Write(_factory.EmailsFolder, "hello", Initial.AddDays(2), "Nos vemos el lunes.", "Reunión de padres", "colegio@escuela.example");
    }

    public void Dispose()
    {
        _classifier.Dispose();
        _extractor.Dispose();
        _factory.Dispose();
    }

    private static Uri U(string path) => new(path, UriKind.Relative);

    /// <summary>Everything a write could change, as text.</summary>
    private Task<string> SnapshotAsync() => _factory.WithDbAsync(async db =>
    {
        var classifications = await db.Classifications.AsNoTracking().OrderBy(c => c.EmailId)
            .Select(c => $"{c.EmailId}|{c.CategoryId}|{c.Source}|{c.Version}|{c.ReviewStatus}|{string.Join(",", c.MatchedRules)}").ToListAsync();
        var counts = new[]
        {
            await db.Emails.CountAsync(), await db.Runs.CountAsync(), await db.RunAccounts.CountAsync(), await db.Rules.CountAsync(),
            await db.Categories.CountAsync(), await db.TrustedSenders.CountAsync(), await db.Purchases.CountAsync(), await db.Statements.CountAsync(),
        };
        var accounts = await db.MailAccounts.AsNoTracking().Select(a => $"{a.Id}|{a.ExpiredAt}|{a.LastSuccessfulReadAt}").ToListAsync();
        return string.Join("\n", classifications.Concat(counts.Select(c => c.ToString(System.Globalization.CultureInfo.InvariantCulture))).Concat(accounts));
    });

    [Fact]
    public async Task Preview_without_any_run_is_empty()
    {
        using var client = _factory.CreateClient();

        var preview = await (await client.PostAsync(U("/api/rules/preview"), null)).Content.ReadFromJsonAsync<RulePreviewDto>(ApiFactory.Json);

        preview.Should().BeEquivalentTo(new RulePreviewDto(null, 0, 0, []));
    }

    [Fact]
    public async Task Preview_makes_no_writes_and_no_model_calls_and_shows_what_would_change()
    {
        _classifier.ReturnsJson(new { categoryId = "1", confidence = 0.9, reason = "School notice.", injectionDetected = false });
        using var client = _factory.CreateClient();
        var run = await _factory.RunAndWaitAsync(client);
        run.ByRules.Should().Be(1);
        run.ByLlm.Should().Be(1);
        var modelCalls = _classifier.CallCount + _extractor.CallCount;

        // A new rule: the school email would now be decided by rules (Education).
        var created = await client.PostAsJsonAsync(U($"/api/categories/{DemoCategories.EducationId}/rules"), new { type = "SenderDomain", value = "escuela.example", weight = 3 }, ApiFactory.Json);
        created.EnsureSuccessStatusCode();
        var rule = (await created.Content.ReadFromJsonAsync<RuleDto>(ApiFactory.Json))!;
        var before = await SnapshotAsync();

        var response = await client.PostAsync(U("/api/rules/preview"), null);
        response.EnsureSuccessStatusCode();
        var preview = (await response.Content.ReadFromJsonAsync<RulePreviewDto>(ApiFactory.Json))!;

        (await SnapshotAsync()).Should().Be(before, "preview never writes");
        (_classifier.CallCount + _extractor.CallCount).Should().Be(modelCalls, "preview never calls the model");

        preview.RunId.Should().Be(run.Id);
        preview.Requested.Should().Be(2);
        preview.Skipped.Should().Be(0);
        var hello = preview.Items.Single(i => i.EmailId == "hello");
        hello.RulesCategoryId.Should().Be(DemoCategories.EducationId);
        hello.MatchedRuleIds.Should().Contain(rule.Id);
        hello.PreviousCategoryId.Should().Be(DemoCategories.OtherId);
        hello.PreviousSource.Should().Be(PipelineSources.Llm);
        hello.Changed.Should().BeTrue();
        var promo = preview.Items.Single(i => i.EmailId == "promo");
        promo.RulesCategoryId.Should().Be(DemoCategories.AdvertisingId);
        promo.PreviousSource.Should().Be(PipelineSources.Rules);
        promo.Changed.Should().BeFalse();
    }

    [Fact]
    public async Task An_email_no_longer_decided_by_rules_is_reported_as_changed()
    {
        _classifier.ReturnsJson(new { categoryId = "1", confidence = 0.9, reason = "School notice.", injectionDetected = false });
        using var client = _factory.CreateClient();
        await _factory.RunAndWaitAsync(client);

        // Archive Advertising: its rules stop counting.
        await client.PostAsync(U($"/api/categories/{DemoCategories.AdvertisingId}/archive"), null);
        var preview = (await (await client.PostAsync(U("/api/rules/preview"), null)).Content.ReadFromJsonAsync<RulePreviewDto>(ApiFactory.Json))!;

        var promo = preview.Items.Single(i => i.EmailId == "promo");
        promo.RulesCategoryId.Should().BeNull();
        promo.Changed.Should().BeTrue();
    }

    [Fact]
    public async Task Emails_that_cannot_be_read_again_are_counted_as_skipped()
    {
        _classifier.ReturnsJson(new { categoryId = "1", confidence = 0.9, reason = "School notice.", injectionDetected = false });
        using var client = _factory.CreateClient();
        await _factory.RunAndWaitAsync(client);
        File.Delete(Path.Combine(_factory.EmailsFolder, "hello.json"));

        var preview = (await (await client.PostAsync(U("/api/rules/preview"), null)).Content.ReadFromJsonAsync<RulePreviewDto>(ApiFactory.Json))!;

        preview.Requested.Should().Be(2);
        preview.Skipped.Should().Be(1);
        preview.Items.Should().ContainSingle(i => i.EmailId == "promo");
    }
}
