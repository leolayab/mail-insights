using MailInsights.Agents;
using Microsoft.Extensions.Configuration;

namespace MailInsights.Evals;

/// <summary>
/// Binds and validates the Llm settings for a mode that calls the real model. Missing settings print a clear message
/// and give exit code 0 (so CI without keys passes); invalid settings give exit code 2.
/// </summary>
public static class LlmSettingsCheck
{
    public static async Task<(LlmOptions? Options, int ExitCode)> LoadAsync(IConfiguration configuration, string modeName, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);

        var llm = new LlmOptions();
        try
        {
            configuration.GetSection(LlmOptions.SectionName).Bind(llm);
            var missing = llm.MissingSettings();
            if (missing.Count > 0)
            {
                await output.WriteLineAsync(
                    $"{modeName} skipped: missing {string.Join(", ", missing)} for provider {llm.Provider}.\n" +
                    "Set them as environment variables (Llm__Provider, Llm__Endpoint, Llm__ClassifierDeployment, " +
                    "Llm__ExtractorDeployment, Llm__ApiKey) or user secrets. See .env.example.")
                    .ConfigureAwait(false);
                return (null, 0);
            }

            llm.Validate();
            return (llm, 0);
        }
        catch (InvalidOperationException ex)
        {
            await output.WriteLineAsync($"{modeName}: invalid Llm settings. " + ex.Message).ConfigureAwait(false);
            return (null, 2);
        }
    }
}
