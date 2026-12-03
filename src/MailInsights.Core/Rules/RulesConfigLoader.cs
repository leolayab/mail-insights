using System.Text.Json;
using System.Text.Json.Serialization;

namespace MailInsights.Core.Rules;

/// <summary>Reads and validates config/rules.json. Invalid data throws <see cref="InvalidDataException"/>.</summary>
public static class RulesConfigLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static RulesConfig Load(string path) => Parse(File.ReadAllText(path));

    public static async Task<RulesConfig> LoadAsync(string path, CancellationToken ct)
    {
        var json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        return Parse(json);
    }

    public static RulesConfig Parse(string json)
    {
        RulesFile? file;
        try
        {
            file = JsonSerializer.Deserialize<RulesFile>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid rules config: {ex.Message}", ex);
        }

        if (file is null)
        {
            throw new InvalidDataException("Invalid rules config: empty document.");
        }

        return Validate(file);
    }

    private static RulesConfig Validate(RulesFile file)
    {
        if (!(file.MinEvidence > 0))
        {
            throw new InvalidDataException("minEvidence must be positive.");
        }

        var senders = new Dictionary<string, TrustedSender>(StringComparer.OrdinalIgnoreCase);
        foreach (var (domain, sender) in file.TrustedSenders ?? [])
        {
            if (string.IsNullOrWhiteSpace(domain) || !domain.Contains('.') || domain.Contains('@'))
            {
                throw new InvalidDataException($"Invalid trusted domain '{domain}'.");
            }

            if (sender is null || string.IsNullOrWhiteSpace(sender.Organization))
            {
                throw new InvalidDataException($"Trusted domain '{domain}' needs an organization.");
            }

            senders[domain.Trim().ToLowerInvariant()] = sender with { Organization = sender.Organization.Trim() };
        }

        var kindWeights = new Dictionary<SenderKind, IReadOnlyDictionary<string, double>>();
        foreach (var (kind, weights) in file.KindWeights ?? [])
        {
            var checkedWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var (category, weight) in weights ?? [])
            {
                RequireName(category);
                RequirePositive(weight, $"kindWeights.{kind}.{category}");
                checkedWeights[category.Trim()] = weight;
            }

            kindWeights[kind] = checkedWeights;
        }

        var keywords = new Dictionary<string, CategoryKeywords>(StringComparer.OrdinalIgnoreCase);
        foreach (var (category, lists) in file.Keywords ?? [])
        {
            RequireName(category);
            keywords[category.Trim()] = new CategoryKeywords(
                CheckKeywords(lists?.Subject, $"{category}.subject"),
                CheckKeywords(lists?.Body, $"{category}.body"));
        }

        return new RulesConfig(file.MinEvidence, senders, kindWeights, keywords);
    }

    private static IReadOnlyList<Keyword> CheckKeywords(IReadOnlyList<Keyword>? list, string where)
    {
        var result = new List<Keyword>();
        foreach (var keyword in list ?? [])
        {
            if (keyword is null || string.IsNullOrWhiteSpace(keyword.Term))
            {
                throw new InvalidDataException($"Empty keyword in {where}.");
            }

            RequirePositive(keyword.Weight, $"{where} '{keyword.Term}'");
            result.Add(keyword with { Term = keyword.Term.Trim() });
        }

        return result;
    }

    private static void RequireName(string category)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            throw new InvalidDataException("Empty category name.");
        }
    }

    private static void RequirePositive(double weight, string where)
    {
        if (!(weight > 0) || double.IsInfinity(weight))
        {
            throw new InvalidDataException($"Weight must be positive: {where}.");
        }
    }

    private sealed record RulesFile(
        double MinEvidence,
        Dictionary<string, TrustedSender>? TrustedSenders,
        Dictionary<SenderKind, Dictionary<string, double>?>? KindWeights,
        Dictionary<string, KeywordLists?>? Keywords);

    private sealed record KeywordLists(IReadOnlyList<Keyword>? Subject, IReadOnlyList<Keyword>? Body);
}
