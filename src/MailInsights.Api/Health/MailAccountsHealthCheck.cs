using MailInsights.Api.Accounts;
using MailInsights.Data;
using MailInsights.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MailInsights.Api.Health;

/// <summary>
/// "mail-accounts" (tag "dependencies", GET /health/dependencies only). Unhealthy only when there are enabled mailboxes
/// and none of them can be read (all expired, disconnected or not configured); a single expired mailbox shows in
/// Settings, not here. Reads the database only: no provider call, no token refresh. Never names a mailbox.
/// </summary>
public sealed class MailAccountsHealthCheck(AppDbContext db, MailProviderRegistry providers) : IHealthCheck
{
    public const string Name = "mail-accounts";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var enabled = await db.MailAccounts.AsNoTracking().Where(a => a.Enabled).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (enabled.Count == 0)
        {
            return HealthCheckResult.Healthy("No enabled mailboxes");
        }

        var readable = enabled.Count(a => AccountReadiness.Problem(a, providers) is null);
        return readable > 0
            ? HealthCheckResult.Healthy($"{readable} of {enabled.Count} enabled mailboxes can be read")
            : HealthCheckResult.Unhealthy($"None of the {enabled.Count} enabled mailboxes can be read; reconnect from Settings");
    }
}
