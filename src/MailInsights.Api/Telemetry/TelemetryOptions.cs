namespace MailInsights.Api.Telemetry;

/// <summary>Section "Telemetry".</summary>
public sealed class TelemetryOptions
{
    public const string SectionName = "Telemetry";

    /// <summary>
    /// Puts model prompts and responses (EMAIL CONTENT, even if masked) into agent spans. MUST STAY OFF WITH REAL
    /// EMAIL. Only honoured when the environment is Development; ignored (always off) everywhere else.
    /// </summary>
    public bool EnableSensitiveData { get; set; }
}

/// <summary>The resolved agent telemetry setting the pipeline uses.</summary>
public sealed record AgentTelemetrySettings(bool EnableSensitiveData);

public static class TelemetrySettings
{
    /// <summary>True only when the environment is Development AND Telemetry:EnableSensitiveData is true.</summary>
    public static bool SensitiveDataEnabled(IHostEnvironment environment, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(configuration);
        return environment.IsDevelopment()
            && configuration.GetSection(TelemetryOptions.SectionName).GetValue<bool>(nameof(TelemetryOptions.EnableSensitiveData));
    }
}
