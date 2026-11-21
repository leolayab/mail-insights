namespace MailInsights.Data.Entities;

/// <summary>
/// A mailbox the app reads (one row per connected account, plus the seeded Json demo mailbox). Which mailboxes a run
/// reads is data, changed from the dashboard, never configuration. Holds no plain address and no plain token: the
/// address is stored masked for display and encrypted for matching reconnects; the refresh token only encrypted.
/// </summary>
public sealed class MailAccount
{
    /// <summary>The Json demo mailbox, seeded by the migration (enabled by default).</summary>
    public static readonly Guid DemoAccountId = new("00000000-0000-0000-0000-00000000de30");

    public const string DemoProvider = "json";

    public Guid Id { get; set; }

    /// <summary>Provider key ("json", "gmail", ...).</summary>
    public required string Provider { get; set; }

    /// <summary>Masked address for display ("l***@gmail.com"), or the demo mailbox's name.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>The address, encrypted with Data Protection; used only to match a reconnect of the same mailbox.</summary>
    public string? EncryptedAddress { get; set; }

    /// <summary>Encrypted with Data Protection; null when disconnected. Never logged or returned.</summary>
    public string? EncryptedRefreshToken { get; set; }

    /// <summary>Scopes granted at connect time (space separated).</summary>
    public string? Scopes { get; set; }

    /// <summary>Read by "Run now".</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC; null when disconnected.</summary>
    public DateTime? ConnectedAt { get; set; }

    /// <summary>UTC end of the last run that read this account successfully.</summary>
    public DateTime? LastSuccessfulReadAt { get; set; }

    /// <summary>UTC; set when the refresh token stopped working (cleared by a reconnect).</summary>
    public DateTime? ExpiredAt { get; set; }

    public bool IsDemo => Provider == DemoProvider;
}
