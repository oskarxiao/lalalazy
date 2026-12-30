using LazyCrafter.Core.Model;

namespace LazyCrafter.Core;

/// <summary>What selling a gathered item brings.</summary>
/// <param name="Price">Per unit, before tax.</param>
/// <param name="SoldPerDay">Units the whole market sells a day, NQ and HQ.</param>
/// <param name="StockDays">Days until the units on the board are sold; <c>null</c> when their number is unknown.</param>
/// <param name="GilPerDay">Price after tax times <paramref name="SoldPerDay"/>: what the market pays for it a day, not what one player gathers.</param>
public sealed record GatherSale(long Price, double SoldPerDay, double? StockDays, double GilPerDay);

/// <summary>Which gathered items need market numbers, and the best-seller limits (those of the crafted ones) that tell how soon to ask again.</summary>
public sealed record GatherScanRequest(double MinSoldPerDay, double MaxStockDays, bool AboveLevel);

/// <summary>
/// The best sellers among gathered items, by the rule of the crafted ones (<see cref="UndersuppliedFinder"/>): sells often
/// enough and the stock on the board runs out soon. Gathering costs nothing, so there is no margin to judge, but an item a
/// vendor sells for gil is left out altogether: its market price is a resale price, not what gathering is worth.
/// </summary>
public static class GatherSales
{
    /// <summary>Its price says what gathering it is worth.</summary>
    public static bool Counts(MaterialRow row) => !row.SoldByVendor;

    /// <summary>
    /// <c>null</c> without a quote or a price. With nothing on the board the average sale price stands in for the listing:
    /// sold out is the best time to gather, not a reason to drop the item.
    /// </summary>
    public static GatherSale? Of(PriceQuote? quote, RevenueBasis basis, double taxPct)
    {
        if (quote is null) return null;
        var price = ProfitModel.SellPrice(quote, hq: false, basis) ?? quote.AvgSaleNq ?? ProfitModel.SellPrice(quote, hq: true, basis) ?? quote.AvgSaleHq;
        if (price is not { } unit || unit <= 0) return null;
        var sold = ProfitModel.SaneVelocity(quote.VelocityNq) + ProfitModel.SaneVelocity(quote.VelocityHq);
        return new GatherSale(unit, sold, sold > 0 && quote.UnitsForSale is { } units ? units / sold : null, unit * (1 - (taxPct / 100)) * sold);
    }

    public static bool IsBestSeller(GatherSale sale, double minSoldPerDay, double maxStockDays) =>
        sale.SoldPerDay > 0 && sale.SoldPerDay >= minSoldPerDay && sale.StockDays <= maxStockDays;

    /// <summary>The character's gathering job is high enough; everything passes while no job level is known. Fishing holes carry no level.</summary>
    public static bool InLevelRange(MaterialRow row, IReadOnlyDictionary<uint, int> jobs) =>
        jobs.Count == 0 || (jobs.TryGetValue(row.Group switch { MaterialGroup.Mining => 16u, MaterialGroup.Botany => 17u, _ => 18u }, out var level) && row.Level <= level);
}
