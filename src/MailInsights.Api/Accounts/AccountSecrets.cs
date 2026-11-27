using Microsoft.AspNetCore.DataProtection;

namespace MailInsights.Api.Accounts;

/// <summary>
/// Encrypts refresh tokens and mailbox addresses at rest with ASP.NET Core Data Protection (keys in the data volume,
/// /data/keys). The stored value is never the plain text. Plain values exist only in memory and are never logged.
/// </summary>
public sealed class AccountSecrets(IDataProtectionProvider provider)
{
    private readonly IDataProtector _tokens = provider.CreateProtector("MailInsights.MailAccount.RefreshToken.v1");
    private readonly IDataProtector _addresses = provider.CreateProtector("MailInsights.MailAccount.Address.v1");

    public string ProtectToken(string token) => _tokens.Protect(token);

    /// <exception cref="System.Security.Cryptography.CryptographicException">The keys were lost or changed.</exception>
    public string UnprotectToken(string protectedToken) => _tokens.Unprotect(protectedToken);

    public string ProtectAddress(string address) => _addresses.Protect(address.Trim().ToLowerInvariant());

    public string? TryUnprotectAddress(string? protectedAddress)
    {
        if (string.IsNullOrEmpty(protectedAddress))
        {
            return null;
        }

        try
        {
            return _addresses.Unprotect(protectedAddress);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }
}
