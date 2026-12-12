# TokenUsage UI review plan

12 December 2026 · Baseline `4e2c4b6` · [In review](../tasks.json) `winui-capture-review-2026-12-12`

T1–T12 are implemented. The findings below describe the baseline and the acceptance criteria. Compare the original captures with the local results in `.scratch/review12/` using `comparar.html`. T10 only required a fixture change. The live account projection already supplies names and provider marks. The sample empty state explains how to reload sample data. The normal empty state opens Providers.

## Scope

The review covers the 18 [flyout and tray scenarios](../scripts/ui-capture/views.psd1), five [report scenarios](../scripts/ui-capture/reports.psd1) and the existing spending video summary. File names refer to local evidence under `.scratch/ui-capture/` in `views/`, `reports/` and `review-spending.jpg`. The images show English, dark theme, a 440 DIP panel and 1220 DIP reports at 125% display scale. Text scale is unknown.

Source references below start at [the app](../src/TokenUsage.App/) or [the presentation view models](../src/TokenUsage.Presentation/ViewModels/). The offscreen pass covers layout and visible text. Interactive checks remain separate.

## P1 · Prevent misreading a value or action

### T1. Say which part of a quota the report shows

In `report-limits.png`, Codex shows “38%” and Claude “72%”. A person coming from “Live Quotas” in `list.png` or “36% left” in `provider-claude.png` could read those as remaining. “Recent resets” also includes “26 Oct – now” under “Used at close”. That cycle is still open.

- In `Reports/ReportProjection.cs`, `Pace` uses `UsedPercent` and `Resets` includes the current cycle. In `Views/Reports/ReportPage.xaml`, label each pace value “used”. Mark the open period as current and use “Used” for the mixed column. Keep the provider and quota window together.
- Check the lower edge of the amber “Runs out in about…” verdict. It looks cut off in the capture. Compare the rendered bounds of both verdicts in `PaceRepeater` after layout settles. Try a two-line translation beside a one-line verdict. If clipping persists, let each row fit its tallest item.
- **Accept when** a reader can tell consumed from remaining without interpreting a line color. With the same input, 38% used corresponds to 62% left. An open cycle never implies a final reading or a completed reset. Keep unavailable account attribution distinct from measured zero and scope its explanation to the affected rows.

### T2. Preserve the direction of small changes

`report-tokens.png` says “0% vs previous period” alongside 46.3M previous, 46.2M current and a net change of −90K tokens. A small decline reads as no change. In `report-cost.png`, “0% · API list price, not an invoice” also omits the comparison period.

- `ReportProjection.Change` rounds to whole percentages while `Tone` uses the raw values. Use a signed decimal for small changes and a directional label below display precision. Keep the comparison period in the cost summary and the pricing caveat nearby.
- **Accept when** the sample reads about −0.2%. A small increase, small decrease, exact equality and missing baseline all have distinct text. Check the sign, tone and accessible description together in the summary and detail rows.

### T3. Make the effect of history recovery clear before activation

In `advanced.png`, “Preview recovery” and “Recover Claude history” look equally available. The second action sits on a new line without explaining what it changes. `Surfaces/GeneralOptionsViewModel.Claude.cs` gives both commands the same availability check. One calls `RunClaudeRecoveryAsync(true)`, the other passes false. The view model does not require a previous preview.

- Make Preview the first step. Explain what the write action will update, show the scope and distinguish it from a read-only estimate. Check the downstream confirmation path before introducing any extra prompt. Keep Cancel available during work.
- **Accept when** a first-time user can identify the read-only action and see the scope before applying a change. Verify empty, failed, cancelled and successful previews with isolated synthetic history. A preview must leave stored history intact.

## P2 · Fit and interpret the data

### T4. Fit provider names at the actual flyout width

`provider-codex.png`, `provider-claude.png`, `provider-grok.png` and `provider-opencode.png` show “OpenCo…”. In `provider-antigravity.png` even the selected “Antigra…” loses its ending. The heading uses “Antigravity CLI” while `list.png` uses “Antigravity”. A tooltip alone cannot help a person scanning the tabs.

- Revisit the 480 DIP assumption in `ProviderTabCarouselLayout.cs`. In `Views/Dashboard/CompactUsageDashboard.ProviderTabs.cs`, account for both arrows, marks, spacing, current text scale and the widest visible label. Show three tabs when four cannot fit. Use one deliberate short name per provider and keep the full accessible name.
- **Accept when** OpenCode and Antigravity fit at 440 DIPs on both pages, including selection. Keep the selected provider visible as the page changes. Verify first and last arrows, keyboard focus and longer translations. Keep one row and the current font size.

### T5. Preserve model versions in legends

In `report-model.png`, “Claude · claude-sonnet-…” loses the distinguishing suffix. The detail table shows “claude-sonnet-4-5”. The legend leaves unused space to the right.

- `HistoryLegend` and `CostLegend` in `ReportPage.xaml` use a uniform grid with 170 DIP minimum items. Let the visible entries use the row width. Wrap whole entries before trimming text. If a single identifier exceeds the row, preserve its version and expose the complete name on focus and hover.
- **Accept when** the three sample names fit at the captured width. Two versions of one model remain distinguishable with six series, at narrower widths and with larger text. Keep each swatch with its label.

### T6. Give the daily table its own columns

In `report-day.png`, all 30 rows have a blank “Change” and “1” in “Active days”. “Name” contains dates. The extra columns squeeze the values that vary.

- `ReportProjection.Rows` supplies an empty delta and one active day for this grouping. Match the headers and cells in `ReportDetailRows` to the grouping. Use Date, token count and share for days. Give the share indicator the freed width and keep the numeric percentage.
- **Accept when** the daily table has no empty or constant columns. Switching back restores valid comparisons and active-day counts for agents and models. Keep headers, row values, reading order and sorting aligned.

### T7. Distinguish chart grouping from table grouping

`report-tokens.png` uses “By provider”, “Active providers” and “Agent” for the same provider dimension. The detail selector also offers Model and Day. In `report-model.png`, “By model” appears with “Colors identify providers”. A reader cannot tell which control changes the table or how to match a model to the plot.

- Use one term for the provider dimension where `ReportProjection.AgentName` resolves a provider. Name the chart and table controls independently in `ReportPage.xaml`. Explain how models within a provider differ. Keep the comparison totals visible when cumulative lines overlap.
- **Accept when** a person can identify the series and table grouping after changing each control independently. Check two models under one provider and nearly equal comparison totals. Use the legend and values as cues in addition to color.

### T8. Explain the calendar scale

`calendar.png` gives 1 October (3.7M) and 2 October (2.4M) the same strongest shade. The four swatches only say “Low” and “High”. Comparing months by color alone can suggest equal volumes.

- `UsageHeatmapProjector.cs` uses a square-root scale relative to the maximum. Keep the daily numbers. Use the existing legend area to identify the period maximum and make each range available on hover and focus. Derive the ranges from the same calculation as the cells.
- **Accept when** a reader can explain why the two dates share a shade and distinguish no activity from a low value. Check a single active day, an all-zero range and a month with one outlier. Preserve today’s outline and day/value contrast.

### T9. Name the measure in the spending view

`spending.png` repeats $48.12 USD in the header and donut. A strip and the donut encode the same split. “Share by Provider” sits over rows mixing 15.4M, 25.6% and $12.30 without labeling the first two quantities.

- In `Views/Dashboard/CompactUsageDashboard.xaml`, label the breakdown “Share of spend” and identify token counts. Keep the shared header stable across tabs. Use one distribution graphic in this view and give the center a distinct purpose or remove its repeated text.
- **Accept when** readers can tell which measure the percentages use even when token and cost shares differ. Keep the 0.8% provider readable in text, totals unchanged and the panel no taller. Review each period and the no-priced-data state.

### T10. Make tray rows identifiable without matching percentages

`tray.png` shows “Session” and “Weekly” twice. The provider logos appear in the strip but the four rings below have empty centers and the names above the window labels are blank. Compare the clearly labeled rows in `spending.png`. **Verify in the running tray first.** The adapter supplies synthetic accounts and the shared template already requests a mark and profile label.

- Trace `Views/Tray/TraySummaryView.xaml`, `Controls/AccountQuotaList.xaml` and `QuotaRowResources.xaml`. Check the profile label and image load after layout settles. If the problem persists, identify each group with a safe provider name even when logos fail or the strip hides names.
- **Accept when** two providers with identical percentages and two accounts under one provider remain distinguishable without exposing account identifiers. Check accessible names and the missing-reading state. If the issue only occurs in the host, keep the resolution in the adapter.

### T11. Route the empty state to provider setup

`empty.png` says “No providers yet” and offers “Open options”. `FlyoutViewModel.OpenOptions` calls `OptionsNavigationViewModel.Open`, which selects Home. The setup destination is another tab. The sample's “This build has no data source connected” requires a different explanation if setup is unavailable.

- Send the empty-state action to Providers when setup is possible. Preserve the toolbar settings destination. When setup is unavailable, explain the limitation without offering a dead end.
- **Accept when** the next action leads directly to provider status or setup and Back is predictable. Keep `loading.png`, `unavailable.png` and the Pending row in `providers.png` distinct from a successful empty result. Avoid claiming that a disconnected sample can collect data.

## P3 · Clarify secondary controls

### T12. Distinguish saved settings from active behavior

In `general.png`, “Collect after each task” is on beside “Manual only”. “Retry limits” looks available while “Account limits” is off. In `notifications.png`, the Windows alerts switch is off but the disabled child switches retain their on positions. In `personalization.png`, two “Reset” actions affect different settings.

- In `Views/Options/`, name the scheduled refresh separately from collection after a task. Clarify whether Retry runs a one-time check or requires enabled limits. Use the existing alerts section title to explain that saved choices are paused. Give folder and layout resets distinct tooltips and accessible names.
- **Accept when** a reader can predict what runs automatically and which choice each Reset affects. Turning alerts back on restores the previous choices. Verify the Retry command before changing availability. Keep the existing vertical footprint.

## Evidence limits and follow-up

- [The dashboard adapter](../scripts/ui-capture/TokenUsage.cs) selects 30 days for the sample. The seven-day default in `appearance.png` is compatible with that selection. [The reports and tray adapter](../scripts/ui-capture/TokenUsage.Reports.cs) uses separate inputs. Different totals across those images do not prove a calculation error.
- The host measures full panels. The top edges of Undo and Reset in `personalization.png`, the expanded chevron and the missing tab marks in `provider-opencode.png` need a settled-window check. The spending sequence explicitly restarts the animation. It cannot establish a startup flash or frame timing.
- During future implementation, use the same isolated sample for cross-view comparisons. Share enlarged-text verification with `claude-history-reports-2026-10-05`. Check dark, light and contrast themes, keyboard navigation, Narrator and reduced motion. Preserve the panel height cap, selected period and account privacy. No real histories or live accounts are needed.
