namespace MailInsights.Api;

/// <summary>Section "App".</summary>
public sealed class AppOptions
{
    public const string SectionName = "App";

    /// <summary>IANA time zone for date filters and "today" (Colombia has no DST).</summary>
    public string TimeZone { get; set; } = "America/Bogota";

    /// <summary>Folder with rules.json and the optional pricing.json; relative paths resolve from the content root.</summary>
    public string ConfigFolder { get; set; } = "../../config";
}

/// <summary>Section "Runs".</summary>
public sealed class RunsOptions
{
    public const string SectionName = "Runs";

    /// <summary>Lower bound for the very first run; null reads the whole mailbox.</summary>
    public DateTimeOffset? InitialSince { get; set; }

    /// <summary>Summaries requested per page from the mail source.</summary>
    public int PageSize { get; set; } = 50;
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
    /// <summary>The configured zone, or UTC-05:00 when the system has no tz database entry for it.</summary>
    public static TimeZoneInfo ResolveZone(string id) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)
            ? zone
            : TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.FromHours(-5), id, id);
}
