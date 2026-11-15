using MailInsights.Core.Rules;
using MailInsights.Evals;
using MailInsights.Mcp;
using Microsoft.Extensions.Configuration;

// Usage: dotnet run --project src/MailInsights.Evals -- rules [--data <emails folder>] [--rules <rules.json>] [--labels <labels.json>] [--out <folder>]
//        dotnet run --project src/MailInsights.Evals -- pipeline [--details] [--data <emails folder>] [--rules <rules.json>] [--labels <labels.json>]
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

    default:
        Console.WriteLine("MailInsights.Evals");
        Console.WriteLine("Modes:");
        Console.WriteLine("  rules     Deterministic rule classifier vs data/labels.json (coverage, precision, misclassified).");
        Console.WriteLine("  pipeline  Smoke run of the full pipeline with the real model (needs Llm__* settings; skips otherwise).");
        Console.WriteLine("            --details adds one line per email: expected vs actual category, review reasons, field issues.");
        return string.IsNullOrEmpty(mode) ? 0 : 2;
}

static string? Option(string[] args, string name)
{
    for (var i = 1; i < args.Length - 1; i++)
    {
        if (args[i] == name)
        {
            return Path.GetFullPath(args[i + 1]);
        }
    }

    return null;
}
