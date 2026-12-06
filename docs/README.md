# TokenUsage documentation

The [main README](../README.md) covers download, providers, and privacy in short form. Each guide below goes deeper.

## Using the app

- [User guide](USER-GUIDE.md): tray view, quota displays, report, appearance, refresh, and CLI commands.
- [Provider matrix](PROVIDER-MATRIX.md): what each tool's reader uses, its coverage, and its limits.
- [Pricing evidence](PRICING.md): reported and estimated cost, unpriced usage, and price refresh.
- [Usage history and storage](USAGE-STORAGE.md): data folders, upgrades, recovery, retention, and reset cycles.
- [Release notes](releases/): one page per preview. The [changelog](../CHANGELOG.md) lists every change.

## Contributing

- [CONTRIBUTING.md](../CONTRIBUTING.md): issues first, build and run, the required gate, and pull requests.
- [Contributor testing guide](CONTRIBUTOR-TESTING.md): the evidence each kind of change needs.
- [Release procedure](RELEASING.md): portable ZIP and signed MSIX publication, and automatic updates.
- [Dependency maintenance](DEPENDENCY_UPDATES.md): package sources, update checks, and audit commands.
- [Code map](codemap/codemap.md): generated source inventory and dependencies.
- [App icon sources](design/icon/): master SVGs per size and the asset generator.
- [Microsoft Store submission](store/README.md): Partner Center identity, listing copy, and certification notes.
- [TokenUsage maintenance skill](../.agents/skills/tokenusage-maintenance/SKILL.md): `$tokenusage-maintenance` for provider releases, dependencies, and reviews.

## Repository layout

| Path | Responsibility |
|---|---|
| `src/TokenUsage.App` | WinUI views, view models, and app composition |
| `src/TokenUsage.Core` | Domain, storage, cache, and coordination contracts |
| `src/TokenUsage.Providers` | Provider readers and pricing |
| `src/TokenUsage.Presentation` | Shared dashboard and report presentation |
| `src/TokenUsage.Platform.Windows` | Windows integration |
| `src/TokenUsage.Runtime.Windows` | Shared Windows runtime composition |
| `src/TokenUsage.Cli` | Commands and stable JSON output |
| `src/TokenUsage.Package` | MSIX manifest and packaged payloads |
| `tests` | Architecture, core, provider, Windows platform, and CLI tests |

Open an issue before you change a public contract or add a provider.
