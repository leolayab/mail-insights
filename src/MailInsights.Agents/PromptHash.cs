using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MailInsights.Core.Categories;

namespace MailInsights.Agents;

/// <summary>
/// SHA-256 "versions" of the agent instructions and config files, saved with every eval run so a changed result can
/// be traced to a changed prompt. The classifier's instructions are built from the active categories, so its hash (and
/// the pipeline version) changes whenever a category's name, description, extraction type, order or active state
/// changes. Line endings are normalized so Windows and Linux checkouts give the same hash.
/// </summary>
public static class PromptHash
{
    public static string Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    public static async Task<string> OfFileAsync(string path, CancellationToken ct) =>
        Of(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false));

    /// <summary>Canonical text of the category definitions (id, name, description, extraction type, order).</summary>
    public static string CategoryDefinitions(CategorySet categories)
    {
        ArgumentNullException.ThrowIfNull(categories);
        var sb = new StringBuilder();
        foreach (var c in categories.Active)
        {
            sb.Append(c.Id.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(c.Name).Append('\t')
                .Append(c.ExtractionType.ToString()).Append('\t')
                .Append(c.IsSystem ? "system" : "user").Append('\t')
                .Append(c.Description.Replace("\r\n", "\n", StringComparison.Ordinal)).Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>Agent name -> hash of its system instructions (the classifier's include the categories).</summary>
    public static IReadOnlyDictionary<string, string> ForAgents(CategorySet categories) => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ClassifierAgent.Name] = Of(AgentInstructions.Classifier(categories)),
        ["categories"] = Of(CategoryDefinitions(categories)),
        [ExtractorAgent.PurchaseName] = Of(AgentInstructions.PurchaseExtractor),
        [ExtractorAgent.StatementName] = Of(AgentInstructions.StatementExtractor),
    };

    /// <summary>
    /// One short version for the whole pipeline's instructions and category definitions (first 12 hex chars of the
    /// hash of the per-agent hashes), stored with every classification so a changed result can be traced to a prompt
    /// or category change.
    /// </summary>
    public static string PipelineVersion(CategorySet categories) =>
        Of(string.Join("\n", ForAgents(categories).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)))[..12];
}
