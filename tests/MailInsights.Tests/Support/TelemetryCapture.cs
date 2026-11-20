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
/// In-memory telemetry for one ApiFactory: spans and log records (exporters that write under the same lock the
/// readers take) and metrics (OpenTelemetry.Exporter.InMemory, read only after an explicit flush). The pipeline's
/// ActivitySource and Meter are static, so parallel tests can add spans here too: filter by trace id.
/// </summary>
public sealed class TelemetryCapture
{
    private readonly List<CapturedLog> _logs = [];
    private readonly List<Activity> _spans = [];

    public BaseExporter<Activity> SpanExporter => new SpanCopier(this);

    public List<Metric> MetricSink { get; } = [];

    public BaseExporter<LogRecord> LogExporter => new LogCopier(this);

    /// <summary>A copy of the spans exported so far.</summary>
    public IReadOnlyList<Activity> Spans()
    {
        lock (_spans)
        {
            return _spans.ToList();
        }
    }

    /// <summary>
    /// Waits (bounded) until a span matching <paramref name="match"/> has been exported. A run is marked Completed in
    /// the database just before its pipeline.run span ends, and a server span ends just after the response is sent.
    /// </summary>
    public async Task<Activity> WaitForSpanAsync(Func<Activity, bool> match, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (true)
        {
            if (Spans().FirstOrDefault(match) is { } span)
            {
                return span;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The expected span was not exported in time.");
            }

            await Task.Delay(10);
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

    private sealed class SpanCopier(TelemetryCapture capture) : BaseExporter<Activity>
    {
        public override ExportResult Export(in Batch<Activity> batch)
        {
            lock (capture._spans)
            {
                foreach (var span in batch)
                {
                    capture._spans.Add(span);
                }
            }

            return ExportResult.Success;
        }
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
