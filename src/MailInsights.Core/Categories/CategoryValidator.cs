using System.Text;
using System.Text.RegularExpressions;

namespace MailInsights.Core.Categories;

/// <summary>Validates category fields for the API and for configuration imports (same rules everywhere).</summary>
public static partial class CategoryValidator
{
    /// <returns>An error message, or null when valid (then <paramref name="normalized"/> is what to store).</returns>
    public static string? Name(string? value, out string normalized)
    {
        normalized = Regex.Replace((value ?? string.Empty).Trim(), @"\s+", " ").Normalize(NormalizationForm.FormC);
        return normalized.Length is 0 or > CategoryDefinition.NameMaxLength || normalized.Any(char.IsControl) || normalized.Contains('<') || normalized.Contains('>')
            ? $"Must be 1 to {CategoryDefinition.NameMaxLength} characters, without < or >."
            : null;
    }

    public static string? Description(string? value, out string normalized)
    {
        normalized = (value ?? string.Empty).Trim();
        return normalized.Length < CategoryDefinition.DescriptionMinLength || normalized.Length > CategoryDefinition.DescriptionMaxLength
            ? $"Must be {CategoryDefinition.DescriptionMinLength} to {CategoryDefinition.DescriptionMaxLength} characters: the AI reads it, so say what belongs and what does not."
            : null;
    }

    public static string? Color(string? value, out string normalized)
    {
        normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return ColorPattern().IsMatch(normalized) ? null : "Must be a hex color like #2563eb.";
    }

    [GeneratedRegex("^#[0-9a-f]{6}$")]
    private static partial Regex ColorPattern();
}
