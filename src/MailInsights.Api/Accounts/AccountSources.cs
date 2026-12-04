using MailInsights.Core;
using MailInsights.Data.Entities;
using MailInsights.Mail;

namespace MailInsights.Api.Accounts;

/// <summary>Why an account cannot be read right now, or null when it can.</summary>
public static class AccountReadiness
{
    public static string? Problem(MailAccount account, MailProviderRegistry providers)
    {
        ArgumentNullException.ThrowIfNull(account);
        return MailAccountReadiness.Problem(account.Provider, account.EncryptedRefreshToken is not null, account.ExpiredAt, providers);
    }
}

/// <summary>Builds the read-only source for an account, with its token provider.</summary>
public sealed class AccountSources(MailProviderRegistry providers, AccountSecrets secrets, OAuthClient oauth, AccessTokenCache cache)
{
    public IMailProvider ProviderOf(MailAccount account) => providers.Get(account.Provider);

    public IMailSource Create(MailAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        var provider = providers.Get(account.Provider);
        return provider.CreateSource(
            new MailAccountRef(account.Id, account.Provider),
            new AccountTokenProvider(account.Id, account.EncryptedRefreshToken, provider, secrets, oauth, cache));
    }

    public void Forget(Guid accountId) => cache.Remove(accountId);
}
