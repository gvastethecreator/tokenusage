# Provider support and data sources

TokenUsage separates observed local usage, account readings, and quota.
Missing data stays missing; the app does not create sample activity.

The [provider catalog](../src/TokenUsage.Providers/Catalog/ProviderModuleCatalog.cs)
lists the thirteen tools TokenUsage reads. Each one has a bounded local reader.
A provider without a working reader is not listed.

## Compatibility review

On 2026-11-14, local version commands reported Codex CLI `0.167.0`, Claude Code
`2.1.325`, ZCode app CLI `3.11.2-25` / runtime `0.16.5`, and VS Code `1.146.0`
on Windows x64. The installed OpenCode launcher last failed on November 9 because
its Bun package mapping was broken; that failure was not retried.
These checks did not query accounts or provider data.

The official Codex account-limit schema is identical in releases
[`0.165.0`](https://github.com/openai/codex/blob/rust-v0.165.0/codex-rs/app-server-protocol/schema/json/v2/GetAccountRateLimitsResponse.json)
and [`0.169.0`](https://github.com/openai/codex/blob/rust-v0.169.0/codex-rs/app-server-protocol/schema/json/v2/GetAccountRateLimitsResponse.json).
The account-usage schema and local `TokenCountEvent` structures also remain
unchanged from `0.167.2`, and the state index remains `state_5.sqlite`.
The [Claude status line documentation](https://code.claude.com/docs/en/statusline)
still specifies independently absent `rate_limits.five_hour` and
`rate_limits.seven_day` windows. The
[VS Code serializer at the installed commit](https://github.com/microsoft/vscode/blob/69047191fc427f2f92828279aae1d90d8eeda7ab/src/vs/workbench/contrib/chat/common/model/chatSessionOperationLog.ts)
matches the `1.146.0` source checked on November 12. Its change to when it writes
`lastCallCompletionTokens` affects a field this reader does not use; the admitted
token, credit, and per-model fields remain unchanged. These are source and documentation
checks, not real-total comparisons or installed-package proof.
No provider changed support stage during this review. Private-format limits for
Cursor, ZCode, Antigravity, and Amp remain open.
Codex windows use their reported duration. Seven-day windows keep the Weekly
label; other windows of at least one day show their length in days.

On 2026-11-17, the release review covered
[Claude Code 2.1.326](https://github.com/anthropics/claude-code/releases/tag/v2.1.326),
[Goose 1.59.2](https://github.com/aaif-goose/goose/compare/v1.59.1...v1.59.2),
[OpenCode 1.19.6](https://github.com/anomalyco/opencode/compare/v1.19.5...v1.19.6),
and [Hermes 0.23.2](https://github.com/NousResearch/hermes-agent/compare/v0.23.1...v0.23.2).
Claude's release notes describe session recovery and usage UI fixes without
announcing changes to the fields TokenUsage reads. The Goose session manager
matches 1.59.1 byte for byte. OpenCode 1.19.6 limits images sent to the model
and offers a separate upgrade to 2.0. The 2.0 storage format remains unverified.
Hermes changes database write coordination and adds prompt cache metadata.
This release review did not use live accounts or compare real usage totals.

On 2026-11-18, the published [Codex 0.170.0](https://github.com/openai/codex/releases/tag/rust-v0.170.0)
account, usage and rate-limit schemas matched 0.169.0. The
[Claude Code 2.1.327 notes](https://github.com/anthropics/claude-code/releases/tag/v2.1.327)
add billing-group attribution without documenting a change to the numeric fields
TokenUsage reads. [Goose 1.60.1](https://github.com/aaif-goose/goose/compare/v1.59.2...v1.60.1)
widens upstream token counters to 64 bits. The SQLite reader already reads
64-bit integers. The chat serializer and chat model in
[VS Code 1.147.0](https://code.visualstudio.com/updates/v1_147) match 1.146.0.
These checks used published source and release notes.

On 2026-11-19, the [Claude Code 2.1.328 notes](https://github.com/anthropics/claude-code/releases/tag/v2.1.328)
describe token count corrections in the spinner and subagent display. The
notes do not describe a change to the transcript fields TokenUsage reads.
[Xum 0.32.3](https://github.com/coder/xum/releases/tag/v0.32.3) adds GPT-6.2 model
routes and prices. The [session usage writer](https://github.com/coder/xum/blob/v0.32.3/src/node/services/sessionUsageService.ts)
matches 0.32.2, and TokenUsage uses the aggregate cost reported by Xum.
This review did not compare live accounts or real usage totals.

[ZCode 3.18.2](https://github.com/zai-org/ZCode/releases/tag/v3.18.2) removes
its 30-day automatic usage cleanup. The
[`model_usage` table definition](https://github.com/zai-org/ZCode/blob/v3.18.2/apps/zcode-cli/packages/adapters/src/storage/session-store/schema.baseline.sql)
matches 3.17.2. TokenUsage still bounds the date range, rows, and database size.
[Antigravity](https://antigravity.google/blog/gemini-4-neon-in-google-antigravity/)
can pair Neon and Hydrogen in one session. TokenUsage prices the model named
in each readable generation. The new Orchestrator mode has no live validation.

On 2026-11-20, [Codex 0.171.0](https://github.com/openai/codex/releases/tag/rust-v0.171.0)
added an optional reason to the account notification. The numeric account,
rate-limit, and token count contracts reviewed match 0.170.0. The
[rollout policy](https://github.com/openai/codex/blob/rust-v0.171.0/codex-rs/rollout/src/policy.rs)
keeps thread settings. TokenUsage uses a nonstandard setting from the same
thread to withhold a Standard estimate when the turn tier is missing.

[Hermes 0.23.3](https://github.com/NousResearch/hermes-agent/releases/tag/v0.23.3)
moves SQLite code behind a persistence interface. The
[`sessions` and `session_model_usage` definitions](https://github.com/NousResearch/hermes-agent/blob/v0.23.3/persistence/sqlite/_schema_ddl.py)
match 0.23.2. The Goose 1.60.2 and Xum 0.32.4 usage writers match their previous
releases. Claude Code 2.1.329 describes corrections to the usage credits
display. These checks used published source and release notes.

On 2026-12-23, published source and release notes were compared with the
versions reviewed before. No reader needed a change:

- [Codex 0.180.0](https://github.com/openai/codex/releases/tag/rust-v0.180.0): the
  account usage schema and stored token counts match 0.175.0. The rate-limit
  schema adds plan types, which TokenUsage now labels with the names Codex uses.
- [Claude Code 2.1.357](https://github.com/anthropics/claude-code/releases/tag/v2.1.357):
  2.1.354 fixes double counting in its own `/usage` view. TokenUsage already
  counts each message ID once.
- [OpenCode 2.6.7](https://github.com/anomalyco/opencode/releases/tag/v2.6.7): the
  session changes only add tables that TokenUsage does not read.
- [Hermes 1.0.8](https://github.com/NousResearch/hermes-agent/releases/tag/v1.0.8):
  the usage tables match 1.0.0.
- [Goose 1.64.0](https://github.com/aaif-goose/goose/releases/tag/v1.64.0) and
  [Xum 0.32.5](https://github.com/coder/xum/releases/tag/v0.32.5): the stored usage
  fields are unchanged.
- [ZCode 4.0.0](https://github.com/zai-org/ZCode/releases/tag/v4.0.0): the schema
  changes do not touch the token, usage, cost, or model columns.

This review did not compare real usage totals for these versions.

## Local readers

| Provider | Source | Cost and coverage | Quota |
|---|---|---|---|
| Codex | Official local `app-server` and bounded session logs | Reported or estimated; account-day totals remain separate | Official account limits for a suitable ChatGPT account |
| Claude | Claude Code project logs | Reported or estimated; excludes sessions that were not saved | Opt-in account usage; private endpoint used by Claude Code |
| Devin | Read-only numeric JSON projection from the CLI/Desktop `sessions.db` | Per-request tokens; local records carry no USD price, and credits/ACU are not USD | No common source |
| Cursor (Grok Build desktop) | Read-only numeric projection from `state.vscdb` | Per-turn counters when present; context estimate otherwise | Unavailable through this local source |
| GitHub Copilot | VS Code chat session snapshots and operation logs | Partial tokens and recorded credits before plan allowances | Experimental monthly quota from GitHub's Copilot user endpoint, signed in through the GitHub CLI |
| Grok Build CLI | Unified log and session usage snapshots | Reported or estimated; source precedence prevents double counting | Experimental quota from `grok usage --json` |
| OpenCode | Read-only `opencode.db` and legacy JSON storage | Reported cost when present, estimated otherwise | No common source across providers and plans |
| ZCode | Read-only `model_usage` table | Per-request counters and estimated API cost | Blocked without an approved interface |
| Antigravity | Read-only generation metadata in local databases | Experimental, partial tokens and estimated cost | Experimental model-group quota from `agy usage --json` |
| Amp | `ledger.jsonl` | Partial tokens; credits are not USD | No stable public source |
| Mux / Xum | `session-usage.json` | Tokens and reported aggregate cost by model | No common source |
| Goose | Read-only numeric query of `sessions.db` | Cumulative session tokens; estimated cost when priced | No common source |
| Hermes | `state.db` in `.hermes` or a profile | Per-model usage plus remaining session totals; reported or estimated cost | No common source |

Local coverage excludes activity that the source never recorded. Unknown models
stay unpriced. API-rate estimates are not subscription invoices. See
[pricing evidence](PRICING.md) and [storage and retention](USAGE-STORAGE.md).

## Codex

Local detail reads both JSONL rollouts and Zstandard-compressed
rollouts. Both representations share the same usage identity and the
35-day reconciliation window. An incomplete compressed read remains partial.

Each readable code-swap profile shows its own quotas; hide one in
Advanced › Dashboard layout. Without profiles, TokenUsage reads the active xswap
profile when it can verify it. If no managed profile is usable, it reads the standard Codex profile.
Each account shows its available windows, plan,
reset times, active state, and reading status. Percentages are never added across
accounts. Failed updates retain the last reading and its observation time.

Discovery requires the installed `xswap list --json` schema version 1 and respects
`XSWAP_HOME`. TokenUsage verifies the effective `home`, account identity, and email
before accepting quota data. Ambiguous or changed identities block that reading.
Discovery is checked again after the query. Codex `0.169.0` adds an optional
ChatGPT `userId` to [account/read](https://github.com/openai/codex/blob/rust-v0.169.0/codex-rs/app-server-protocol/schema/json/v2/GetAccountResponse.json); TokenUsage does not admit that identifier or
use it to bind a profile. Code-swap remains responsible for login and switching.

Local tokens, costs, and conversations keep their existing accounting. Extra
profiles add quota observations only. The CLI JSON contract still has one Codex
entry for the active account. Hiding an account in Advanced › Dashboard layout
stops its queries and retains its data. After first activation, the previous
global Codex quota history remains available as history without an identified
account; it does not resume writing if code-swap is missing or every account is
hidden.

The official local `app-server` handles login and renewal. TokenUsage uses
`account/read` with `refreshToken: false`, `account/rateLimits/read`, and
`account/usage/read`. It keeps only the admitted account type, plan, auth status,
limits, and numeric usage. It does not retain email, account identifiers,
tokens, raw responses, or `codexHome`. The quota path does not open `auth.json`;
only the settings identity line below reads its email claim.

Optional local detail comes from `CODEX_HOME/sessions` and `archived_sessions`.
The `state_5.sqlite` index is merged with those folders so index lag does not
hide a new session. Multiple accounts need separate `CODEX_HOME` instances and
processes. A compatible Codex binary is required. API-key, Bedrock, local, or
unknown auth modes do not imply ChatGPT subscription quota. TokenUsage never
consumes a reset credit.

Limits can include primary and secondary windows, named additional pools,
resets, plan, and available spending controls. The `base_model_inference` pool
is shown as `GPT reserve`. Account-day totals have no proved matching local
scope or timezone, so they are not added to local model totals.

## Claude

The local reader uses `%USERPROFILE%\.claude\projects`, or the equivalent under
`CLAUDE_CONFIG_DIR`. It projects tokens, model, message timestamp, and recorded
cost when present. It omits prompt and response content. Sessions that were not saved
are outside coverage. Large files are streamed in batches of up to 64 MiB per
file and 256 MiB per iteration, rotating between files. Checkpoints retain
hashed identities, offsets, fingerprints, and numeric streaming merge state;
they advance only after database persistence. Incomplete trailing lines resume
when writing continues. File replacement or truncation resets only that cursor.

Settings → Advanced offers a recovery preview, progress, and cancellation.
Recovery scans all available files, including those outside the normal 35-day
window, and respects 400-day detail retention, retired totals, and tombstones.
A repeat with unchanged sources adds no consumption. Excluded records are reported
by reason. Existing recorded prices are preserved; an ambiguous price change does
not silently revalue stored usage.

Quota is opt-in through Settings.
The versioned TokenUsage consent is independent of `statusLine`; a Ghostex or
other wrapper can remain in place. Only a direct, recognizable TokenUsage
registration migrates automatically. Turning limits off stops OAuth reads and
status line persistence while preserving forwarding. The legacy
`tokenusage claude install-statusline|uninstall-statusline` commands remain available.
With that opt-in, TokenUsage reads the current Claude Code access token from
`.credentials.json` in memory and calls `https://api.anthropic.com/api/oauth/usage`.
This is a private endpoint used by Claude Code, not a documented public API.
The response's named `limits` array supplies consumed percentages and reset
times for the five-hour session, weekly all-model allowance, and model or
surface scopes such as Fable. Inactive limits still appear, including 0% use.
Opaque legacy fields and status line percentages do not replace those limits.

The Windows app and `tokenusage limits claude` share the provider snapshot
cache. Normal background refresh runs every five minutes. Refresh, also during
startup, and Fix issues force a request, at most one every 30 seconds. A throttled response
delays the next request until its `Retry-After` time, or five minutes when the
server gives none. Failed refreshes keep the last reading with a warning. Readings older
than ten minutes are marked stale. Claude Code owns sign-in renewal; expired
credentials require running `/usage` in Claude Code, then refreshing TokenUsage.
If Claude cannot renew its session, run `/login` in Claude Code. A local
`claude auth status` result alone does not prove that the access token is valid.
TokenUsage shows the refresh failure reason and distinguishes throttling from
sign-in failures. TokenUsage does not copy or write
tokens, use refresh tokens, or send model prompts. Each successful refresh
replaces the reading with the currently signed-in Claude account. Multiple
Claude accounts are not tracked separately.

The existing status line command still forwards stdin to the user's previous
command, stored in `tokenusage-statusline.json` next to `settings.json`, with a
five-second execution limit and an inherited recursion guard. Nonzero exit codes
remain failures. The numeric sidecar requires the same consent as OAuth reads.
Turning off limits in Settings clears quota caches and stops account requests
without changing the command. `CLAUDE_CONFIG_DIR` applies to both settings
and the credential file. Token reads and responses are limited to 64 KiB, and
requests have a 15-second timeout with redirects disabled.

Each readable claude-swap profile also shows its own quotas; hide one in
Advanced › Dashboard layout. Discovery runs `cswap list --json` (schema 1) from `PATH` or
`%USERPROFILE%\.local\bin`. TokenUsage reads the usage that claude-swap already
cached for each profile. It sends no request of its own and does not open profile
credentials. Missing usage falls back to claude-swap's last good reading and its
observation time. Identity is the email plus organization ID. A changed identity
blocks that reading. A saved reading remains labeled as such if claude-swap
cannot refresh it, and a window with a passed reset stays hidden in that state.
With no saved selection, the active managed profile is used when its quota is
readable and Claude limits are enabled. With no usable managed profile, the
standard Claude Code sign-in is used. Profiles share `~/.claude/projects`, so
local tokens and costs stay on the single Claude entry.

## Cursor (Grok Build desktop)

Cursor became the Grok Build desktop app on November 30, 2026. TokenUsage
uses `cursor` for the desktop and `grok` for the terminal in storage and the
CLI. Both identities keep their existing history.
[Grok Build announcement](https://grok.com/news/cursor-is-now-grok-build)

The reader opens `state.vscdb` read-only and selects a fixed scalar projection
from `cursorDiskKV`: `composerData:` and `bubbleId:` metadata only. It does not
return full JSON values, prompts, responses, paths, commands, transcript,
credentials, or unhashed IDs. Other tables, search databases, AI Code Tracking,
private dashboard routes, RPCs, cookies, and credential stores are excluded.
The one exception is the settings identity line below, which reads
`cursorAuth/cachedEmail` from `ItemTable`.

On December 1, a read-only check of the Windows x64 desktop app, version
`3.32.24`, found the database at the existing Cursor path. The current reader
returned `NoData`. The database had composer metadata and no `bubbleId:` rows
in the checked file. The search database indexes conversations and has no
dedicated usage columns. Desktop usage on the new version remains unverified.

Per-turn counters take precedence over conversation context estimates. The
fallback `estimatedTokens` value describes current context, not cumulative
billed usage. Auto and unknown models remain unpriced. Host-specific rates are
used only when the pricing catalog identifies them. Local coverage excludes
Tab, cloud agents, account quota, and billing.

The [Enterprise Admin API](https://docs.grok.com/build/agents-window/account/teams/admin-api#get-usage-events-data)
can provide hourly team usage, model tokens, and charged cents. It requires
an Enterprise admin key. A future opt-in reader would keep these billed
totals separate from the local session estimates. The [Grok Build SDK](https://docs.grok.com/build/agents-window/sdk/typescript)
can report token usage for its own runs. Local billed usage is being rolled
out by account. [Team analytics CSV exports](https://docs.grok.com/build/agents-window/account/teams/analytics)
cover dashboard charts. The [personal dashboard](https://docs.grok.com/build/agents-window/help/models-and-usage/usage-limits)
shows plan usage and resets. None of these sources is connected in TokenUsage.

Optional session links require consent. Their opaque identities distinguish
the same composer fragment in different databases. Parent and workspace
inference remain blocked; a session link does not turn a context estimate into
a request. Already-scanned rows require explicit backfill to gain links.
Revoking desktop links keeps Codex links and numeric totals.

## GitHub Copilot

The active local reader supports VS Code, Insiders, and VSCodium. It reads
`User\workspaceStorage\<hash>\chatSessions\` and
`User\globalStorage\emptyWindowChatSessions\`, including `.json` snapshots
and `.jsonl` operation logs. Linked directories are excluded. It projects only
the approved request IDs, times, model IDs, counters, and credits; message text,
tool data, workspace descriptors, extension storage, and logs are not admitted.
Raw files are never copied into usage storage.

Output tokens and credits are measured. Input is a lower bound unless the
request supplies per-model totals. One recorded AI credit is valued at $0.01
before the plan allowance; that is not the net account charge. The
[VS Code source gate](source-gates/COPILOT-VSCODE.md) defines the allowlist,
format limits, and privacy boundary.

**Copilot account quota.** The user approved this source on December 8, 2026.
TokenUsage reads the GitHub CLI sign-in with `gh auth token --hostname
github.com` for each request and keeps it in memory only. It sends one `GET`
to `https://api.github.com/copilot_internal/user`, the endpoint Copilot
editors read, at most every 30 seconds. Premium requests, chat, and completions
become monthly windows from `quota_snapshots`; unlimited pools and pools with no
allowance are left out. Free plans without snapshots use `monthly_quotas` and
`limited_user_quotas`. The reset comes from `quota_reset_date_utc`. A missing
or signed-out GitHub CLI means not configured; a 403 or 404 means the account
has no Copilot plan. This reader lives apart from the local VS Code reader,
which stays free of network and credential access. The endpoint is private and
can change without notice.

Copilot cloud sandbox compute has its own billing meter. GitHub started
billing for that compute on November 23, 2026. The TokenUsage cost estimate
covers the AI credits recorded in local VS Code sessions.
[GitHub billing announcement](https://github.blog/changelog/2026-10-28-work-from-anywhere-with-a-new-connected-copilot-cloud-experience/)

Copilot CLI telemetry remains blocked: its exporter mixes metrics with other
signals and identity. It requires a documented metrics-only export that filters
content and identity before writing. Apart from the quota request above,
TokenUsage never borrows editor authentication. It reads `hosts.yml` only for
the settings identity line below.

## Signed-in account in settings

Options › Providers shows the account each tool is signed in with, masked until
the user clicks it. It is read when the page opens or refreshes, kept only in
memory, and never written to a snapshot, log, alert, or settings file. Token
values read along the way are dropped at once.

| Tool | Source | Field |
| --- | --- | --- |
| Claude | `CLAUDE_CONFIG_DIR/.claude.json`, else `~/.claude.json` | `oauthAccount.emailAddress` |
| Codex | `CODEX_HOME/auth.json` | `email` claim of `tokens.id_token` |
| Copilot | `GH_CONFIG_DIR/hosts.yml`, else `%APPDATA%\GitHub CLI\hosts.yml` | `github.com` `user` |
| Grok | `GROK_HOME/auth.json` | `email` of the `https://auth.x.ai` entry |
| Cursor | `state.vscdb` `ItemTable` | `cursorAuth/cachedEmail` |

claude-swap and code-swap accounts show the email their switcher lists.

## Other local sources

**Devin** (experimental) reads `%APPDATA%\devin\cli\sessions.db` in read-only
mode. The reader combines accounts in that file without assigning usage to
individual accounts. It checks up to 500,000 nodes, including non-assistant
messages, in one refresh, and marks a truncated scan partial. A checkpoint keeps
the last row read and the numeric requests found, so later refreshes read only
new rows and the rows that were unfinished or unreadable before. The reader accepts databases up to 64 GB; the previous 1 GB
limit stopped updates for active users. The SQL query projects only
request/message IDs, timestamps, model names, completion state, and token counters.
Message text, tool calls, workspace paths, prompts, credentials, and session
metadata are not selected. Devin copies the same assistant request across
conversation branches; TokenUsage counts one copy by request or message ID,
and a conflicting copy makes the scan partial. Rows without final input/output
counters are treated as unfinished generations. Input excludes cache-read
and cache-creation tokens when `context_input_tokens` confirms that split.
Missing cache counters are unavailable, not measured zeros;
a missing or conflicting context total makes the row malformed. Reasoning
tokens are not exposed by the checked format. Devin credits and
ACU are not converted to USD. The reader accepts `schema_compat_version` 0
and reports a missing or newer compatibility version as an unsupported schema.
Hidden sessions still count because hiding is not deletion. The December 17,
2026 check used Devin CLI `3000.17.20` on Windows x64 with a copy of a real
local database; only numeric totals were compared.

**Grok Build (terminal)** reads `GROK_HOME/logs/unified.jsonl` first and session
`updates.jsonl` snapshots when needed. A summary is optional if the snapshot
already provides model and time. Reported cost takes precedence over estimates.
Build logs and xAI API credits are not Grok Bot usage or quota.
The December 1 Windows check recovered 18 historical snapshots from the
installed CLI `1.0.70`. The [Terminal UI 2.0](https://docs.grok.com/build/whats-new)
can resume earlier sessions. Compatibility with new 2.0 usage records
requires a separate Windows check.
The [2.0.6 release](https://grok.com/product/build/changelog) adds
`--output-format stream-json` for headless runs. It streams events from the
invocation, including workflow output. The local reader uses a bounded
numeric projection from persisted files.

**Grok account quota.** The Grok CLI stopped writing billing rows to
`GROK_HOME/logs/unified.jsonl` in August 2026. On December 5, 2026, the
Windows x64 CLI `2.0.13` printed the plan's usage limit with
`grok usage --json`: `status`, `plan`, `period` (`weekly` or `monthly`),
`usedPercent`, `resetsAt`, `payAsYouGo.mode` and `usedCents`, and
`partialFailure`. The help text says the plan limit needs Grok's background
service. The output has no prepaid balance.
[CLI reference](https://docs.grok.com/build/cli/reference)

TokenUsage runs `GROK_HOME\bin\grok.exe usage --json` without a shell or
input, with bounded output and a 30-second limit. A run that times out is
killed. The quota reads no Grok credential or log file; only the settings
identity line below reads the email in `auth.json`. A reading younger than the
stale age is reused until a forced refresh, because the command takes several
seconds. A missing executable means not configured. A failed status, a
timeout, or unreadable output keeps the last good reading. The global panel
shows the remaining quota and reset, and pay-as-you-go spend when it is above
zero. A stale or failed reading shows "!" after the name with the recovery
step. After the reset, the panel waits for a new reading before showing a
percentage. Cached readings belong to the local CLI profile. This experimental
source sends no alerts. The quota uses the same ring, bar, or numeric display
setting as Codex.
[Usage and limits](https://docs.grok.com/build/agents-window/help/models-and-usage/usage-limits)

**OpenCode** uses `%USERPROFILE%\.local\share\opencode`, accepts SQLite and
legacy JSON, and excludes `auth.json`. It deduplicates across formats without
copying the database. Native Windows is the supported local path; each WSL
distro needs separate detection and consent. `opencode stats` can serve as a
comparison reference, but its human-readable output is not the adapter format.
Published version `1.19.5` stores the session model as structured JSON. Available
message detail supplies the model, provider, and date instead of assigning all
session usage to the last activity day. The bounded full read must complete
before replacing saved session aggregates; a partial read retains the last
accepted snapshot.

[OpenCode 2.4.4](https://github.com/anomalyco/opencode/releases/tag/v2.4.4)
stores assistant and compaction usage in the
[`session_message` projection](https://github.com/anomalyco/opencode/blob/v2.4.4/packages/core/src/session/sql.ts).
TokenUsage reads the model, tokens, and recorded cost from that projection.
The [migration](https://github.com/anomalyco/opencode/blob/v2.4.4/packages/core/src/database/v1-migration.bun.ts)
keeps the original session and message IDs, so an imported message keeps its
previous usage identity. Copied messages in a fork do not add usage again.
The reader skips legacy sessions with no model and zero recorded usage.
The new reader was checked with a synthetic SQLite database. The OpenCode
account quota meter still has no validated local source.

**ZCode** reads only numeric usage columns from
`%USERPROFILE%\.zcode\cli\db\db.sqlite`. Input includes read-cache tokens;
reasoning is part of output. Event keys hash the row ID. Missing required
columns produce `UnsupportedSchema`. Credentials, message/session tables,
history, and rollout files are excluded. Reconciliation covers 35 days. Plan
credits do not become invoice cost or an estimate of remaining quota.

**Antigravity** accepts bounded generation metadata from local `.db` files in
the `antigravity`, `antigravity-cli`, and `antigravity-ide` roots. A conversation
file is counted once, from the first root that holds it: the IDE migrated its
conversations into `antigravity` and left the copies. Generations without usage
counts (interrupted or failed) are skipped. Unknown rows stay partial and
unknown models stay unpriced. Encrypted `.pb` files, transcript,
decryption, helper daemons, tokens, CSRF values, private RPCs, and automated TUI
access are excluded. Local tokens do not establish quota or credits.

**Antigravity account quota.** Antigravity CLI `1.5.22` added `agy usage`,
which prints the signed-in account's quota and exits without starting a session
or MCP servers. On December 8, 2026, CLI `1.5.27` on Windows printed
`command.data.groups[].buckets[]` with `id` (`gemini-5h`, `gemini-weekly`,
`3p-5h`, `3p-weekly`), `window`, `remaining_fraction`, and `reset_time`.
TokenUsage runs `agy usage --json` from `PATH` or `%LOCALAPPDATA%\agy\bin`
without a shell or input, with bounded output, a 30-second limit, and
`AGY_CLI_DISABLE_AUTO_UPDATE=true`. It reads no Antigravity credential. Each
bucket becomes a 5-hour or weekly window per model group (Gemini, Claude/GPT).
Proto3 omits a zero fraction, so a bucket with a reset time and no fraction is
exhausted; a bucket with neither is unused. Caching, failure handling, and
display follow the Grok quota below.

[Antigravity App 2.39.0](https://antigravity.google/releases/?tab=hub&version=2.39.0)
adds local conversation forks and optional OpenTelemetry export. TokenUsage
continues to read local generation metadata. Forked usage has yet to be
verified with a sanitized fixture. The exporter requires a configured collector
and falls outside the current reader's coverage.

**Amp** uses the ledger without opening threads. **Mux / Xum** uses aggregate
`session-usage.json` without transcripts. Root discovery follows version `0.32.1`,
including `.xum`, `XUM_ROOT`, `MUX_ROOT`, and the documented legacy-root selection.
The same root contract is present in `0.32.2`. Its
[usage service](https://github.com/coder/xum/blob/v0.32.2/src/node/services/sessionUsageService.ts)
merges removed child usage into the parent's `byModel` and records `rolledUpFrom`.
TokenUsage rejects a parent snapshot with non-empty or malformed rollup metadata
as partial because it can overlap retained child usage without a reliable
per-model split. Previously accepted parent and child observations remain stored.
Valid observations from other sessions continue to update by stable event identity
through the existing windowed snapshot contract, including during a partial scan.
New usage mixed into that parent is not imported, and historical overcounts
already stored are not repaired automatically. Empty or absent rollup metadata
continues through the normal reader.
**Goose** reads session totals with their recorded cache breakdown.
**Hermes** reads model routes, including auxiliary usage, and reconciles remaining
session totals using the upstream accounting rule. Remaining usage has partial
attribution. A zero residual can remain stored to replace a previous aggregate;
it is not additional token usage. Normal empty sessions do not block either
provider's valid observations; malformed rows still make the read partial.
An empty `.hermes` directory, or one owned by another application, does not
establish an installed Hermes source.

The November 7 checks used published OpenCode `1.19.5`, Xum `0.32.1`,
Goose `1.57.0`, and Hermes `0.23.0` schemas with synthetic Windows fixtures.
The November 9 release-metadata check still identified the same OpenCode, Xum,
and Hermes versions. Goose `1.58.0` was also reviewed: its
[session storage source](https://github.com/aaif-goose/goose/blob/v1.58.0/crates/goose/src/session/session_manager.rs)
is byte-identical to `1.57.0`. This does not establish live Goose compatibility.
The November 12 review checked Goose `1.59.0`: schema 18 adds session tags and
changes connection initialization, while the numeric session fields read here
remain unchanged. The November 14 check found the
[`1.59.1` session storage source](https://github.com/aaif-goose/goose/blob/v1.59.1/crates/goose/src/session/session_manager.rs)
byte-identical to `1.59.0`. Hermes `0.23.1` retains the same
[usage-storage implementation](https://github.com/NousResearch/hermes-agent/blob/v0.23.1/hermes_state_usage.py)
as `0.23.0`; OpenCode's release metadata still identifies `1.19.5`.
The Goose reader now marks malformed, non-empty model JSON as a partial scan
while retaining valid session observations, instead of silently omitting the
malformed row from a complete result.
Grok's current official source defines cache creation inside input and reasoning
inside output; the reader separates those buckets before adding totals.
These checks do not establish live-account totals or signed-package compatibility.
Cursor, ZCode, Antigravity, and Amp retain their documented private-format limits.

When background collection is on, detected Claude, Cursor, Grok, and ZCode
clients can use task-completion hooks. The hook discards its payload and only
requests a refresh of TokenUsage's own data. The app installs the hooks when it
opens and removes them when background collection is off; removal preserves the
rest of the client's configuration. Hooks do not supply token counters or
remaining quota.

## Measurement limits

Reports describe observed usage, not model quality or all activity on the PC.
Quota observations are sampled levels, not a complete consumption ledger.
Reset cycles follow the provider schedule. Tokens per quota point divide this
PC's recorded tokens by the points used, so use on other devices or the web lowers
the ratio. Account quotas show no ratio because local tokens cannot be assigned to
one account. Cycle totals exclude daily or unknown timing. Raw retention, source
authority, reset cycles, and recovery limits are documented in
[usage storage](USAGE-STORAGE.md). A new collection cannot reconstruct quota
history that was never observed.

## Publication gate

Every integration starts with a provider issue and follows the
[contributor testing guide](CONTRIBUTOR-TESTING.md), even when maintainers cannot
access the provider. Before publication, provide:

- A documented source, precedence rules, and terms, policy, and brand review.
- A Windows check of default paths and environment overrides, plus a check
  inside the signed MSIX and against a real supported provider version.
- Sanitized fixtures, a settled response contract, size limits, timeout, and
  cancellation handling.
- Missing, expired, unsuitable, throttled, and changed-schema cases; defined
  account switching and safe credential rotation.
- Proof that only admitted fields reach storage. Readers of mixed files must
  skip prompt, response, task, and command content; credential files remain
  excluded.
- Logs and cache without secrets, and a differential total against a reference
  on the same fixture.
- UI text that states source, coverage, and limits, separates reported and
  estimated cost, and keeps unpriced models visible.
