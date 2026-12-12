using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using TokenUsage.App.Controls;
using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.App.ViewModels.Reports;
using TokenUsage.App.ViewModels.Sample;
using TokenUsage.App.ViewModels.Tray;
using TokenUsage.App.Views.Reports;
using TokenUsage.App.Views.Tray;
using TokenUsage.Core.Appearance;
using TokenUsage.Core.Automation;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;

namespace WinUIProof
{
    internal sealed partial class CaptureApp
    {
        private static void PopulateDashboard(TokenUsage.App.MainPage page)
        {
            var dashboard = page.ViewModel.Dashboard;
            if (!dashboard.IsSampleModeEnabled) throw new InvalidOperationException("Sample mode required.");
            var resources = new ResourceLoader();
            var today = new DateOnly(2026, 10, 30);
            int days = dashboard.CompactPeriodDays;
            var rows = new List<DailyUsageRollup>();
            foreach (var slice in dashboard.ActiveSample.SpendSlices)
            {
                // Distribute each sample amount over the month without changing its total.
                int seed = slice.ProviderId.Sum(c => (int)c);
                int[] weights = Enumerable.Range(0, days).Select(i =>
                    today.AddDays(-i).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday
                        ? 3 + (seed + i) % 8 : 12 + (seed + i * (seed % 13 + 9)) % 53).ToArray();
                int total = weights.Sum();
                decimal amount = (decimal)slice.Amount;
                decimal remaining = amount;
                for (int i = 0; i < days; i++)
                {
                    decimal cost = i == days - 1 ? remaining : decimal.Round(amount * weights[i] / total, 6);
                    remaining -= cost;
                    long tokens = (long)(cost * 1_250_000);
                    rows.Add(new(today.AddDays(-i), "UTC", new AgentId(slice.ProviderId), null,
                        new ModelId("sample"), new TokenBreakdown(tokens - tokens / 5, tokens / 5, 0, 0, 0),
                        null, cost, 0, 0, weights[i], CoverageKind.Complete));
                }
            }

            // The sample projector intentionally discards rollups. Project in memory without
            // switching the live session on. Select first, since selection resets the trend.
            if (Scenario.StartsWith("provider-", StringComparison.Ordinal))
            {
                var id = Scenario["provider-".Length..];
                dashboard.SelectedProvider = dashboard.ProviderOptions.Single(p => p.ProviderId == id)
                    with { IsSelected = true };
            }
            var local = LocalUsageCardProjector.Create(rows, today, resources.GetString);
            var data = CompactDashboardProjector.Create(today, rows, [], false, null, local,
                dashboard.SelectedProvider?.ProviderId, resources.GetString, dashboard.GetProviderLimits,
                periodDays: days);
            // These observable setters are private in the separate Presentation assembly.
            void Set(string name, object value) => dashboard.GetType().GetProperty(name)!.SetValue(dashboard, value);
            Set(nameof(dashboard.LocalUsage), local);
            Set(nameof(dashboard.ProviderSummaries), data.ProviderSummaries);
            Set(nameof(dashboard.PeriodProviderSummaries), data.PeriodProviderSummaries);
            Set(nameof(dashboard.ObservedProviders), data.PeriodProviderSummaries);
            Set(nameof(dashboard.SpendProviders), data.PeriodProviderSummaries);
            Set(nameof(dashboard.GlobalSpendSlices), data.GlobalSpendSlices);
            Set(nameof(dashboard.GlobalDonutCenterText), data.GlobalDonutCenterText);
            Set(nameof(dashboard.GlobalTokensText), data.GlobalTokensText);
            Set(nameof(dashboard.GlobalActivity), data.GlobalActivity);
            Set(nameof(dashboard.GlobalHeatmap), data.GlobalHeatmap);
            Set(nameof(dashboard.SelectedProviderHeatmap), data.SelectedProviderHeatmap);
            Set(nameof(dashboard.SelectedProviderTrend), data.SelectedProviderTrend);
        }

        private FrameworkElement CreateReportOrTray()
        {
            var resources = new ResourceLoader();
            var theme = RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
            var background = new SolidColorBrush(GetShellColor(theme));
            if (Scenario == "tray")
            {
                var sample = SampleDashboardCatalog.Create(SampleScenario.Normal, resources.GetString);
                var cards = sample.Providers.Where(card => card.Windows.Count > 0).ToArray();
                IReadOnlyList<QuotaWindow> Limits(string id) =>
                    cards.FirstOrDefault(card => card.ProviderId == id)?.Windows ?? [];
                var today = new DateOnly(2026, 10, 30);
                var dashboard = CompactDashboardProjector.Create(today, [], [], true, sample,
                    LocalUsageCardProjector.Create([], today, resources.GetString), null, resources.GetString,
                    Limits, includeVisualizations: false);
                var items = TraySummaryProjector.Create(
                    cards.Select(card => new TrayProviderPreference(card.ProviderId, card.Name, true, true)).ToArray(),
                    dashboard.ProviderSummaries, Limits, resources.GetString);
                var accounts = cards.Select((card, i) => new AccountQuota(card.ProviderId, card.ProviderId,
                    card.Name, card.PlanLabel, QuotaReading.Create("Sample", "Current", "12:00", false, resources.GetString),
                    // AccountQuota.Create decorates each live window with its profile.
                    card.Windows.Select(window => window with
                    {
                        ProviderId = card.ProviderId,
                        ProfileLabel = card.Name,
                        AutomationName = TextParts.Sentences(card.Name, window.AutomationName)
                    }).ToArray()) { Number = i + 1 }).ToArray();
                if (items.Count == 0 || accounts.Length == 0) throw new InvalidOperationException("Empty tray sample.");
                var tray = new TraySummaryView { Background = background };
                tray.Apply(items, AppearanceSettings.Default, accounts);
                PrepareAsync = async () =>
                {
                    await Task.Delay(250); // Provider marks decode asynchronously.
                    tray.MeasureContent();
                };
                return tray;
            }

            var (section, grouping) = Scenario switch
            {
                "report-tokens" => (ReportSection.Tokens, ReportGrouping.Agent),
                "report-model" => (ReportSection.Tokens, ReportGrouping.Model),
                "report-day" => (ReportSection.Tokens, ReportGrouping.Day),
                "report-cost" => (ReportSection.Cost, ReportGrouping.Agent),
                "report-limits" => (ReportSection.Limits, ReportGrouping.Agent),
                _ => throw new ArgumentException($"Unknown report scenario: {Scenario}")
            };
            var model = new ReportViewModel(Path.Combine(DataDirectory, "sample.db"), () => [], resources.GetString);
            model.LoadProof();
            var page = new ReportPage(model) { Background = background };
            page.SelectProof(section, grouping);
            PrepareAsync = async () =>
            {
                page.UpdateLayout();
                await Task.Delay(250);
                DataReveal.CompleteAll(page.XamlRoot);
            };
            return page;
        }
    }
}

namespace TokenUsage.App.Views.Reports
{
    public sealed partial class ReportPage
    {
        internal void SelectProof(ReportSection section, ReportGrouping grouping)
        {
            _capturing = true;
            ReportScrollViewer.CanContentRenderOutsideBounds = true;
            ViewModel.Section = section;
            ViewModel.Grouping = grouping;
            ViewModel.ShowModels = grouping == ReportGrouping.Model;
            static void Select(StackPanel panel, string tag) =>
                panel.Children.OfType<RadioButton>().Single(button => Equals(button.Tag, tag)).IsChecked = true;
            Select((StackPanel)ReportSectionHost.Child, section.ToString());
            Select(ReportGroupingChips, grouping.ToString());
            foreach (var rows in new[] { ReportChangeRows, ReportResetRows, ReportDetailRows })
                rows.Layout = new ReportCaptureStackLayout(Orientation.Vertical, 0);
            Bindings.Update();
        }
    }
}

namespace TokenUsage.App.ViewModels.Reports
{
    public sealed partial class ReportViewModel
    {
        internal void LoadProof()
        {
            var now = new DateTimeOffset(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);
            var period = ReportPeriod.LastDays(DateOnly.FromDateTime(now.LocalDateTime), PeriodDays);
            var previous = period.Previous!;
            var current = SampleUsage(period);
            _current = current;
            _previous = SampleUsage(previous);
            ReportQuotaInput[] quotas = [Weekly("codex", "Codex", 38), Weekly("claude", "Claude", 72)];
            Subtitle = string.Format(System.Globalization.CultureInfo.CurrentCulture, _text("ReportSubtitleFormat"), Range(period), Range(previous));
            Daily = ReportProjection.Daily(_current, _previous, period);
            Paces = quotas.Select(q => ReportProjection.Pace(q, now, _text)).OfType<ReportPace>().ToArray();
            Resets = quotas.SelectMany(q => ReportProjection.Resets(q, Cycles, now, _text)).ToArray();
            Kpis = ReportProjection.Kpis(_current, _previous, period, now, Paces, _text);
            Steps = ReportProjection.Waterfall(_current, _previous, _text);
            UpdateRows();
            IsLoading = false;
            IsContentReady = true;
            // Keep the capture lock until this single-use process exits. Loaded must never read a store.
            if (!TryBeginCapture()) throw new InvalidOperationException("Report sample unavailable.");

            ReportQuotaInput Weekly(string id, string title, int used)
            {
                var cycles = new List<QuotaResetCycle>();
                var observations = new Dictionary<DateTimeOffset, IReadOnlyList<QuotaObservation>>();
                var totals = new Dictionary<DateTimeOffset, long>();
                for (int i = 0; i < Cycles; i++)
                {
                    var start = now.AddDays(-4 - 7 * i);
                    var reset = start.AddDays(7);
                    var end = i == 0 ? now : reset;
                    int percent = i == 0 ? used : 92 - 9 * i;
                    cycles.Add(new(id, "quota.weekly", start, end, i == 0, 10080, percent, end, reset, null, null, null));
                    int days = (end - start).Days;
                    observations[start] = Enumerable.Range(1, days).Select(day =>
                    {
                        var at = start.AddDays(day);
                        decimal value = percent * (day == days ? 1m : (day - (day % 2) * .35m) / days);
                        return new QuotaObservation(id, "quota.weekly", at, at, value, 100, 10080, reset);
                    }).ToArray();
                    totals[start] = current.AgentDays.Where(row => row.AgentId.Value == id
                        && row.Date > DateOnly.FromDateTime(start.LocalDateTime)
                        && row.Date <= DateOnly.FromDateTime(end.LocalDateTime)).Sum(row => row.Metrics.Tokens.Total);
                }
                return new(title, id, cycles, observations, totals);
            }
        }

        private static UsageReport SampleUsage(ReportPeriod period)
        {
            var rows = new List<DailyUsageRollup>();
            for (int day = 0; day < period.Days; day++)
            {
                var date = period.From.AddDays(day);
                int n = date.DayNumber;
                Add("codex", "gpt-5", 46 + n * 17 % 91, 2.5m);
                Add("claude", "claude-sonnet-4-5", 28 + n * 23 % 74, 4m);
                Add("opencode", "gpt-5-mini", 9 + n * 13 % 48, .8m);

                void Add(string agent, string model, int units, decimal rate)
                {
                    if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) units /= 3;
                    rows.Add(new(date, "UTC", new AgentId(agent), null, new ModelId(model),
                        new TokenBreakdown(units * 8000, units * 2000, 0, 0, 0),
                        null, units * rate / 100m, 0, 0, units, CoverageKind.Complete));
                }
            }
            return UsageReportQuery.Build(rows);
        }
    }
}
