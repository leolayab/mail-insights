# MailInsights evaluation report

No evaluation with a real model has been recorded yet. This file is overwritten by every run of:

```bash
dotnet run --project src/MailInsights.Evals -- evals
```

The run needs the `Llm__*` settings (see `.env.example`) and writes `evals/results-{yyyyMMdd-HHmm}.json` next to this report. See the Evaluation section of the README for the metrics and the quality gate.
