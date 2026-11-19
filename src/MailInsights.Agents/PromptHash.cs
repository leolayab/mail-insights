using System.Security.Cryptography;
using System.Text;

namespace MailInsights.Agents;

/// <summary>
/// SHA-256 "versions" of the agent instructions and config files, saved with every eval run so a changed result can
/// be traced to a changed prompt. Line endings are normalized so Windows and Linux checkouts give the same hash.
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

    /// <summary>Agent name -> hash of its system instructions.</summary>
    public static IReadOnlyDictionary<string, string> ForAgents() => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ClassifierAgent.Name] = Of(AgentInstructions.Classifier),
        [ExtractorAgent.PurchaseName] = Of(AgentInstructions.PurchaseExtractor),
        [ExtractorAgent.StatementName] = Of(AgentInstructions.StatementExtractor),
    };

    /// <summary>
    /// One short version for the whole pipeline's instructions (first 12 hex chars of the hash of the three agent
    /// hashes), stored with every classification so a changed result can be traced to a prompt change.
    /// </summary>
    public static string PipelineVersion() =>
        Of(string.Join("\n", ForAgents().OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)))[..12];
}
