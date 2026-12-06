# Code map: tokenusage

Generated: 2026-12-06T06:30:35Z | Commit: `0e797debb7b9` | Schema: 2
Generation: `5d180d4df5c1e07b5731ce1d9f11a16ab748b8cee980f69c9b18a4e57602882b`
Scope: BuildAndRun.ps1, Directory.Build.props, TokenUsage.slnx, scripts, src, tests | Inventory: working-tree
Nodes: 518 | Edges: 3359 | Flows: 0

## Coverage

- Analysis: **partial**; 473 analyzed of 510 included files.
- Configuration files: 0; omitted untracked files: 0.
- Unresolved references and analysis limits: 1500.
- Static references and call paths do not prove runtime execution or test coverage.

## Modules

- `BuildAndRun.ps1` | module | Repository | callers: none | callees: none | tests: 0 | entry: none
- `external:csharp:CommunityToolkit` | external | External | callers: src/TokenUsage.App/ViewModels/FlyoutViewModel.cs, src/TokenUsage.App/ViewModels/Reports/ReportViewModel.cs, src/TokenUsage.App/ViewModels/Surfaces/UpdateOptionsViewModel.cs, src/TokenUsage.Presentation/ViewModels/Surfaces/AppearanceSurfaceViewModel.cs | callees: none | tests: 0 | entry: none
- `external:csharp:Microsoft` | external | External | callers: src/TokenUsage.App/App.xaml.cs, src/TokenUsage.App/Controls/AccountQuotaList.xaml.cs, src/TokenUsage.App/Controls/CaptionButtons.xaml.cs, src/TokenUsage.App/Controls/ContentMotion.Views.cs | callees: none | tests: 9 | entry: none
- `external:csharp:System` | external | External | callers: src/TokenUsage.App/App.xaml.cs, src/TokenUsage.App/Controls/ContentMotion.Views.cs, src/TokenUsage.App/Controls/ContentMotion.cs, src/TokenUsage.App/Controls/DataReveal.CountUp.cs | callees: none | tests: 62 | entry: none
- `external:csharp:TokenUsage` | external | External | callers: src/TokenUsage.App/MainPage.xaml.cs, src/TokenUsage.App/MainWindow.xaml.cs | callees: none | tests: 0 | entry: none
- `external:csharp:WinRT` | external | External | callers: src/TokenUsage.App/MainWindow.xaml.cs, src/TokenUsage.App/Services/ShareCaptureService.cs, src/TokenUsage.App/TraySummaryWindow.xaml.cs | callees: none | tests: 0 | entry: none
- `external:csharp:Windows` | external | External | callers: src/TokenUsage.App/Controls/DataReveal.cs, src/TokenUsage.App/Controls/MotionSettings.cs, src/TokenUsage.App/Controls/OptionRowPanel.cs, src/TokenUsage.App/Controls/ProviderColorPalette.cs | callees: none | tests: 0 | entry: none
- `external:csharp:Xunit` | external | External | callers: tests/TokenUsage.Platform.Windows.Tests/AssemblyInfo.cs | callees: none | tests: 1 | entry: none
- `external:csharp:ZstdSharp` | external | External | callers: src/TokenUsage.Providers/Codex/CodexUsageEventSource.Scan.cs | callees: none | tests: 0 | entry: none
- `scripts/audit.ps1` | module | Repository | callers: none | callees: none | tests: 0 | entry: none
- `scripts/check.ps1` | module | Repository | callers: none | callees: none | tests: 0 | entry: none
- `scripts/deps-check.ps1` | module | Repository | callers: none | callees: none | tests: 0 | entry: none
- `scripts/install-local.ps1` | module | Repository | callers: none | callees: none | tests: 0 | entry: none
- `scripts/package.ps1` | module | Repository | callers: none | callees: none | tests: 0 | entry: none
- `scripts/release.ps1` | module | Repository | callers: none | callees: none | tests: 0 | entry: none
- `scripts/store/Build-StoreUpload.ps1` | module | Repository | callers: none | callees: none | tests: 0 | entry: none
- `scripts/store/Test-StoreReadiness.ps1` | module | Repository | callers: none | callees: none | tests: 0 | entry: none
- `scripts/ui-proof.ps1` | module | Repository | callers: none | callees: none | tests: 0 | entry: none
- `src/TokenUsage.App/App.xaml` | module | Repository | callers: none | callees: none | tests: 0 | entry: none
- `src/TokenUsage.App/App.xaml.cs` | module | Repository | callers: src/TokenUsage.App/MainPage.xaml.cs, src/TokenUsage.App/MainPage.xaml.cs, src/TokenUsage.App/MainWindow.xaml.cs, src/TokenUsage.App/MainWindow.xaml.cs | callees: external:csharp:Microsoft, external:csharp:System, src/TokenUsage.App/Localization/AppLanguageRuntime.cs, src/TokenUsage.App/Localization/AppLanguageRuntime.cs | tests: 0 | entry: none
- Showing 20 of 518 nodes. Query `impact --module <path>` or open the HTML hierarchy for the rest.

## Edges

- `src/TokenUsage.App/App.xaml.cs` -> `external:csharp:Microsoft` | imports (type only)
- `src/TokenUsage.App/App.xaml.cs` -> `external:csharp:System` | imports (type only)
- `src/TokenUsage.App/App.xaml.cs` -> `src/TokenUsage.App/Localization/AppLanguageRuntime.cs` | calls
- `src/TokenUsage.App/App.xaml.cs` -> `src/TokenUsage.App/Localization/AppLanguageRuntime.cs` | imports (type only)
- `src/TokenUsage.App/App.xaml.cs` -> `src/TokenUsage.App/MainWindow.Resize.cs` | imports (type only)
- `src/TokenUsage.App/App.xaml.cs` -> `src/TokenUsage.App/MainWindow.TrayOptions.cs` | imports (type only)
- `src/TokenUsage.App/App.xaml.cs` -> `src/TokenUsage.App/MainWindow.Updates.cs` | imports (type only)
- `src/TokenUsage.App/App.xaml.cs` -> `src/TokenUsage.App/MainWindow.xaml.cs` | imports (type only)
- `src/TokenUsage.App/App.xaml.cs` -> `src/TokenUsage.App/Services/WindowsAlertNotificationService.cs` | calls
- `src/TokenUsage.App/App.xaml.cs` -> `src/TokenUsage.App/Services/WindowsAlertNotificationService.cs` | imports (type only)
- `src/TokenUsage.App/App.xaml.cs` -> `src/TokenUsage.Core/Alerts/AlertNotification.cs` | imports (type only)
- `src/TokenUsage.App/Controls/AccountQuotaList.xaml.cs` -> `external:csharp:Microsoft` | imports (type only)
- `src/TokenUsage.App/Controls/AccountQuotaList.xaml.cs` -> `src/TokenUsage.Presentation/ViewModels/AccountQuota.cs` | imports (type only)
- `src/TokenUsage.App/Controls/CaptionButtons.xaml.cs` -> `external:csharp:Microsoft` | imports (type only)
- `src/TokenUsage.App/Controls/CaptionButtons.xaml.cs` -> `src/TokenUsage.App/Controls/InfoTooltip.xaml.cs` | calls
- `src/TokenUsage.App/Controls/CaptionButtons.xaml.cs` -> `src/TokenUsage.App/Controls/InfoTooltip.xaml.cs` | imports (type only)
- `src/TokenUsage.App/Controls/CaptionButtons.xaml.cs` -> `src/TokenUsage.Presentation/ViewModels/Dashboard/TooltipContent.cs` | imports (type only)
- `src/TokenUsage.App/Controls/ContentMotion.Views.cs` -> `external:csharp:Microsoft` | imports (type only)
- `src/TokenUsage.App/Controls/ContentMotion.Views.cs` -> `external:csharp:System` | imports (type only)
- `src/TokenUsage.App/Controls/ContentMotion.Views.cs` -> `src/TokenUsage.App/Controls/ContentMotion.cs` | calls
- `src/TokenUsage.App/Controls/ContentMotion.Views.cs` -> `src/TokenUsage.App/Controls/MotionSettings.cs` | calls
- `src/TokenUsage.App/Controls/ContentMotion.Views.cs` -> `src/TokenUsage.App/Controls/MotionSettings.cs` | imports (type only)
- `src/TokenUsage.App/Controls/ContentMotion.cs` -> `external:csharp:Microsoft` | imports (type only)
- `src/TokenUsage.App/Controls/ContentMotion.cs` -> `external:csharp:System` | imports (type only)
- `src/TokenUsage.App/Controls/ContentMotion.cs` -> `src/TokenUsage.App/Controls/ContentMotion.Views.cs` | calls
- `src/TokenUsage.App/Controls/ContentMotion.cs` -> `src/TokenUsage.App/Controls/DataReveal.CountUp.cs` | imports (type only)
- `src/TokenUsage.App/Controls/ContentMotion.cs` -> `src/TokenUsage.App/Controls/DataReveal.cs` | calls
- `src/TokenUsage.App/Controls/ContentMotion.cs` -> `src/TokenUsage.App/Controls/DataReveal.cs` | imports (type only)
- `src/TokenUsage.App/Controls/ContentMotion.cs` -> `src/TokenUsage.App/Controls/MotionSettings.cs` | calls
- `src/TokenUsage.App/Controls/ContentMotion.cs` -> `src/TokenUsage.App/Controls/MotionSettings.cs` | imports (type only)
- `src/TokenUsage.App/Controls/ContentMotion.cs` -> `src/TokenUsage.App/Controls/OptionRowPanel.cs` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.CountUp.cs` -> `external:csharp:Microsoft` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.CountUp.cs` -> `external:csharp:System` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.CountUp.cs` -> `src/TokenUsage.App/Controls/MotionSettings.cs` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `external:csharp:Microsoft` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `external:csharp:System` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `external:csharp:Windows` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `src/TokenUsage.App/Controls/ContentMotion.Views.cs` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `src/TokenUsage.App/Controls/ContentMotion.cs` | calls
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `src/TokenUsage.App/Controls/ContentMotion.cs` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `src/TokenUsage.App/Controls/DataReveal.CountUp.cs` | calls
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `src/TokenUsage.App/Controls/DataReveal.CountUp.cs` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `src/TokenUsage.App/Controls/MotionSettings.cs` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `src/TokenUsage.App/Controls/QuotaMeter.Motion.cs` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `src/TokenUsage.App/Controls/QuotaMeter.xaml.cs` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `src/TokenUsage.App/Controls/SpendDonutChart.xaml.cs` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `src/TokenUsage.App/Controls/UsageHeatmap.xaml.cs` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `src/TokenUsage.App/Controls/UsageTrendChart.Hover.cs` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `src/TokenUsage.App/Controls/UsageTrendChart.Rendering.cs` | imports (type only)
- `src/TokenUsage.App/Controls/DataReveal.cs` -> `src/TokenUsage.App/Controls/UsageTrendChart.Story.cs` | imports (type only)
- Showing 50 of 3359 edges; JSON contains every edge and its evidence.

## Unknown

- `BuildAndRun.ps1:1`: unsupported-language (.ps1)
- `scripts/audit.ps1:1`: unsupported-language (.ps1)
- `scripts/check.ps1:1`: unsupported-language (.ps1)
- `scripts/deps-check.ps1:1`: unsupported-language (.ps1)
- `scripts/install-local.ps1:1`: unsupported-language (.ps1)
- `scripts/package.ps1:1`: unsupported-language (.ps1)
- `scripts/release.ps1:1`: unsupported-language (.ps1)
- `scripts/store/Build-StoreUpload.ps1:1`: unsupported-language (.ps1)
- `scripts/store/Test-StoreReadiness.ps1:1`: unsupported-language (.ps1)
- `scripts/ui-proof.ps1:1`: unsupported-language (.ps1)
- `src/TokenUsage.App/App.xaml:1`: unsupported-language (.xaml)
- `src/TokenUsage.App/App.xaml.cs:62`: call-target-symbol-not-resolved (notifications)

## Flows

- no source-backed call path from a recognized trigger

## Architecture changes

- Nodes: +0 / -0; edges: +0 / -0.
- Boundary changes: 0; new cycles: 0.

## Read next

- Use `status` before relying on this generation.
- Use `impact --changed` for possible impact and related test evidence.
- Use `diff --before <model> --after <model>` for architecture changes.
