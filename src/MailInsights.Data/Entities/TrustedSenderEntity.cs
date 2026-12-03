using MailInsights.Core.Rules;

namespace MailInsights.Data.Entities;

/// <summary>
/// A trusted domain (and its subdomains): who sent an email, used for spoofing detection (a display name that looks
/// like <see cref="OrganizationName"/> from another domain is suspicious) and for the Statement gate (kind Bank).
/// </summary>
public sealed class TrustedSenderEntity
{
    public int Id { get; set; }

    /// <summary>Lower-case, unique.</summary>
    public required string Domain { get; set; }

    public required string OrganizationName { get; set; }

    public SenderKind Kind { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime UpdatedAt { get; set; }

    public const int OrganizationMaxLength = 100;

    public TrustedSenderDefinition ToDefinition() => new(Id, Domain, OrganizationName, Kind);
}
