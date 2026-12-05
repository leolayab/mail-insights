# MailInsights

Reads a mailbox (read-only), classifies emails into **categories you define** (stored only in your database; the repo ships a fictional demo set: Advertising, Education, Purchases, Financial, Other) with a deterministic + agentic pipeline, extracts purchase and statement data, and shows a dashboard.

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
  MailInsights.Mcp      MCP server exposing read-only mail tools (Json dataset; connected mailboxes on opt-in)
  MailInsights.Mail     Mailbox providers (Strategy per provider): Gmail source, MIME parser, retries, OAuth and token encryption
  MailInsights.Data     EF Core + SQLite: AppDbContext, entities, migrations, result writer
  MailInsights.Api      Minimal API: runs (background processor), stats, review queue, health
  MailInsights.Evals    Evals runner
  MailInsights.Ops      Backup console: list, verify, restore (API stopped)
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

Rules, trusted senders and thresholds live in the database (see [Categories and rules](#categories-and-rules)). The evals and tests use the fictional demo set in `data/demo/demo-config.json`.

## Evaluation

The `evals` mode runs all 61 labeled emails through the real pipeline and grades the results with deterministic C# against `data/labels.json`. There is no LLM judge. Every run is saved with enough metadata to explain why results changed. Latest report: [evals/report-latest.md](evals/report-latest.md).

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
  - Run metadata: git commit and whether the work tree had uncommitted changes (in Docker, pass `GIT_COMMIT`), provider and model names, reasoning effort, the SHA-256 hash of each agent's instructions (the prompt version), hashes of the demo rules file (`data/demo/demo-config.json`) and `labels.json`, and the thresholds, prices and pipeline settings.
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

### Categories and rules

![Settings › Categories with the rules of a category (fictional demo set)](docs/screenshots/categories-rules.png)

**Code first, then the AI.** Every email goes through the deterministic rules first. Only when the rules are unsure (or the sender looks spoofed) does the classifier model decide, and only emails in a category whose extraction type is Purchase or Statement go to the extractor. Everything below is yours: it lives only in your database.

Categories are data in the SQLite database, not code. Each one has a name (unique ignoring case for every letter, so "École" and "école" are the same name), a **description** (what the AI reads to decide what belongs and what does not: 20 to 500 characters), a color, an order, active/archived, and an **extraction type** (`None`, `Purchase` or `Statement`) that decides whether the extractor runs. Nothing in the code depends on a category name.

- **Other** is the system category: the fallback. It cannot be renamed, archived or deleted (its description can be edited).
- **First start**: a new database has only Other. The dashboard asks you to **Start empty** or **Start from template** (Advertising, Education, Purchases, Financial with generic descriptions and no rules). Nothing is created until you choose. Runs are refused (`409`) until at least one active category besides Other exists.
- **Classifier**: the prompt is built at runtime from the active categories (id, name, description, in your order), and the JSON schema restricts `categoryId` to their ids. The answer is still checked in code: an unknown or inactive id becomes Other with review reason `UnknownCategory`, and so does a result whose category was archived or deleted while the run was in progress. The prompt version stored on every classification hashes the agent instructions **and** the category definitions, so evals and telemetry show when categories changed.
- **Rules (Settings › Categories › Rules)**: each rule belongs to one category: **sender domain** (and its subdomains, never a look-alike), **sender address**, **subject contains**, **body contains** (whole words) or **subject regex** (stopped after 100 ms; an invalid pattern is refused when you save it). Matching ignores case and accents. Each rule has a positive **weight**; an **exclusion** rule subtracts its weight from its category (for example "newsletter" lowers Purchases). Rules of archived categories and inactive rules do not count.
- **When rules decide**: every active category gets a score (its rules' weights, minus exclusions, never below 0). Confidence = score / max(total of all scores, **minimum evidence**). The best category wins only if its confidence is at least the **minimum confidence** (default 0.85) and at least the **minimum margin** (default 0.2) above the second; otherwise the AI decides. Change these in Settings › Thresholds. Minimum evidence (default 3) means one weak rule never decides alone.
- **Trusted senders (Settings › Trusted senders)**: a domain, the organization that owns it, and its kind (bank, store, education, other). A display name that looks like a trusted organization but comes from another domain is **suspicious**: it always goes to the AI and to the review queue. A category with Statement extraction is never decided by rules unless the sender is a trusted **bank**.
- **Matched rules** are stored as ids (`rule:42:SubjectContains:4:+2`, `trusted:3:bank`), never as values, and the rules are kept in memory between runs (refreshed after any change).
- **Test rules** (below; fictional demo set): the button in Settings › Categories runs the current rules over up to 50 emails of the latest run, read again from the mailbox (no AI call, nothing saved), and shows which emails rules would now decide and which changed since last time.

  ![Test rules over the latest run (fictional demo set)](docs/screenshots/test-rules.png)

- **Learn from review**: when you correct an email to another category, the review queue offers "Always classify sender `<domain>` as `<category>`?". The rule is created only if you accept; rules are never created automatically.
- **Fired counts and rules vs AI**: the rules table shows how often each rule fired in the last 30 days, and the share of each category's emails decided by rules vs the AI (`GET /api/rules/stats`).
- **Archive, don't delete**: an archived category keeps its history (classifications point to it by id, so renaming never breaks anything) but the AI and the reviewer can no longer choose it. A category without emails can be deleted (a soft delete that frees its name).
- **Upgrading from the fixed five categories**: the migration creates only Other and moves every existing classification to Other in the review queue, with the reasons `CategoryReset` and `CategoryReset:<old name>` as a hint. Extracted purchase and statement values are kept: correct an item into a category with that extraction type and the form starts from them. Filter the queue by reason to work through them, or create your categories and use **Reprocess with model**.

**Privacy**: your categories, rules and configuration exports live only in the database (the Docker volume) or in git-ignored files, never in the repository. The repository only contains the fictional demo set (`DemoCategories.cs` and `data/demo/demo-config.json`), which tests and evals seed into temporary databases, never into yours. Logs, spans and metrics name categories and rules by id only, never by name or value (`RulesPrivacyTests` runs a category named `PRIVACY-MARKER-CAT` and a rule `PRIVACY-MARKER-RULE` through every feature and checks that neither appears).

**Backup (Settings › Backup)**: **Download configuration** saves categories, rules, trusted senders and thresholds as one `*.mailinsights-config.json` file (`GET /api/config/export`). **Import** (`POST /api/config/import?mode=merge|replace`) validates the whole file first and applies it in one transaction, so a bad file changes nothing. *Merge* adds and updates (nothing is removed, names are never changed); *replace* makes the file your configuration (categories missing from it are archived when they have emails, deleted otherwise; rules and trusted senders are replaced). Categories and rules are matched by name and value, never by id, so the file moves between databases. The file is personal data: `*.mailinsights-config.json` is in `.gitignore`.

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
| Overview | Summary cards (emails, in review, rules vs LLM, purchase totals per currency, trusted counts per category in your colors), purchases over time (one chart per currency, per day for short ranges and per month otherwise), top merchants per currency, top senders and category over time (each with its own category picker), statements |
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
| `POST /api/runs` | Start a run over every enabled mailbox: `202` with its id, `409` with the active run's id, or `400` when no enabled mailbox can be read |
| `POST /api/runs/reprocess-review` | Reprocess the emails waiting for review with the model: `202`, `409` while a run is active, or `400` without a model |
| `GET /api/runs/{id}` | Status and live counters (read, processed, rules, LLM, in review, tokens, cost) |
| `GET /api/runs` | Run history, latest first |
| `GET /api/accounts` | Mailboxes (masked addresses only), providers that can be connected, `canRun` and `cannotRunReason` |
| `PATCH /api/accounts/{id}` | `{"enabled": false}`: include or skip a mailbox in the next runs |
| `POST /api/accounts/{id}/disconnect` | Revoke the mailbox's token at the provider and delete it locally (`400` for the demo mailbox) |
| `GET /api/accounts/gmail/connect` | Browser navigation: redirects to Google's consent page (read-only scope, state, PKCE) |
| `GET /api/accounts/gmail/callback` | OAuth redirect URI: checks state and scopes, stores the encrypted refresh token, redirects to `/settings` |
| `GET /api/settings` | `{ "timeZone": "America/Bogota" }`: the zone the dashboard uses for Today, Last 7 days and This month |
| `GET /api/stats/summary` | Trusted counts per category, totals per currency, % rules vs LLM, % in review |
| `GET /api/stats/purchases-by-day`, `/purchases-by-month` | Trusted purchase totals per currency |
| `GET /api/stats/top-merchants?categoryId=&limit=` | Merchants ranked within each currency (optional category; omit `limit` for every merchant) |
| `GET /api/stats/category-over-time?categoryId=` | Trusted emails of one category per month, plus count per sender |
| `GET /api/stats/top-senders?categoryId=&limit=` | Senders with the most trusted emails in one category (omit `limit` for every sender) |
| `GET /api/stats/statements` | Trusted statements and alerts (categories with Statement extraction) |
| `GET /api/emails` | Paged email list; adds `reviewStatus`, `page`, `pageSize` |
| `GET /api/review-queue` | Paged items waiting for review (`status=Pending`, default) or rejected ones (`status=Rejected`): metadata, reasons, extracted values; no body, no evidence. `reason=` keeps items with that exact reason (e.g. `CategoryReset:Purchases`) |
| `GET /api/review-queue/reasons` | Review reasons in the queue with their counts |
| `GET /api/categories` | Every category that is not deleted, in display order, with its classification count |
| `POST /api/categories`, `PUT /api/categories/{id}` | Create or update (name unique, description 20-500 characters, color `#rrggbb`, extraction type). Other cannot be renamed |
| `POST /api/categories/{id}/archive`, `/restore` | Archive keeps the history; Other cannot be archived (`409`) |
| `DELETE /api/categories/{id}` | Soft delete, only without classifications (`409` otherwise: archive it) |
| `PUT /api/categories/order` | `{"ids":[...]}` with every category id once |
| `GET`, `POST /api/categories/{id}/rules`; `PUT`, `DELETE /api/categories/{id}/rules/{ruleId}` | A category's rules: `{"type":"SubjectRegex","value":"^pedido \\d+$","weight":3,"isExclusion":false,"isActive":true,"note":null}`. Invalid regex or duplicate rule: `400` |
| `GET`, `POST /api/trusted-senders`; `PUT`, `DELETE /api/trusted-senders/{id}` | Trusted domains: `{"domain":"bank.example","organizationName":"Bank","kind":"Bank"}` |
| `GET`, `PUT /api/classification-settings` | `{"minConfidence":0.85,"minMargin":0.2,"minEvidence":3}` (0 < margin < confidence ≤ 1) |
| `POST /api/rules/preview` | The current rules over up to 50 emails of the latest completed run, read again (no model, no writes) |
| `GET /api/rules/stats` | Last 30 days: fired count per rule; rules vs LLM share per category |
| `GET /api/review-queue/{emailId}/rule-suggestion` | After a correction to another category: a sender-domain rule to offer (`204` when none) |
| `GET /api/config/export`, `POST /api/config/import?mode=` | Configuration backup (see Backup above) |
| `GET` / `POST /api/categories/setup` | First start: `{"mode":"Empty"}` or `{"mode":"Template"}`; `canRun` says whether runs can start |
| `PATCH /api/review-queue/{emailId}` | `{"action":"Approve"}`, `{"action":"Reject"}` or `{"action":"Correct","categoryId":4,"purchase":{"amount":45.99,"currency":"USD"}}` (an active category id; purchase fields need a category with Purchase extraction). A rejected email accepts only `Correct` (`409` otherwise) |

Common filters on every stats endpoint and the lists: `from`, `to` (dates between 2000-01-01 and 2100-12-31, inclusive, in `App:TimeZone`, default America/Bogota, applied to the received date), `categoryId`, `sender` (an address, or a domain that also matches subdomains), `currency` (`COP` or `USD`), `account` (a mailbox id from `GET /api/accounts`).

**Health checks.** `GET /health` runs every check except the dependency checks, `GET /health/live` only the process check, `GET /health/ready` only the SQLite check, and `GET /health/dependencies` only the dependency checks. Each returns `200 ok` or `503 unhealthy`.

- `mail-accounts` (dependencies): unhealthy only when there are enabled mailboxes and **none** of them can be read (all expired, disconnected or not configured). One expired mailbox shows in Settings, not as a 503. Reads the database only; no call to Google.
- `model-provider` (dependencies): healthy in rules-only mode (no `Llm` settings at all), unhealthy when the `Llm` settings are invalid or incomplete (for example model ids without a key; runs then stay rules-only, as before). Otherwise it looks up the classifier model at the provider (Claude: Models API; Azure OpenAI: list models), which spends no tokens; the answer is cached for 5 minutes.

The dependency checks are kept off `/health`, `/health/live` and `/health/ready` on purpose: an expired Gmail connection or a model outage never makes the API itself look down.

### Known limitations

- **No authentication.** This is a local personal app. The API and dashboard ports are published on `127.0.0.1` only; do not expose them beyond localhost. CORS allows only the dashboard origin (`Dashboard:Origin`).
- Mailboxes: the JSON demo dataset in `data/emails` (mounted read-only) and Gmail (read-only, see [Real Gmail](#real-gmail-phase-6b)). Outlook is not implemented yet; it would be one new provider class.
- No backups yet (Phase 7).

## Real Gmail (Phase 6b)

MailInsights can read your real Gmail **read-only** next to the demo dataset. Which mailboxes a run reads is chosen in the dashboard (**Settings**), not in configuration: Run now reads every enabled mailbox one after another (the demo mailbox first, then Gmail accounts), each from its own watermark. One mailbox failing (for example an expired connection) does not stop the others.

- **Scope:** `https://www.googleapis.com/auth/gmail.readonly` only. After consent the granted scopes are checked; if Google granted anything else, the token is revoked and discarded and Settings shows an error.
- **Calls:** only `users.messages.list`, `users.messages.get` (in batches of up to 50) and `users.getProfile`. Nothing that modifies, trashes, deletes, sends or labels mail exists in the code (a test fails if it appears).
- **What is read:** received mail only (`-in:spam -in:trash -in:drafts -in:sent -in:chats`). The first run of an account reads the last `Runs:GmailInitialSinceDays` days (30); later runs continue from the account's watermark minus a 10-minute overlap (already-saved emails are skipped by id). Each run reads at most `Runs:MaxEmailsPerAccount` emails per mailbox (default 20; override it in `.env`, 1 to 200). If more than 50,000 emails match since the starting point, that mailbox fails with a clear message (lower `Runs:GmailInitialSinceDays`) instead of skipping the oldest ones; its watermark does not move.
- **Bodies:** text/plain is preferred, text/html is the fallback; nested multipart, base64url and charsets (UTF-8, ISO-8859-1, Windows-1252) are handled. Attachments: file names only, never downloaded. Bodies are never stored or logged (only metadata and extracted values are saved, as with the demo data).
- **Tokens:** the refresh token is encrypted with ASP.NET Core Data Protection and stored in the `MailAccounts` table; the keys live in the data volume (`/data/keys`). Access tokens stay in memory. No endpoint returns a token or the full address (`l***@gmail.com` only). Note: on Linux the Data Protection key files themselves are not encrypted (the startup log says so); they protect the database file if it is copied on its own, not someone with access to the whole volume.
- **Rate limits:** 429 and 403 `rateLimitExceeded`/`userRateLimitExceeded` are retried with exponential backoff and jitter (whole calls and single batch items). Watch the `mailinsights.mail.requests` metric (tags `operation`, `outcome`).
- **Expired connection:** the run fails with `Gmail connection expired, reconnect from Settings`, that mailbox's watermark does not move, Settings shows **Expired** with a Reconnect button and a banner appears on every page.

### Google Cloud setup (once)

1. Open <https://console.cloud.google.com/> and create a project (for example `mailinsights-local`).
2. **APIs & Services > Library**: enable the **Gmail API**.
3. **APIs & Services > OAuth consent screen** (Google Auth Platform): user type **External**, publishing status **Testing**. Add your own Gmail address under **Test users**. Under **Data access** add only the scope `.../auth/gmail.readonly`.
4. **APIs & Services > Credentials > Create credentials > OAuth client ID**: application type **Web application**. Under **Authorized redirect URIs** add exactly:

   ```
   http://localhost:8081/api/accounts/gmail/callback
   ```

   It must match character for character (scheme, `localhost`, port `8081`, path, no trailing slash). It is the dashboard's public URL in docker-compose; nginx forwards `/api` to the API. Leave Authorized JavaScript origins empty.
5. Copy the client id and secret into your local `.env` (git-ignored; never commit them):

   ```
   GOOGLE_CLIENT_ID=1234567890-abc.apps.googleusercontent.com
   GOOGLE_CLIENT_SECRET=GOCSPX-...
   ```

6. Recreate the api container: `docker compose up -d --build api`.

**Testing status:** while the Google app is in Testing, Google expires refresh tokens after about **7 days**. The next run then fails with the reconnect message: open Settings and click **Reconnect**.

### Connect, switch and disconnect

- **Connect:** dashboard > **Settings** > **Connect Gmail** > choose your account > allow read-only access. You come back to Settings with the mailbox listed as Connected. Connecting the same address again updates it; another address adds a second Gmail mailbox.
- **Switch what is read:** Settings > **Disable** / **Enable** per mailbox. For example, disable the demo mailbox to read only Gmail, or disable Gmail for demos. Nothing in `.env` changes. Use the **Mailbox** filter on Overview and Emails to see one mailbox at a time.
- **Run now** is disabled (with the reason, e.g. "Connect Gmail in Settings") when no enabled mailbox can be read.
- **Disconnect:** Settings > **Disconnect** revokes the token at Google and deletes it locally; the mailbox stays listed (disabled) with its history. You can also remove access at <https://myaccount.google.com/permissions>.
- **Running without Docker** (`dotnet run` + Vite on 5173): the redirect URI is fixed to port 8081 by default. Either use Docker for connecting, or register `http://localhost:5173/api/accounts/gmail/callback` as a second redirect URI and set `Gmail__RedirectUri` to it.

### Privacy

- Portfolio screenshots and demos must use the **demo mailbox (Json)** only: disable Gmail first or filter by the demo mailbox.
- Real email data never goes into the repository: the database and keys live in the Docker volume (or `.local/` for `dotnet run`), both git-ignored. Telemetry carries counts, durations, provider and outcome for Gmail calls; never subjects, addresses, bodies, queries, tokens or the account email (a test checks it with a unique marker).
- The MCP server reads only the demo dataset unless you opt in (see [MCP over real mailboxes](#mcp-over-real-mailboxes-phase-6c)).

## MCP over real mailboxes (Phase 6c)

By default the MCP server reads only the demo dataset. With `Mcp__MailSource=Accounts` (in `.env`; set only on the `mcp` service) it reads the mailboxes connected in the dashboard **Settings** instead.

> **Privacy warning.** With `Accounts`, the MCP client you connect (Claude Code, Claude Desktop, ...) receives **real email content** and sends it to its own model provider. Card and account numbers are masked and bodies are wrapped as untrusted content, as for the demo data, but subjects, senders and the rest of the text are real. Turn it on only on purpose, and turn it off (`Json`) for demos and screenshots.

- **Read-only, everywhere.** The `mailinsights-data` volume is mounted **read-only** in the `mcp` container. The database is opened with `Mode=ReadOnly`, so it always sees the API's latest changes. **The API must be running**: on the read-only mount SQLite can open the database only while the API keeps it open, so with the API stopped the tools answer "The MailInsights API is not running: start it (`docker compose up -d api`)". The demo mode (`Json`) does not need the API. MCP never writes the database: no refresh-token updates, no "expired" marks. Data Protection key generation is **disabled** in MCP; only the API creates or rotates keys. Access tokens stay in MCP's memory.
- **Same keys, same client.** Refresh tokens are decrypted with the API's key ring (`/data/keys`, application name `MailInsights`). Refreshing them needs `GOOGLE_CLIENT_ID` / `GOOGLE_CLIENT_SECRET`, which compose passes to the `mcp` service from `.env`.
- **Tools.** `list_accounts` lists the mailboxes (id, provider, masked address, enabled, status). `list_messages` and `get_message` take an optional `account_id`. Without it, `list_messages` reads every enabled mailbox whose status is Ready (newest first across mailboxes), and `get_message` finds the mailbox from the email id. Gmail reads the last 30 days when `since` is not given.
- **Errors.** A disabled, disconnected or expired mailbox asked for by id gives a clear tool error. When Google rejects the refresh token, the tool answers `Gmail connection expired, reconnect from the dashboard Settings` and nothing is written; the next API run marks the mailbox Expired as usual.

## Observability (Phase 6a)

Every run is a trace: the run, each email, each pipeline step and each model call, with tokens, latency and errors. The API uses OpenTelemetry for traces, metrics and logs, and exports them over OTLP to the [Aspire dashboard](https://aspire.dev/dashboard/standalone/) in Docker. **Telemetry never contains email content.**

### What is traced

```
pipeline.run                     run.id, run.kind, run.trigger_source, run.triggered_by, emails.read, emails.processed, status
└─ email.process                 email.id, sender.domain, category.id, source (rules|llm), confidence, needs_review, review.reasons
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
| `mailinsights.emails.processed` | counter | `category.id`, `source` |
| `mailinsights.emails.review` | counter (once per reason) | `reason` |
| `mailinsights.llm.tokens` | counter | `agent` (classifier\|extractor), `direction` (input\|output), `invocation.reason` |
| `mailinsights.llm.cost` | counter (pricing.json currency) | `agent` |
| `mailinsights.email.duration` | histogram, ms | |
| `mailinsights.run.duration` | histogram, s | `status`, `run.kind` |
| `mailinsights.mail.requests` | counter (one per provider HTTP call, retries included) | `mail.provider`, `operation` (list\|get\|get_batch\|profile), `outcome` (success\|rate_limited\|not_found\|auth_expired\|error) |

Mailbox spans (source `MailInsights.Mail`): `mail.list` (tags `mail.provider`, `mail.page_count`, `mail.message_count`, `outcome`) and `mail.get_batch` (`mail.batch_size`, `mail.message_count`, `mail.format`, `outcome`). Counts and durations only. Google calls get no HTTP client span, because their URLs carry message ids and queries.

Plus ASP.NET Core and HttpClient metrics and Agent Framework's `gen_ai.client.*` metrics (meters `MailInsights.Agents` and `*Microsoft.Agents.AI`).

### Privacy rules

- Span names, tags, events, metric tags and logs hold ids, the sender **domain**, category ids (never category names), sources, reasons, counts, durations and model names. Never a subject, a full sender address, a body, a snippet, evidence text or a model response. Tested by `TelemetryTests.Email_content_never_reaches_spans_metrics_or_logs` runs emails whose subject and body contain a unique marker (also in the model's answers, its evidence and an exception message) and asserts the marker appears in no span, metric or log.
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
| `ops` | `mail-insights-ops` | Runs once: lists, verifies and restores backups (`tools` profile, see [Backups and restore](#backups-and-restore-phase-7)) |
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

To use the MCP server from a client through Docker, build the images first, then set the `mail` server in `.mcp.json` (the client must start it from the repo root). It reads `data/emails` mounted read-only; with `Mcp__MailSource=Accounts` in `.env` it reads the connected mailboxes instead (see [MCP over real mailboxes](#mcp-over-real-mailboxes-phase-6c)).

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

## Backups and restore (Phase 7)

The database lives in the `mailinsights-data` volume. Backups are zip files written **outside Docker**, to a host
folder, so they survive `docker compose down -v`, a deleted volume or a new machine. Details and decisions:
[docs/phase-7.md](docs/phase-7.md).

### Where backups go

| How you run it | Folder | Change it with |
|---|---|---|
| Docker | `C:\backups` on the host, mounted at `/backups` | `BACKUP_DIR` in `.env` (e.g. `BACKUP_DIR=D:/MailInsights/backups`) |
| `dotnet run` | `C:\backups` on Windows, `.local/backups` elsewhere | `Backup__Path` (environment variable or user secrets) |

Docker Desktop creates the folder if it is missing. On Linux there is no `C:` drive: set `BACKUP_DIR=./backups`
(git-ignored) and make it writable by the container user (`sudo chown 1654 ./backups`).

File names are the local time (`App:TimeZone`) the backup ran, so they sort by date:

```
mailinsights-backup-2026-12-04_14-35-12.zip               Back up now
mailinsights-backup-2026-12-04_14-35-12-2.zip             a second one in the same second
mailinsights-backup-2026-12-05_09-02-41-premigration.zip  taken automatically before a database migration
```

### Back up now

Open **Runs › Backup runs** and press **Back up now** (`POST /api/backups`). It is disabled while a run is active,
and **Run now** waits while a backup is in progress, so a backup never captures half a run. The tab shows the last
backup, its row counts and every backup in the folder.

Each zip holds:

- `mailinsights.db`: a consistent `VACUUM INTO` snapshot (never a raw copy of a live file);
- `keys/*.xml`: the Data Protection keys that decrypt the stored mailbox addresses;
- `manifest.json`: time, kind, app commit, last migration, row counts, integrity check and SHA-256 of every file.

**Mailbox connections are never in a backup.** The Gmail refresh token is removed from the copy (and its bytes
wiped), so a backup file cannot read your mail. After a restore you reconnect each mailbox in Settings.

Every backup is verified before it gets its final name. Then backups older than `Backup__RetentionDays` (default 7)
are deleted; the newest one is always kept, and files that are not MailInsights backups are never touched.

Before applying a database migration at startup, the API takes a `-premigration` backup. If it fails, nothing is
migrated and the API does not start (the error explains why; `Backup__PreMigration=false` skips it).

### Restore

Restore is a command, not a button, and runs only while the API is stopped (it checks `/health/live` and refuses if
the API answers):

```bash
docker compose stop api
```

```bash
docker compose run --rm ops list
```

```bash
docker compose run --rm ops verify mailinsights-backup-2026-12-04_14-35-12.zip
```

```bash
docker compose run --rm ops restore mailinsights-backup-2026-12-04_14-35-12.zip
```

```bash
docker compose start api
```

`restore` verifies the backup first (checksums, integrity, and a migration this version knows: older backups are
migrated at the next start, newer ones are refused). The current database is moved to
`/data/pre-restore-<time>/`, never deleted, so a restore can be undone. Missing keys are added; existing keys are
never replaced. Then open **Settings** (it is red: no mailbox connected) and reconnect Gmail. The same address finds
the same account, so its emails and watermark are kept and nothing is read twice.

Without Docker, stop the API first, then point `ops` at the same files the local API uses (its defaults are the Docker
paths). From the repo root, in PowerShell:

```powershell
$env:Database__Path = ".local/mailinsights.db"; $env:Backup__Path = "C:\backups"; $env:MAILINSIGHTS_API_URL = "http://localhost:5265"
```

```bash
dotnet run --project src/MailInsights.Ops -- restore mailinsights-backup-2026-12-04_14-35-12.zip
```

Keys go to `keys` next to the database unless `DataProtection__KeysPath` is set (use the same value as the API).

Exit codes: `0` success, `1` failure (the message says whether the database was replaced; problems found before the
swap, such as a bad checksum or an unwritable key folder, change nothing), `2` wrong arguments.

### Restore drill

Do this once on a fresh setup to prove backups work (Docker Desktop, PowerShell):

1. Note the numbers on the dashboard Overview, then **Runs › Backup runs › Back up now**.
2. Delete everything, including the data volume: `docker compose down`, then `docker volume rm mailinsights-data`.
3. Start again with an empty database: `docker compose up -d`, then `docker compose stop api`. (Build the `ops`
   image once first if needed: `docker compose --profile tools build ops`.)
4. Restore the backup: `docker compose run --rm ops restore <file name>`.
5. `docker compose start api`, open http://localhost:8081: the numbers match step 1 and Settings is red.
6. Reconnect Gmail in Settings: still one Gmail account. Run once: no email is stored twice.

## Roadmap

- [x] **Phase 0**: Scaffold
- [x] **Phase 1**: Dataset + MCP server
- [x] **Phase 2**: Cleaning + deterministic rules
- [x] **Phase 3**: Classifier and extractor agents with evidence verification
- [x] **Phase 4**: Evaluation suite, compare mode and quality gate
- [x] **Phase 5**: Manual runs, SQLite persistence, stats API and dashboard
- [x] **Phase 6**: Observability + real mailbox
  - [x] **Phase 6a**: OpenTelemetry tracing, metrics and logs; Aspire dashboard; who triggered each run
  - [x] **Phase 6b**: Read-only Gmail with OAuth, several mailboxes per run, Settings page
  - [x] **Phase 6c**: MCP over real mailboxes (opt-in, read-only) and dependency health checks on `/health/dependencies` (see [docs/phase-6c.md](docs/phase-6c.md))
- [x] **User-defined categories and per-category rules** stored only in the database, with rule preview, learning from review and configuration export/import
- [x] **Phase 7**: Manual backups (Runs › Backup runs, dated files outside Docker, 7-day retention, pre-migration backup) and a tested restore (see [Backups and restore](#backups-and-restore-phase-7) and [docs/phase-7.md](docs/phase-7.md))

### Follow-ups (not implemented)

- **Reclassify history after changes**: changing categories or rules only affects new runs (and "Reprocess with model" for items still in review). Emails already accepted keep their category.
- **Multi-user support and authentication** for the settings screens (the API is reachable on localhost only and has no login).
