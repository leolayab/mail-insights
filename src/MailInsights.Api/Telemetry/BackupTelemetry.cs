using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace MailInsights.Api.Telemetry;

/// <summary>Spans and metrics of backups ("MailInsights.Backup"). File names, sizes, kinds and outcomes only.</summary>
public static class BackupTelemetry
{
    public const string SourceName = "MailInsights.Backup";

    public static readonly ActivitySource Source = new(SourceName);
    public static readonly Meter Meter = new(SourceName);

    public static readonly Counter<long> Runs = Meter.CreateCounter<long>(
        "mailinsights.backup.runs", unit: "{backup}", description: "Backups attempted, by kind and outcome.");

    public static readonly Histogram<double> Duration = Meter.CreateHistogram<double>(
        "mailinsights.backup.duration", unit: "s", description: "Time to create and verify one backup.");

    public static readonly Histogram<long> Size = Meter.CreateHistogram<long>(
        "mailinsights.backup.size", unit: "By", description: "Size of each backup file.");

    public const string CreateSpan = "backup.create";
}
