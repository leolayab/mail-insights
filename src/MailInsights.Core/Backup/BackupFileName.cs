using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MailInsights.Core.Backup;

/// <summary>A backup file name, parsed: the local time the backup was executed, its kind and its same-second sequence.</summary>
public sealed record BackupFileInfo(string FileName, DateTime LocalTime, BackupKind Kind, int Sequence);

/// <summary>
/// Backup file names: <c>mailinsights-backup-2026-12-04_14-35-12.zip</c>, the moment the backup was executed in the
/// app time zone. No <c>:</c> (valid on Windows) and they sort chronologically. A pre-migration backup ends in
/// <c>-premigration</c>; a second backup in the same second gets <c>-2</c> (then <c>-3</c>, ...).
/// </summary>
public static partial class BackupFileName
{
    public const string Prefix = "mailinsights-backup-";

    public const string Extension = ".zip";

    /// <summary>Appended while a backup is being written and verified; such files are never backups.</summary>
    public const string TempSuffix = ".tmp";

    private const string StampFormat = "yyyy-MM-dd_HH-mm-ss";

    private const string PreMigrationSuffix = "-premigration";

    /// <summary>The name for a backup executed at <paramref name="instant"/>, shown in <paramref name="zone"/>.</summary>
    public static string Format(DateTimeOffset instant, TimeZoneInfo zone, BackupKind kind, int sequence = 1)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return Format(TimeZoneInfo.ConvertTime(instant, zone).DateTime, kind, sequence);
    }

    /// <summary>The name for a backup executed at <paramref name="localTime"/> (fractions of a second are dropped).</summary>
    public static string Format(DateTime localTime, BackupKind kind, int sequence = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sequence, 1);
        var name = Prefix + localTime.ToString(StampFormat, CultureInfo.InvariantCulture);
        if (kind == BackupKind.PreMigration)
        {
            name += PreMigrationSuffix;
        }

        if (sequence > 1)
        {
            name += "-" + sequence.ToString(CultureInfo.InvariantCulture);
        }

        return name + Extension;
    }

    /// <summary>
    /// Parses a name made by <see cref="Format(DateTime, BackupKind, int)"/>. Anything else (other files, <c>.tmp</c>
    /// files, impossible dates, non-canonical sequences) is not a backup and returns false.
    /// </summary>
    public static bool TryParse(string? fileName, [NotNullWhen(true)] out BackupFileInfo? info)
    {
        info = null;
        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        var match = NamePattern().Match(fileName);
        if (!match.Success
            || !DateTime.TryParseExact(match.Groups["stamp"].Value, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            return false;
        }

        var kind = match.Groups["pre"].Success ? BackupKind.PreMigration : BackupKind.Manual;
        var sequence = match.Groups["seq"].Success
            ? int.Parse(match.Groups["seq"].Value, NumberStyles.None, CultureInfo.InvariantCulture)
            : 1;
        info = new BackupFileInfo(fileName, DateTime.SpecifyKind(local, DateTimeKind.Unspecified), kind, sequence);
        return true;
    }

    // Sequence: 2-9 or 10+ without leading zeros, so every backup has exactly one name.
    [GeneratedRegex(@"^mailinsights-backup-(?<stamp>\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2})(?<pre>-premigration)?(?:-(?<seq>[2-9]|[1-9]\d{1,4}))?\.zip$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
