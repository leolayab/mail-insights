using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Api.Rules;
using MailInsights.Core.Categories;
using MailInsights.Core.Rules;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MailInsights.Tests.Integration.Api;

/// <summary>Rules, trusted senders and settings API on a temp database with the fictional demo set (no demo rules).</summary>
[Trait("Category", "Integration")]
public sealed class RuleEndpointTests : IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 9, 5, 10, 0, 0, TimeSpan.FromHours(-5));
    private readonly ApiFactory _factory = new() { SeedDemoRules = false };
    private readonly HttpClient _client;

    public RuleEndpointTests()
    {
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static Uri U(string path) => new(path, UriKind.Relative);

    private static string Rules(int categoryId) => $"/api/categories/{categoryId}/rules";

    private Task<HttpResponseMessage> AddRule(int categoryId, object body) => _client.PostAsJsonAsync(U(Rules(categoryId)), body, ApiFactory.Json);

    private async Task<RuleDto> AddRuleOk(int categoryId, object body)
    {
        var response = await AddRule(categoryId, body);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RuleDto>(ApiFactory.Json))!;
    }

    private static async Task<ValidationProblemDetails> Problem(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }

    private RuleConfigCache Cache => _factory.Services.GetRequiredService<RuleConfigCache>();

    private Task<RuleConfig> CachedConfig() => _factory.WithDbAsync(db => Cache.GetAsync(db, CancellationToken.None));

    [Fact]
    public async Task Creates_lists_updates_and_deletes_rules_with_normalized_values()
    {
        var created = await AddRuleOk(DemoCategories.PurchasesId, new { type = "SenderDomain", value = " @Tienda.Example ", weight = 3, note = "my store" });

        created.Value.Should().Be("tienda.example");
        created.IsActive.Should().BeTrue();
        created.IsExclusion.Should().BeFalse();
        var updated = await _client.PutAsJsonAsync(U($"{Rules(DemoCategories.PurchasesId)}/{created.Id}"), new { weight = 1.5, isExclusion = true }, ApiFactory.Json);
        updated.StatusCode.Should().Be(HttpStatusCode.OK);
        var list = await _client.GetFromJsonAsync<List<RuleDto>>(U(Rules(DemoCategories.PurchasesId)), ApiFactory.Json);
        list!.Should().ContainSingle().Which.Should().Match<RuleDto>(r => r.Weight == 1.5 && r.IsExclusion && r.Value == "tienda.example" && r.Note == "my store");

        (await _client.DeleteAsync(U($"{Rules(DemoCategories.PurchasesId)}/{created.Id}"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.GetFromJsonAsync<List<RuleDto>>(U(Rules(DemoCategories.PurchasesId)), ApiFactory.Json)).Should().BeEmpty();
        (await _client.DeleteAsync(U($"{Rules(DemoCategories.PurchasesId)}/{created.Id}"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("""{"type":"SubjectRegex","value":"(unclosed","weight":2}""", "value")]
    [InlineData("""{"type":"SubjectRegex","value":"[z-a]","weight":2}""", "value")]
    [InlineData("""{"type":"SenderDomain","value":"not a domain","weight":2}""", "value")]
    [InlineData("""{"type":"SenderAddress","value":"tienda.example","weight":2}""", "value")]
    [InlineData("""{"type":"SubjectContains","value":"   ","weight":2}""", "value")]
    [InlineData("""{"type":"SubjectContains","value":"factura","weight":0}""", "weight")]
    [InlineData("""{"type":"SubjectContains","value":"factura","weight":-1}""", "weight")]
    [InlineData("""{"type":"SubjectContains","value":"factura"}""", "weight")]
    [InlineData("""{"value":"factura","weight":1}""", "type")]
    public async Task Invalid_rules_are_rejected_with_problem_details(string body, string field)
    {
        var response = await _client.PostAsync(U(Rules(DemoCategories.PurchasesId)), new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        (await Problem(response)).Errors.Should().ContainKey(field);
    }

    [Fact]
    public async Task Invalid_regex_message_names_the_pattern_problem()
    {
        var problem = await Problem(await AddRule(DemoCategories.PurchasesId, new { type = "SubjectRegex", value = "(unclosed", weight = 2 }));

        problem.Errors["value"].Single().Should().StartWith("Invalid regular expression");
    }

    [Theory]
    [InlineData("SubjectContains", "Factura", "FACTURA")]
    [InlineData("SubjectContains", "Educación", "EDUCACIÓN")]
    [InlineData("SenderDomain", "Tienda.Example", "tienda.example")]
    public async Task The_same_rule_twice_in_a_category_is_rejected_ignoring_case(string type, string first, string second)
    {
        await AddRuleOk(DemoCategories.PurchasesId, new { type, value = first, weight = 2 });

        (await Problem(await AddRule(DemoCategories.PurchasesId, new { type, value = second, weight = 2 }))).Errors.Should().ContainKey("value");
        (await AddRule(DemoCategories.EducationId, new { type, value = second, weight = 2 })).StatusCode.Should().Be(HttpStatusCode.Created, "another category may have it");
    }

    [Fact]
    public async Task Rules_of_an_unknown_or_deleted_category_are_404()
    {
        (await AddRule(999, new { type = "SubjectContains", value = "x", weight = 1 })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.GetAsync(U(Rules(999)))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Trusted_senders_crud_validates_and_keeps_domains_unique()
    {
        var created = await _client.PostAsJsonAsync(U("/api/trusted-senders"), new { domain = "Banco.Example", organizationName = "Banco Uno", kind = "Bank" }, ApiFactory.Json);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var dto = (await created.Content.ReadFromJsonAsync<TrustedSenderDto>(ApiFactory.Json))!;
        dto.Domain.Should().Be("banco.example");

        (await Problem(await _client.PostAsJsonAsync(U("/api/trusted-senders"), new { domain = "BANCO.example", organizationName = "Otro", kind = "Bank" }, ApiFactory.Json)))
            .Errors.Should().ContainKey("domain");
        (await Problem(await _client.PostAsJsonAsync(U("/api/trusted-senders"), new { domain = "x@y.example", organizationName = "Otro", kind = "Bank" }, ApiFactory.Json)))
            .Errors.Should().ContainKey("domain");
        (await Problem(await _client.PostAsJsonAsync(U("/api/trusted-senders"), new { domain = "y.example", organizationName = "", kind = "Bank" }, ApiFactory.Json)))
            .Errors.Should().ContainKey("organizationName");

        (await _client.PutAsJsonAsync(U($"/api/trusted-senders/{dto.Id}"), new { kind = "Store" }, ApiFactory.Json)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.GetFromJsonAsync<List<TrustedSenderDto>>(U("/api/trusted-senders"), ApiFactory.Json)).Should()
            .Equal(new TrustedSenderDto(dto.Id, "banco.example", "Banco Uno", SenderKind.Store));
        (await _client.DeleteAsync(U($"/api/trusted-senders/{dto.Id}"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Theory]
    [InlineData(0.85, 0.2, 3.0, HttpStatusCode.OK)]
    [InlineData(0.5, 0.6, 3.0, HttpStatusCode.BadRequest)]
    [InlineData(1.2, 0.2, 3.0, HttpStatusCode.BadRequest)]
    [InlineData(0.85, 0.2, 0.0, HttpStatusCode.BadRequest)]
    public async Task Settings_are_validated(double minConfidence, double minMargin, double minEvidence, HttpStatusCode expected)
    {
        var response = await _client.PutAsJsonAsync(U("/api/classification-settings"), new { minConfidence, minMargin, minEvidence }, ApiFactory.Json);

        response.StatusCode.Should().Be(expected);
    }

    [Fact]
    public async Task Settings_default_to_the_documented_values()
    {
        (await _client.GetFromJsonAsync<ClassificationSettingsDto>(U("/api/classification-settings"), ApiFactory.Json)).Should()
            .Be(new ClassificationSettingsDto(0.85, 0.2, 3.0));
    }

    [Fact]
    public async Task The_cache_is_invalidated_after_every_rule_trusted_sender_settings_and_category_change()
    {
        async Task<RuleConfig> AfterChange(Func<Task<HttpResponseMessage>> change)
        {
            await CachedConfig();
            var loads = Cache.Loads;
            (await CachedConfig()).Should().NotBeNull();
            Cache.Loads.Should().Be(loads, "reads between changes hit the cache");
            var response = await change();
            response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
            var config = await CachedConfig();
            Cache.Loads.Should().Be(loads + 1, "a change forces one reload");
            return config;
        }

        RuleDto? rule = null;
        (await AfterChange(async () =>
        {
            var response = await AddRule(DemoCategories.PurchasesId, new { type = "SubjectContains", value = "factura", weight = 2 });
            rule = await response.Content.ReadFromJsonAsync<RuleDto>(ApiFactory.Json);
            return response;
        })).Rules.Should().ContainSingle(r => r.Id == rule!.Id && r.Weight == 2);

        (await AfterChange(() => _client.PutAsJsonAsync(U($"{Rules(DemoCategories.PurchasesId)}/{rule!.Id}"), new { weight = 4 }, ApiFactory.Json)))
            .Rules.Single().Weight.Should().Be(4);
        (await AfterChange(() => _client.PutAsJsonAsync(U($"{Rules(DemoCategories.PurchasesId)}/{rule!.Id}"), new { isActive = false }, ApiFactory.Json)))
            .Rules.Should().BeEmpty("inactive rules are not loaded");
        await AfterChange(() => _client.PutAsJsonAsync(U($"{Rules(DemoCategories.PurchasesId)}/{rule!.Id}"), new { isActive = true }, ApiFactory.Json));
        (await AfterChange(() => _client.PostAsync(U($"/api/categories/{DemoCategories.PurchasesId}/archive"), null)))
            .Rules.Should().BeEmpty("rules of archived categories are not loaded");
        (await AfterChange(() => _client.PostAsync(U($"/api/categories/{DemoCategories.PurchasesId}/restore"), null)))
            .Rules.Should().ContainSingle();
        (await AfterChange(() => _client.PostAsJsonAsync(U("/api/trusted-senders"), new { domain = "banco.example", organizationName = "Banco Uno", kind = "Bank" }, ApiFactory.Json)))
            .TrustedSenders.Should().ContainSingle();
        (await AfterChange(() => _client.PutAsJsonAsync(U("/api/classification-settings"), new { minConfidence = 0.9, minMargin = 0.3, minEvidence = 4.0 }, ApiFactory.Json)))
            .Settings.Should().Be(new RuleSettings(0.9, 0.3, 4.0));
        (await AfterChange(() => _client.DeleteAsync(U($"{Rules(DemoCategories.PurchasesId)}/{rule!.Id}"))))
            .Rules.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_change_does_not_invalidate_the_cache()
    {
        await CachedConfig();
        var loads = Cache.Loads;

        await AddRule(DemoCategories.PurchasesId, new { type = "SubjectRegex", value = "(bad", weight = 2 });
        await CachedConfig();

        Cache.Loads.Should().Be(loads);
    }

    [Fact]
    public async Task Stats_count_rule_firings_and_rules_vs_llm_share_in_the_last_30_days()
    {
        var rule = await AddRuleOk(DemoCategories.AdvertisingId, new { type = "SubjectContains", value = "oferta", weight = 3 });
        var unused = await AddRuleOk(DemoCategories.AdvertisingId, new { type = "SubjectContains", value = "rebaja", weight = 3 });
        var now = DateTime.UtcNow;
        await _factory.WithDbAsync(async db =>
        {
            void Add(string id, string source, DateTime at, params string[] matched)
            {
                var email = SeedData.Email(db, id, DemoCategories.AdvertisingId, Day, source: source);
                email.Classification!.ClassifiedAt = at;
                email.Classification.MatchedRules = [.. matched];
            }

            Add("a", "Rules", now.AddDays(-1), $"rule:{rule.Id}:SubjectContains:2:+3");
            Add("b", "Rules", now.AddDays(-2), $"rule:{rule.Id}:SubjectContains:2:+3", "trusted:1:store");
            Add("c", "Llm", now.AddDays(-3));
            Add("old", "Rules", now.AddDays(-45), $"rule:{rule.Id}:SubjectContains:2:+3");
            Add("legacy", "Llm", now.AddDays(-1), "subject:2:'oferta'+2");
            await db.SaveChangesAsync();
        });

        var stats = await _client.GetFromJsonAsync<RuleStatsDto>(U("/api/rules/stats"), ApiFactory.Json);

        stats!.Rules.Should().Contain(new RuleFiredCount(rule.Id, DemoCategories.AdvertisingId, 2)).And.Contain(new RuleFiredCount(unused.Id, DemoCategories.AdvertisingId, 0));
        var ads = stats.Categories.Single(c => c.CategoryId == DemoCategories.AdvertisingId);
        ads.Emails.Should().Be(4);
        ads.ByRules.Should().Be(2);
        ads.ByLlm.Should().Be(2);
        ads.ByRulesPercent.Should().Be(50);
    }

    [Fact]
    public async Task Accepting_a_review_suggestion_creates_exactly_one_rule_and_declining_creates_none()
    {
        await _factory.WithDbAsync(async db =>
        {
            SeedData.Email(db, "promo", DemoCategories.OtherId, Day, from: "news@mail.promo.example", status: ReviewStatus.Pending);
            SeedData.Email(db, "other", DemoCategories.OtherId, Day, from: "hello@friend.example", status: ReviewStatus.Pending);
            await db.SaveChangesAsync();
        });
        (await _client.GetAsync(U("/api/review-queue/promo/rule-suggestion"))).StatusCode.Should().Be(HttpStatusCode.NoContent, "not corrected yet");

        await _client.PatchAsJsonAsync(U("/api/review-queue/promo"), new { action = "Correct", categoryId = DemoCategories.AdvertisingId }, ApiFactory.Json);
        await _client.PatchAsJsonAsync(U("/api/review-queue/other"), new { action = "Correct", categoryId = DemoCategories.EducationId }, ApiFactory.Json);
        var suggestion = await _client.GetFromJsonAsync<RuleSuggestionDto>(U("/api/review-queue/promo/rule-suggestion"), ApiFactory.Json);
        await _client.GetAsync(U("/api/review-queue/other/rule-suggestion"));

        suggestion.Should().Be(new RuleSuggestionDto(DemoCategories.AdvertisingId, RuleType.SenderDomain, "mail.promo.example", 3.0));
        (await _factory.WithDbAsync(db => db.Rules.CountAsync())).Should().Be(0, "a suggestion never creates a rule by itself");

        // Accept (twice, like a double click): exactly one rule.
        var body = new { type = suggestion!.Type.ToString(), value = suggestion.Value, weight = suggestion.Weight };
        (await AddRule(suggestion.CategoryId, body)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await AddRule(suggestion.CategoryId, body)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var rules = await _factory.WithDbAsync(db => db.Rules.ToListAsync());
        rules.Should().ContainSingle().Which.Should().Match<Rule>(r => r.CategoryId == DemoCategories.AdvertisingId && r.Value == "mail.promo.example");
        (await _client.GetAsync(U("/api/review-queue/promo/rule-suggestion"))).StatusCode.Should().Be(HttpStatusCode.NoContent, "the rule now exists");
    }

    [Fact]
    public async Task No_suggestion_when_the_category_did_not_change_or_the_email_is_unknown()
    {
        await _factory.WithDbAsync(async db =>
        {
            SeedData.Email(db, "same", DemoCategories.AdvertisingId, Day, from: "news@promo.example", status: ReviewStatus.Pending);
            await db.SaveChangesAsync();
        });
        await _client.PatchAsJsonAsync(U("/api/review-queue/same"), new { action = "Approve" }, ApiFactory.Json);

        (await _client.GetAsync(U("/api/review-queue/same/rule-suggestion"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.GetAsync(U("/api/review-queue/missing/rule-suggestion"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Regexes_that_differ_only_in_case_are_different_rules()
    {
        // \d (a digit) and \D (anything but a digit) are opposite patterns, even when matching ignores case.
        await AddRuleOk(DemoCategories.PurchasesId, new { type = "SubjectRegex", value = @"^\d+$", weight = 2 });

        (await AddRule(DemoCategories.PurchasesId, new { type = "SubjectRegex", value = @"^\D+$", weight = 2 })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await Problem(await AddRule(DemoCategories.PurchasesId, new { type = "SubjectRegex", value = @"^\d+$", weight = 3 }))).Errors.Should().ContainKey("value");
        var regexes = await _factory.WithDbAsync(db => db.Rules.Where(r => r.Type == RuleType.SubjectRegex).Select(r => r.Value).ToListAsync());
        regexes.Should().BeEquivalentTo([@"^\d+$", @"^\D+$"]);
    }
}
