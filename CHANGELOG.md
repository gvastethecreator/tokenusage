# Changelog

User-facing changes for TokenUsage. Release notes include installation details and known limits.

## 0.1.0 Unreleased

- Keep the app running when the usage database is locked or damaged while quota windows refresh.
- Read OpenCode timestamps that carry no offset as UTC instead of local time.
- Link the privacy policy and the project page from Options › About.
- Show the product version in About for every distribution.
- Prepare the Microsoft Store package, which carries package version 1.1.0.0 for product version 0.1.0.

## 0.0.1 Preview 14 — Unsigned portable

Released 2026-12-23.

- Price Claude Opus 5.6 and Sonnet 5.6, GPT-6.2 Cyber, Gemini Helium, Kimi K3.2 Flash, GLM-5.4, and Muse Ember 1.1 in Cursor. GPT-6 Cyber requests with a long context and cache writes now get an estimate.
- Price Claude usage that was recorded before its model had a rate. After a pricing update, one refresh adds the missing estimates. Costs already recorded do not change.
- Keep Devin usage up to date when its local database is larger than 1 GB. The first refresh reads the whole database; later ones read only new requests.
- Refresh faster with a long history. Saving new Claude or Codex usage no longer reads the whole stored history.
- Show the current Codex plan names, including Pro (Max), Education Plus, and Academic Researchers. Codex now calls its two main tiers Pro and Pro (More).

Read the [Preview 14 release notes](docs/releases/0.0.1-preview.14.md).

## 0.0.1 Preview 13 — Unsigned portable

Released 2026-12-17.

- Read local Devin request usage from the Devin CLI/Desktop database. Count copied branch requests once and separate cache-read and cache-creation tokens. Cost stays unavailable because local records carry no USD price and Devin credits and ACU are not USD.
- Keep the local usage source label accurate as more tools are added.
- Show the dashboard even when every recorded request has tokens but no price.

Read the [Preview 13 release notes](docs/releases/0.0.1-preview.13.md).

## 0.0.1 Preview 11 — Unsigned portable

Released 2026-12-12.

- Fit longer provider names, clarify usage reports and preview missing Claude history before recovery.

Read the [Preview 11 release notes](docs/releases/0.0.1-preview.11.md).

## 0.0.1 Preview 10 — Unsigned portable

Released 2026-12-11.

- The tray starts on the last 7 days. Set the default in **Options › Appearance**. Provider totals, daily bars, spending shares and detail charts follow the selected range.
- The compact layout fits more providers and gives long names more room. The calendar shows daily token counts and active days over the last 30 days.
- Reports label short or sparse charts and hide comparisons without earlier data. The dashboard identifies unpriced usage.
- Added GPT-6.3 Astra pricing. Codex rechecks retained counters after catalog changes to update previously unpriced history.

Read the [Preview 10 release notes](docs/releases/0.0.1-preview.10.md).

## 0.0.1 Preview 9 — Unsigned portable

Released 2026-12-09.

- Show Antigravity limits from `agy usage --json` (Antigravity CLI 1.5.22 or later): 5-hour and weekly windows for Gemini and for Claude/GPT models.
- Show GitHub Copilot monthly limits for premium requests, chat, and completions. TokenUsage reads the GitHub CLI sign-in (`gh auth token`) in memory for each request and never stores it.
- Show every readable claude-swap and code-swap account without selecting it first, including new profiles. The earlier opt-in selection is no longer read, so previously unselected accounts appear. The separate Accounts section and its save button are gone.
- Options › Providers lists the detected sources first; the ones not found wait under **Not detected**. Each source shows the account it is signed in with (Claude, Codex, Copilot, Grok, and Cursor), and a provider with claude-swap or code-swap accounts lists each one with its number, active mark, and state. Addresses are masked; click one to show it. TokenUsage reads them from the tools' own local files and keeps them only in memory.
- **Advanced › Dashboard layout** lists the accounts under their provider. Use the eye to hide an account, or one of its quota bars, and the change applies at once. Hiding a provider also hides its accounts, and accounts follow their provider's place in the order.
- A provider whose scan finished and simply has no usage shows Detected. Pending stays for a source that has not been read yet.
- Live quota tooltips in the compact view close when the pointer leaves the row or tile. A tooltip opened from the keyboard stays until focus moves on.
- The tray hover keeps a long account list inside the work area and scrolls the rows that do not fit. It waits 0.4 seconds before opening; Appearance can choose Immediately, 0.25 seconds, 0.7 seconds, or 1.2 seconds instead.
- Drop a claude-swap account's windows once their reset time has passed, instead of showing usage from an old reading.
- A refresh no longer closes the panel when the Antigravity editor is open. Reading `agy usage` let the editor take the foreground, which hid the panel when **Hide when inactive** was on.
- In **Icons**, the number on a provider mark is now its claude-swap or code-swap account number. A letter before each percentage names the window: S for session, W for weekly, M for a model limit, and P, C, or A for Copilot premium requests, chat, and completions.
- In **Icons**, each tile centers its mark and values, and a short last row sits in the middle.
- Option descriptions in General, Updates, and Dashboard layout moved into the option's tooltip, so the settings pages read faster.
- Update the .NET SDK to 10.0.405, the Windows App SDK to 2.7.2, Microsoft.Data.Sqlite to 11.0.1, and Microsoft.NET.Test.Sdk to 18.13.0.

Read the [Preview 9 release notes](docs/releases/0.0.1-preview.9.md).

## 0.0.1 Preview 8 — Unsigned portable

Released 2026-12-06.

- Add **Icons** to the compact quota display: one tile per provider, with the provider mark on the left and the weekly and session percentages stacked on the right. Full readings and reset times are in keyboard-accessible tooltips. Extra accounts and quota scopes wrap onto more rows.
- Put each compact quota bar on the title line, between its label and value. All live quota rows share one geometry: the same gaps, icon positions, and bar and percentage columns. At large text sizes, the bar can move below the title. Scroll the tray when its content is taller than the work area.
- Choose Acrylic, Acrylic Thin, Mica, or Mica Alt. A **Backdrop intensity** slider from Off to 100% replaces the transparency switch, with presets in the tray menu; a saved "on" becomes 60%, and "off" stays off. Add a surface tint with the Windows accent, six presets, or a custom color; its strength is limited automatically to keep text readable. The flyout, tray popover, and report follow the same settings.
- Keep quota notices out of the compact dashboard and tray. Hover or focus a stale or failed reading to see its "!" mark and its source, status, and last-reading details.
- Give every tooltip a structured layout. Setting descriptions that only repeat their label move into tooltips, which also open on keyboard focus and stay available to screen readers. Consent, privacy, status, and warning text stays visible.
- Use Title Case for compact and settings section captions, with quieter keyboard focus rings in light and dark themes.
- Bring the compact view and report closer to the Fluent design: a segmented period bar, a split total with a provider share bar, labeled cards, segmented report tabs, larger report values, and legend pills. Options use Windows 11 style rows.
- Name the refresh button, show when data was last updated, and show a progress ring while refreshing. First-run and replay progress come from real signals. Claude, Codex, and Grok quotas follow the same used-or-left and reset-time settings.
- Refine motion in the tray and report with spring movement, eased fades, staggered rows, and animated numbers. Windows animation settings still apply.
- Align the report window controls with its header. Minimize, maximize, restore, and close sit in the same row as the report controls.
- Redraw the app icon with a small glyph for 16–24 px and per-size assets. The tray icon loads at the taskbar small-icon size and follows the light or dark taskbar theme.
- Refresh reloads live quotas, also during first startup. **Fix issues** always reloads them too. Claude requests wait at least 30 seconds between them and follow the server's retry limit.
- Add **Fix issues** to Options › Providers. It refreshes incomplete providers, recovers missing Claude history, and installs missing refresh hooks while background collection is on.
- Reduce background refresh work for Antigravity, Cursor, Grok Build, Claude, claude-swap, and Copilot. Unchanged local sources reuse their last complete reading; Refresh and Fix issues check them again. Cut background memory and CPU while the app sits in the tray.
- Start faster and refresh with less work. Task-end hooks hand their refresh to the running app, which merges bursts into one refresh. Startup runs the local scan beside the live quota readers. Claude no longer replays its whole history when hooks use another `CLAUDE_CONFIG_DIR`.
- Read Zstandard-compressed Codex rollouts and OpenCode 2.4.4 sessions. OpenCode ignores copied fork activity and empty sessions.
- Fix a crash when **Retry limits** ran while another refresh replaced it.
- Read the Grok Build quota from `grok usage --json`, because the CLI no longer writes its billing log. Prepaid credit is no longer shown; pay-as-you-go spend appears when it is above zero. A stale or failed Grok reading shows "!" with what to do.
- Antigravity no longer double-counts conversations migrated by the IDE, its readings are Complete again, and model names are read correctly.
- Upgrades now require 0.0.1 Preview 6 or later. Data from an earlier release stays unchanged and reports that it needs Preview 6 first.

Read the [Preview 8 release notes](docs/releases/0.0.1-preview.8.md).

## 0.0.1 Preview 7 — Unsigned portable

- Separate the report into Tokens, Cost, and Limits. Add all-history intervals, stacked bars, and exact values on hover or keyboard focus.
- Keep report cards and existing values visible while changing the date range. Fade in the new data when Windows animations are enabled.
- Show seven-day token bars beside each provider with known cost. Keep unpriced usage in the token report and distinguish zero from a day without a reading.
- The tray hover uses the app's transparency setting and fades in and out when Windows animations are enabled.
- Report and settings cards let the acrylic backdrop show through. The tray hover uses the measured width of its contents, settings tabs fit into two rows in wider panels, and the Cost chart uses more of a tall report window.
- Use the shared remaining-quota display for Grok Build. Keep prepaid credit separate and omit default profile numbers when only one unnamed profile is shown.
- Use active xswap and cswap profiles when no selection is saved. Use the standard account source when a managed profile cannot supply quota.
- Save the entire selected report section to PNG and copy it to the clipboard. Show a Windows notification with a preview when enabled, and report clipboard failures accurately.

Read the [Preview 7 release notes](docs/releases/0.0.1-preview.7.md).

## 0.0.1 Preview 6 — Unsigned portable

A smaller catalog of the 12 tools with a local reader, a rebuilt report, and current pricing for Windows x64. It remains an unsigned portable preview.

### Fixed

- Apply Grok Build Fast's higher rates from exactly 200,000 prompt tokens, as xAI now publishes; Cursor keeps its own 256,000-token threshold.
- Keep normal empty Hermes and Goose sessions from blocking usage imports.
- Detect current Mux/Xum roots and preserve OpenCode message dates and model identities when replacing session aggregates.
- Correct Hermes and Grok reasoning counts, retain Goose cache usage, and include Hermes model routes and auxiliary usage without adding session totals twice.
- Leave ambiguous session-level context pricing unpriced and use local civil dates for relative CLI reports.
- Add current OpenAI, Kimi, and Z.ai model prices; extend GPT-5.6 Sol's verified promotion through November 30.
- Correct Gemini 3.8 Flash output estimates in Cursor to $3.75 per million tokens.
- Show Codex quota windows by their reported duration; a 30-day window is no longer labeled Weekly.
- Show Claude's actual quota refresh error, with session renewal steps, and distinguish rate limiting from sign-in failures.
- Read Cursor's measured turn counters even when newer turns contain zero counters.
- Correct Sonnet 5.5 cache-read estimates to $0.10 per million tokens.
- Refresh Anthropic from official Markdown and Kimi from its official HTML price tables within the existing download limit.
- Stop packaged builds when Visual Studio MSBuild is missing, instead of reporting success from a skipped build.
- Count Claude usage in reset-cycle totals. Claude records always held each message's time but marked it unknown; the schema 13 upgrade marks stored records, and new ones arrive marked. No logs are read again.
- Place reset cycles on the provider's schedule, so a reset that happened while TokenUsage was closed no longer stretches the next cycle backwards.
- Stop `tokenusage claude statusline` and provider hooks from waiting forever when their host is killed and leaves the input pipe open; they now read at most 2 seconds of input. Orphaned status line processes had piled up for hours.
- Serialize usage collection across the app and CLI. A Stop hook that fires during a refresh asks for one more pass and exits, so many agents finishing together no longer stack refresh processes. Pending work can resume after a collector exits.

### Removed

- The 44 catalog providers without a reader (33 prepared, 9 policy-blocked) and the OpenRouter and Vercel AI Gateway key connections. The catalog now lists only the 12 tools with a local reader.
- CLI commands `usage`, `providers`, `cursor`, `grok`, the `zcode` management subcommands, and `claude install-hook|uninstall-hook|enable-limits|disable-limits|recover-history|status`. Use `report`, `doctor`, and Settings instead; the app installs refresh hooks itself.
- The 7-day tile, the composition strip, and the separate cost-split line from the dashboard. The reported and estimated split is in the coverage hint.
- Optional session, project, tool, MCP, command, and file attribution, with its backfill, aliases, explorer, and operation views. Upgrading to usage schema 13 deletes the stored links, operation records, and consent; numeric usage is unchanged.
- Report views for saved comparisons, linear price scenarios, measurement details, activity windows, change explanations, and per-section toggles.
- `tokenusage report --format json-v2|csv|html` and `--selection-file`. `report` keeps `human` and `json` (`tokenusage.report.v1`).
- The Report charts appearance option. The report has no chart styles, and the provider trend always draws a smooth line (one bar for a single day).

### Changed

- Options has an Advanced tab for screenshots, Claude history recovery, and the dashboard layout.
- The report is rebuilt around three questions: will each quota last to its reset, why usage changed from the previous period, and how many tokens each quota point covered in recent resets. It keeps 7, 30, and 90-day periods, a daily chart by agent, and a detail table by agent, model, or day.
- Update the Windows App SDK to 2.7.0, referencing only its WinUI and Runtime packages, Microsoft.Data.Sqlite to 11.0.0, and Microsoft.NET.Test.Sdk to 18.12.0.
- Keep unchanged usage refreshes from rewriting events, rebuilding daily totals, and invalidating reports.
- Store Codex and Claude checkpoints incrementally in SQLite. Existing JSON checkpoints are imported once and preserved unchanged; source cursors let a recreated or restored usage database replay retained observations safely.
- Share one private .NET runtime between the portable app and CLI. The ZIP still includes the runtime and does not require a separate .NET installation.

### Added

- Price Gemini 4 Argon from Google and Cursor, including Google's published December 1 transition, and Muse Wonder from Cursor.
- Separate Claude quotas for claude-swap profiles, next to code-swap profiles for Codex, in Settings → Providers → Accounts. TokenUsage reads the usage claude-swap already cached and sends no request of its own.

## 0.0.1 Preview 5 — Unsigned portable

### Fixed

- Build the portable resource index independently of the MSIX index so WinUI's theme resources are included at startup.
- Keep Codex's 5-hour reading when its keyed limits contain more information than the legacy summary. Refresh Claude's local quota reading every 30 seconds, including percentage changes with the same observation timestamp.
- Keep sample dashboards separate from previously collected usage.
- Close reports safely when Windows detaches the window's theme resources.

### Changed

- Put usage limits in the fourth report summary cell with compact provider labels and bars.
- Leave collapsed sections out of shared report images; expanded sections remain included.

### Added

- Claude Code subscription limits (5-hour and weekly, plus a gateway spend limit). They come from the documented status line reading and are opt-in in Settings. They appear in the Claude card, the global limits strip, the tray, provider status, `tokenusage limits`, and report reset cycles. Any existing Claude Code status line keeps running.
- A Claude Code `Stop` hook that refreshes TokenUsage after each task, managed like the Grok, Cursor, and ZCode hooks.
- `tokenusage claude <install-hook|uninstall-hook|install-statusline|uninstall-statusline|status|statusline>`.
- Vercel AI Gateway and OpenRouter key connections, opt-in. Changing or removing a key clears that provider's cached reading.
- GitHub Copilot usage from VS Code chat sessions (also Insiders and VSCodium). Output tokens and Copilot credits are measured; input is a lower bound unless per-model totals exist. Cost is the credit value before the plan allowance. Only numeric fields are read; messages and paths are not.

### Removed

- Upgrades from files that only builds older than Preview 1 wrote: appearance settings before schema 5, `quota-resets.v1.json`, and Codex scan checkpoints at schema 2. Such appearance or reset-history files are set aside unchanged and TokenUsage starts from defaults; such a Codex checkpoint is reported as unreadable and kept unchanged. Files written by Preview 1 or later are not affected.

## 0.0.1 Preview 2 — Unsigned portable

The first Windows x64 preview uses an unsigned portable ZIP. No MSIX installer is included. Stable releases remain subject to signing and install checks.

### Added

- Opt-in GitHub updates every 24 hours, with manual checks, progress, cancellation, retry, and installation after exit.
- Verified downloads, portable recovery backups, unchanged-file skipping, and trusted MSIX deployment.
- Local token and cost dashboards, a compact tray view, and CLI reports.
- Week, model, and two-to-four-cycle comparisons with provider labels and separate cost and coverage states.
- Six report chart styles, provider/model grouping, optional small-value scaling, and recorded-reset markers.
- Sortable full-result tables with active-day counts and clean report captures.

### Improved

- Portable startup includes the required Windows App SDK resource and third-party license notices. The first unpublished candidate was rejected during native startup checks.

- Report headers, action placement, chart controls, and cached-token breakdown placement.
- Options tabs, label-and-switch rows, animated panel sizing, and compact two-column quota cards.
- Quieter chart motion, clearer hover states, and keyboard access to report details.
- Usage accounting for idle periods and Grok records with an unknown model.

### Release checks

- Version, package identity, signature, asset size, and SHA-256 checks in the release pipeline.
- Stable publication remains gated on signing and install verification. Unsigned portable previews are labeled as pre-releases and are excluded from automatic delivery. No unsigned MSIX is published.

Read the [Preview 6 release notes](docs/releases/0.0.1-preview.6.md).
