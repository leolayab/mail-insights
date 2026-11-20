using MailInsights.Data.Entities;
using Microsoft.Extensions.Options;

namespace MailInsights.Api.Runs;

/// <summary>Who a run is recorded as triggered by, and from where.</summary>
public sealed record RunTrigger(TriggerSource Source, string TriggeredBy);

/// <summary>
/// The id recorded as TriggeredBy. No authentication exists yet, so it is App:LocalUserName ("local-user").
/// TODO(auth): when authentication is added, TriggeredBy must come from the authenticated user's object id claim
/// (e.g. "oid"), never from a client-supplied value such as a header, query string or body.
/// </summary>
public sealed partial class RunIdentity
{
    public const string DefaultUser = "local-user";

    /// <summary>The value the dashboard sends in X-MailInsights-Client.</summary>
    public const string DashboardClient = "dashboard";

    private readonly ILogger _logger;

    public RunIdentity(IOptions<AppOptions> options, ILogger<RunIdentity> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger;
        TriggeredBy = Resolve(options.Value.LocalUserName, out var replaced);
        if (replaced)
        {
            LogReplaced(DefaultUser);
        }
    }

    /// <summary>Pseudonymous; never contains "@".</summary>
    public string TriggeredBy { get; }

    /// <summary>
    /// Dashboard when the client header says "dashboard", Api for any other caller. The header is not authentication:
    /// any local caller can set it (acceptable while the API is localhost-only without auth).
    /// </summary>
    public RunTrigger For(string? clientHeader) => new(
        string.Equals(clientHeader?.Trim(), DashboardClient, StringComparison.OrdinalIgnoreCase) ? TriggerSource.Dashboard : TriggerSource.Api,
        TriggeredBy);

    /// <summary>Empty, too long or address-like names fall back to <see cref="DefaultUser"/>.</summary>
    public static string Resolve(string? configured, out bool replaced)
    {
        var name = configured?.Trim();
        replaced = !string.IsNullOrEmpty(name) && (name.Contains('@', StringComparison.Ordinal) || name.Length > 64);
        return string.IsNullOrEmpty(name) || replaced ? DefaultUser : name;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "App:LocalUserName looks like an email address or is too long; runs are recorded as triggered by {User} instead")]
    private partial void LogReplaced(string user);
}
