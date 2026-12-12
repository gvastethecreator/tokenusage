using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using TokenUsage.Core.Automation;

namespace TokenUsage.App.ViewModels.Reports;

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
    private readonly IReadOnlyList<ReportKpi> _placeholders;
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
        DateTimeOffset now = _clock.GetUtcNow();
        ReportPeriod period = ReportPeriod.LastDays(DateOnly.FromDateTime(now.ToLocalTime().DateTime), PeriodDays);
        _placeholders = ReportProjection.Kpis(null, null, period, now, [], _text)
            .Select(kpi => kpi with { IsPlaceholder = true }).ToArray();
        Kpis = _placeholders;
    }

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

    partial void OnPeriodDaysChanged(int value)
    {
        ClearContent();
        _ = LoadAsync();
    }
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
                quotas = await ReportQuotaReader.ReadAsync(_getQuotaSources(), _databasePath, usage.IsRecorded, now,
                    Cycles, _clock, _text, token);
            }
            finally
            {
                _readGate.Release();
            }
            UsageReport current = usage.Current;
            UsageReport? previous = usage.Previous is { Days.Count: > 0 } ? usage.Previous : null;
            if (version != _loadVersion || token.IsCancellationRequested) return;

            if (period.IsAllHistory) period = period with { From = usage.FirstRecordedDate ?? today };
            ReportPace[] paces = quotas.Select(quota => ReportProjection.Pace(quota, now, _text))
                .OfType<ReportPace>().ToArray();
            string subtitle = previous is not null && period.Previous is { } comparison
                ? string.Format(CultureInfo.CurrentCulture, _text("ReportSubtitleFormat"), Range(period), Range(comparison))
                : period.IsAllHistory
                    ? string.Format(CultureInfo.CurrentCulture, _text("ReportHistorySubtitleFormat"), Range(period))
                    : Range(period);
            ReportDaily daily = ReportProjection.Daily(current, previous, period);
            IReadOnlyList<ReportKpi> kpis = ReportProjection.Kpis(usage.IsRecorded ? current : null,
                previous, period, now, paces, _text);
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
            ClearContent();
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

    private void ClearContent()
    {
        IsContentReady = false;
        _current = _previous = null;
        Subtitle = "";
        HasComparison = false;
        NoUsageText = null;
        Daily = null;
        Paces = [];
        Steps = [];
        Resets = [];
        Rows = [];
        Kpis = _placeholders;
    }

    private void UpdateRows()
    {
        if (_current is not null)
            Rows = ReportProjection.Rows(_current, _previous, Grouping, _text);
    }

    private static string Range(ReportPeriod period)
    {
        string format = period.IsAllHistory ? "d MMM yyyy" : "d MMM";
        return period.From.ToString(format, CultureInfo.CurrentCulture) + " – " + period.To.ToString(format, CultureInfo.CurrentCulture);
    }
}
