using System.Globalization;
using MailInsights.Core.Categories;
using MailInsights.Core.Rules;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Data.Config;

/// <summary>
/// Exports and imports the whole classification configuration. An import is validated completely first (errors by
/// path, e.g. "categories[2].rules[0].value") and then applied in one transaction, so a bad file changes nothing.
/// The caller invalidates <see cref="RuleConfigCache"/> after a successful import.
/// </summary>
public sealed class ConfigTransfer(AppDbContext db, TimeProvider time)
{
    public async Task<ConfigDocument> ExportAsync(CancellationToken ct)
    {
        var categories = await db.Categories.Visible()
            .AsNoTracking()
            .Include(c => c.Rules)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var trusted = await db.TrustedSenders.AsNoTracking().OrderBy(t => t.Domain).ToListAsync(ct).ConfigureAwait(false);
        var settings = await SettingsAsync(ct).ConfigureAwait(false);

        return new ConfigDocument(
            ConfigDocument.FormatName,
            ConfigDocument.CurrentVersion,
            time.GetUtcNow(),
            new ConfigSettings(settings.MinConfidence, settings.MinMargin, settings.MinEvidence),
            categories.Select(c => new ConfigCategory(
                c.Name,
                c.Description,
                c.Color,
                c.SortOrder,
                c.IsActive,
                c.ExtractionType,
                c.IsSystem,
                c.Rules
                    .OrderBy(r => r.Type).ThenBy(r => r.Value, StringComparer.Ordinal)
                    .Select(r => new ConfigRule(r.Type, r.Value, r.Weight, r.IsExclusion, r.IsActive, r.Note))
                    .ToList())).ToList(),
            trusted.Select(t => new ConfigTrustedSender(t.Domain, t.OrganizationName, t.Kind)).ToList());
    }

    /// <summary>Every problem in the document, by path. Empty when it can be imported.</summary>
    public async Task<Dictionary<string, string[]>> ValidateAsync(ConfigDocument? document, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (document is null)
        {
            errors["document"] = ["Empty or unreadable file."];
            return errors;
        }

        if (document.Format is not null && document.Format != ConfigDocument.FormatName)
        {
            errors["format"] = [$"Must be \"{ConfigDocument.FormatName}\"."];
        }

        if (document.Version != ConfigDocument.CurrentVersion)
        {
            errors["version"] = [$"Must be {ConfigDocument.CurrentVersion}."];
        }

        if (document.Settings is { } s)
        {
            foreach (var (field, error) in new RuleSettings(s.MinConfidence, s.MinMargin, s.MinEvidence).Validate())
            {
                errors["settings." + field] = [error];
            }
        }

        var existing = await db.Categories.Visible().AsNoTracking().Select(c => new { c.Name, c.IsSystem }).ToListAsync(ct).ConfigureAwait(false);
        var systemName = existing.SingleOrDefault(c => c.IsSystem)?.Name ?? CategoryDefinition.OtherName;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var systems = 0;
        var categories = document.Categories ?? [];
        for (var i = 0; i < categories.Count; i++)
        {
            var path = $"categories[{i.ToString(CultureInfo.InvariantCulture)}]";
            var c = categories[i];
            if (c is null)
            {
                errors[path] = ["Empty entry."];
                continue;
            }

            if (CategoryValidator.Name(c.Name, out var name) is { } nameError)
            {
                errors[path + ".name"] = [nameError];
            }
            else if (!names.Add(CategoryDefinition.NameKey(name)))
            {
                errors[path + ".name"] = ["Appears more than once."];
            }

            var isSystem = c.IsSystem == true || CategoryDefinition.SameName(name, systemName);
            if (isSystem && ++systems > 1)
            {
                errors[path + ".isSystem"] = ["Only one system category."];
            }

            var exists = existing.Any(e => CategoryDefinition.SameName(e.Name, name)) || isSystem;
            if (c.Description is null && !exists)
            {
                errors[path + ".description"] = ["Required for a new category: the AI reads it."];
            }
            else if (c.Description is not null && CategoryValidator.Description(c.Description, out _) is { } descriptionError)
            {
                errors[path + ".description"] = [descriptionError];
            }

            if (c.Color is not null && CategoryValidator.Color(c.Color, out _) is { } colorError)
            {
                errors[path + ".color"] = [colorError];
            }

            if (c.ExtractionType is { } extraction && (!Enum.IsDefined(extraction) || (isSystem && extraction != ExtractionType.None)))
            {
                errors[path + ".extractionType"] = [isSystem ? "The system category has no extraction." : "Must be None, Purchase or Statement."];
            }

            if (isSystem && c.IsActive == false)
            {
                errors[path + ".isActive"] = ["The system category is always active."];
            }

            ValidateRules(c.Rules ?? [], path, errors);
        }

        var domains = new HashSet<string>(StringComparer.Ordinal);
        var senders = document.TrustedSenders ?? [];
        for (var i = 0; i < senders.Count; i++)
        {
            var path = $"trustedSenders[{i.ToString(CultureInfo.InvariantCulture)}]";
            var t = senders[i];
            if (t is null)
            {
                errors[path] = ["Empty entry."];
                continue;
            }

            if (RuleValueValidator.ValidateDomain(t.Domain, out var domain) is { } domainError)
            {
                errors[path + ".domain"] = [domainError];
            }
            else if (!domains.Add(domain))
            {
                errors[path + ".domain"] = ["Appears more than once."];
            }

            if (string.IsNullOrWhiteSpace(t.OrganizationName) || t.OrganizationName.Trim().Length > TrustedSenderEntity.OrganizationMaxLength)
            {
                errors[path + ".organizationName"] = [$"Must be 1 to {TrustedSenderEntity.OrganizationMaxLength.ToString(CultureInfo.InvariantCulture)} characters."];
            }

            if (!Enum.IsDefined(t.Kind))
            {
                errors[path + ".kind"] = ["Must be Bank, Store, Education or Other."];
            }
        }

        return errors;
    }

    private static void ValidateRules(IReadOnlyList<ConfigRule> rules, string categoryPath, Dictionary<string, string[]> errors)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var j = 0; j < rules.Count; j++)
        {
            var path = $"{categoryPath}.rules[{j.ToString(CultureInfo.InvariantCulture)}]";
            var r = rules[j];
            if (r is null)
            {
                errors[path] = ["Empty entry."];
                continue;
            }

            if (!Enum.IsDefined(r.Type))
            {
                errors[path + ".type"] = ["Unknown rule type."];
                continue;
            }

            if (RuleValueValidator.Validate(r.Type, r.Value, out var value) is { } valueError)
            {
                errors[path + ".value"] = [valueError];
            }
            else if (!keys.Add(RuleKey(r.Type, value)))
            {
                errors[path + ".value"] = ["The same rule appears more than once in this category."];
            }

            if (RuleValueValidator.ValidateWeight(r.Weight) is { } weightError)
            {
                errors[path + ".weight"] = [weightError];
            }

            if (r.Note is { Length: > Rule.NoteMaxLength })
            {
                errors[path + ".note"] = [$"Must be at most {Rule.NoteMaxLength.ToString(CultureInfo.InvariantCulture)} characters."];
            }
        }
    }

    /// <summary>Validates, then applies everything in one transaction. Returns the errors (nothing changed) or the summary.</summary>
    public async Task<(ImportSummary? Summary, Dictionary<string, string[]> Errors)> ImportAsync(ConfigDocument? document, ImportMode mode, CancellationToken ct)
    {
        var errors = await ValidateAsync(document, ct).ConfigureAwait(false);
        if (errors.Count > 0)
        {
            return (null, errors);
        }

        var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var summary = await ApplyAsync(document!, mode, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return (summary, errors);
        }
    }

    private async Task<ImportSummary> ApplyAsync(ConfigDocument document, ImportMode mode, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var replace = mode == ImportMode.Replace;
        int created = 0, updated = 0, archived = 0, deleted = 0, rulesCreated = 0, rulesUpdated = 0, rulesDeleted = 0;

        var settingsUpdated = false;
        if (document.Settings is { } s)
        {
            var row = await SettingsAsync(ct).ConfigureAwait(false);
            (row.MinConfidence, row.MinMargin, row.MinEvidence, row.UpdatedAt) = (s.MinConfidence, s.MinMargin, s.MinEvidence, now);
            settingsUpdated = true;
        }

        var categories = await db.Categories.Visible().Include(c => c.Rules).ToListAsync(ct).ConfigureAwait(false);
        var system = categories.Single(c => c.IsSystem);
        var touched = new HashSet<Category>(ReferenceEqualityComparer.Instance);
        var nextOrder = categories.Count == 0 ? 0 : categories.Max(c => c.SortOrder) + 1;

        foreach (var entry in document.Categories ?? [])
        {
            CategoryValidator.Name(entry.Name, out var name);
            var isSystem = entry.IsSystem == true || CategoryDefinition.SameName(name, system.Name);
            var category = isSystem ? system : categories.FirstOrDefault(c => !c.IsSystem && CategoryDefinition.SameName(c.Name, name));
            if (category is null)
            {
                CategoryValidator.Description(entry.Description, out var description);
                category = new Category
                {
                    Name = name,
                    Description = description,
                    CreatedAt = now,
                    SortOrder = entry.SortOrder ?? nextOrder++,
                };
                db.Categories.Add(category);
                categories.Add(category);
                created++;
            }
            else
            {
                updated++;

                // Replace makes the file the configuration, including the spelling of names; merge never renames.
                if (!isSystem && replace)
                {
                    category.Name = name;
                }
            }

            if (entry.Description is not null)
            {
                CategoryValidator.Description(entry.Description, out var description);
                category.Description = description;
            }

            if (entry.Color is not null)
            {
                CategoryValidator.Color(entry.Color, out var color);
                category.Color = color;
            }

            category.SortOrder = entry.SortOrder ?? category.SortOrder;
            if (!isSystem)
            {
                // Omitted: keep the current value in both modes (a new category starts active).
                category.IsActive = entry.IsActive ?? category.IsActive;
                category.ExtractionType = entry.ExtractionType ?? category.ExtractionType;
            }

            category.UpdatedAt = now;
            (var added, var changed, var removed) = ApplyRules(category, entry.Rules ?? [], replace, now);
            (rulesCreated, rulesUpdated, rulesDeleted) = (rulesCreated + added, rulesUpdated + changed, rulesDeleted + removed);
            touched.Add(category);
        }

        if (replace && !touched.Contains(system))
        {
            // The system category always stays, but replace means its rules are replaced too (by none).
            rulesDeleted += system.Rules.Count;
            db.Rules.RemoveRange(system.Rules);
            system.Rules.Clear();
        }

        if (replace)
        {
            var used = await db.Classifications
                .Select(c => c.CategoryId)
                .Union(db.Classifications.Where(c => c.OriginalCategoryId != null).Select(c => c.OriginalCategoryId!.Value))
                .ToListAsync(ct)
                .ConfigureAwait(false);
            foreach (var category in categories.Where(c => !c.IsSystem && !touched.Contains(c)))
            {
                rulesDeleted += category.Rules.Count;
                db.Rules.RemoveRange(category.Rules);
                category.IsActive = false;
                category.UpdatedAt = now;
                if (used.Contains(category.Id))
                {
                    archived++;
                }
                else
                {
                    category.DeletedAt = now;
                    deleted++;
                }
            }
        }

        var (sendersCreated, sendersUpdated, sendersDeleted) = await ApplyTrustedSendersAsync(document.TrustedSenders ?? [], replace, now, ct).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new ImportSummary(created, updated, archived, deleted, rulesCreated, rulesUpdated, rulesDeleted, sendersCreated, sendersUpdated, sendersDeleted, settingsUpdated);
    }

    private (int Created, int Updated, int Deleted) ApplyRules(Category category, IReadOnlyList<ConfigRule> rules, bool replace, DateTime now)
    {
        int created = 0, updated = 0, deleted = 0;
        var incoming = rules.Select(r =>
        {
            RuleValueValidator.Validate(r.Type, r.Value, out var value);
            return (Rule: r, Value: value, Key: RuleKey(r.Type, value));
        }).ToList();

        if (replace)
        {
            foreach (var old in category.Rules.Where(o => incoming.All(i => i.Key != RuleKey(o.Type, o.Value))).ToList())
            {
                category.Rules.Remove(old);
                db.Rules.Remove(old);
                deleted++;
            }
        }

        foreach (var (r, value, key) in incoming)
        {
            var rule = category.Rules.FirstOrDefault(o => RuleKey(o.Type, o.Value) == key);
            if (rule is null)
            {
                rule = new Rule { Type = r.Type, Value = value, CreatedAt = now };
                category.Rules.Add(rule);
                created++;
            }
            else
            {
                updated++;
            }

            rule.Weight = r.Weight;
            rule.IsExclusion = r.IsExclusion;
            rule.IsActive = r.IsActive;
            rule.Note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
            rule.UpdatedAt = now;
        }

        return (created, updated, deleted);
    }

    private async Task<(int Created, int Updated, int Deleted)> ApplyTrustedSendersAsync(IReadOnlyList<ConfigTrustedSender> senders, bool replace, DateTime now, CancellationToken ct)
    {
        int created = 0, updated = 0, deleted = 0;
        var existing = await db.TrustedSenders.ToListAsync(ct).ConfigureAwait(false);
        var incoming = senders.Select(t =>
        {
            RuleValueValidator.ValidateDomain(t.Domain, out var domain);
            return (Sender: t, Domain: domain);
        }).ToList();

        if (replace)
        {
            foreach (var old in existing.Where(e => incoming.All(i => i.Domain != e.Domain)).ToList())
            {
                db.TrustedSenders.Remove(old);
                deleted++;
            }
        }

        foreach (var (t, domain) in incoming)
        {
            var row = existing.FirstOrDefault(e => e.Domain == domain);
            if (row is null)
            {
                row = new TrustedSenderEntity { Domain = domain, OrganizationName = string.Empty, CreatedAt = now };
                db.TrustedSenders.Add(row);
                created++;
            }
            else
            {
                updated++;
            }

            row.OrganizationName = t.OrganizationName.Trim();
            row.Kind = t.Kind;
            row.UpdatedAt = now;
        }

        return (created, updated, deleted);
    }

    private async Task<ClassificationSettings> SettingsAsync(CancellationToken ct) =>
        await db.ClassificationSettings.SingleOrDefaultAsync(s => s.Id == ClassificationSettings.SingletonId, ct).ConfigureAwait(false)
            ?? db.ClassificationSettings.Add(new ClassificationSettings()).Entity;

    /// <summary>
    /// Two rules are the same when type and value match, ignoring case for every letter, except regexes: their case is
    /// part of the pattern (\d is a digit, \D is anything else), so they are compared exactly.
    /// </summary>
    public static string RuleKey(RuleType type, string normalizedValue) =>
        type.ToString() + "\u0001" + (type == RuleType.SubjectRegex
            ? (normalizedValue ?? string.Empty).Trim().Normalize(System.Text.NormalizationForm.FormC)
            : CategoryDefinition.NameKey(normalizedValue));
}
