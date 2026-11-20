# MailInsights

Reads a mailbox (read-only), classifies emails into **Advertising, Education, Purchases, Financial, Other** with a deterministic + agentic pipeline, extracts purchase and statement data, and shows a dashboard.

## Pipeline

1. **Clean**: normalize the email (strip HTML, signatures and quoted replies; mask card and account numbers).
2. **Rules**: deterministic C# rules classify what they can with confidence.
3. **Classifier agent**: runs only when the rules are unsure.
4. **Extractor agent**: runs only for Purchases and Financial emails (orders, amounts, statements).
5. **Validation**: C# checks amounts, dates and duplicates. The model never owns facts.
6. **Store**: results are saved to SQLite (metadata and extracted values only, never bodies) and served to the dashboard.

## Tech stack

- **.NET 10 / C#**: ASP.NET Core minimal API with a background run processor, EF Core + SQLite (WAL)
- **Microsoft Agent Framework** + Azure OpenAI (structured output, temperature 0)
- **Model Context Protocol (MCP)** server for read-only mailbox access
- **xUnit, FluentAssertions, Moq** for tests, plus a custom evals runner
- **Dashboard**: React + Vite + TypeScript, TanStack Query, Recharts, types generated from the OpenAPI document (openapi-typescript), Vitest + React Testing Library
- **GitHub Actions** CI

## Repository layout

```
src/
  MailInsights.Core     Domain records and deterministic rules (no AI dependencies)
  MailInsights.Agents   Classifier and extractor agents
  MailInsights.Mcp      MCP server exposing read-only mail tools
  MailInsights.Data     EF Core + SQLite: AppDbContext, entities, migrations, result writer
  MailInsights.Api      Minimal API: runs (background processor), stats, review queue, health
  MailInsights.Evals    Evals runner
tests/
  MailInsights.Tests    Unit and integration tests
data/emails             Sample dataset
evals/                  Eval results, report-latest.md, thresholds.json
dashboard/              React dashboard (served by nginx in Docker)
docs/                   Design notes
```

## Build and test

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet build
dotnet test
dotnet run --project src/MailInsights.Api   # http://localhost:5265, GET /health -> "ok" (see "Run the app")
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

## Run the app (Phase 5)

### Architecture

```
 browser ──> dashboard (nginx :8081) ──/api──> api (:8080) ──> SQLite file in volume mailinsights-data (/data)
                                                 │
                                                 ├─ POST /api/runs ─> Channel ─> RunProcessor (BackgroundService)
                                                 │                     reads new emails (read-only) ─> EmailPipeline ─> save each email
                                                 └─ stats, emails, review queue (read-only queries + review PATCH)
```

- **Manual runs.** "Run now" in the dashboard calls `POST /api/runs`. The API queues the run and a background service processes it: it reads the emails received after the last **completed** run (oldest first, paged, at most `Pipeline:MaxEmailsPerRun`), classifies each with `EmailPipeline` and saves it in its own transaction. The dashboard polls `GET /api/runs/{id}` every 2 seconds for live counters.
- **One run at a time.** A second `POST /api/runs` while one is queued or running returns `409` with the active run's id.
- **Watermark.** A run is marked Completed and records `ProcessedTo` (plus the last email id, so emails sharing a timestamp are never skipped) only if every email was saved. A failed run does not advance the watermark, so the next run retries the same emails. Saving is idempotent by email id: reprocessing updates rows, never duplicates them, and never overwrites a review decision. The first run starts at `Runs:InitialSince` (2026-08-01 in `.env.example` and `launchSettings.json`, so the fake dataset is included; empty reads everything). A date without an offset is midnight in `App:TimeZone`; a value with an offset or `Z` is used as is. A capped run continues where it stopped on the next run.
- **Restarts.** Stopping the API cancels the active run cleanly (Failed, "Cancelled"). At startup, any run left Queued or Running is marked Failed with "Interrupted".
- **Storage.** One SQLite file (`Database:Path`, default `/data/mailinsights.db`) in the named Docker volume `mailinsights-data`. WAL mode and a busy timeout are set on every connection, so the dashboard reads while a run writes. Migrations are applied at startup. Only metadata (sender, subject, date) and extracted values are stored; email bodies and evidence text are never stored or logged. Runs log summaries only (counts, tokens, estimated cost, duration).
- **Reprocess review items.** "Reprocess with model" on the Review queue page (`POST /api/runs/reprocess-review`) sends every email still waiting for review back through the pipeline, oldest first and up to `Pipeline:MaxEmailsPerRun`, and updates it in place. Approved, corrected and rejected emails are never touched, and the watermark does not move. It needs a model, follows the same one-run-at-a-time rule, and shows on the Runs page as a "Reprocess review" run with its own tokens and cost. Use it after configuring or fixing the model, instead of deleting the database.
- **Without model settings** the API runs **rules-only**: emails the rules cannot decide (and purchase/statement extraction) go to the review queue with `ModelError`. Set the `Llm__*` values in `.env` for the full pipeline. **Invalid** settings (an unedited `.env.example` placeholder, or an Azure OpenAI endpoint with `Llm__Provider=Anthropic`; leave `Llm__Endpoint` empty for Anthropic) are logged as an error at startup, and every run fails at once with "Invalid model settings: ..." instead of sending every email to review. The estimated cost uses the prices in `config/pricing.json` (same as the evals).

### Trusted data only

Totals only include **trusted** results: accepted by validation, or approved/corrected by you in the review queue. Items that need review are excluded from every count and total until you resolve them; rejected items never count unless you later assign them the right category (they then become corrected); duplicate orders (same merchant and order id as another email) never count. Amounts are stored in minor units per currency, and COP and USD are never added together or converted: every total and chart is per currency. Order ids are compared case-insensitively (`TM-1` and `tm-1` are the same order), within a run and across runs.

The share of emails decided by rules vs the LLM and the share in review are computed over all classified emails in the filter.

### Start, use and stop (Docker)

```bash
cp .env.example .env          # optional: fill in Llm__* for the full pipeline
docker compose up -d --build
```

Open http://localhost:8081, press **Run now**, and watch the progress in the header. When the run completes, every card refreshes and a short summary shows how many new emails were processed and how many went to review. Approve, correct or reject items on the **Review queue** page; approved and corrected items then enter the totals. A rejected item can still be fixed later in the **Rejected** tab: assign the right category (and values for purchases and statements) and it becomes corrected and counts.

Stop the app **without losing data**:

```bash
docker compose down
```

The database lives in the named volume `mailinsights-data`, which survives `docker compose down` and image rebuilds. `docker compose down -v` deletes it, so do not use `-v` unless you want to start over. The live database is never bind-mounted to a host (Windows) folder. Backups are Phase 7.

### Run locally (without Docker)

```bash
dotnet run --project src/MailInsights.Api        # http://localhost:5265; database in .local/mailinsights.db
cd dashboard && npm install && npm run dev       # http://localhost:5173, proxies /api to the API
```

### Dashboard

| Page | What it shows |
| --- | --- |
| Overview | Summary cards (emails, in review, rules vs LLM, purchase totals per currency, trusted counts per category), purchases over time (one chart per currency, per day for short ranges and per month otherwise), top merchants per currency, ads by sender, education by month, statements |
| Emails | Filterable, paged table: date, sender, subject, category, amount and currency, review status, classified at |
| Review queue | **Reprocess with model** for everything waiting. **Waiting for review**: confidence, reasons and extracted values; approve, correct (category and/or fields) or reject. **Rejected**: rejected items, where you can assign the right category (and values) to accept one as corrected |
| Runs | History with status, processed date range, processed/read, rules vs LLM, items to review, tokens, estimated cost, triggered by, trigger source, trace id (with a Copy button, to search in the Aspire dashboard) and error |

The filter bar (Today, Last 7 days, This month, All time or a custom range, plus category, sender address or domain, and currency) applies to every card and table and is kept in the URL, so a view can be bookmarked. COP is formatted with `es-CO` and no decimals, USD with `en-US`. Every email-derived value is rendered as plain text. Each chart has a "Show as table" view. The layout works on a phone.

Screenshots (placeholders):

- Overview: `docs/screenshots/overview.png`
- Review queue: `docs/screenshots/review-queue.png`
- Runs: `docs/screenshots/runs.png`

API types for the dashboard come from `dashboard/openapi.json`. After an API change, refresh both:

```bash
UPDATE_OPENAPI=1 dotnet test --filter OpenApiSnapshotTests
cd dashboard && npm run gen:api
```

### API

All endpoints are read-only except the run POSTs and `PATCH /api/review-queue/{emailId}`. Invalid input returns `400` ProblemDetails. The OpenAPI document is at `/openapi/v1.json`.

**Writes need the `X-MailInsights-Client` header** (any non-empty value; the dashboard sends it). Without it a POST or PATCH returns `403`. This stops another website from starting a run, and spending model tokens, with a hidden form posted to localhost. For example:

```bash
curl -X POST -H "X-MailInsights-Client: cli" http://localhost:8080/api/runs
```

Review decisions carry the item's `version` (from the queue). If the item changed since it was loaded (for example, a reprocess run updated it), the PATCH returns `409` and the dashboard asks you to reload, so a value you never saw is never accepted.

| Endpoint | Purpose |
| --- | --- |
| `POST /api/runs` | Start a run: `202` with its id, or `409` with the active run's id |
| `POST /api/runs/reprocess-review` | Reprocess the emails waiting for review with the model: `202`, `409` while a run is active, or `400` without a model |
| `GET /api/runs/{id}` | Status and live counters (read, processed, rules, LLM, in review, tokens, cost) |
| `GET /api/runs` | Run history, latest first |
| `GET /api/settings` | `{ "timeZone": "America/Bogota" }`: the zone the dashboard uses for Today, Last 7 days and This month |
| `GET /api/stats/summary` | Trusted counts per category, totals per currency, % rules vs LLM, % in review |
| `GET /api/stats/purchases-by-day`, `/purchases-by-month` | Trusted purchase totals per currency |
| `GET /api/stats/top-merchants?limit=10` | Top merchants within each currency |
| `GET /api/stats/education-by-month` | Count per month, plus count per sender |
| `GET /api/stats/ads-by-sender?limit=10` | Advertising emails per sender |
| `GET /api/stats/statements` | Trusted statements and alerts |
| `GET /api/emails` | Paged email list; adds `reviewStatus`, `page`, `pageSize` |
| `GET /api/review-queue` | Paged items waiting for review (`status=Pending`, default) or rejected ones (`status=Rejected`): metadata, reasons, extracted values; no body, no evidence |
| `PATCH /api/review-queue/{emailId}` | `{"action":"Approve"}`, `{"action":"Reject"}` or `{"action":"Correct","category":"Purchases","purchase":{"amount":45.99,"currency":"USD"}}`. A rejected email accepts only `Correct` (`409` otherwise) |

Common filters on every stats endpoint and the lists: `from`, `to` (dates between 2000-01-01 and 2100-12-31, inclusive, in `App:TimeZone`, default America/Bogota, applied to the received date), `category`, `sender` (an address, or a domain that also matches subdomains), `currency` (`COP` or `USD`).

**Health checks.** `GET /health` runs every check, `GET /health/live` only the process check, and `GET /health/ready` only the SQLite check. Each returns `200 ok` or `503 unhealthy`.

### Known limitations

- **No authentication.** This is a local personal app. The API and dashboard ports are published on `127.0.0.1` only; do not expose them beyond localhost. CORS allows only the dashboard origin (`Dashboard:Origin`).
- The mail source is the JSON dataset in `data/emails` (mounted read-only). A real mailbox is Phase 6.
- No backups yet (Phase 7).

## Observability (Phase 6a)

Every run is a trace: the run, each email, each pipeline step and each model call, with tokens, latency and errors. The API uses OpenTelemetry for traces, metrics and logs, and exports them over OTLP to the [Aspire dashboard](https://aspire.dev/dashboard/standalone/) in Docker. **Telemetry never contains email content.**

### What is traced

```
pipeline.run                     run.id, run.kind, run.trigger_source, run.triggered_by, emails.read, emails.processed, status
└─ email.process                 email.id, sender.domain, category, source (rules|llm), confidence, needs_review, review.reasons
   ├─ email.clean
   ├─ email.rules
   ├─ email.classify             only when the rules are unsure or the sender is suspicious
   │  └─ invoke_agent classifier Agent Framework span: gen_ai.agent.name, gen_ai.request.model, gen_ai.usage.*_tokens,
   │     └─ chat                 mailinsights.invocation.reason, mailinsights.prompt.version, run.id, email.id
   ├─ email.extract              only for Purchases / Financial
   │  └─ invoke_agent extractor  same tags, plus mailinsights.extraction.kind (purchase|statement)
   │     └─ chat
   ├─ email.validate
   └─ email.save
```

- A run is its own trace (it runs in the background after `POST /api/runs` has returned), with a **link** to that request's span.
- `run.id` and `run.triggered_by` are on **every** span of a run, HTTP calls to the model included. They are carried in-process (an AsyncLocal), deliberately **not** as OpenTelemetry Baggage, because baggage is sent as an HTTP header and would reach the model provider.
- Each model attempt is one `invoke_agent` span with a nested `chat` span (Agent Framework's own instrumentation, at agent level only, so there are no duplicate spans). A retried call shows two attempts.
- `mailinsights.invocation.reason` says why the model was called: `rules_unsure`, `suspicious_sender` or `extraction_required`. Emails the rules decide have no `email.classify` span and no model span.
- Failures set the span status to error with the exception **type** only; exception messages can echo model output or email text, so they are never exported.
- Every log written during a run carries the run's trace id. `GET /health*` requests are not traced.
- Each run saves its trace id (`TraceId`). The **Runs** page shows it with a **Copy** button: paste it into the search box on the Traces page of the Aspire dashboard.

### Metrics

| Metric | Type | Tags |
| --- | --- | --- |
| `mailinsights.emails.processed` | counter | `category`, `source` |
| `mailinsights.emails.review` | counter (once per reason) | `reason` |
| `mailinsights.llm.tokens` | counter | `agent` (classifier\|extractor), `direction` (input\|output), `invocation.reason` |
| `mailinsights.llm.cost` | counter (pricing.json currency) | `agent` |
| `mailinsights.email.duration` | histogram, ms | |
| `mailinsights.run.duration` | histogram, s | `status`, `run.kind` |

Plus ASP.NET Core and HttpClient metrics and Agent Framework's `gen_ai.client.*` metrics (meters `MailInsights.Agents` and `*Microsoft.Agents.AI`).

### Privacy rules

- Span names, tags, events, metric tags and logs hold ids, the sender **domain**, categories, sources, reasons, counts, durations and model names. Never a subject, a full sender address, a body, a snippet, evidence text or a model response. Tested by `TelemetryTests.Email_content_never_reaches_spans_metrics_or_logs` runs emails whose subject and body contain a unique marker (also in the model's answers, its evidence and an exception message) and asserts the marker appears in no span, metric or log.
- `run.triggered_by` is a pseudonymous id, never an email address. There is no authentication yet, so it is `App:LocalUserName` (default `local-user`; a value containing `@` is replaced by `local-user` with a startup warning). **When authentication is added, `TriggeredBy` must come from the authenticated user's object id claim, never from a client-supplied value.**
- `run.trigger_source` is `Dashboard` when the request has `X-MailInsights-Client: dashboard` (the dashboard sends it) and `Api` otherwise. This header is not authentication: any local caller can set it.
- **`Telemetry:EnableSensitiveData` must stay off with real email.** When on, Agent Framework writes the prompts and responses (email content, masked or not) into the model spans. It defaults to `false` and is honoured only when the environment is `Development` **and** the setting is explicitly `true`; in any other environment it is ignored. The API logs a warning at startup when it is on.

### Open the Aspire dashboard

```bash
docker compose up -d --build
docker compose logs aspire-dashboard
```

Open the `http://0.0.0.0:18888/login?t=...` link from the log as `http://localhost:18888/login?t=...` (the browser login stays on; the token changes every time the container starts). Press **Run now** in the app dashboard, then open **Traces** in the Aspire dashboard and search for the trace id from the Runs page. **Structured** shows the logs (each with its trace id) and **Metrics** the counters above.

Screenshot (placeholder): `docs/screenshots/aspire-trace.png`

- **In memory only.** The Aspire dashboard keeps telemetry in memory: everything disappears when its container stops or restarts. The UI is published on `127.0.0.1:18888` only; the OTLP port 18889 is reachable only from the compose network.
- **Export off.** Without `OTEL_EXPORTER_OTLP_ENDPOINT` (for example `dotnet run` locally) the API runs normally and logs one line at startup: "Telemetry export is off". Trace ids are still created, saved on runs and written in the logs.
- **Production.** To send the same telemetry to Application Insights, change only the exporter (e.g. `UseAzureMonitor()` from `Azure.Monitor.OpenTelemetry.AspNetCore` instead of `UseOtlpExporter()` in `src/MailInsights.Api/Telemetry/TelemetrySetup.cs`); spans, metrics and privacy rules stay the same.
- `OTEL_SERVICE_NAME` overrides the service name (default `mailinsights-api`).

## Run with Docker

Requires Docker with Compose v2. One `Dockerfile` builds a separate image per app; `data/`, `config/` and `evals/` are mounted at run time, never copied into an image. Containers run as a non-root user, and the email data and rules are mounted read-only. The database lives in the named volume `mailinsights-data`.

| Service | Image | What it does |
|---|---|---|
| `api` | `mail-insights-api` | Web API on http://localhost:8080 (localhost only), runs and SQLite in the `mailinsights-data` volume |
| `dashboard` | `mail-insights-dashboard` | Dashboard on http://localhost:8081 (nginx, proxies `/api` to `api`) |
| `evals` | `mail-insights-evals` | Runs once: rules report (`evals/rules-*.json`) by default; `evals`, `compare` and `pipeline` modes with a command |
| `mcp` | `mail-insights-mcp` | Read-only MCP mail server over stdio |
| `aspire-dashboard` | `mcr.microsoft.com/dotnet/aspire-dashboard:13.6.5` | Traces, metrics and logs on http://localhost:18888 (localhost only); receives OTLP on 18889 inside the compose network only |

Build all images:

```bash
docker compose --profile tools build
```

Start the app and check the API:

```bash
docker compose up -d --build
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

Stop everything (keeps the data volume):

```bash
docker compose down
```

The containers have no Docker `HEALTHCHECK` (the .NET runtime images do not include `curl`, and health check changes need confirmation). Compose restarts a container only if its process exits. nginx resolves the API per request, so the dashboard starts even before the API is ready.

## Roadmap

- [x] **Phase 0**: Scaffold
- [x] **Phase 1**: Dataset + MCP server
- [x] **Phase 2**: Cleaning + deterministic rules
- [x] **Phase 3**: Classifier and extractor agents with evidence verification
- [x] **Phase 4**: Evaluation suite, compare mode and quality gate
- [x] **Phase 5**: Manual runs, SQLite persistence, stats API and dashboard
- [ ] **Phase 6**: Observability + real mailbox
  - [x] **Phase 6a**: OpenTelemetry tracing, metrics and logs; Aspire dashboard; who triggered each run
  - [ ] **Phase 6b**: Real mailbox
- [ ] **Phase 7**: Backup and recovery for the SQLite database (dated backups outside Docker, retention, documented restore)
