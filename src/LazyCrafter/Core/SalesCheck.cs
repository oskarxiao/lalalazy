using LazyCrafter.Core.Model;

namespace LazyCrafter.Core;

/// <summary>
/// What the best-seller scan learned about one item from Universalis' current-data endpoint: listings, stock and the sales
/// of the last <see cref="Days"/> days. It answers ten times faster than the aggregated price query, and the numbers are the
/// same (2026-12-30, 900 gathered items: every cheapest listing equal, median ratio of the average sale 1.00) as long as
/// all those sales fit into the answer.
/// </summary>
/// <param name="AtLeast">There were more sales than were asked for: the item sells at least this fast, possibly far faster, so its sales have to be asked for again.</param>
public sealed record SalesCheck(PriceQuote Quote, bool AtLeast, DateTime At)
{
    /// <summary>The span the aggregated query averages over too, so both speak of the same sales.</summary>
    public const int Days = 4;
    public const int Entries = 100;

    /// <summary>A clear miss will hardly turn into a best seller within a day; anything nearer may within the hour.</summary>
    public static readonly TimeSpan KeepNear = TimeSpan.FromHours(1), KeepClearMiss = TimeSpan.FromHours(24);

    /// <summary>Still good at <paramref name="now"/>: a clear miss sells less than half as often as asked for, or has more than twice the stock.</summary>
    public bool IsFresh(DateTime now, double minSoldPerDay, double maxStockDays)
    {
        var sold = ProfitModel.SaneVelocity(Quote.VelocityNq) + ProfitModel.SaneVelocity(Quote.VelocityHq);
        var near = AtLeast || (sold > 0 && sold >= minSoldPerDay / 2 && (Quote.UnitsForSale is not { } units || units / sold <= maxStockDays * 2));
        return now - At <= (near ? KeepNear : KeepClearMiss);
    }
}
