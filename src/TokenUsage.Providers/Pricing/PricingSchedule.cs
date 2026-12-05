using System.Diagnostics.CodeAnalysis;

namespace TokenUsage.Providers.Pricing;

/// <summary>
/// The one effective-date policy every pricing catalog shares. A catalog pairs each rate with
/// the evidence that dates it, and a rate applies to an event only when that evidence is
/// effective at the event's UTC timestamp. No catalog reads the clock, so pricing the same
/// event again always picks the same rate.
/// </summary>
internal sealed class PricingSchedule<TRates>
    where TRates : class
{
    private readonly Dictionary<(string CatalogVersion, string ExactPriceMatch), List<DatedRates>> ratesByMatch = [];

    public PricingSchedule(IEnumerable<(PricingRateEvidence Evidence, TRates Rates)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var evidence = new List<PricingRateEvidence>();
        foreach ((PricingRateEvidence item, TRates rates) in entries)
        {
            ArgumentNullException.ThrowIfNull(item);
            ArgumentNullException.ThrowIfNull(rates);
            (string, string) key = (item.CatalogVersion, item.ExactPriceMatch);
            if (!ratesByMatch.TryGetValue(key, out List<DatedRates>? dated))
            {
                dated = [];
                ratesByMatch.Add(key, dated);
            }

            if (dated.Any(existing => Overlaps(existing.Evidence, item)))
            {
                throw new InvalidDataException(
                    $"Pricing evidence for '{item.ExactPriceMatch}' in catalog '{item.CatalogVersion}' overlaps.");
            }

            dated.Add(new(item, rates));
            evidence.Add(item);
        }

        Evidence = evidence;
    }

    public IReadOnlyList<PricingRateEvidence> Evidence { get; }

    /// <summary>Picks the rate whose evidence is effective at the event's UTC timestamp.</summary>
    public bool TryResolve(
        string catalogVersion,
        string exactPriceMatch,
        DateTimeOffset occurredAtUtc,
        [NotNullWhen(true)] out TRates? rates)
    {
        if (occurredAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("The timestamp must use the UTC offset.", nameof(occurredAtUtc));
        }

        if (ratesByMatch.TryGetValue((catalogVersion, exactPriceMatch), out List<DatedRates>? dated))
        {
            foreach (DatedRates candidate in dated)
            {
                if (candidate.Evidence.IsEffectiveAt(occurredAtUtc))
                {
                    rates = candidate.Rates;
                    return true;
                }
            }
        }

        rates = null;
        return false;
    }

    private static bool Overlaps(PricingRateEvidence first, PricingRateEvidence second) =>
        StartsBeforeEnd(first, second) && StartsBeforeEnd(second, first);

    private static bool StartsBeforeEnd(PricingRateEvidence start, PricingRateEvidence end) =>
        end.EffectiveUntilUtc switch
        {
            null => true,
            DateTimeOffset until when end.EndRule == PricingValidityEndRule.Inclusive =>
                start.EffectiveFromUtc <= until,
            DateTimeOffset until => start.EffectiveFromUtc < until,
        };

    private sealed record DatedRates(PricingRateEvidence Evidence, TRates Rates);
}
