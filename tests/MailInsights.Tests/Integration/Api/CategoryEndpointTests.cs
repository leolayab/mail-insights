using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Api.Categories;
using MailInsights.Api.Runs;
using MailInsights.Api.Stats;
using MailInsights.Core.Categories;
using MailInsights.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MailInsights.Tests.Integration.Api;

/// <summary>Categories API on a temp database seeded with the fictional demo set.</summary>
[Trait("Category", "Integration")]
public sealed class CategoryEndpointTests : IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 9, 5, 10, 0, 0, TimeSpan.FromHours(-5));
    private const string GoodDescription = "Invoices and receipts from my utility companies (water, power, gas).";

    private readonly ApiFactory _factory = new();
    private readonly HttpClient _client;

    public CategoryEndpointTests()
    {
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static Uri U(string path) => new(path, UriKind.Relative);

    private async Task<List<CategoryDto>> List() => (await _client.GetFromJsonAsync<List<CategoryDto>>(U("/api/categories"), ApiFactory.Json))!;

    private Task<HttpResponseMessage> Create(object body) => _client.PostAsJsonAsync(U("/api/categories"), body, ApiFactory.Json);

    private async Task<CategoryDto> CreateOk(string name, string description = GoodDescription, string? extraction = null)
    {
        var response = await Create(new { name, description, extractionType = extraction });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<CategoryDto>(ApiFactory.Json))!;
    }

    private static async Task<ValidationProblemDetails> Problem(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }

    private static void Conflict(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
    }

    [Fact]
    public async Task Lists_the_demo_set_in_display_order_with_other_locked_last()
    {
        var categories = await List();

        categories.Select(c => c.Name).Should().Equal("Advertising", "Education", "Purchases", "Financial", "Other");
        categories.Should().ContainSingle(c => c.IsSystem).Which.Id.Should().Be(CategoryDefinition.OtherId);
        categories.Single(c => c.Name == "Purchases").ExtractionType.Should().Be(ExtractionType.Purchase);
        categories.Single(c => c.Name == "Financial").ExtractionType.Should().Be(ExtractionType.Statement);
    }

    [Fact]
    public async Task Creates_a_category_at_the_end_with_defaults()
    {
        var created = await CreateOk("  Utilities  ", extraction: "Purchase");

        created.Name.Should().Be("Utilities");
        created.IsActive.Should().BeTrue();
        created.IsSystem.Should().BeFalse();
        created.ExtractionType.Should().Be(ExtractionType.Purchase);
        created.Color.Should().MatchRegex("^#[0-9a-f]{6}$");
        (await List()).Last().Id.Should().Be(created.Id);
    }

    [Theory]
    [InlineData("""{"description":"Invoices and receipts from my utility companies."}""", "name")]
    [InlineData("""{"name":"","description":"Invoices and receipts from my utility companies."}""", "name")]
    [InlineData("""{"name":"Bills <script>","description":"Invoices and receipts from my utility companies."}""", "name")]
    [InlineData("""{"name":"Utilities"}""", "description")]
    [InlineData("""{"name":"Utilities","description":"Too short."}""", "description")]
    [InlineData("""{"name":"Utilities","description":"Invoices and receipts from my utility companies.","color":"red"}""", "color")]
    [InlineData("""{"name":"purchases","description":"Invoices and receipts from my utility companies."}""", "name")]
    public async Task Invalid_categories_return_problem_details(string body, string field)
    {
        var response = await _client.PostAsync(U("/api/categories"), new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        (await Problem(response)).Errors.Should().ContainKey(field);
    }

    [Theory]
    [InlineData("École", "école")]
    [InlineData("ÉCOLE", "école")]
    [InlineData("Niño", "NIÑO")]
    [InlineData("Cafe\u0301", "Café")]
    public async Task Names_are_unique_ignoring_case_for_every_letter_not_only_ascii(string first, string second)
    {
        await CreateOk(first);

        (await Problem(await Create(new { name = second, description = GoodDescription }))).Errors.Should().ContainKey("name");
        var other = await CreateOk("Bills");
        (await Problem(await _client.PutAsJsonAsync(U($"/api/categories/{other.Id}"), new { name = second }, ApiFactory.Json)))
            .Errors.Should().ContainKey("name");
        (await _client.GetAsync(U("/api/categories/setup"))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_category_can_keep_its_own_name_with_different_case()
    {
        var created = await CreateOk("école");

        var response = await _client.PutAsJsonAsync(U($"/api/categories/{created.Id}"), new { name = "École" }, ApiFactory.Json);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Description_must_be_long_enough_for_the_model()
    {
        var problem = await Problem(await Create(new { name = "Bills", description = new string('x', CategoryDefinition.DescriptionMinLength - 1) }));

        problem.Errors["description"].Single().Should().Contain("AI");
        (await Create(new { name = "Bills", description = new string('x', CategoryDefinition.DescriptionMinLength) })).StatusCode
            .Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Updates_keep_omitted_fields_and_reject_a_taken_name()
    {
        var created = await CreateOk("Utilities");

        var renamed = await _client.PutAsJsonAsync(U($"/api/categories/{created.Id}"), new { name = "Bills" }, ApiFactory.Json);
        var taken = await _client.PutAsJsonAsync(U($"/api/categories/{created.Id}"), new { name = "EDUCATION" }, ApiFactory.Json);

        renamed.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = (await renamed.Content.ReadFromJsonAsync<CategoryDto>(ApiFactory.Json))!;
        dto.Name.Should().Be("Bills");
        dto.Description.Should().Be(GoodDescription);
        (await Problem(taken)).Errors.Should().ContainKey("name");
    }

    [Fact]
    public async Task System_category_cannot_be_renamed_archived_or_deleted()
    {
        var other = CategoryDefinition.OtherId;

        var rename = await _client.PutAsJsonAsync(U($"/api/categories/{other}"), new { name = "Misc" }, ApiFactory.Json);
        var extraction = await _client.PutAsJsonAsync(U($"/api/categories/{other}"), new { extractionType = "Purchase" }, ApiFactory.Json);
        var archive = await _client.PostAsync(U($"/api/categories/{other}/archive"), null);
        var delete = await _client.DeleteAsync(U($"/api/categories/{other}"));
        var describe = await _client.PutAsJsonAsync(U($"/api/categories/{other}"), new { description = "Everything else, including personal mail and spam." }, ApiFactory.Json);

        (await Problem(rename)).Errors.Should().ContainKey("name");
        (await Problem(extraction)).Errors.Should().ContainKey("extractionType");
        Conflict(archive);
        Conflict(delete);
        describe.StatusCode.Should().Be(HttpStatusCode.OK, "the model still needs a good description of Other");
        var row = (await List()).Single(c => c.Id == other);
        row.Name.Should().Be(CategoryDefinition.OtherName);
        row.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task Archived_category_keeps_its_history_and_cannot_receive_new_classifications()
    {
        await _factory.WithDbAsync(async db =>
        {
            SeedData.Email(db, "course", DemoCategories.EducationId, Day);
            SeedData.Email(db, "pending", DemoCategories.OtherId, Day, status: ReviewStatus.Pending);
            await db.SaveChangesAsync();
        });

        (await _client.PostAsync(U($"/api/categories/{DemoCategories.EducationId}/archive"), null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var education = (await List()).Single(c => c.Id == DemoCategories.EducationId);
        education.IsActive.Should().BeFalse();
        education.ClassificationCount.Should().Be(1);
        var summary = await _client.GetFromJsonAsync<SummaryDto>(U("/api/stats/summary"), ApiFactory.Json);
        summary!.Categories.Single(c => c.CategoryId == DemoCategories.EducationId).Count.Should().Be(1, "history still counts");
        var stored = await _factory.WithDbAsync(db => db.Classifications.SingleAsync(c => c.EmailId == "course"));
        stored.CategoryId.Should().Be(DemoCategories.EducationId);

        var correct = await _client.PatchAsJsonAsync(U("/api/review-queue/pending"), new { action = "Correct", categoryId = DemoCategories.EducationId }, ApiFactory.Json);
        (await Problem(correct)).Errors.Should().ContainKey("categoryId");

        (await _client.PostAsync(U($"/api/categories/{DemoCategories.EducationId}/restore"), null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.PatchAsJsonAsync(U("/api/review-queue/pending"), new { action = "Correct", categoryId = DemoCategories.EducationId }, ApiFactory.Json))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Renaming_never_breaks_history()
    {
        await _factory.WithDbAsync(async db =>
        {
            SeedData.Email(db, "course", DemoCategories.EducationId, Day);
            await db.SaveChangesAsync();
        });

        await _client.PutAsJsonAsync(U($"/api/categories/{DemoCategories.EducationId}"), new { name = "Courses" }, ApiFactory.Json);

        var page = await _client.GetFromJsonAsync<EmailPage>(U($"/api/emails?categoryId={DemoCategories.EducationId}"), ApiFactory.Json);
        page!.Items.Should().ContainSingle().Which.CategoryId.Should().Be(DemoCategories.EducationId);
    }

    [Fact]
    public async Task Delete_is_soft_only_for_unused_categories_and_frees_the_name()
    {
        await _factory.WithDbAsync(async db =>
        {
            SeedData.Email(db, "course", DemoCategories.EducationId, Day);
            await db.SaveChangesAsync();
        });
        var unused = await CreateOk("Utilities");

        Conflict(await _client.DeleteAsync(U($"/api/categories/{DemoCategories.EducationId}")));
        (await _client.DeleteAsync(U($"/api/categories/{unused.Id}"))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await List()).Should().NotContain(c => c.Id == unused.Id);
        var row = await _factory.WithDbAsync(db => db.Categories.SingleAsync(c => c.Id == unused.Id));
        row.DeletedAt.Should().NotBeNull("soft delete keeps the row");
        row.IsActive.Should().BeFalse();
        (await _client.PostAsync(U($"/api/categories/{unused.Id}/restore"), null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CreateOk("Utilities")).Id.Should().NotBe(unused.Id);
    }

    [Fact]
    public async Task Category_used_only_as_the_original_of_a_correction_cannot_be_deleted()
    {
        var created = await CreateOk("Utilities");
        await _factory.WithDbAsync(async db =>
        {
            var email = SeedData.Email(db, "fixed", DemoCategories.OtherId, Day, status: ReviewStatus.Corrected);
            email.Classification!.OriginalCategoryId = created.Id;
            await db.SaveChangesAsync();
        });

        Conflict(await _client.DeleteAsync(U($"/api/categories/{created.Id}")));
        (await List()).Single(c => c.Id == created.Id).ClassificationCount.Should().Be(1);
    }

    [Fact]
    public async Task Reorder_needs_every_id_once()
    {
        var ids = (await List()).Select(c => c.Id).Reverse().ToList();

        var ok = await _client.PutAsJsonAsync(U("/api/categories/order"), new { ids }, ApiFactory.Json);
        var missing = await _client.PutAsJsonAsync(U("/api/categories/order"), new { ids = ids.Skip(1) }, ApiFactory.Json);
        var duplicated = await _client.PutAsJsonAsync(U("/api/categories/order"), new { ids = ids.Skip(1).Append(ids[1]) }, ApiFactory.Json);

        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        (await List()).Select(c => c.Id).Should().Equal(ids);
        (await Problem(missing)).Errors.Should().ContainKey("ids");
        (await Problem(duplicated)).Errors.Should().ContainKey("ids");
    }

    [Fact]
    public async Task Category_names_never_reach_logs_or_telemetry()
    {
        var created = await CreateOk("PRIVACY-MARKER-CAT", "PRIVACY-MARKER-DESC: what belongs in this test category.");
        await _client.PutAsJsonAsync(U($"/api/categories/{created.Id}"), new { name = "PRIVACY-MARKER-CAT2" }, ApiFactory.Json);
        await _client.PostAsync(U($"/api/categories/{created.Id}/archive"), null);
        _factory.FlushMetrics();

        var texts = _factory.Telemetry.Logs().SelectMany(l => l.AllText())
            .Concat(_factory.Telemetry.Spans().SelectMany(s => s.TagObjects.Select(t => t.Value?.ToString() ?? string.Empty)))
            .ToList();
        texts.Should().NotBeEmpty();
        texts.Should().NotContain(t => t.Contains("PRIVACY-MARKER", StringComparison.Ordinal));
        _factory.Telemetry.Logs().Should().Contain(l => l.AllText().Any(t => t.Contains($"Category {created.Id} archived", StringComparison.Ordinal)));
    }
}

/// <summary>First start and the run guard, on a database with only the system category (like a brand-new real one).</summary>
[Trait("Category", "Integration")]
public sealed class CategorySetupTests : IDisposable
{
    private readonly ApiFactory _factory = new() { SeedDemoCategories = false };
    private readonly HttpClient _client;

    public CategorySetupTests()
    {
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static Uri U(string path) => new(path, UriKind.Relative);

    private async Task<CategorySetupDto> Setup() => (await _client.GetFromJsonAsync<CategorySetupDto>(U("/api/categories/setup"), ApiFactory.Json))!;

    [Fact]
    public async Task A_new_database_has_only_other_and_asks_how_to_start()
    {
        var categories = await _client.GetFromJsonAsync<List<CategoryDto>>(U("/api/categories"), ApiFactory.Json);

        categories!.Should().ContainSingle().Which.Should().Match<CategoryDto>(c => c.IsSystem && c.Name == "Other");
        (await Setup()).Should().Be(new CategorySetupDto(Required: true, Choice: null, CanRun: false));
    }

    [Fact]
    public async Task Template_creates_the_generic_categories_without_rules_once()
    {
        var response = await _client.PostAsJsonAsync(U("/api/categories/setup"), new { mode = "Template" }, ApiFactory.Json);
        var again = await _client.PostAsJsonAsync(U("/api/categories/setup"), new { mode = "Template" }, ApiFactory.Json);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<CategorySetupDto>(ApiFactory.Json)).Should()
            .Be(new CategorySetupDto(Required: false, Choice: CategorySetupChoice.Template, CanRun: true));
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var names = (await _client.GetFromJsonAsync<List<CategoryDto>>(U("/api/categories"), ApiFactory.Json))!.Select(c => c.Name);
        names.Should().Equal("Advertising", "Education", "Purchases", "Financial", "Other");
    }

    [Fact]
    public async Task Start_empty_creates_nothing_and_runs_stay_blocked_until_a_category_exists()
    {
        (await _client.PostAsJsonAsync(U("/api/categories/setup"), new { mode = "Empty" }, ApiFactory.Json)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await Setup()).Should().Be(new CategorySetupDto(Required: false, Choice: CategorySetupChoice.Empty, CanRun: false));
        var blocked = await _client.PostAsync(U("/api/runs"), null);
        blocked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await blocked.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Detail.Should().Be(CategoryService.RunBlockedMessage);
        (await _client.PostAsync(U("/api/runs/reprocess-review"), null)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        await _client.PostAsJsonAsync(U("/api/categories"), new { name = "Bills", description = "Invoices and receipts from my utility companies." }, ApiFactory.Json);

        (await Setup()).CanRun.Should().BeTrue();
        (await _client.PostAsync(U("/api/runs"), null)).StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task Invalid_setup_mode_is_rejected()
    {
        var response = await _client.PostAsJsonAsync(U("/api/categories/setup"), new { mode = (string?)null }, ApiFactory.Json);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_queued_run_fails_if_only_other_is_active_when_it_starts()
    {
        // Queued while a category existed, then it was archived before the run started.
        var runId = Guid.NewGuid();
        await _factory.WithDbAsync(async db =>
        {
            db.Runs.Add(new PipelineRun { Id = runId, Status = RunStatus.Queued, Kind = RunKind.NewEmails, StartedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        });

        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<RunExecutor>().ExecuteAsync(runId, CancellationToken.None);
        }

        var run = await _factory.WithDbAsync(db => db.Runs.SingleAsync(r => r.Id == runId));
        run.Status.Should().Be(RunStatus.Failed);
        run.ErrorMessage.Should().Be(CategoryService.RunBlockedMessage);
    }
}
