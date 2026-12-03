using System.Globalization;
using MailInsights.Api.Categories;
using MailInsights.Core.Categories;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Rules;
using MailInsights.Data;
using MailInsights.Data.Config;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Api.Rules;

/// <summary>
/// Rules, trusted senders and settings. Every successful write invalidates the shared <see cref="RuleConfigCache"/>.
/// Rule values, notes and organization names are personal configuration: this service logs ids only.
/// </summary>
public sealed partial class RuleService(AppDbContext db, TimeProvider time, RuleConfigCache cache, ILogger<RuleService> logger)
{
    public const int StatsDays = 30;

    // ---- Rules -------------------------------------------------------------------------------------------------

    public async Task<CategoryOutcome<List<RuleDto>>> ListAsync(int categoryId, CancellationToken ct)
    {
        if (!await CategoryExistsAsync(categoryId, ct).ConfigureAwait(false))
        {
            return new(CategoryOutcomeKind.NotFound);
        }

        var rules = await db.Rules.AsNoTracking()
            .Where(r => r.CategoryId == categoryId)
            .OrderBy(r => r.Type).ThenBy(r => r.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return Ok(rules.Select(ToDto).ToList());
    }

    public async Task<CategoryOutcome<RuleDto>> CreateAsync(int categoryId, RuleRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!await CategoryExistsAsync(categoryId, ct).ConfigureAwait(false))
        {
            return new(CategoryOutcomeKind.NotFound);
        }

        var errors = new Dictionary<string, string[]>();
        if (request.Type is not { } type || !Enum.IsDefined(type))
        {
            errors["type"] = ["Must be SenderDomain, SenderAddress, SubjectContains, BodyContains or SubjectRegex."];
            return Invalid<RuleDto>(errors);
        }

        var value = ValidValue(type, request.Value, errors);
        var weight = ValidWeight(request.Weight ?? double.NaN, errors);
        var note = ValidNote(request.Note, errors);
        if (value is not null && await DuplicateAsync(categoryId, type, value, exceptId: null, ct).ConfigureAwait(false))
        {
            errors["value"] = [DuplicateMessage];
        }

        if (errors.Count > 0)
        {
            return Invalid<RuleDto>(errors);
        }

        var now = Now;
        var rule = new Rule
        {
            CategoryId = categoryId,
            Type = type,
            Value = value!,
            Weight = weight!.Value,
            IsExclusion = request.IsExclusion ?? false,
            IsActive = request.IsActive ?? true,
            Note = note,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Rules.Add(rule);
        if (!await SaveUniqueAsync(ct).ConfigureAwait(false))
        {
            return Invalid<RuleDto>(new() { ["value"] = [DuplicateMessage] });
        }

        LogRule(rule.Id, categoryId, "created");
        return Ok(ToDto(rule));
    }

    public async Task<CategoryOutcome<RuleDto>> UpdateAsync(int categoryId, int ruleId, RuleRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var rule = await FindRuleAsync(categoryId, ruleId, ct).ConfigureAwait(false);
        if (rule is null)
        {
            return new(CategoryOutcomeKind.NotFound);
        }

        var errors = new Dictionary<string, string[]>();
        var type = request.Type ?? rule.Type;
        if (!Enum.IsDefined(type))
        {
            errors["type"] = ["Must be SenderDomain, SenderAddress, SubjectContains, BodyContains or SubjectRegex."];
            return Invalid<RuleDto>(errors);
        }

        var value = ValidValue(type, request.Value ?? rule.Value, errors);
        var weight = request.Weight is { } w ? ValidWeight(w, errors) : rule.Weight;
        var note = request.Note is null ? rule.Note : ValidNote(request.Note, errors);
        if (value is not null && await DuplicateAsync(categoryId, type, value, ruleId, ct).ConfigureAwait(false))
        {
            errors["value"] = [DuplicateMessage];
        }

        if (errors.Count > 0)
        {
            return Invalid<RuleDto>(errors);
        }

        rule.Type = type;
        rule.Value = value!;
        rule.Weight = weight!.Value;
        rule.IsExclusion = request.IsExclusion ?? rule.IsExclusion;
        rule.IsActive = request.IsActive ?? rule.IsActive;
        rule.Note = note;
        rule.UpdatedAt = Now;
        if (!await SaveUniqueAsync(ct).ConfigureAwait(false))
        {
            return Invalid<RuleDto>(new() { ["value"] = [DuplicateMessage] });
        }

        LogRule(rule.Id, categoryId, "updated");
        return Ok(ToDto(rule));
    }

    public async Task<CategoryOutcomeKind> DeleteAsync(int categoryId, int ruleId, CancellationToken ct)
    {
        var rule = await FindRuleAsync(categoryId, ruleId, ct).ConfigureAwait(false);
        if (rule is null)
        {
            return CategoryOutcomeKind.NotFound;
        }

        db.Rules.Remove(rule);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        cache.Invalidate();
        LogRule(ruleId, categoryId, "deleted");
        return CategoryOutcomeKind.Ok;
    }

    // ---- Trusted senders ---------------------------------------------------------------------------------------

    public async Task<List<TrustedSenderDto>> TrustedSendersAsync(CancellationToken ct) =>
        (await db.TrustedSenders.AsNoTracking().OrderBy(t => t.Domain).ToListAsync(ct).ConfigureAwait(false)).Select(ToDto).ToList();

    public async Task<CategoryOutcome<TrustedSenderDto>> CreateTrustedSenderAsync(TrustedSenderRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, string[]>();
        var domain = ValidDomain(request.Domain, errors);
        var organization = ValidOrganization(request.OrganizationName, errors, required: true);
        var kind = ValidKind(request.Kind, errors, required: true);
        if (domain is not null && await db.TrustedSenders.AnyAsync(t => t.Domain == domain, ct).ConfigureAwait(false))
        {
            errors["domain"] = ["This domain is already trusted."];
        }

        if (errors.Count > 0)
        {
            return Invalid<TrustedSenderDto>(errors);
        }

        var now = Now;
        var sender = new TrustedSenderEntity { Domain = domain!, OrganizationName = organization!, Kind = kind!.Value, CreatedAt = now, UpdatedAt = now };
        db.TrustedSenders.Add(sender);
        if (!await SaveUniqueAsync(ct).ConfigureAwait(false))
        {
            return Invalid<TrustedSenderDto>(new() { ["domain"] = ["This domain is already trusted."] });
        }

        LogTrusted(sender.Id, "created");
        return Ok(ToDto(sender));
    }

    public async Task<CategoryOutcome<TrustedSenderDto>> UpdateTrustedSenderAsync(int id, TrustedSenderRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sender = await db.TrustedSenders.SingleOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
        if (sender is null)
        {
            return new(CategoryOutcomeKind.NotFound);
        }

        var errors = new Dictionary<string, string[]>();
        var domain = request.Domain is null ? sender.Domain : ValidDomain(request.Domain, errors);
        var organization = request.OrganizationName is null ? sender.OrganizationName : ValidOrganization(request.OrganizationName, errors, required: true);
        var kind = request.Kind is null ? sender.Kind : ValidKind(request.Kind, errors, required: true);
        if (domain is not null && await db.TrustedSenders.AnyAsync(t => t.Id != id && t.Domain == domain, ct).ConfigureAwait(false))
        {
            errors["domain"] = ["This domain is already trusted."];
        }

        if (errors.Count > 0)
        {
            return Invalid<TrustedSenderDto>(errors);
        }

        (sender.Domain, sender.OrganizationName, sender.Kind, sender.UpdatedAt) = (domain!, organization!, kind!.Value, Now);
        if (!await SaveUniqueAsync(ct).ConfigureAwait(false))
        {
            return Invalid<TrustedSenderDto>(new() { ["domain"] = ["This domain is already trusted."] });
        }

        LogTrusted(sender.Id, "updated");
        return Ok(ToDto(sender));
    }

    public async Task<CategoryOutcomeKind> DeleteTrustedSenderAsync(int id, CancellationToken ct)
    {
        var sender = await db.TrustedSenders.SingleOrDefaultAsync(t => t.Id == id, ct).ConfigureAwait(false);
        if (sender is null)
        {
            return CategoryOutcomeKind.NotFound;
        }

        db.TrustedSenders.Remove(sender);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        cache.Invalidate();
        LogTrusted(id, "deleted");
        return CategoryOutcomeKind.Ok;
    }

    // ---- Settings ----------------------------------------------------------------------------------------------

    public async Task<ClassificationSettingsDto> SettingsAsync(CancellationToken ct)
    {
        var s = (await SettingsRowAsync(ct).ConfigureAwait(false)).ToSettings();
        return new ClassificationSettingsDto(s.MinConfidence, s.MinMargin, s.MinEvidence);
    }

    public async Task<CategoryOutcome<ClassificationSettingsDto>> UpdateSettingsAsync(ClassificationSettingsDto request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new RuleSettings(request.MinConfidence, request.MinMargin, request.MinEvidence).Validate();
        if (errors.Count > 0)
        {
            return Invalid<ClassificationSettingsDto>(errors.ToDictionary(e => e.Key, e => new[] { e.Value }));
        }

        var row = await SettingsRowAsync(ct).ConfigureAwait(false);
        (row.MinConfidence, row.MinMargin, row.MinEvidence, row.UpdatedAt) = (request.MinConfidence, request.MinMargin, request.MinEvidence, Now);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        cache.Invalidate();
        LogSettings();
        return Ok(request);
    }

    // ---- Stats -------------------------------------------------------------------------------------------------

    /// <summary>Counted in C# from the stored matched-rule ids and sources of the last 30 days.</summary>
    public async Task<RuleStatsDto> StatsAsync(CancellationToken ct)
    {
        var since = Now.AddDays(-StatsDays);
        var rows = await db.Classifications.AsNoTracking()
            .Where(c => c.ClassifiedAt >= since)
            .Select(c => new { c.CategoryId, c.Source, c.MatchedRules })
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var rules = await db.Rules.AsNoTracking().Select(r => new { r.Id, r.CategoryId }).ToListAsync(ct).ConfigureAwait(false);
        var fired = rows
            .SelectMany(r => RuleEngine.RuleIds(r.MatchedRules).Distinct())
            .GroupBy(id => id)
            .ToDictionary(g => g.Key, g => g.Count());

        var perRule = rules
            .Select(r => new RuleFiredCount(r.Id, r.CategoryId, fired.GetValueOrDefault(r.Id)))
            .OrderBy(r => r.RuleId)
            .ToList();
        var perCategory = rows
            .GroupBy(r => r.CategoryId)
            .Select(g =>
            {
                var total = g.Count();
                var byRules = g.Count(r => r.Source == PipelineSources.Rules);
                var byLlm = g.Count(r => r.Source == PipelineSources.Llm);
                return new CategoryDecisionShare(g.Key, total, byRules, byLlm, Percent(byRules, total), Percent(byLlm, total));
            })
            .OrderBy(c => c.CategoryId)
            .ToList();
        return new RuleStatsDto(new DateTimeOffset(since, TimeSpan.Zero), perRule, perCategory);
    }

    // ---- Learn from review -------------------------------------------------------------------------------------

    /// <summary>
    /// After a correction that changed the category: "Always classify sender {domain} as {category}?". Null when the
    /// email was not corrected to another category, has no sender domain, the category is not active, or that rule
    /// already exists. The weight alone reaches MinEvidence, so the rule can decide by itself.
    /// </summary>
    public async Task<RuleSuggestionDto?> SuggestionAsync(string emailId, CancellationToken ct)
    {
        var row = await db.Classifications.AsNoTracking()
            .Where(c => c.EmailId == emailId && c.ReviewStatus == ReviewStatus.Corrected && c.OriginalCategoryId != null && c.OriginalCategoryId != c.CategoryId)
            .Select(c => new { c.CategoryId, c.Email!.FromDomain, Active = c.Category!.IsActive && c.Category.DeletedAt == null })
            .SingleOrDefaultAsync(ct)
            .ConfigureAwait(false);
        if (row is not { Active: true } || RuleValueValidator.Validate(RuleType.SenderDomain, row.FromDomain, out var domain) is not null)
        {
            return null;
        }

        if (await DuplicateAsync(row.CategoryId, RuleType.SenderDomain, domain, exceptId: null, ct).ConfigureAwait(false))
        {
            return null;
        }

        var settings = (await SettingsRowAsync(ct).ConfigureAwait(false)).ToSettings();
        return new RuleSuggestionDto(row.CategoryId, RuleType.SenderDomain, domain, Math.Round(settings.MinEvidence, 2));
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private const string DuplicateMessage = "This category already has the same rule.";

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private Task<bool> CategoryExistsAsync(int categoryId, CancellationToken ct) => db.Categories.Visible().AnyAsync(c => c.Id == categoryId, ct);

    private Task<Rule?> FindRuleAsync(int categoryId, int ruleId, CancellationToken ct) =>
        db.Rules.SingleOrDefaultAsync(r => r.Id == ruleId && r.CategoryId == categoryId && r.Category!.DeletedAt == null, ct);

    /// <summary>Unicode-aware, like category names (SQLite NOCASE folds A-Z only).</summary>
    private async Task<bool> DuplicateAsync(int categoryId, RuleType type, string value, int? exceptId, CancellationToken ct)
    {
        var values = await db.Rules.AsNoTracking()
            .Where(r => r.CategoryId == categoryId && r.Type == type && r.Id != exceptId)
            .Select(r => r.Value)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var key = ConfigTransfer.RuleKey(type, value);
        return values.Any(v => ConfigTransfer.RuleKey(type, v) == key);
    }

    private async Task<bool> SaveUniqueAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            cache.Invalidate();
            return true;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    private async Task<ClassificationSettings> SettingsRowAsync(CancellationToken ct) =>
        await db.ClassificationSettings.SingleOrDefaultAsync(s => s.Id == ClassificationSettings.SingletonId, ct).ConfigureAwait(false)
            ?? db.ClassificationSettings.Add(new ClassificationSettings()).Entity;

    private static string? ValidValue(RuleType type, string? value, Dictionary<string, string[]> errors)
    {
        if (RuleValueValidator.Validate(type, value, out var normalized) is { } error)
        {
            errors["value"] = [error];
            return null;
        }

        return normalized;
    }

    private static double? ValidWeight(double weight, Dictionary<string, string[]> errors)
    {
        if (RuleValueValidator.ValidateWeight(weight) is { } error)
        {
            errors["weight"] = [error];
            return null;
        }

        return weight;
    }

    private static string? ValidNote(string? note, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return null;
        }

        var trimmed = note.Trim();
        if (trimmed.Length > Rule.NoteMaxLength)
        {
            errors["note"] = [$"Must be at most {Rule.NoteMaxLength.ToString(CultureInfo.InvariantCulture)} characters."];
            return null;
        }

        return trimmed;
    }

    private static string? ValidDomain(string? value, Dictionary<string, string[]> errors)
    {
        if (RuleValueValidator.ValidateDomain(value, out var domain) is { } error)
        {
            errors["domain"] = [error];
            return null;
        }

        return domain;
    }

    private static string? ValidOrganization(string? value, Dictionary<string, string[]> errors, bool required)
    {
        var name = value?.Trim() ?? string.Empty;
        if ((name.Length == 0 && required) || name.Length > TrustedSenderEntity.OrganizationMaxLength || name.Any(char.IsControl))
        {
            errors["organizationName"] = [$"Must be 1 to {TrustedSenderEntity.OrganizationMaxLength.ToString(CultureInfo.InvariantCulture)} characters."];
            return null;
        }

        return name;
    }

    private static SenderKind? ValidKind(SenderKind? kind, Dictionary<string, string[]> errors, bool required)
    {
        if (kind is null ? required : !Enum.IsDefined(kind.Value))
        {
            errors["kind"] = ["Must be Bank, Store, Education or Other."];
            return null;
        }

        return kind;
    }

    private static double Percent(int part, int total) => total == 0 ? 0 : Math.Round(100.0 * part / total, 1);

    public static RuleDto ToDto(Rule r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new RuleDto(r.Id, r.CategoryId, r.Type, r.Value, r.Weight, r.IsExclusion, r.IsActive, r.Note, Utc(r.CreatedAt), Utc(r.UpdatedAt));
    }

    private static TrustedSenderDto ToDto(TrustedSenderEntity t) => new(t.Id, t.Domain, t.OrganizationName, t.Kind);

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static CategoryOutcome<T> Ok<T>(T value) => new(CategoryOutcomeKind.Ok, value);

    private static CategoryOutcome<T> Invalid<T>(Dictionary<string, string[]> errors) => new(CategoryOutcomeKind.Invalid, Errors: errors);

    // Ids only: rule values, notes and organization names are personal configuration.
    [LoggerMessage(Level = LogLevel.Information, Message = "Rule {RuleId} of category {CategoryId} {Change}")]
    private partial void LogRule(int ruleId, int categoryId, string change);

    [LoggerMessage(Level = LogLevel.Information, Message = "Trusted sender {TrustedSenderId} {Change}")]
    private partial void LogTrusted(int trustedSenderId, string change);

    [LoggerMessage(Level = LogLevel.Information, Message = "Classification settings updated")]
    private partial void LogSettings();
}
