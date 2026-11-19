using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;

namespace MailInsights.Tests.Support;

/// <summary>A log record copied at export time (the SDK reuses LogRecord instances).</summary>
public sealed record CapturedLog(string Category, string? TraceId, string? Message, string? Body, IReadOnlyList<string> Attributes, string? Exception)
{
    /// <summary>Every piece of text this record would export.</summary>
    public IEnumerable<string> AllText() =>
        new[] { Category, Message, Body, Exception }.Concat(Attributes).OfType<string>();
}

/// <summary>
/// In-memory telemetry for one ApiFactory: spans (OpenTelemetry.Exporter.InMemory), metrics and copied log records.
/// The pipeline's ActivitySource and Meter are static, so parallel tests can add spans here too: filter by trace id.
/// </summary>
public sealed class TelemetryCapture
{
    private readonly List<CapturedLog> _logs = [];

    public List<Activity> SpanSink { get; } = [];

    public List<Metric> MetricSink { get; } = [];

    public BaseExporter<LogRecord> LogExporter => new LogCopier(this);

    /// <summary>A copy of the spans so far (exporters may add more while we read).</summary>
    public IReadOnlyList<Activity> Spans()
    {
        // The in-memory exporter appends without our lock (and other tests' runs can add spans): retry the copy.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return SpanSink.ToArray().Where(a => a is not null).ToList();
            }
            catch (Exception ex) when (attempt < 20 && ex is InvalidOperationException or ArgumentException or IndexOutOfRangeException)
            {
                Thread.Sleep(5);
            }
        }
    }

    public IReadOnlyList<Activity> SpansOfTrace(string traceId) =>
        Spans().Where(a => a.TraceId.ToHexString() == traceId).ToList();

    public IReadOnlyList<CapturedLog> Logs()
    {
        lock (_logs)
        {
            return _logs.ToList();
        }
    }

    /// <summary>Every metric name and tag (key=value) collected after a flush.</summary>
    public IReadOnlyList<(string Metric, IReadOnlyList<string> Tags, double Value)> MetricPoints()
    {
        var points = new List<(string, IReadOnlyList<string>, double)>();
        lock (MetricSink)
        {
            foreach (var metric in MetricSink)
            {
                foreach (ref readonly var point in metric.GetMetricPoints())
                {
                    var tags = new List<string>();
                    foreach (var tag in point.Tags)
                    {
                        tags.Add($"{tag.Key}={tag.Value}");
                    }

                    double value = metric.MetricType switch
                    {
                        MetricType.LongSum => point.GetSumLong(),
                        MetricType.DoubleSum => point.GetSumDouble(),
                        MetricType.Histogram => point.GetHistogramCount(),
                        _ => 0,
                    };
                    points.Add((metric.Name, tags, value));
                }
            }
        }

        return points;
    }

    private sealed class LogCopier(TelemetryCapture capture) : BaseExporter<LogRecord>
    {
        public override ExportResult Export(in Batch<LogRecord> batch)
        {
            foreach (var record in batch)
            {
                var attributes = record.Attributes?.Select(a => $"{a.Key}={a.Value}").ToList() ?? [];
                var copy = new CapturedLog(
                    record.CategoryName ?? string.Empty,
                    record.TraceId == default ? null : record.TraceId.ToHexString(),
                    record.FormattedMessage,
                    record.Body,
                    attributes,
                    record.Exception?.ToString());
                lock (capture._logs)
                {
                    capture._logs.Add(copy);
                }
            }

            return ExportResult.Success;
        }
    }
}
