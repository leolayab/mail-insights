using MailInsights.Core;
using MailInsights.Data.Entities;
using MailInsights.Mail;

namespace MailInsights.Api.Pipeline;

/// <summary>The demo mailbox: the fake JSON dataset, read through <see cref="IMailSourceFactory"/>. No connection needed.</summary>
public sealed class JsonMailProvider(IMailSourceFactory sources) : IMailProvider
{
    public string Key => MailAccount.DemoProvider;

    public string DisplayName => "Demo mailbox";

    public OAuthProviderSettings? OAuth => null;

    public TimeSpan WatermarkOverlap => TimeSpan.Zero;

    public int? InitialLookbackDays => null;

    public Task<string> GetAccountAddressAsync(string accessToken, CancellationToken ct) =>
        throw new NotSupportedException("The demo mailbox has no account address.");

    public IMailSource CreateSource(MailAccountRef account, ITokenProvider tokens) => sources.Create();
}
