using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using MailInsights.Api.Categories;
using MailInsights.Api.Rules;
using MailInsights.Core.Categories;
using MailInsights.Data.Config;
using MailInsights.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Tests.Integration.Api;

/// <summary>Configuration backup: export, then import into another database (replace or merge) in one transaction.</summary>
[Trait("Category", "Integration")]
public sealed class ConfigTransferTests : IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 9, 5, 10, 0, 0, TimeSpan.FromHours(-5));
    private readonly ApiFactory _source = new();
    private readonly ApiFactory _target = new() { SeedDemoCategories = false };

    public void Dispose()
    {
        _source.Dispose();
        _target.Dispose();
    }

    private static Uri U(string path) => new(path, UriKind.Relative);

    private static async Task<string> Export(HttpClient client)
    {
        var response = await client.GetAsync(U("/api/config/export"));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentDisposition!.FileName.Should().EndWith(".mailinsights-config.json");
        return await response.Content.ReadAsStringAsync();
    }

    private static Task<HttpResponseMessage> Import(HttpClient client, string json, string mode) =>
        client.PostAsync(U($"/api/config/import?mode={mode}"), new StringContent(json, Encoding.UTF8, "application/json"));

    /// <summary>The export without the timestamp, for comparison.</summary>
    private static string Normalized(string json)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        node.Remove("exportedAt");
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static async Task AddCustomConfigAsync(HttpClient client)
    {
        var created = await client.PostAsJsonAsync(U("/api/categories"), new { name = "Viajes", description = "Flight, bus and hotel bookings I made myself.", extractionType = "Purchase", color = "#0891b2" }, ApiFactory.Json);
        var category = (await created.Content.ReadFromJsonAsync<CategoryDto>(ApiFactory.Json))!;
        (await client.PostAsJsonAsync(U($"/api/categories/{category.Id}/rules"), new { type = "SubjectRegex", value = @"^reserva\s+\d+$", weight = 3, note = "bookings" }, ApiFactory.Json)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(U($"/api/categories/{category.Id}/rules"), new { type = "BodyContains", value = "newsletter", weight = 2, isExclusion = true, isActive = false }, ApiFactory.Json)).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(U("/api/classification-settings"), new { minConfidence = 0.9, minMargin = 0.25, minEvidence = 4.0 }, ApiFactory.Json)).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(U($"/api/categories/{CategoryDefinition.OtherId}"), new { description = "Everything else: personal mail and spam I do not care about." }, ApiFactory.Json)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Export_then_import_into_a_new_database_reproduces_the_same_configuration()
    {
        using var source = _source.CreateClient();
        await AddCustomConfigAsync(source);
        var exported = await Export(source);

        using var target = _target.CreateClient();
        var response = await Import(target, exported, "replace");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Normalized(await Export(target)).Should().Be(Normalized(exported));
        var setup = await target.GetFromJsonAsync<CategorySetupDto>(U("/api/categories/setup"), ApiFactory.Json);
        setup!.CanRun.Should().BeTrue();
    }

    [Fact]
    public async Task Import_twice_is_stable()
    {
        using var source = _source.CreateClient();
        await AddCustomConfigAsync(source);
        var exported = await Export(source);
        using var target = _target.CreateClient();

        await Import(target, exported, "replace");
        await Import(target, exported, "replace");
        await Import(target, exported, "merge");

        Normalized(await Export(target)).Should().Be(Normalized(exported));
    }

    [Fact]
    public async Task Replace_archives_used_categories_missing_from_the_file_and_deletes_unused_ones()
    {
        using var client = _source.CreateClient();
        await _source.WithDbAsync(async db =>
        {
            SeedData.Email(db, "course", DemoCategories.EducationId, Day);
            await db.SaveChangesAsync();
        });
        var file = """
            { "format": "mailinsights-config", "version": 1,
              "categories": [ { "name": "Purchases", "rules": [ { "type": "SubjectContains", "value": "recibo", "weight": 3 } ] } ],
              "trustedSenders": [] }
            """;

        var response = await Import(client, file, "replace");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var summary = (await response.Content.ReadFromJsonAsync<ImportSummary>(ApiFactory.Json))!;
        summary.CategoriesArchived.Should().Be(1);
        summary.CategoriesDeleted.Should().Be(2);
        var categories = await client.GetFromJsonAsync<List<CategoryDto>>(U("/api/categories"), ApiFactory.Json);
        categories!.Select(c => (c.Name, c.IsActive)).Should().BeEquivalentTo(new[] { ("Education", false), ("Purchases", true), ("Other", true) });
        (await _source.WithDbAsync(db => db.Rules.CountAsync())).Should().Be(1, "every other rule was replaced");
        (await _source.WithDbAsync(db => db.TrustedSenders.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task Merge_adds_and_updates_without_removing_anything()
    {
        using var client = _source.CreateClient();
        var rulesBefore = await _source.WithDbAsync(db => db.Rules.CountAsync());
        var file = """
            { "format": "mailinsights-config", "version": 1,
              "categories": [
                { "name": "purchases", "rules": [ { "type": "SubjectContains", "value": "RECIBO", "weight": 3 } ] },
                { "name": "Mascotas", "description": "Vet appointments and pet food orders for my dog.", "rules": [] } ],
              "trustedSenders": [ { "domain": "Vet.Example", "organizationName": "Vet", "kind": "Store" } ] }
            """;

        var response = await Import(client, file, "merge");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await _source.WithDbAsync(db => db.Rules.CountAsync())).Should().Be(rulesBefore + 1);
        var names = (await client.GetFromJsonAsync<List<CategoryDto>>(U("/api/categories"), ApiFactory.Json))!.Select(c => c.Name);
        names.Should().Contain(["Advertising", "Education", "Purchases", "Financial", "Other", "Mascotas"]);
        (await _source.WithDbAsync(db => db.TrustedSenders.AnyAsync(t => t.Domain == "vet.example"))).Should().BeTrue();
    }

    [Theory]
    [InlineData("""{ "format": "mailinsights-config", "version": 1, "categories": [ { "name": "Purchases", "rules": [ { "type": "SubjectRegex", "value": "(bad", "weight": 2 } ] } ] }""", "categories[0].rules[0].value")]
    [InlineData("""{ "format": "mailinsights-config", "version": 1, "categories": [ { "name": "New one" } ] }""", "categories[0].description")]
    [InlineData("""{ "format": "mailinsights-config", "version": 1, "categories": [ { "name": "A", "description": "A long enough description here." }, { "name": "a", "description": "A long enough description here." } ] }""", "categories[1].name")]
    [InlineData("""{ "format": "mailinsights-config", "version": 1, "categories": [ { "name": "Other", "isActive": false } ] }""", "categories[0].isActive")]
    [InlineData("""{ "format": "mailinsights-config", "version": 1, "trustedSenders": [ { "domain": "x@y", "organizationName": "X", "kind": "Bank" } ] }""", "trustedSenders[0].domain")]
    [InlineData("""{ "format": "mailinsights-config", "version": 1, "settings": { "minConfidence": 0.5, "minMargin": 0.6, "minEvidence": 3 } }""", "settings.minMargin")]
    [InlineData("""{ "format": "other", "version": 1 }""", "format")]
    [InlineData("""{ "format": "mailinsights-config", "version": 7 }""", "version")]
    [InlineData("""not json""", "document")]
    public async Task An_invalid_file_is_rejected_and_changes_nothing(string file, string field)
    {
        using var client = _source.CreateClient();
        var before = Normalized(await Export(client));

        var response = await Import(client, file, "replace");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!.Errors.Should().ContainKey(field);
        Normalized(await Export(client)).Should().Be(before);
    }

    [Fact]
    public async Task Import_needs_a_mode()
    {
        using var client = _source.CreateClient();

        (await Import(client, "{}", "everything")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Import_refreshes_the_rules_the_next_run_uses()
    {
        using var client = _source.CreateClient();
        var cache = _source.Services.GetService(typeof(MailInsights.Data.RuleConfigCache)) as MailInsights.Data.RuleConfigCache;
        var before = await _source.WithDbAsync(db => cache!.GetAsync(db, CancellationToken.None));

        await Import(client, """{ "format": "mailinsights-config", "version": 1, "settings": { "minConfidence": 0.95, "minMargin": 0.3, "minEvidence": 5 } }""", "merge");

        var after = await _source.WithDbAsync(db => cache!.GetAsync(db, CancellationToken.None));
        before.Settings.MinConfidence.Should().Be(0.85);
        after.Settings.MinConfidence.Should().Be(0.95);
    }

    [Fact]
    public void Real_exports_are_git_ignored()
    {
        File.ReadAllText(Path.Combine(RepoPaths.Root, ".gitignore")).Should().Contain("*.mailinsights-config.json");
        Path.GetFileName(RepoPaths.DemoConfigFile).Should().NotEndWith(".mailinsights-config.json", "the fictional fixture must stay committed");
    }

    [Fact]
    public async Task The_demo_fixture_is_a_valid_configuration_file()
    {
        var document = ConfigJson.Parse(await File.ReadAllTextAsync(RepoPaths.DemoConfigFile));

        document!.Categories!.Select(c => c.Name).Should().BeSubsetOf(DemoCategories.Template.Select(c => c.Name));
        document.Categories!.SelectMany(c => c.Rules ?? []).Should().NotBeEmpty();
        using var temp = new TempDatabase(seedDemoRules: true);
        await using var db = temp.CreateContext();
        (await db.Rules.CountAsync()).Should().Be(document.Categories!.Sum(c => c.Rules!.Count));
    }

    [Fact]
    public async Task Replace_without_isActive_keeps_an_archived_category_archived()
    {
        using var client = _source.CreateClient();
        await client.PostAsync(U($"/api/categories/{DemoCategories.EducationId}/archive"), null);
        var file = """
            { "format": "mailinsights-config", "version": 1,
              "categories": [ { "name": "Education" }, { "name": "Purchases", "isActive": true } ] }
            """;

        (await Import(client, file, "replace")).StatusCode.Should().Be(HttpStatusCode.OK);

        var categories = (await client.GetFromJsonAsync<List<CategoryDto>>(U("/api/categories"), ApiFactory.Json))!;
        categories.Single(c => c.Id == DemoCategories.EducationId).IsActive.Should().BeFalse("an omitted isActive keeps the current value");

        await Import(client, """{ "format": "mailinsights-config", "version": 1, "categories": [ { "name": "Education", "isActive": true } ] }""", "replace");
        (await client.GetFromJsonAsync<List<CategoryDto>>(U("/api/categories"), ApiFactory.Json))!
            .Single(c => c.Id == DemoCategories.EducationId).IsActive.Should().BeTrue("an explicit isActive is applied");
    }

    [Fact]
    public async Task Replace_without_other_keeps_the_category_but_removes_its_rules()
    {
        using var client = _source.CreateClient();
        (await client.PostAsJsonAsync(U($"/api/categories/{CategoryDefinition.OtherId}/rules"), new { type = "SubjectContains", value = "hola", weight = 3 }, ApiFactory.Json)).EnsureSuccessStatusCode();

        var response = await Import(client, """{ "format": "mailinsights-config", "version": 1, "categories": [ { "name": "Purchases" } ] }""", "replace");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await _source.WithDbAsync(db => db.Rules.CountAsync(r => r.CategoryId == CategoryDefinition.OtherId))).Should().Be(0);
        (await client.GetFromJsonAsync<List<CategoryDto>>(U("/api/categories"), ApiFactory.Json))!
            .Should().ContainSingle(c => c.IsSystem && c.IsActive);
    }

    [Fact]
    public async Task Import_keeps_regexes_that_differ_only_in_case_apart()
    {
        using var client = _source.CreateClient();
        var file = """
            { "format": "mailinsights-config", "version": 1,
              "categories": [ { "name": "Purchases", "rules": [
                { "type": "SubjectRegex", "value": "^\\d+$", "weight": 2 },
                { "type": "SubjectRegex", "value": "^\\D+$", "weight": 2 } ] } ] }
            """;

        (await Import(client, file, "merge")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Import(client, file, "merge")).StatusCode.Should().Be(HttpStatusCode.OK);

        var regexes = await _source.WithDbAsync(db => db.Rules.Where(r => r.Type == Core.Rules.RuleType.SubjectRegex).Select(r => r.Value).ToListAsync());
        regexes.Should().BeEquivalentTo([@"^\d+$", @"^\D+$"], "both kept, and the second import updated them instead of adding copies");
    }
}
