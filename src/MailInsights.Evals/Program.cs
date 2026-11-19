using MailInsights.Core.Rules;
using MailInsights.Evals;
using MailInsights.Mcp;
using Microsoft.Extensions.Configuration;

// Usage: dotnet run --project src/MailInsights.Evals -- rules [--data <emails folder>] [--rules <rules.json>] [--labels <labels.json>] [--out <folder>]
//        dotnet run --project src/MailInsights.Evals -- pipeline [--details] [--data <emails folder>] [--rules <rules.json>] [--labels <labels.json>]
//        dotnet run --project src/MailInsights.Evals -- evals [--runs N] [--data <folder>] [--rules <file>] [--labels <file>] [--thresholds <file>] [--out <folder>]
//        dotnet run --project src/MailInsights.Evals -- compare <results A.json> <results B.json>
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var mode = args.Length > 0 ? args[0] : string.Empty;
switch (mode)
{
    case "rules":
    {
        var root = RepoRoot.Find();
        var data = Option(args, "--data") ?? Path.Combine(root, "data", "emails");
        var rules = Option(args, "--rules") ?? Path.Combine(root, "config", "rules.json");
        var labels = Option(args, "--labels") ?? Path.Combine(root, "data", "labels.json");
        var output = Option(args, "--out") ?? Path.Combine(root, "evals");

        var config = await RulesConfigLoader.LoadAsync(rules, cts.Token);
        return await RulesEval.RunAsync(new JsonFolderMailSource(data), config, labels, output, cts.Token);
    }

    case "pipeline":
    {
        var root = RepoRoot.Find();
        var data = Option(args, "--data") ?? Path.Combine(root, "data", "emails");
        var rules = Option(args, "--rules") ?? Path.Combine(root, "config", "rules.json");

        // Llm and Pipeline settings: environment variables (Llm__Endpoint, ...) or user secrets. Never appsettings.
        var configuration = new ConfigurationBuilder()
            .AddUserSecrets(typeof(PipelineEval).Assembly, optional: true)
            .AddEnvironmentVariables()
            .Build();

        // --details: one line per email (ids, categories, reasons, field codes; never email text or evidence).
        var report = PipelineReport.Summary;
        if (args.Contains("--details"))
        {
            var labelsPath = Option(args, "--labels") ?? Path.Combine(root, "data", "labels.json");
            report = new PipelineReport(true, await RulesEval.LoadLabelsAsync(labelsPath, cts.Token));
        }

        var config = await RulesConfigLoader.LoadAsync(rules, cts.Token);
        return await PipelineEval.RunAsync(configuration, new JsonFolderMailSource(data), config, Console.Out, report, cts.Token);
    }

    case "evals":
    {
        var root = RepoRoot.Find();
        var defaults = EvalPaths.Defaults(root);
        var paths = defaults with
        {
            Data = Option(args, "--data") ?? defaults.Data,
            Rules = Option(args, "--rules") ?? defaults.Rules,
            Labels = Option(args, "--labels") ?? defaults.Labels,
            Thresholds = Option(args, "--thresholds") ?? defaults.Thresholds,
            Output = Option(args, "--out") ?? defaults.Output,
        };

        var runsText = RawOption(args, "--runs");
        var runs = 1;
        if (runsText is not null && (!int.TryParse(runsText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out runs) || runs < 1))
        {
            Console.Error.WriteLine($"--runs must be a whole number of at least 1 (got '{runsText}').");
            return 2;
        }

        // Llm settings: environment variables or user secrets. Prices per 1M tokens: config/pricing.json, user secrets or environment.
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(root, "config", "pricing.json"), optional: true)
            .AddUserSecrets(typeof(EvalsMode).Assembly, optional: true)
            .AddEnvironmentVariables()
            .Build();

        return await EvalsMode.RunAsync(configuration, paths, runs, Console.Out, cts.Token);
    }

    case "compare":
    {
        if (args.Length != 3)
        {
            Console.Error.WriteLine("Usage: compare <results A.json> <results B.json>");
            return 2;
        }

        string? root = null;
        try
        {
            root = RepoRoot.Find();
        }
        catch (Exception ex) when (ex is InvalidOperationException or DirectoryNotFoundException)
        {
            // No repo root: paths resolve from the current folder only.
        }

        var cwd = Directory.GetCurrentDirectory();
        var (fileA, fileB) = (EvalPaths.ResolveInput(args[1], cwd, root), EvalPaths.ResolveInput(args[2], cwd, root));
        foreach (var file in new[] { fileA, fileB }.Where(f => !File.Exists(f)))
        {
            Console.Error.WriteLine($"File not found: {file}");
            return 2;
        }

        var result = RunComparer.Compare(
            await EvalStore.LoadResultsAsync(fileA, cts.Token),
            await EvalStore.LoadResultsAsync(fileB, cts.Token));
        Console.Write(RunComparer.Format(result, Path.GetFileName(fileA), Path.GetFileName(fileB)));
        return 0;
    }

    default:
        Console.WriteLine("MailInsights.Evals");
        Console.WriteLine("Modes:");
        Console.WriteLine("  rules     Deterministic rule classifier vs data/labels.json (coverage, precision, misclassified).");
        Console.WriteLine("  pipeline  Smoke run of the full pipeline with the real model (needs Llm__* settings; skips otherwise).");
        Console.WriteLine("            --details adds one line per email: expected vs actual category, review reasons, field issues.");
        Console.WriteLine("  evals     Full evaluation with the real model vs labels.json; writes evals/results-*.json and evals/report-latest.md.");
        Console.WriteLine("            --runs N repeats the set N times to measure variance. Exit 1 when evals/thresholds.json fails.");
        Console.WriteLine("  compare   compare <A.json> <B.json>: metric deltas, regressions, emails that flipped, prompt/model changes.");
        return string.IsNullOrEmpty(mode) ? 0 : 2;
}

static string? Option(string[] args, string name) => RawOption(args, name) is { } value ? Path.GetFullPath(value) : null;

static string? RawOption(string[] args, string name)
{
    for (var i = 1; i < args.Length - 1; i++)
    {
        if (args[i] == name)
        {
            return args[i + 1];
        }
    }

    return null;
}
