using System.Security.Cryptography;
using System.Text;
using MailInsights.Agents;

namespace MailInsights.Evals;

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
}
