namespace MailInsights.Api;

/// <summary>Section "App".</summary>
public sealed class AppOptions
{
    public const string SectionName = "App";

    /// <summary>IANA time zone for date filters and "today" (Colombia has no DST).</summary>
    public string TimeZone { get; set; } = "America/Bogota";

    /// <summary>Folder with the optional pricing.json (model prices); relative paths resolve from the content root.</summary>
    public string ConfigFolder { get; set; } = "../../config";

    /// <summary>
    /// Pseudonymous id recorded as a run's TriggeredBy while there is no authentication. Never an email address:
    /// a value with "@" is replaced by "local-user" (with a startup warning).
    /// </summary>
    public string LocalUserName { get; set; } = Runs.RunIdentity.DefaultUser;
}

/// <summary>Settings the dashboard needs. TimeZone is the IANA zone for date filters and presets (Today, This month...).</summary>
public sealed record AppSettingsDto(string TimeZone);

/// <summary>Section "Runs".</summary>
public sealed class RunsOptions
{
    public const string SectionName = "Runs";

    /// <summary>
    /// Lower bound for the very first run; empty reads the whole mailbox. A date or time without an offset
    /// ("2026-08-01") is local to App:TimeZone (midnight there); one with an offset or "Z" is used as is.
    /// </summary>
    public string? InitialSince { get; set; }

    /// <summary>Summaries requested per page from the mail source.</summary>
    public int PageSize { get; set; } = 50;

    /// <summary>Most emails one run reads from EACH enabled mailbox (1..200). Pipeline:MaxEmailsPerRun is for evals only.</summary>
    public int MaxEmailsPerAccount { get; set; } = DefaultMaxEmailsPerAccount;

    public const int DefaultMaxEmailsPerAccount = 20;

    /// <summary>Days a Gmail account's first run reads (later runs continue from its watermark).</summary>
    public int GmailInitialSinceDays { get; set; } = 30;
}

/// <summary>Section "Mail".</summary>
public sealed class MailOptions
{
    public const string SectionName = "Mail";

    /// <summary>Folder of {id}.json emails (read-only); relative paths resolve from the content root.</summary>
    public string DataPath { get; set; } = "../../data/emails";
}

/// <summary>Section "Dashboard".</summary>
public sealed class DashboardOptions
{
    public const string SectionName = "Dashboard";

    /// <summary>The only origin CORS allows (the Vite dev server by default; in Docker nginx serves both on one origin).</summary>
    public string Origin { get; set; } = "http://localhost:5173";
}

public static class AppTime
{
    /// <summary>
    /// Parses a date or date-time. Without an offset it is local time in <paramref name="zone"/> (a bare date is
    /// midnight there); with an offset or "Z" it is that instant.
    /// </summary>
    public static bool TryParseInstant(string text, TimeZoneInfo zone, out DateTimeOffset instant)
    {
        ArgumentNullException.ThrowIfNull(zone);
        instant = default;
        if (!DateTime.TryParse(
                text?.Trim(),
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out var parsed))
        {
            return false;
        }

        instant = parsed.Kind == DateTimeKind.Unspecified
            ? new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(parsed, zone))
            : new DateTimeOffset(parsed.ToUniversalTime());
        return true;
    }

    /// <summary>The configured zone, or UTC-05:00 when the system has no tz database entry for it.</summary>
    public static TimeZoneInfo ResolveZone(string id) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)
            ? zone
            : TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.FromHours(-5), id, id);
}
