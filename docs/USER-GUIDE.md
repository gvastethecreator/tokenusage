# Using TokenUsage

A short tour of the tray view, the report, and the options. For data sources, see
the [provider matrix](PROVIDER-MATRIX.md).

## Tray view

Click the TokenUsage icon in the tray. The view shows tokens for today, 7 days,
and 30 days. It starts on the last 7 days. Change this in **Options › Appearance ›
Default period**. Selecting another period in the tray updates tool totals,
known costs, the spending donut and each tool’s detail chart. The 7-day and
30-day lists show a bar per day. A tool with unpriced tokens stays in the list.

The calendar always shows the last 30 days. Each active day shows its token
count, including unpriced usage. Hover or focus a day for exact figures.

Hover over the tray icon for a short quota summary. It opens after 0.4 seconds;
choose another delay in **Options › Appearance**. The tray icon follows the
light or dark taskbar theme.

If the content is taller than the screen, scroll the tray view.

## Quota

Quota rows show what is left and when it resets. In **Options › Appearance ›
Compact limits**, choose one display:

- **Bars**: the bar sits on the title line, between the quota name and the
  reading. All rows share the same columns, so bars start and end at the same
  place. At large text sizes, the bar moves below the title.
- **Rings**: a ring for each quota window.
- **Numbers only**: the readings without a meter.
- **Icons**: one tile per provider, with its mark on the left and the weekly and
  session percentages stacked on the right. Six or more tiles fit in one row.
  Extra accounts and quota scopes wrap to more rows.

Point to a quota or focus it with the keyboard to see its source, status, last
reading, and reset time. A stale or failed reading shows a "!" only on hover or
keyboard focus.

**Show usage as** switches between remaining and used. **Reset times** switches
between relative and exact times.

## Providers and accounts

**Options › Providers** lists the detected sources first; the others wait under
**Not detected**. Each source shows the account it is signed in with, masked
until you click it. TokenUsage reads the address from the tool's own local files
and keeps it only in memory.

Every readable claude-swap and code-swap account appears in the tray view with
its number. In **Options › Advanced › Dashboard layout**, each provider lists its
accounts. Use the eye to hide an account or one of its quota bars. Accounts
follow their provider's place in the order, and hiding a provider hides its
accounts.

## Report

Open the report from the tray view. **Tokens** shows usage by provider or model,
a cumulative chart, and the largest changes from the previous period. **Cost**
shows reported and estimated spend in USD. **Limits** shows quota pace and
recent resets.

Choose 7, 30, or 90 days to compare with the period before it, or **All
history**. Point to a bar for its exact values, or press Tab to focus the chart
and use the arrow keys.

The share button saves the selected tab as a PNG and copies it to the
clipboard. Set the folder in **Options › Advanced**.

See the [Cost tab](assets/screenshots/report-cost.webp), the
[Limits tab](assets/screenshots/report-limits.webp), and the
[largest changes](assets/screenshots/report-changes.webp).

## Appearance

In **Options › Appearance**:

- **Theme**: System, Light, or Dark. **Density**: Default or Compact.
- **Backdrop**: Acrylic, Acrylic Thin, Mica, or Mica Alt. Mica uses the desktop
  wallpaper, not the windows behind the app.
- **Backdrop intensity**: Off to 100%. Off keeps the surface solid. The tray
  menu has presets.
- **Surface tint**: Off, the Windows accent, a preset (Slate, Ocean, Sage, Rose,
  Amber, Violet), or a custom color. **Tint strength** goes from 0 to 100%.
  TokenUsage lowers the applied strength when text would lose contrast. High
  contrast or turned-off Windows transparency effects turn the tint off.

The tray view, the tray hover, and the report follow the same settings. Motion
follows the Windows animation setting.

![Appearance options](assets/screenshots/appearance-settings.webp)

## Refresh

While the app is open, **Scheduled refresh** in **Options › General** controls
the timer. Turning it off leaves **Collect after each task** unchanged.
A background refresh skips local sources that have not
changed and keeps their last complete reading.

**Refresh** reads every source again and reloads live quotas, also during
startup. Claude quota requests wait at least 30 seconds between them and follow
the server's retry limit. A failed request keeps the last good reading.

To review missing Claude usage first, choose **Options › Advanced › Preview recovery**.
The preview reads up to 400 days of local history. **Add missing usage to history**
appears only after a complete preview finds missing records.

**Fix issues** in **Options › Providers** refreshes incomplete providers,
recovers missing Claude history, installs missing refresh hooks when background
collection is on, and reloads live quotas.

## Command line

The portable ZIP includes `tokenusage.cmd`. Packaged installs can use the
`tokenusage` execution alias.

```powershell
tokenusage refresh
tokenusage report --days 30 --format human
tokenusage report --from 2026-07-01 --to 2026-07-31 --agent codex --format json
tokenusage limits --format json
tokenusage doctor --format human
tokenusage pricing audit --format human
```

Run `tokenusage refresh` before a report when the app has not updated the local
store. JSON output uses versioned names such as `tokenusage.report.v1`,
`tokenusage.limits.v1`, and `tokenusage.doctor.v1`. See
[pricing evidence](PRICING.md) for `tokenusage pricing refresh`.
