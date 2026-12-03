using System.Text;
using System.Text.RegularExpressions;
using MailInsights.Core.Text;

namespace MailInsights.Core.Rules;

/// <summary>Validates and normalizes rule values, weights and trusted domains before they are saved or imported.</summary>
public static partial class RuleValueValidator
{
    public const int MaxLength = 200;
    public const double MaxWeight = 100;

    /// <summary>The time a subject regex may run on one email before it counts as no match.</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    public const RegexOptions RegexFlags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <returns>An error message, or null when valid (then <paramref name="normalized"/> is what to store).</returns>
    public static string? Validate(RuleType type, string? value, out string normalized)
    {
        normalized = string.Empty;
        var trimmed = (value ?? string.Empty).Trim().Normalize(NormalizationForm.FormC);
        if (trimmed.Length == 0)
        {
            return "Required.";
        }

        if (trimmed.Length > MaxLength)
        {
            return $"Must be at most {MaxLength} characters.";
        }

        switch (type)
        {
            case RuleType.SenderDomain:
                var domain = trimmed.TrimStart('@').ToLowerInvariant();
                if (!IsDomain(domain))
                {
                    return "Must be a domain such as shop.example (no @, no spaces).";
                }

                normalized = domain;
                return null;

            case RuleType.SenderAddress:
                var address = trimmed.ToLowerInvariant();
                var at = address.IndexOf('@', StringComparison.Ordinal);
                if (at <= 0 || at != address.LastIndexOf('@') || !LocalPart().IsMatch(address[..at]) || !IsDomain(address[(at + 1)..]))
                {
                    return "Must be an email address such as orders@shop.example.";
                }

                normalized = address;
                return null;

            case RuleType.SubjectContains:
            case RuleType.BodyContains:
                var words = Regex.Replace(trimmed, @"\s+", " ");
                if (!words.Any(char.IsLetterOrDigit) || TextNormalizer.Normalize(words).Length == 0)
                {
                    return "Must contain at least one letter or digit.";
                }

                normalized = words;
                return null;

            case RuleType.SubjectRegex:
                try
                {
                    _ = new Regex(PatternForMatching(trimmed), RegexFlags, RegexTimeout);
                }
                catch (ArgumentException ex)
                {
                    return "Invalid regular expression: " + ex.Message;
                }

                normalized = trimmed;
                return null;

            default:
                return "Unknown rule type.";
        }
    }

    public static string? ValidateWeight(double weight) =>
        weight > 0 && weight <= MaxWeight && double.IsFinite(weight) ? null : $"Must be greater than 0 and at most {MaxWeight}.";

    /// <summary>A trusted domain: lower-case, no @.</summary>
    public static string? ValidateDomain(string? value, out string normalized)
    {
        normalized = (value ?? string.Empty).Trim().TrimStart('@').ToLowerInvariant();
        return IsDomain(normalized) && normalized.Length <= MaxLength ? null : "Must be a domain such as bank.example (no @, no spaces).";
    }

    /// <summary>
    /// Regex patterns are matched against the normalized subject (lower case, no accents), so the pattern loses its
    /// accents too ("calificación" matches "Calificacion"); case is handled by IgnoreCase.
    /// </summary>
    public static string PatternForMatching(string pattern) => TextNormalizer.RemoveAccents(pattern);

    private static bool IsDomain(string value) => value.Length is > 0 and <= 253 && DomainPattern().IsMatch(value);

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$")]
    private static partial Regex DomainPattern();

    [GeneratedRegex(@"^[a-z0-9.!#$%&'*+/=?^_`{|}~-]+$")]
    private static partial Regex LocalPart();
}
