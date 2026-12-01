using MailInsights.Agents.Providers;
using MailInsights.Api.Pipeline;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MailInsights.Api.Health;

/// <summary>
/// "model-provider" (tag "dependencies", GET /health/dependencies only). Rules-only setups (no Llm settings at all)
/// are Healthy; invalid or incomplete Llm settings (e.g. model ids without a key) are Unhealthy. Otherwise the provider gets a lightweight request that spends no
/// tokens (a model lookup), and the answer is cached for <see cref="CacheDuration"/> so probes never hammer it.
/// </summary>
public sealed class ModelProviderHealthCheck(AgentClients clients, IHttpClientFactory httpClients, TimeProvider time) : IHealthCheck
{
    public const string Name = "model-provider";

    /// <summary>Named HttpClient for the probe (tests swap its handler for a fake).</summary>
    public const string HttpClientName = "model-provider-health";

    public static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private (HealthCheckResult Result, DateTimeOffset At)? _cached;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!clients.ModelConfigured)
        {
            if (clients.ConfigurationError is not null)
            {
                return HealthCheckResult.Unhealthy("The Llm settings are invalid (see the startup log)");
            }

            // Setting names only, never values.
            return clients.IncompleteSettings.Count > 0
                ? HealthCheckResult.Unhealthy($"Incomplete Llm settings: missing {string.Join(", ", clients.IncompleteSettings)}")
                : HealthCheckResult.Healthy("Rules-only: no model configured");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cached is { } cached && time.GetUtcNow() - cached.At < CacheDuration)
            {
                return cached.Result;
            }

            var result = await ProbeAsync(cancellationToken).ConfigureAwait(false);
            _cached = (result, time.GetUtcNow());
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<HealthCheckResult> ProbeAsync(CancellationToken ct)
    {
        var options = clients.Options;
        try
        {
            using var http = httpClients.CreateClient(HttpClientName);
            await LlmProviders.For(options).ProbeAsync(options, http, ct).ConfigureAwait(false);
            return HealthCheckResult.Healthy($"{options.Provider} answered");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Any failure means "not ready"; the type name is enough (never the message: it may echo a URL or key hint).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return HealthCheckResult.Unhealthy($"{options.Provider} did not answer ({ex.GetType().Name})");
        }
    }
}
