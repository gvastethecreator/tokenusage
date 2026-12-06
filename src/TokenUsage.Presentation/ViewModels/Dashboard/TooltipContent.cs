using System.Globalization;

namespace TokenUsage.App.ViewModels.Dashboard;

/// <summary>One aligned label and value line in a structured tooltip.</summary>
public sealed record TooltipRow(string Label, string Value, bool IsAttention = false)
{
    public bool IsNormal => !IsAttention;
}

/// <summary>
/// A structured tooltip, read top to bottom: a semibold title, an optional status line, a summary
/// line, aligned label/value rows, optional detail rows after a divider, and a short muted note.
/// Blank parts are not shown. The App renders every structured tooltip from this one shape.
/// </summary>
public sealed record TooltipContent(string Title)
{
    public string Status { get; init; } = string.Empty;

    /// <summary>The status needs the user's attention, such as a reading that could not refresh.</summary>
    public bool IsStatusAttention { get; init; }

    public string Summary { get; init; } = string.Empty;

    public IReadOnlyList<TooltipRow> Rows { get; init; } = [];

    public IReadOnlyList<TooltipRow> DetailRows { get; init; } = [];

    public string Note { get; init; } = string.Empty;

    public bool HasTitle => !string.IsNullOrWhiteSpace(Title);

    public bool HasStatus => !string.IsNullOrWhiteSpace(Status);

    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);

    public bool HasRows => Rows.Count > 0;

    public bool HasDetailRows => DetailRows.Count > 0;

    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    /// <summary>Compares rows by value, so a reprojected model with the same text stays equal.</summary>
    public bool Equals(TooltipContent? other) => other is not null
        && Title == other.Title && Status == other.Status && IsStatusAttention == other.IsStatusAttention
        && Summary == other.Summary && Note == other.Note
        && Rows.SequenceEqual(other.Rows) && DetailRows.SequenceEqual(other.DetailRows);

    public override int GetHashCode() => HashCode.Combine(Title, Status, Summary, Note, Rows.Count, DetailRows.Count);

    /// <summary>A plain wrapped line, for help text that has no title.</summary>
    public static TooltipContent Text(string text) => new(string.Empty) { Summary = text };
}

/// <summary>Tooltips for chart and list rows whose models carry no labels of their own.</summary>
public static class TooltipProjector
{
    public static TooltipContent SpendSlice(SpendSlice slice, double sharePercent, Func<string, string> getString)
    {
        ArgumentNullException.ThrowIfNull(slice);
        ArgumentNullException.ThrowIfNull(getString);
        return new TooltipContent(slice.ProviderName)
        {
            Rows =
            [
                new(getString("UsageHeatmapTooltipCostLabel"), slice.AmountText),
                new(getString("ProviderTooltipShareLabel"), string.Format(CultureInfo.CurrentCulture, "{0:0.#}%", sharePercent)),
            ],
        };
    }
}
