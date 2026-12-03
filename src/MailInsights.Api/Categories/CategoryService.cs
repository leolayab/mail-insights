using System.Text.RegularExpressions;
using MailInsights.Core.Categories;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Api.Categories;

/// <summary>Outcome of a category write: Ok with the value, or an error kind with field errors / a message.</summary>
public sealed record CategoryOutcome<T>(CategoryOutcomeKind Kind, T? Value = default, Dictionary<string, string[]>? Errors = null, string? Message = null);

public enum CategoryOutcomeKind
{
    Ok,
    NotFound,
    Invalid,
    Conflict,
}

/// <summary>
/// Category configuration. Categories live only in the database: names and descriptions are personal data, so this
/// service logs category ids only. The system category (Other) cannot be renamed, archived or deleted. A category
/// with classifications can only be archived; an unused one can be soft-deleted.
/// </summary>
public sealed partial class CategoryService(AppDbContext db, TimeProvider time, ILogger<CategoryService> logger)
{
    public const string RunBlockedMessage =
        "Create at least one active category besides Other in Settings › Categories before running.";

    public async Task<List<CategoryDto>> ListAsync(CancellationToken ct)
    {
        var categories = await db.Categories.Visible()
            .AsNoTracking()
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var counts = await CountsAsync(ct).ConfigureAwait(false);
        return categories.Select(c => ToDto(c, counts.GetValueOrDefault(c.Id))).ToList();
    }

    public async Task<CategoryOutcome<CategoryDto>> CreateAsync(CategoryRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, string[]>();
        var name = ValidName(request.Name, errors, required: true);
        var description = ValidDescription(request.Description, errors, required: true);
        var color = ValidColor(request.Color, errors) ?? Category.DefaultColor;
        var extraction = ValidExtraction(request.ExtractionType, errors) ?? ExtractionType.None;
        if (name is not null && await NameTakenAsync(name, exceptId: null, ct).ConfigureAwait(false))
        {
            errors["name"] = [NameTakenMessage];
        }

        if (errors.Count > 0)
        {
            return Invalid<CategoryDto>(errors);
        }

        var now = time.GetUtcNow().UtcDateTime;
        var maxOrder = await db.Categories.Visible().MaxAsync(c => (int?)c.SortOrder, ct).ConfigureAwait(false) ?? -1;
        var category = new Category
        {
            Name = name!,
            Description = description!,
            Color = color,
            ExtractionType = extraction,
            SortOrder = maxOrder + 1,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Categories.Add(category);
        if (await SaveUniqueAsync(ct).ConfigureAwait(false) is { } conflict)
        {
            return conflict.As<CategoryDto>();
        }

        LogChanged(category.Id, "created");
        return Ok(ToDto(category, 0));
    }

    public async Task<CategoryOutcome<CategoryDto>> UpdateAsync(int id, CategoryRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var category = await FindAsync(id, ct).ConfigureAwait(false);
        if (category is null)
        {
            return new(CategoryOutcomeKind.NotFound);
        }

        var errors = new Dictionary<string, string[]>();
        var name = ValidName(request.Name, errors, required: false);
        var description = ValidDescription(request.Description, errors, required: false);
        var color = ValidColor(request.Color, errors);
        var extraction = ValidExtraction(request.ExtractionType, errors);
        if (category.IsSystem)
        {
            if (name is not null && !string.Equals(name, category.Name, StringComparison.Ordinal))
            {
                errors["name"] = ["The system category Other cannot be renamed."];
            }

            if (extraction is { } e && e != category.ExtractionType)
            {
                errors["extractionType"] = ["The system category Other has no extraction."];
            }
        }

        if (name is not null && !errors.ContainsKey("name") && await NameTakenAsync(name, id, ct).ConfigureAwait(false))
        {
            errors["name"] = [NameTakenMessage];
        }

        if (errors.Count > 0)
        {
            return Invalid<CategoryDto>(errors);
        }

        category.Name = name ?? category.Name;
        category.Description = description ?? category.Description;
        category.Color = color ?? category.Color;
        category.ExtractionType = extraction ?? category.ExtractionType;
        category.UpdatedAt = time.GetUtcNow().UtcDateTime;
        if (await SaveUniqueAsync(ct).ConfigureAwait(false) is { } conflict)
        {
            return conflict.As<CategoryDto>();
        }

        LogChanged(category.Id, "updated");
        return Ok(ToDto(category, await CountAsync(id, ct).ConfigureAwait(false)));
    }

    /// <summary>Archived: kept with its history, but never offered to the classifier or the reviewer.</summary>
    public Task<CategoryOutcome<CategoryDto>> ArchiveAsync(int id, CancellationToken ct) => SetActiveAsync(id, active: false, ct);

    public Task<CategoryOutcome<CategoryDto>> RestoreAsync(int id, CancellationToken ct) => SetActiveAsync(id, active: true, ct);

    private async Task<CategoryOutcome<CategoryDto>> SetActiveAsync(int id, bool active, CancellationToken ct)
    {
        var category = await FindAsync(id, ct).ConfigureAwait(false);
        if (category is null)
        {
            return new(CategoryOutcomeKind.NotFound);
        }

        if (category.IsSystem)
        {
            return Conflict<CategoryDto>("The system category Other cannot be archived.");
        }

        if (category.IsActive != active)
        {
            category.IsActive = active;
            category.UpdatedAt = time.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            LogChanged(category.Id, active ? "restored" : "archived");
        }

        return Ok(ToDto(category, await CountAsync(id, ct).ConfigureAwait(false)));
    }

    /// <summary>
    /// Soft delete: only for a category with no classifications (archive it otherwise). It disappears everywhere and
    /// its name can be used again; the row stays so nothing can ever point to a missing id.
    /// </summary>
    public async Task<CategoryOutcome<bool>> DeleteAsync(int id, CancellationToken ct)
    {
        var category = await FindAsync(id, ct).ConfigureAwait(false);
        if (category is null)
        {
            return new(CategoryOutcomeKind.NotFound);
        }

        if (category.IsSystem)
        {
            return Conflict<bool>("The system category Other cannot be deleted.");
        }

        if (await CountAsync(id, ct).ConfigureAwait(false) > 0)
        {
            return Conflict<bool>("This category has classifications: archive it instead, so its history is kept.");
        }

        var now = time.GetUtcNow().UtcDateTime;
        category.DeletedAt = now;
        category.IsActive = false;
        category.UpdatedAt = now;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        LogChanged(category.Id, "deleted");
        return new(CategoryOutcomeKind.Ok, true);
    }

    public async Task<CategoryOutcome<List<CategoryDto>>> ReorderAsync(CategoryOrderRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var categories = await db.Categories.Visible().ToListAsync(ct).ConfigureAwait(false);
        var ids = request.Ids ?? [];
        if (ids.Count != categories.Count || ids.Distinct().Count() != ids.Count || !ids.All(i => categories.Any(c => c.Id == i)))
        {
            return Invalid<List<CategoryDto>>(new() { ["ids"] = ["Must list every category id exactly once."] });
        }

        var now = time.GetUtcNow().UtcDateTime;
        for (var i = 0; i < ids.Count; i++)
        {
            var category = categories.Single(c => c.Id == ids[i]);
            if (category.SortOrder != i)
            {
                category.SortOrder = i;
                category.UpdatedAt = now;
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        LogReordered(ids.Count);
        return Ok(await ListAsync(ct).ConfigureAwait(false));
    }

    public async Task<CategorySetupDto> SetupAsync(CancellationToken ct)
    {
        var state = await db.AppStates.AsNoTracking().SingleAsync(s => s.Id == AppState.SingletonId, ct).ConfigureAwait(false);
        var anyUser = await db.Categories.Visible().AnyAsync(c => !c.IsSystem, ct).ConfigureAwait(false);
        return new CategorySetupDto(
            state.CategorySetupChoice is null && !anyUser,
            state.CategorySetupChoice,
            await CanRunAsync(ct).ConfigureAwait(false));
    }

    public async Task<CategoryOutcome<CategorySetupDto>> ChooseSetupAsync(CategorySetupRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Mode is not { } mode || !Enum.IsDefined(mode))
        {
            return Invalid<CategorySetupDto>(new() { ["mode"] = ["Must be Empty or Template."] });
        }

        if (!(await SetupAsync(ct).ConfigureAwait(false)).Required)
        {
            return Conflict<CategorySetupDto>("Categories are already set up.");
        }

        var now = time.GetUtcNow().UtcDateTime;
        if (mode == CategorySetupChoice.Template)
        {
            db.Categories.AddRange(DemoCategorySeeder.Build(now));
            await DemoCategorySeeder.MarkOtherLastAsync(db, ct).ConfigureAwait(false);
        }

        await DemoCategorySeeder.RecordChoiceAsync(db, mode, now, ct).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        LogSetup(mode);
        return Ok(await SetupAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Runs need at least one active category besides Other.</summary>
    public Task<bool> CanRunAsync(CancellationToken ct) =>
        db.Categories.Visible().AnyAsync(c => c.IsActive && !c.IsSystem, ct);

    private Task<Category?> FindAsync(int id, CancellationToken ct) =>
        db.Categories.Visible().SingleOrDefaultAsync(c => c.Id == id, ct);

    /// <summary>
    /// Compared in C# (Unicode-aware, see CategoryDefinition.SameName): SQLite's NOCASE and lower() only fold A-Z, so
    /// "École" and "école" would both pass the database index. The table is small, so the names are loaded.
    /// </summary>
    private async Task<bool> NameTakenAsync(string name, int? exceptId, CancellationToken ct)
    {
        var names = await db.Categories.Visible()
            .Where(c => c.Id != exceptId)
            .Select(c => c.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return names.Any(n => CategoryDefinition.SameName(n, name));
    }

    /// <summary>Classifications that point to the category now or as their original category (history).</summary>
    private Task<int> CountAsync(int id, CancellationToken ct) =>
        db.Classifications.CountAsync(c => c.CategoryId == id || c.OriginalCategoryId == id, ct);

    private async Task<Dictionary<int, int>> CountsAsync(CancellationToken ct)
    {
        var current = await db.Classifications.GroupBy(c => c.CategoryId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct).ConfigureAwait(false);
        var original = await db.Classifications.Where(c => c.OriginalCategoryId != null && c.OriginalCategoryId != c.CategoryId)
            .GroupBy(c => c.OriginalCategoryId!.Value)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct).ConfigureAwait(false);
        var counts = current.ToDictionary(x => x.Key, x => x.Count);
        foreach (var o in original)
        {
            counts[o.Key] = counts.GetValueOrDefault(o.Key) + o.Count;
        }

        return counts;
    }

    /// <summary>A concurrent create/rename with the same name hits the unique index: report it as a validation error.</summary>
    private async Task<CategoryOutcome<object>?> SaveUniqueAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return null;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return new CategoryOutcome<object>(CategoryOutcomeKind.Invalid, Errors: new() { ["name"] = [NameTakenMessage] });
        }
    }

    private const string NameTakenMessage = "Another category already has this name.";

    private static string? ValidName(string? value, Dictionary<string, string[]> errors, bool required)
    {
        if (value is null)
        {
            if (required)
            {
                errors["name"] = ["Required."];
            }

            return null;
        }

        var name = Regex.Replace(value.Trim(), @"\s+", " ").Normalize(System.Text.NormalizationForm.FormC);
        if (name.Length is 0 or > CategoryDefinition.NameMaxLength || name.Any(char.IsControl) || name.Contains('<') || name.Contains('>'))
        {
            errors["name"] = [$"Must be 1 to {CategoryDefinition.NameMaxLength} characters, without < or >."];
            return null;
        }

        return name;
    }

    private static string? ValidDescription(string? value, Dictionary<string, string[]> errors, bool required)
    {
        if (value is null)
        {
            if (required)
            {
                errors["description"] = ["Required: the AI reads it to decide what belongs in this category."];
            }

            return null;
        }

        var description = value.Trim();
        if (description.Length < CategoryDefinition.DescriptionMinLength || description.Length > CategoryDefinition.DescriptionMaxLength)
        {
            errors["description"] = [
                $"Must be {CategoryDefinition.DescriptionMinLength} to {CategoryDefinition.DescriptionMaxLength} characters: the AI reads it, so say what belongs and what does not."];
            return null;
        }

        return description;
    }

    private static string? ValidColor(string? value, Dictionary<string, string[]> errors)
    {
        if (value is null)
        {
            return null;
        }

        var color = value.Trim().ToLowerInvariant();
        if (!ColorPattern().IsMatch(color))
        {
            errors["color"] = ["Must be a hex color like #2563eb."];
            return null;
        }

        return color;
    }

    private static ExtractionType? ValidExtraction(ExtractionType? value, Dictionary<string, string[]> errors)
    {
        if (value is { } e && !Enum.IsDefined(e))
        {
            errors["extractionType"] = ["Must be None, Purchase or Statement."];
            return null;
        }

        return value;
    }

    public static CategoryDto ToDto(Category c, int count)
    {
        ArgumentNullException.ThrowIfNull(c);
        return new CategoryDto(
            c.Id,
            c.Name,
            c.Description,
            c.Color,
            c.SortOrder,
            c.IsActive,
            c.ExtractionType,
            c.IsSystem,
            count,
            new DateTimeOffset(DateTime.SpecifyKind(c.CreatedAt, DateTimeKind.Utc)),
            new DateTimeOffset(DateTime.SpecifyKind(c.UpdatedAt, DateTimeKind.Utc)));
    }

    private static CategoryOutcome<T> Ok<T>(T value) => new(CategoryOutcomeKind.Ok, value);

    private static CategoryOutcome<T> Invalid<T>(Dictionary<string, string[]> errors) => new(CategoryOutcomeKind.Invalid, Errors: errors);

    private static CategoryOutcome<T> Conflict<T>(string message) => new(CategoryOutcomeKind.Conflict, Message: message);

    [GeneratedRegex("^#[0-9a-f]{6}$")]
    private static partial Regex ColorPattern();

    // Ids only: category names and descriptions are personal configuration.
    [LoggerMessage(Level = LogLevel.Information, Message = "Category {CategoryId} {Change}")]
    private partial void LogChanged(int categoryId, string change);

    [LoggerMessage(Level = LogLevel.Information, Message = "Categories reordered ({Count})")]
    private partial void LogReordered(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Category setup chosen: {Choice}")]
    private partial void LogSetup(CategorySetupChoice choice);
}

internal static class CategoryOutcomeExtensions
{
    public static CategoryOutcome<T> As<T>(this CategoryOutcome<object> outcome) =>
        new(outcome.Kind, default, outcome.Errors, outcome.Message);
}
