using MailInsights.Core;
using MailInsights.Data.Entities;
using ModelContextProtocol;

namespace MailInsights.Mcp;

/// <summary>A mailbox as list_accounts shows it: masked address only, never a token.</summary>
public sealed record MailboxInfo(
    Guid Id,
    string Provider,
    string ProviderName,
    string DisplayName,
    bool Enabled,
    string Status,
    string? Problem);

/// <summary>Mailbox status names, as the dashboard's Settings page shows them.</summary>
public static class MailboxStatus
{
    public const string Ready = "Ready";
    public const string Disabled = "Disabled";
    public const string Disconnected = "Disconnected";
    public const string Expired = "Expired";
    public const string NotConfigured = "NotConfigured";
}

/// <summary>
/// The mailboxes the tools may read and how to reach them. Every source handed out is read-only. Failures meant for
/// the MCP client (unknown or disabled mailbox, expired connection) are <see cref="McpException"/>s with a clear
/// message; they never contain a token or a full address.
/// </summary>
public interface IMailboxes
{
    Task<IReadOnlyList<MailboxInfo>> ListAsync(CancellationToken ct);

    /// <summary>The sources list_messages reads: the one account asked for, or every enabled, readable mailbox.</summary>
    Task<IReadOnlyList<IMailSource>> SourcesForListAsync(Guid? accountId, CancellationToken ct);

    /// <summary>The source that holds <paramref name="messageId"/> (from its id, or <paramref name="accountId"/>), or null when none can.</summary>
    Task<IMailSource?> SourceForMessageAsync(string messageId, Guid? accountId, CancellationToken ct);
}

/// <summary>Mcp:MailSource=Json (default): only the demo dataset. No database, no key ring, no network.</summary>
public sealed class JsonMailboxes(IMailSource demo) : IMailboxes
{
    public const string DemoName = "Demo mailbox";

    public Task<IReadOnlyList<MailboxInfo>> ListAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<MailboxInfo>>(
            [new MailboxInfo(MailAccount.DemoAccountId, MailAccount.DemoProvider, DemoName, DemoName, true, MailboxStatus.Ready, null)]);

    public Task<IReadOnlyList<IMailSource>> SourcesForListAsync(Guid? accountId, CancellationToken ct)
    {
        RequireDemo(accountId);
        return Task.FromResult<IReadOnlyList<IMailSource>>([demo]);
    }

    public Task<IMailSource?> SourceForMessageAsync(string messageId, Guid? accountId, CancellationToken ct)
    {
        RequireDemo(accountId);
        return Task.FromResult<IMailSource?>(demo);
    }

    private static void RequireDemo(Guid? accountId)
    {
        if (accountId is { } id && id != MailAccount.DemoAccountId)
        {
            throw new McpException($"Unknown account '{id}'. Use list_accounts to see the mailboxes.");
        }
    }
}
