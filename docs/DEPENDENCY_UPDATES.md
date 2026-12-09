# Dependency maintenance

TokenUsage uses .NET, WinUI, and NuGet. Package versions live in the project
files under `src/` and `tests/`. GitHub Actions revisions live in
`.github/workflows/`. Read those files for the configured versions.

## Check for updates

Run these commands from the repository root on Windows with the build tools
listed in [CONTRIBUTING.md](../CONTRIBUTING.md):

```powershell
.\scripts\deps-check.ps1
.\scripts\audit.ps1
```

Both commands inspect every managed project in `TokenUsage.slnx`.
`deps-check.ps1` lists direct package updates and exits with
code 1 when updates are available. The app owns the SDK packages used by the
native package builder. `audit.ps1` reports known vulnerabilities,
including transitive dependencies, and exits with code 1 if it finds one or
cannot complete a project audit.

## Apply an update

Keep updates tied to a compatibility, security, or maintenance need. Review
the package's release notes, update the owning project, and use the
[contributor testing guide](CONTRIBUTOR-TESTING.md) to select evidence. Run the
required repository check before review.

Keep the app's WinApp helper marked `PrivateAssets="all"` so it does not flow
into consumers' dependency graphs. Local research and build output are outside
the active solution and are not part of the dependency update.

The app references the Windows App SDK WinUI and Runtime packages at the same
version. `scripts/package.ps1` uses its restored SDK tools and framework metadata
to package both executables without a separate managed restore graph.
WinUI brings the Foundation and Interactive
Experiences components used by the app. Keep those references aligned; the
aggregate SDK package also includes unrelated AI, ML, Search, and Widgets
components. Portable releases include the exact restored .NET runtime pack
once, under `.dotnet`, for both executables.


## Current notes

These decisions still apply. Earlier dated maintenance entries are in the git
history of this file.

- `global.json` pins the .NET 10 SDK with `latestPatch` roll-forward. A machine
  with a newer SDK, such as .NET 11, would otherwise build with it while CI and
  the `net10.0` targets use .NET 10. Move the targets, CI, and packaging together
  in one reviewed update.
- Updating `Microsoft.NET.Test.Sdk` does not replace the SDK's own VSTest runner.
  A toolchain advisory needs an SDK update, which the NuGet project audit does
  not cover.
- Microsoft.Data.Sqlite 11 has no .NET Standard assets. `scripts/package.ps1`
  copies SQLite from the .NET 10 app and CLI publish outputs, so the package needs
  no separate restore.
- Windows App SDK 2.7 reports `CsWinRT1032` for collection expressions with
  interface targets. App code builds concrete collections at those call sites.
- The five test projects use `xunit.v3.mtp-off` with VSTest.
- ARM64 packaging needs the Visual Studio component listed in
  [CONTRIBUTING.md](../CONTRIBUTING.md).