# Agent notes

- Read `docs/codemap/codemap.md` first for modules, dependencies, and flows.
  Refresh `docs/codemap/codemap.{json,md,html,lock}` together after structural
  changes. Search skips the large generated files through `.ignore`.
- `tasks.json` holds open and in-review work. Closed tasks are archived outside
  the repository.
- The required gate is `.\scripts\check.ps1 -Platform x64 -Configuration Release`.
  `global.json` pins the .NET 10 SDK.
- For a maintenance pass, use the `tokenusage-maintenance` skill in
  `.agents/skills/`.
- Keep task scratch in `.scratch/<task>/`. Install a local MSIX with
  `scripts/install-local.ps1` (see `docs/CONTRIBUTOR-TESTING.md`); it stages
  into the ignored `.local/install-*` folders. Never delete the folder that
  `Get-AppxPackage GVASTETHECREATOR.TokenUsage` reports as its install location.
- Never write to the user's real usage data while testing. Isolated builds use
  `TOKENUSAGE_DATA_DIR` with a copy or synthetic data.
