using LazyCrafter.Core;
using LazyCrafter.Core.Model;

namespace LazyCrafter.Harness;

/// <summary>The gathered best sellers and how long the market scan trusts an answer.</summary>
internal static class GatherSalesTests
{
    private static PriceQuote Quote(long? listing, long? sold, double perDay, int? units) => new(1, listing, null, null, null, sold, null, perDay, 0, 5, null, units);
    private static MaterialRow Row(MaterialGroup group, int level = 50, bool vendor = false) => new(1, "x", group, "node", level, 0, vendor);
    private static SalesCheck Check(double perDay, int? units, double hoursOld = 0) => new(Quote(100, 100, perDay, units), false, DateTime.UtcNow.AddHours(-hoursOld));

    public static readonly List<(string Name, Func<bool> Check)> Tests = new()
    {
        ("an item a vendor sells is not counted", () => GatherSales.Counts(Row(MaterialGroup.Mining)) && !GatherSales.Counts(Row(MaterialGroup.Botany, vendor: true))),
        ("gil per day is the price after tax times the sales; stock is in days", () =>
            GatherSales.Of(Quote(100, 100, 20, 60), RevenueBasis.MinListing, 5) is { Price: 100, SoldPerDay: 20, StockDays: 3, GilPerDay: 1900 }),
        ("sold out: priced by the average sale and a best seller; a joke listing is not believed", () =>
            GatherSales.Of(Quote(null, 80, 20, 0), RevenueBasis.MinListing, 0) is { Price: 80, StockDays: 0 } empty && GatherSales.IsBestSeller(empty, 3, 7)
            && GatherSales.Of(Quote(1_000_000, 80, 20, 1), RevenueBasis.MinListing, 0)!.Price == 80),
        ("no quote, no price, no sales or unknown stock is no best seller", () =>
            GatherSales.Of(null, RevenueBasis.MinListing, 5) is null && GatherSales.Of(Quote(null, null, 20, 5), RevenueBasis.MinListing, 5) is null
            && !GatherSales.IsBestSeller(GatherSales.Of(Quote(100, 100, 0, 5), RevenueBasis.MinListing, 5)!, 0, 7)
            && !GatherSales.IsBestSeller(GatherSales.Of(Quote(100, 100, 20, null), RevenueBasis.MinListing, 5)!, 3, 7)),
        ("level: the job of the node has to reach it; before a login everything shows", () =>
        {
            var jobs = new Dictionary<uint, int> { [16] = 60, [17] = 40 };
            return GatherSales.InLevelRange(Row(MaterialGroup.Mining), jobs) && !GatherSales.InLevelRange(Row(MaterialGroup.Botany), jobs)
                && !GatherSales.InLevelRange(Row(MaterialGroup.Fishing, 0), jobs) && GatherSales.InLevelRange(Row(MaterialGroup.Botany), new Dictionary<uint, int>());
        }),
        ("a clear miss is trusted for a day, anything near the limits or too fast to count for an hour", () =>
        {
            bool Fresh(SalesCheck c) => c.IsFresh(DateTime.UtcNow, 3, 7);
            return Fresh(Check(1.4, 1, 20)) && !Fresh(Check(1.4, 1, 25)) && Fresh(Check(10, 200, 20)) && Fresh(Check(0, 0, 20))
                && Fresh(Check(1.6, 1, 0.9)) && !Fresh(Check(1.6, 1, 1.1)) && !Fresh(Check(10, 130, 1.1)) && !Fresh(Check(10, 200, 1.1) with { AtLeast = true });
        }),
        ("an unsold item has a price to show but ranks below everything that sells, in both directions", () =>
        {
            MaterialRow[] rows = [new(1, "a", MaterialGroup.Mining, "node", 1, 0), new(2, "b", MaterialGroup.Mining, "node", 1, 0), new(3, "c", MaterialGroup.Mining, "node", 1, 0)];
            GatherSale Sale(MaterialRow r) => r.ItemId == 2 ? new GatherSale(99_999, 0, null, 0) : new GatherSale(r.ItemId * 10, 5, 1, 0);
            IEnumerable<uint> By(bool desc) => MaterialList.Filter(rows, MaterialGroup.Any, "", MaterialSort.Price, desc, Sale).Select(r => r.ItemId);
            return By(true).SequenceEqual([3u, 1u, 2u]) && By(false).SequenceEqual([1u, 3u, 2u]);
        }),
        ("sort by money: best first, rows without a sale last in both directions", () =>
        {
            MaterialRow[] rows = [new(1, "a", MaterialGroup.Mining, "node", 1, 0), new(2, "b", MaterialGroup.Mining, "node", 1, 0), new(3, "c", MaterialGroup.Mining, "node", 1, 0)];
            GatherSale? Sale(MaterialRow r) => r.ItemId == 2 ? null : new GatherSale(r.ItemId * 10, 5, 1, r.ItemId * 50);
            IEnumerable<uint> By(bool desc) => MaterialList.Filter(rows, MaterialGroup.Any, "", MaterialSort.GilPerDay, desc, Sale).Select(r => r.ItemId);
            return By(true).SequenceEqual([3u, 1u, 2u]) && By(false).SequenceEqual([1u, 3u, 2u]);
        }),
    };
}
