using System.Globalization;

namespace TokenUsage.App.ViewModels;

/// <summary>
/// Shared number text for usage surfaces. The dashboard, the report, and the tray all shorten
/// large token counts and money the same way; three copies of these rules used to drift, so a
/// chart and its legend could round the same number differently.
/// </summary>
public static class UsageValueFormatter
{
    /// <summary>
    /// Token counts, shortened past a thousand so a long number never pushes a card wider.
    /// </summary>
    public static string CompactTokens(double value)
    {
        double absolute = Math.Abs(value);
        return absolute switch
        {
            >= 1_000_000_000 => string.Format(
                CultureInfo.CurrentCulture,
                "{0:0.##}B",
                value / 1_000_000_000),
            >= 1_000_000 => string.Format(
                CultureInfo.CurrentCulture,
                "{0:0.#}M",
                value / 1_000_000),
            >= 1_000 => string.Format(
                CultureInfo.CurrentCulture,
                "{0:0.#}K",
                value / 1_000),
            _ => string.Format(CultureInfo.CurrentCulture, "{0:N0}", value),
        };
    }

    /// <summary>
    /// Money for a tight space: whole dollars once the amount reaches a thousand, cents below
    /// it. Tiny nonzero amounts stay visibly nonzero. This is display text, never a value
    /// another program parses.
    /// </summary>
    public static string CompactUsd(double amount)
    {
        if (!double.IsFinite(amount) || amount == 0)
        {
            return string.Format(CultureInfo.CurrentCulture, "${0:0.##}", 0d);
        }

        if (Math.Abs(amount) < 0.01)
        {
            return amount < 0 ? "-<$0.01" : "<$0.01";
        }

        return amount >= 1_000
            ? string.Format(CultureInfo.CurrentCulture, "${0:N0}", amount)
            : string.Format(CultureInfo.CurrentCulture, "${0:0.##}", amount);
    }

    /// <summary>
    /// Axis labels: enough decimals that adjacent ticks stay distinct. Plot values stay exact.
    /// </summary>
    public static string AxisUsd(double amount)
    {
        if (!double.IsFinite(amount) || amount == 0)
        {
            return CompactUsd(0);
        }

        if (Math.Abs(amount) >= 0.01)
        {
            return CompactUsd(amount);
        }

        int decimals = Math.Clamp((int)Math.Ceiling(-Math.Log10(Math.Abs(amount))) + 1, 2, 8);
        return string.Format(
            CultureInfo.CurrentCulture,
            "${0:0." + new string('#', decimals) + "}",
            amount);
    }

    /// <summary>
    /// Hover and detail money: cents with digit grouping, plus enough digits for tiny stored
    /// amounts that would otherwise round to zero.
    /// </summary>
    public static string DetailUsd(double amount)
    {
        if (!double.IsFinite(amount) || amount == 0)
        {
            return CompactUsd(0);
        }

        if (Math.Abs(amount) < 0.01)
        {
            int decimals = Math.Clamp((int)Math.Ceiling(-Math.Log10(Math.Abs(amount))) + 2, 2, 12);
            return string.Format(
                CultureInfo.CurrentCulture,
                "${0:0." + new string('#', decimals) + "}",
                amount);
        }

        return string.Format(CultureInfo.CurrentCulture, "${0:N2}", amount);
    }

    /// <summary>
    /// Money in the localized currency layout the resource file defines.
    /// Measured zero keeps cents. Tiny nonzero amounts keep enough digits to
    /// stay distinct from zero and from each other. This is display text; stored
    /// values stay exact elsewhere.
    /// </summary>
    public static string Usd(decimal amount, Func<string, string> getString)
    {
        ArgumentNullException.ThrowIfNull(getString);
        if (amount != 0m && Math.Abs(amount) < 0.01m)
        {
            string number = FormatTinyUsdNumber(amount);
            string format = getString("LocalUsageUsdTinyFormat");
            return format.Contains("{0}", StringComparison.Ordinal)
                ? string.Format(CultureInfo.CurrentCulture, format, number)
                : number + " USD";
        }

        return string.Format(
            CultureInfo.CurrentCulture,
            getString("LocalUsageUsdFormat"),
            amount);
    }

    private static string FormatTinyUsdNumber(decimal amount)
    {
        string digits = Math.Abs(amount).ToString("0.############", CultureInfo.CurrentCulture);
        return amount < 0 ? "-$" + digits : "$" + digits;
    }

    /// <summary>
    /// The one short date every panel and report date uses, such as "4 Dec".
    /// </summary>
    public static string ShortDate(DateOnly date) => date.ToString("d MMM", CultureInfo.CurrentCulture);

    /// <summary>
    /// A local time, with the short date only when it is not today: "2:10 PM" or "4 Dec 2:10 PM".
    /// </summary>
    public static string ShortDateTime(DateTime local, DateOnly today)
    {
        string time = local.ToString("t", CultureInfo.CurrentCulture);
        return DateOnly.FromDateTime(local) == today
            ? time
            : $"{local.ToString("d MMM", CultureInfo.CurrentCulture)} {time}";
    }

    /// <summary>
    /// A UTC instant in the machine's local time, with the short date only when it is not today.
    /// </summary>
    public static string ShortDateTime(DateTimeOffset instant, DateTimeOffset now) => ShortDateTime(
        instant.ToLocalTime().DateTime,
        DateOnly.FromDateTime(now.ToLocalTime().DateTime));

    /// <summary>
    /// A whole count with digit grouping, for a place with room for every digit.
    /// </summary>
    public static string Count(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>
    /// A percentage sign after a value that already counts in percent units, so 50m reads
    /// as "50%". A share between zero and one has to be scaled by the caller. A positive
    /// share too small to round to 0.1% reads "&lt;0.1%" so it never looks like nothing.
    /// </summary>
    public static string PercentText(decimal percentValue) => percentValue is > 0m and < 0.05m
        ? string.Format(CultureInfo.CurrentCulture, "<{0:0.#}%", 0.1m)
        : string.Format(
            CultureInfo.CurrentCulture,
            "{0:0.#}%",
            percentValue);
}
