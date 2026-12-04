using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using TokenUsage.Core.Automation;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;

namespace TokenUsage.App.ViewModels.Reports;

/// <summary>One quota history to show: the panel's own (one reading per provider) or a selected switcher account.</summary>
public sealed record ReportQuotaSource(string Prefix, string HistoryPath, ProviderInstanceKey? Scope,
    IReadOnlySet<string> Providers, bool TokensAttributable);

/// <summary>
/// The usage report: how much was used against the previous period and why it changed, whether
/// each quota lasts to its reset, and how recent resets compare.
/// </summary>
public sealed partial class ReportViewModel : ObservableObject, IDisposable
{
    // The current cycle and three before it: enough to compare, short enough to scan.
    private const int Cycles = 4;
    private readonly string _databasePath;
    private readonly Func<IReadOnlyList<ReportQuotaSource>> _getQuotaSources;
    private readonly Func<string, string> _text;
    private readonly TimeProvider _clock;
    private UsageReport? _current;
    private UsageReport? _previous;
    private bool _capturing;
    private bool _reloadAfterCapture;
    private int _loadVersion;
    private readonly SemaphoreSlim _readGate = new(1, 1);
    private CancellationTokenSource? _loadCancellation;
    private bool _disposed;

    public ReportViewModel(string databasePath, Func<IReadOnlyList<ReportQuotaSource>> getQuotaSources,
        Func<string, string> text, TimeProvider? clock = null)
    {
        _databasePath = databasePath;
        _getQuotaSources = getQuotaSources;
        _text = text;
        _clock = clock ?? TimeProvider.System;
        Kpis = (ReportKpi[])
        [
            EmptyKpi("ReportKpiTokens", ReportSection.Tokens),
            EmptyKpi("ReportKpiDaily", ReportSection.Tokens),
            EmptyKpi("ReportKpiCost", ReportSection.Cost),
            EmptyKpi("ReportKpiRisk", ReportSection.Limits),
        ];
    }

    public IReadOnlyList<int> PeriodOptions { get; } = Array.AsReadOnly<int>([7, 30, 90, ReportPeriod.AllHistoryDays]);

    [ObservableProperty] public partial int PeriodDays { get; set; } = 30;
    [ObservableProperty] public partial ReportSection Section { get; set; }
    [ObservableProperty] public partial ReportGrouping Grouping { get; set; } = ReportGrouping.Agent;
    [ObservableProperty] public partial string Subtitle { get; private set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCapture))]
    public partial bool IsLoading { get; private set; } = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCapture))]
    public partial bool IsContentReady { get; private set; }
    [ObservableProperty] public partial string? ErrorText { get; private set; }
    [ObservableProperty] public partial string? NoUsageText { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleKpis))]
    public partial IReadOnlyList<ReportKpi> Kpis { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ReportPace> Paces { get; private set; } = [];
    [ObservableProperty] public partial ReportDaily? Daily { get; private set; }
    [ObservableProperty] public partial bool ShowModels { get; set; }
    [ObservableProperty] public partial int ModelFocus { get; set; }
    [ObservableProperty] public partial IReadOnlyList<ReportStep> Steps { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ReportReset> Resets { get; private set; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    public partial IReadOnlyList<ReportRow> Rows { get; private set; } = [];

    public bool HasPaces => Paces.Count > 0;
    public bool HasResets => Resets.Count > 0;
    public bool HasSteps => Steps.Count > 0;
    public bool HasMovers => Steps.Any(step => !step.IsTotal);
    public bool HasRows => Rows.Count > 0;
    [ObservableProperty] public partial bool HasComparison { get; private set; } = true;
    public bool HasError => ErrorText is not null;
    public IReadOnlyList<ReportKpi> VisibleKpis => Kpis.Where(kpi => kpi.Section == Section).ToArray();
    public bool CanCapture => IsContentReady && !IsLoading;
    public event EventHandler? ContentReplaced;

    private ReportKpi EmptyKpi(string key, ReportSection section) => new(_text(key), "—", "", ReportTone.Neutral, section);

    public bool TryBeginCapture()
    {
        if (!CanCapture || _capturing) return false;
        _capturing = true;
        return true;
    }

    public void EndCapture()
    {
        _capturing = false;
        if (!_reloadAfterCapture) return;
        _reloadAfterCapture = false;
        _ = LoadAsync();
    }

    partial void OnPeriodDaysChanged(int value) => _ = LoadAsync();
    partial void OnSectionChanged(ReportSection value) => OnPropertyChanged(nameof(VisibleKpis));
    partial void OnGroupingChanged(ReportGrouping value) => UpdateRows();
    partial void OnPacesChanged(IReadOnlyList<ReportPace> value) => OnPropertyChanged(nameof(HasPaces));
    partial void OnResetsChanged(IReadOnlyList<ReportReset> value) => OnPropertyChanged(nameof(HasResets));
    partial void OnStepsChanged(IReadOnlyList<ReportStep> value)
    {
        OnPropertyChanged(nameof(HasSteps));
        OnPropertyChanged(nameof(HasMovers));
    }
    partial void OnErrorTextChanged(string? value) => OnPropertyChanged(nameof(HasError));

    public async Task LoadAsync()
    {
        if (_disposed) return;
        if (_capturing)
        {
            _reloadAfterCapture = true;
            return;
        }
        int version = ++_loadVersion;
        _loadCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        CancellationToken token = cancellation.Token;
        int requestedDays = PeriodDays;
        ErrorText = null;
        IsLoading = true;
        try
        {
            // Cancel superseded work, and keep at most one store read in progress even if a
            // synchronous SQLite command needs a moment to observe cancellation.
            ReportUsage usage;
            IReadOnlyList<ReportQuotaInput> quotas;
            DateTimeOffset now = _clock.GetUtcNow();
            DateOnly today = DateOnly.FromDateTime(now.ToLocalTime().DateTime);
            ReportPeriod period = ReportPeriod.LastDays(today, requestedDays);
            await _readGate.WaitAsync(token);
            try
            {
                usage = await ReportUsageReader.ReadAsync(_databasePath, period, token);
                quotas = await ReadQuotasAsync(usage.IsRecorded, now, token);
            }
            finally
            {
                _readGate.Release();
            }
            (UsageReport current, UsageReport? previous) = (usage.Current, usage.Previous);
            if (version != _loadVersion || token.IsCancellationRequested) return;

            if (period.IsAllHistory) period = period with { From = usage.FirstRecordedDate ?? today };
            ReportPace[] paces = quotas.Select(quota => ReportProjection.Pace(quota, now, _text))
                .OfType<ReportPace>().ToArray();
            string subtitle = period.Previous is { } comparison
                ? string.Format(CultureInfo.CurrentCulture, _text("ReportSubtitleFormat"), Range(period), Range(comparison))
                : string.Format(CultureInfo.CurrentCulture, _text("ReportHistorySubtitleFormat"), Range(period));
            ReportDaily daily = ReportProjection.Daily(current, previous, period);
            ReportKpi[] kpis = ReportProjection.Kpis(current, previous, period, today,
                    paces.Count(pace => pace.Tone is ReportTone.Warning or ReportTone.Critical), paces.Length, _text)
                .Select(kpi => (kpi.Section switch
                {
                    ReportSection.Cost => daily.HasCost,
                    ReportSection.Limits => paces.Length > 0,
                    _ => usage.IsRecorded,
                }) ? kpi : kpi with { Value = "—", Detail = "", Tone = ReportTone.Neutral })
                .ToArray();
            IReadOnlyList<ReportStep> steps = previous is null ? [] : ReportProjection.Waterfall(current, previous, _text);
            ReportReset[] resets = quotas.SelectMany(quota => ReportProjection.Resets(quota, Cycles, now, _text)).ToArray();
            IReadOnlyList<ReportRow> rows = ReportProjection.Rows(current, previous, Grouping, _text);
            bool hasContent = usage.IsRecorded || paces.Length > 0 || resets.Length > 0;
            string? noUsage = usage.IsRecorded ? null : _text("ReportNoUsageYet");

            _current = current;
            _previous = previous;
            Subtitle = subtitle;
            HasComparison = previous is not null;
            Paces = paces;
            Daily = daily;
            ModelFocus = 0;
            Steps = steps;
            Resets = resets;
            Rows = rows;
            NoUsageText = noUsage;
            Kpis = kpis;
            ErrorText = null;
            IsContentReady = hasContent;
            ContentReplaced?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (version != _loadVersion) return;
            ErrorText = _text("ReportLoadFailed");
        }
        finally
        {
            if (ReferenceEquals(_loadCancellation, cancellation)) _loadCancellation = null;
            if (version == _loadVersion && !_disposed) IsLoading = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ++_loadVersion;
        _loadCancellation?.Cancel();
        GC.SuppressFinalize(this);
    }

    private void UpdateRows()
    {
        if (_current is not null)
            Rows = ReportProjection.Rows(_current, _previous, Grouping, _text);
    }

    private async Task<IReadOnlyList<ReportQuotaInput>> ReadQuotasAsync(bool hasDatabase, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var inputs = new List<ReportQuotaInput>();
        UsageRepository? repository = null;
        var windowTokens = new Dictionary<(string ProviderId, DateTimeOffset From, DateTimeOffset To), long>();
        foreach (ReportQuotaSource source in _getQuotaSources())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var store = new QuotaResetHistoryStore(source.HistoryPath, _clock, source.Scope);
            QuotaHistoryReadResult read = await store.ReadAsync(cancellationToken);
            if (read.Availability != QuotaHistoryAvailability.Available || read.History is null) continue;
            foreach (string providerId in read.History.Windows.Select(window => window.ProviderId).Distinct()
                         .Where(source.Providers.Contains))
            {
                foreach (IGrouping<string, QuotaResetCycle> metric in QuotaResetCycleQuery.Build(read.History, providerId, now)
                             .GroupBy(cycle => cycle.MetricId))
                {
                    QuotaResetCycle[] cycles = metric.OrderBy(cycle => cycle.FromUtc).ToArray();
                    QuotaResetCycle? current = cycles.LastOrDefault(cycle => cycle.IsCurrent);
                    // Day-long and longer windows decide whether work can continue; five-hour
                    // windows refill within a session and would crowd the page.
                    if (current is null || ReportProjection.Duration(current) < TimeSpan.FromDays(1)) continue;
                    bool scoped = metric.Key.Contains(".scoped.", StringComparison.Ordinal);
                    if (scoped && current.UsedPercent < 1m) continue;
                    var observations = new Dictionary<DateTimeOffset, IReadOnlyList<QuotaObservation>>();
                    Dictionary<DateTimeOffset, long>? tokens = source.TokensAttributable && hasDatabase ? [] : null;
                    foreach (QuotaResetCycle cycle in cycles.TakeLast(Cycles))
                    {
                        (DateTimeOffset from, DateTimeOffset to) = ReportProjection.Window(cycle, now);
                        if (to <= from) continue;
                        observations[cycle.FromUtc] = (await store.Journal.ReadAsync(providerId, metric.Key, from, to,
                            cancellationToken)).Observations;
                        if (tokens is null) continue;
                        var key = (providerId, from, to);
                        if (!windowTokens.TryGetValue(key, out long total))
                        {
                            repository ??= await Task.Run(() => UsageRepository.OpenReadOnlyAsync(_databasePath, cancellationToken),
                                cancellationToken);
                            UsageRepository usage = repository;
                            total = await Task.Run(() => usage.SumTokensAsync(from, to, new AgentId(providerId),
                                cancellationToken), cancellationToken);
                            windowTokens.Add(key, total);
                        }
                        tokens.Add(cycle.FromUtc, total);
                    }
                    inputs.Add(new ReportQuotaInput(Title(source.Prefix, providerId, current, scoped), providerId,
                        cycles, observations, tokens));
                }
            }
        }
        return inputs;
    }

    private string Title(string prefix, string providerId, QuotaResetCycle cycle, bool scoped)
    {
        double days = Math.Round(ReportProjection.Duration(cycle).TotalDays);
        string window = days == 7 ? _text(scoped ? "ReportWindowWeeklyScoped" : "ReportWindowWeekly")
            : string.Format(CultureInfo.CurrentCulture, _text("ReportWindowDaysFormat"), days);
        string name = prefix.Length > 0 ? prefix : ReportProjection.AgentName(providerId);
        return name + " · " + window;
    }

    private static string Range(ReportPeriod period)
    {
        string format = period.IsAllHistory ? "d MMM yyyy" : "d MMM";
        return period.From.ToString(format, CultureInfo.CurrentCulture) + " – " + period.To.ToString(format, CultureInfo.CurrentCulture);
    }
}
