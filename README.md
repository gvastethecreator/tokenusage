<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/icon-dark.png" />
    <img src="docs/assets/icon-light.png" alt="TokenUsage mascot counting mint-green tokens" width="112" height="112" />
  </picture>
</p>

# TokenUsage

A Windows tray app that shows the tokens, cost, and quota of your AI coding tools. All data stays on your computer.

[Download](https://github.com/gvastethecreator/tokenusage/releases/tag/v0.0.1-preview.13) · [Project site](https://tokenusage.gvaste.dev/) · [Providers](#providers) · [CLI](#command-line) · [Documentation](docs/README.md)

## Download

1. Download the [Windows x64 portable ZIP (Preview 13)](https://github.com/gvastethecreator/tokenusage/releases/tag/v0.0.1-preview.13) and extract it.
2. Run `TokenUsage.App.exe`.
3. Click the TokenUsage icon in the tray.

It runs on Windows 10 version 1809 or later and includes .NET. The preview is unsigned, so Windows may show a publisher warning. Read the [Preview 13 release notes](docs/releases/0.0.1-preview.13.md).

## Preview 10 in pictures

The tray opens on the last 7 days. Switch to **Today** or **30 days** to update each provider’s totals and bars. Set your preferred range in **Options › Appearance › Default period**.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/tray-overview.webp" />
    <img src="docs/assets/screenshots/tray-overview-light.webp" alt="Seven-day tray dashboard showing 11.8M tokens across five coding tools" width="46%" align="middle" />
  </picture>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/calendar.webp" />
    <img src="docs/assets/screenshots/calendar-light.webp" alt="30-day calendar with daily token counts, 26 active days and a highlight for today" width="51%" align="middle" />
  </picture>
</p>

The **30-day calendar** shows which days were busiest. In this example, December 10 peaked at 3.9M tokens. Open the report to see which tools contributed and how the week compares with the previous one.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/report-overview.webp" />
  <img src="docs/assets/screenshots/report-overview-light.webp" alt="Weekly report with daily totals by provider and markers for the previous week" />
</picture>

*Screenshots use sample data.* [Explore the cost and model reports](https://tokenusage.gvaste.dev/#screens).

## What you get

- **Tray view**: tokens and cost for today, 7 days, and 30 days, with daily bars for the selected range. The default is 7 days.
- **Live quota**: remaining quota and reset times, as bars, rings, numbers, or icons.
- **Report**: Tokens, Cost, and Limits tabs for 7, 30, or 90 days, or all history.
- **Several accounts**: separate quotas for code-swap (Codex) and claude-swap (Claude) profiles.
- **Honest numbers**: reported, estimated, stale, and missing values stay separate.
- **Your look**: Acrylic or Mica backdrop, intensity, and an optional surface tint.

## Providers

| Provider | Usage | Cost | Live quota |
|---|---|---|---|
| Codex | Yes | Reported or estimated | Yes |
| Claude Code | Yes | Reported or estimated | Yes, opt-in |
| Devin | Experimental | Unavailable; no USD price in local records | No |
| Cursor (now Grok Build desktop) | Partial | Estimated | No |
| Grok Build CLI | Yes | Reported or estimated | Experimental |
| GitHub Copilot (VS Code) | Partial | Credits before plan allowance | Experimental, through the GitHub CLI sign-in |
| OpenCode | Yes | Reported or estimated | No |
| ZCode | Yes | Estimated | No |
| Antigravity | Partial, experimental | Estimated | Experimental, from `agy usage` |
| Amp | Partial | Credits, not USD | No |
| Mux / Xum | Yes | Reported | No |
| Goose | Yes | Estimated | No |
| Hermes | Yes | Reported or estimated | No |

The [provider matrix](docs/PROVIDER-MATRIX.md) lists each source and its limits.

## Privacy

- No TokenUsage account. Usage storage holds numbers only: no prompts, responses, commands, or account IDs.
- TokenUsage never saves or copies another app's tokens. Claude quota reads the Claude Code access token, and Copilot quota asks the GitHub CLI for its sign-in (`gh auth token`); both stay in memory for one request.
- **Options › Providers** shows the account each tool is signed in with. TokenUsage reads only the email or login from the tool's own files, keeps it in memory, and masks it until you click it.
- Claude quota, automatic updates, local API access, and telemetry are off until you turn them on. Copilot quota runs when the GitHub CLI is signed in.

Read [SECURITY.md](SECURITY.md) to report a vulnerability.

## Command line

The portable ZIP includes `tokenusage.cmd`. Packaged installs use the `tokenusage` alias.

```powershell
tokenusage report --days 7 --format human
tokenusage report --days 30 --format json
tokenusage limits --format json
tokenusage doctor --format human
```

## Documentation

- [Documentation index](docs/README.md): every guide with one line on what it covers.
- [Provider matrix](docs/PROVIDER-MATRIX.md): sources, coverage, and limits.
- [Usage storage](docs/USAGE-STORAGE.md): data, upgrades, and the data model.
- [Pricing](docs/PRICING.md): reported and estimated cost.
- [Releasing](docs/RELEASING.md): releases and automatic updates.
- [Changelog](CHANGELOG.md).

## Contributing

Open an issue before you write a change, and link it from the pull request. Read [CONTRIBUTING.md](CONTRIBUTING.md) for the build, the gate, and the evidence each change needs.

## Acknowledgements

Inspired by [OpenUsage](https://github.com/janekbaraniewski/openusage), [CodexBar](https://github.com/steipete/CodexBar), and [CodeBurn](https://github.com/getagentseal/codeburn). They do not endorse TokenUsage. Provider names and marks belong to their owners.

## License

[MIT](LICENSE). Third-party terms are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

<h4 align="right">Support continued development</h4>
<p align="right">
  <a href="https://github.com/sponsors/gvastethecreator/"><img src="https://shieldcn.dev/badge/%E2%9D%A4-sponsor%20this%20project-red.svg?animate=pulse" alt="Sponsor this project" /></a>
  <a href="https://ko-fi.com/gvaste"><img src="https://shieldcn.dev/badge/Ko--fi-support%20development-ff5e5b.svg?logo=kofi&variant=branded" alt="Support development on Ko-fi" /></a>
  <a href="https://x.com/gvastebb"><img src="https://shieldcn.dev/x/mention/gvastebb.svg?variant=branded" alt="Follow on X" /></a>
</p>
