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
```

Rules (trusted senders and weighted keywords) live in `config/rules.json`.

## Roadmap

- [x] **Phase 0**: Scaffold
- [x] **Phase 1**: Dataset + MCP server
- [x] **Phase 2**: Cleaning + deterministic rules
- [ ] **Phase 3**: Classifier and extractor agents
- [ ] **Phase 4**: Evals
- [ ] **Phase 5**: API + dashboard
- [ ] **Phase 6**: Observability + real mailbox
