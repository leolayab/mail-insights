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
evals/                  Eval cases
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

## Run with Docker

Requires Docker with Compose v2. One `Dockerfile` builds a separate image per app; `data/`, `config/` and `evals/` are mounted at run time, never copied into an image. Containers run as a non-root user, and the email data and rules are mounted read-only.

| Service | Image | What it does |
|---|---|---|
| `api` | `mail-insights-api` | Web API on http://localhost:8080 (`GET /health` -> `ok`) |
| `evals` | `mail-insights-evals` | Runs once: rules report, saved to `evals/rules-*.json` |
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
- [ ] **Phase 4**: Evals
- [ ] **Phase 5**: API + dashboard
- [ ] **Phase 6**: Observability + real mailbox
