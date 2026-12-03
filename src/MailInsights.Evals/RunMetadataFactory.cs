using MailInsights.Core.Categories;
using System.ComponentModel;
using System.Diagnostics;
using MailInsights.Agents;

namespace MailInsights.Evals;

/// <summary>Collects what explains a change in results: commit, models, prompt and config hashes, settings.</summary>
public static class RunMetadataFactory
{
    public const string GitCommitVariable = "GIT_COMMIT";

    public static async Task<RunMetadata> CreateAsync(
        LlmOptions llm,
        PipelineOptions pipeline,
        EvalThresholds thresholds,
        PricingOptions pricing,
        EvalPaths paths,
        int runs,
        CategorySet categories,
        DateTimeOffset startedAt,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(llm);
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(paths);

        var (commit, dirty) = await GitInfoAsync(paths.Root, ct).ConfigureAwait(false);
        return new RunMetadata(
            startedAt,
            commit,
            dirty,
            llm.Provider.ToString(),
            llm.ClassifierDeployment ?? string.Empty,
            llm.ExtractorDeployment ?? string.Empty,
            llm.ReasoningEffort.ToString(),
            PromptHash.ForAgents(categories),
            await PromptHash.OfFileAsync(paths.Rules, ct).ConfigureAwait(false),
            await PromptHash.OfFileAsync(paths.Labels, ct).ConfigureAwait(false),
            runs,
            new RunSettings(pipeline.MinConfidence, pipeline.MaxEmailsPerRun, llm.TimeoutSeconds, llm.EffectiveMaxOutputTokens, thresholds, pricing));
    }

    /// <summary>
    /// GIT_COMMIT when set (containers have no git); otherwise `git rev-parse HEAD` and whether the work tree has
    /// uncommitted changes. "unknown" when git is not available.
    /// </summary>
    public static async Task<(string Commit, bool? Dirty)> GitInfoAsync(string root, CancellationToken ct)
    {
        var fromEnv = Environment.GetEnvironmentVariable(GitCommitVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return (fromEnv.Trim(), null);
        }

        var commit = await GitAsync(root, ["rev-parse", "HEAD"], ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(commit))
        {
            return ("unknown", null);
        }

        var status = await GitAsync(root, ["status", "--porcelain"], ct).ConfigureAwait(false);
        return (commit.Trim(), status is null ? null : status.Trim().Length > 0);
    }

    private static async Task<string?> GitAsync(string root, string[] args, CancellationToken ct)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return process.ExitCode == 0 ? await stdout.ConfigureAwait(false) : null;
        }
        catch (Exception ex) when ((ex is Win32Exception or InvalidOperationException or OperationCanceledException) && !ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
