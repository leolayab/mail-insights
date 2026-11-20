using System.Diagnostics;
using MailInsights.Agents.Telemetry;
using OpenTelemetry;

namespace MailInsights.Api.Telemetry;

/// <summary>
/// Adds run.id and run.triggered_by to every span started during a run (pipeline, agent, chat and HTTP spans), and
/// the email id and invocation reason to agent spans. On end, an error status description is reduced to the error
/// type, because a framework may put an exception message (which can echo model output or email text) there.
/// Must be registered before any exporter.
/// </summary>
public sealed class RunContextEnricher : BaseProcessor<Activity>
{
    public override void OnStart(Activity data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Source.Name == PipelineTelemetry.AgentsSourceName)
        {
            TelemetryContext.AddModelCallTags(data);
        }
        else
        {
            TelemetryContext.AddRunTags(data);
        }
    }

    public override void OnEnd(Activity data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Status == ActivityStatusCode.Error)
        {
            var type = data.GetTagItem(PipelineTelemetry.Tags.ErrorType) as string ?? "error";
            if (!string.Equals(data.StatusDescription, type, StringComparison.Ordinal))
            {
                data.SetStatus(ActivityStatusCode.Error, type);
            }
        }
    }
}
