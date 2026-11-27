# Phase 6c (next): MCP over real mailboxes and readiness health checks

Both items were deferred from Phase 6b by decision. They build on the `MailAccount` table and the
`MailInsights.Mail` project added in 6b.

## 1. MCP server over real mailboxes

Today the MCP server (stdio) reads only the Json demo dataset. To let it read connected mailboxes:

1. **Access to accounts and keys.** Mount the `mailinsights-data` volume **read-only** in the `mcp` service; read
   `MailAccount` rows and decrypt refresh tokens with the same Data Protection application name (`MailInsights`) and
   key ring, with automatic key generation **disabled** (only the API creates or rotates keys).
2. **Explicit opt-in.** A setting such as `Mcp:MailSource=Accounts` (default `Json`), set only on the `mcp` service.
   Without it nothing changes.
3. **Account selection.** New tool `list_accounts` (provider, masked address, enabled, status) and an optional
   `account_id` on `list_messages` / `get_message`. Registered in `MailServerSetup.AddMailServer`, each with an
   integration test (in-memory pipes, fake Gmail).
4. **Read-only for the database too.** MCP never writes the database (no refresh-token updates, no `ExpiredAt`); on an
   expired token it returns a clear tool error ("reconnect from the dashboard Settings"). Access tokens stay in its memory.
5. **Masking unchanged.** Tool output keeps going through `SensitiveDataMasker` and `UntrustedContent`; tests confirm
   Gmail content gets the same treatment.
6. **Privacy note in the README.** With MCP on real mail, the connected MCP client sends real email content to its
   model provider: a clear warning and a conscious opt-in.
7. **Tests.** Opt-in off means Json only; account selection; an expired token gives a tool error and no database write;
   the read-only mount is respected.

## 2. Readiness health checks (protected area: needs explicit confirmation before implementing)

Proposal, not implemented:

- **`mail-accounts`** (tag `ready`): Unhealthy only when there are enabled mailboxes and **none** of them is readable
  (all expired, disconnected or not configured). A single expired mailbox shows in Settings, not as a 503.
- **`model-provider`** (tag `ready`): registered only when `Llm` settings are configured; Healthy when the provider
  endpoint answers a lightweight request, cached for 5 minutes, no tokens spent. Rules-only setups stay Healthy.
- The `/health` contract is unchanged: `200 ok` / `503 unhealthy`, same writer. Note: `/health` runs every check, so it
  would also return 503 in those cases; if `/health` should stay process + database only, the checks are scoped to
  `/health/ready` instead.
- `HealthEndpointTests` gets cases for both checks.

Per CLAUDE.md, implementation starts only after an explicit "yes" when this phase begins.
