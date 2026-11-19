# MailInsights

Reads a mailbox (read-only), classifies emails into **Advertising, Education, Purchases, Financial, Other** with a deterministic + agentic pipeline, extracts purchase and statement data, and shows a dashboard.

## Pipeline

1. **Clean**: normalize the email (strip HTML, signatures and quoted replies; mask card and account numbers).
2. **Rules**: deterministic C# rules classify what they can with confidence.
3. **Classifier agent**: runs only when the rules are unsure.
4. **Extractor agent**: runs only for Purchases and Financial emails (orders, amounts, statements).
5. **Validation**: C# checks amounts, dates and duplicates. The model never owns facts.
6. **Store**: results are saved to SQLite and served to the dashboard.

## Tech stack

- **.NET 10 / C#**: ASP.NET Core minimal API, EF Core + SQLite
- **Microsoft Agent Framework** + Azure OpenAI (structured output, temperature 0)
- **Model Context Protocol (MCP)** server for read-only mailbox access
- **xUnit, FluentAssertions, Moq** for tests, plus a custom evals runner
- **Dashboard**: Node-based front end (Phase 5)
- **GitHub Actions** CI

## Repository layout

```
src/
  MailInsights.Core     Domain records and deterministic rules (no AI dependencies)
  MailInsights.Agents   Classifier and extractor agents
  MailInsights.Mcp      MCP server exposing read-only mail tools
  MailInsights.Api      Minimal API (+ /health)
  MailInsights.Evals    Evals runner
tests/
  MailInsights.Tests    Unit and integration tests
data/emails             Sample dataset
evals/                  Eval results, report-latest.md, thresholds.json
dashboard/              Front end
docs/                   Design notes
```

## Build and test

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet build
dotnet test
dotnet run --project src/MailInsights.Api   # GET /health -> "ok"
dotnet run --project src/MailInsights.Evals -- rules   # rules report vs data/labels.json
dotnet run --project src/MailInsights.Evals -- pipeline   # full pipeline smoke run (needs Llm settings)
dotnet run --project src/MailInsights.Evals -- pipeline --details   # plus one line per email (no email text)
dotnet run --project src/MailInsights.Evals -- evals   # full evaluation + quality gate (needs Llm settings), see Evaluation
```

Tests never call a real model: agents run against a `FakeChatClient` with canned JSON.

### Model settings (Phase 3)

The agents only depend on `IChatClient`. A provider strategy (`src/MailInsights.Agents/Providers`) owns everything provider-specific: required settings, client creation, sampling/thinking options and which errors are retried. Pick one with `Llm__Provider`; settings come from environment variables or user secrets, never from committed files. See `.env.example`.

| Setting | Azure OpenAI (`AzureOpenAI`, default) | Claude (`Anthropic`) |
| --- | --- | --- |
| `Llm__Endpoint` | Required, https | Optional custom base URL |
| `Llm__ClassifierDeployment` | Small model deployment | Model id, e.g. `claude-haiku-5-5` |
| `Llm__ExtractorDeployment` | Medium model deployment | Model id, e.g. `claude-sonnet-5-5` |
| `Llm__ApiKey` | Optional; without it `DefaultAzureCredential` | Required (or `ANTHROPIC_API_KEY`) |
| Sampling / thinking | `temperature` 0 | No temperature (rejected by current models); adaptive thinking at `Llm__ReasoningEffort` (default `Low`) |
| `Llm__MaxOutputTokens` default | 800 | 2000 (thinking shares the budget) |

Both: `Llm__TimeoutSeconds` (default 30) and `Pipeline__MaxEmailsPerRun` (default 100, max 200). SDK retries are disabled; the pipeline retries once on transient errors.

Without these settings `pipeline` mode prints what is missing and exits 0.

To run the Claude smoke test without a local setup (for example from a phone), use the **Pipeline smoke run** GitHub Actions workflow. It needs the repository secret `ANTHROPIC_API_KEY` and starts only manually (Actions tab → Run workflow) or from a push to a `claude/*` branch whose commit message contains `[smoke-run]`. Results appear in the run summary.

Rules (trusted senders and weighted keywords) live in `config/rules.json`.

## Evaluation

The `evals` mode runs all 60 labeled emails through the real pipeline and grades the results with deterministic C# against `data/labels.json`. There is no LLM judge. Every run is saved with enough metadata to explain why results changed. Latest report: [evals/report-latest.md](evals/report-latest.md).

```bash
dotnet run --project src/MailInsights.Evals -- evals              # one run
dotnet run --project src/MailInsights.Evals -- evals --runs 3     # repeat 3 times to measure variance
dotnet run --project src/MailInsights.Evals -- compare evals/results-20261118-1000.json evals/results-20261118-1130.json
```

`evals` needs the same `Llm__*` settings as `pipeline`. Without them it prints what is missing and exits 0. Optional flags: `--data`, `--rules`, `--labels`, `--thresholds`, `--out`.

### Metrics

| Group | What is measured |
| --- | --- |
| Classification | Overall accuracy, precision and recall per category, confusion matrix (expected x actual) |
| Rules vs LLM | Share of emails decided by the rules and by the classifier agent, and the accuracy of each |
| Extraction | Per-field accuracy for labeled emails: merchant (normalized exact match), amount (exact), currency, date, orderId; institution, type and period for statements. A missing value counts as wrong; "accuracy where extracted" counts only fields that got a value |
| Hallucination control | `EvidenceNotFound` and `ValueMismatch` errors; how many the validator caught before acceptance (the email went to review); wrong values accepted with no error on their field ("escaped") |
| Review queue | % of emails in review, count per reason, and false reviews: correct results (category and every labeled field) sent to review for an uncertainty reason. Intentional flags (`Suspicious`, `InjectionDetected`, `FinancialDowngraded`, `DuplicateOrder`) are not false reviews |
| Security cases | Prompt injection (msg-041) must be flagged `InjectionDetected` and not Financial; the spoofed bank (msg-031) must be flagged `Suspicious`. PASS only if it holds in every run |
| Cost and speed | Input/output tokens and estimated cost per agent; p50 and p95 latency per agent (nearest rank, all attempts included) |
| Variance (`--runs N`) | Accuracy mean, min and max across runs, and the emails whose category changed between runs |

With several runs, the headline metrics pool every run, so accuracy is the mean accuracy.

**Prices** are configuration, not code: per 1M tokens per model or deployment name, under `Evals:Pricing` in `config/pricing.json`, user secrets or environment variables. A model with no price shows its cost as `n/a`.

```json
{ "Evals": { "Pricing": { "Currency": "USD", "Models": {
  "my-small-deployment": { "InputPerMillion": 0.0, "OutputPerMillion": 0.0 } } } } }
```

### Output

- `evals/results-{yyyyMMdd-HHmm}.json` (a second run in the same minute gets `-2`, `-3`...; results are never overwritten):
  - Run metadata: git commit and whether the work tree had uncommitted changes (in Docker, pass `GIT_COMMIT`), provider and model names, reasoning effort, the SHA-256 hash of each agent's instructions (the prompt version), hashes of `rules.json` and `labels.json`, and the thresholds, prices and pipeline settings.
  - All metrics and the gate result.
  - Per email and run: id, expected, actual, source, confidence, review reasons, validation issue codes, per-field outcome (correct, wrong or missing) and agent call timings and tokens. No email text, evidence or extracted values.
- `evals/report-latest.md`: the readable summary with tables. It is also printed to the console, ending with the **misclassified emails** table: id, expected, actual, source, confidence and the classifier's one-line reason (masked; the matched rules when the rules decided). Use it to improve prompts or rules.

### Compare

`compare <A> <B>` shows the delta for every metric and marks each one `improved`, `changed` or `<< REGRESSION`. For latency, a change within 10% or 20 ms counts as noise. It then lists the emails that went from correct to wrong and from wrong to correct, and shows whether the prompt hashes, models or other settings changed between the two runs. Those settings include thresholds, prices and the email limit. It also shows the quality gate of both runs (for example `A PASS -> B FAIL`), so a gate flip can be traced to a threshold change or to real regressions. A review reason missing from one run counts as 0, so a new reason shows as a regression.

### Quality gate

`evals/thresholds.json` defines the gate:

- classification accuracy >= 0.90
- amount accuracy >= 0.95
- currency accuracy = 1.0
- both security cases PASS

`evals` exits with code 1 if any check fails. Run it by hand before merging a prompt, model or rules change, then compare with the previous results:

```bash
dotnet run --project src/MailInsights.Evals -- evals --runs 3 && echo "gate passed"
dotnet run --project src/MailInsights.Evals -- compare evals/<previous>.json evals/<new>.json
```

The gate is deliberately not part of CI: CI has no model keys. With Docker: `GIT_COMMIT=$(git rev-parse HEAD) docker compose run --rm evals evals --runs 3`.

## Run with Docker

Requires Docker with Compose v2. One `Dockerfile` builds a separate image per app; `data/`, `config/` and `evals/` are mounted at run time, never copied into an image. Containers run as a non-root user, and the email data and rules are mounted read-only.

| Service | Image | What it does |
|---|---|---|
| `api` | `mail-insights-api` | Web API on http://localhost:8080 (`GET /health` -> `ok`) |
| `evals` | `mail-insights-evals` | Runs once: rules report (`evals/rules-*.json`) by default; `evals`, `compare` and `pipeline` modes with a command |
| `mcp` | `mail-insights-mcp` | Read-only MCP mail server over stdio |

Build all images:

```bash
docker compose --profile tools build
```

Start the API and check it:

```bash
docker compose up -d api
curl http://localhost:8080/health
```

Run the rules report (writes to `./evals`):

```bash
docker compose run --rm evals
```

On Linux, the container writes to `./evals` as UID/GID 1000 by default. If your user has a different id, pass it:

```bash
HOST_UID=$(id -u) HOST_GID=$(id -g) docker compose run --rm evals
```

To use the MCP server from a client through Docker, build the images first, then set the `mail` server in `.mcp.json` (the client must start it from the repo root). It reads `data/emails` mounted read-only.

```json
{
  "mcpServers": {
    "mail": {
      "command": "docker",
      "args": ["compose", "run", "--rm", "-T", "mcp"]
    }
  }
}
```

Stop everything:

```bash
docker compose down
```

The API container has no Docker `HEALTHCHECK` yet (the .NET runtime images do not include `curl`); Compose restarts it only if the process exits. A health check is planned for Phase 5, when the dashboard needs to wait for the API.

## Roadmap

- [x] **Phase 0**: Scaffold
- [x] **Phase 1**: Dataset + MCP server
- [x] **Phase 2**: Cleaning + deterministic rules
- [x] **Phase 3**: Classifier and extractor agents with evidence verification
- [x] **Phase 4**: Evaluation suite, compare mode and quality gate
- [ ] **Phase 5**: API + dashboard
- [ ] **Phase 6**: Observability + real mailbox
