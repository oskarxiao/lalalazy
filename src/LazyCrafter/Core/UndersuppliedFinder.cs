using LazyCrafter.Core.Model;

namespace LazyCrafter.Core;

/// <summary>A marketable item whose stock on the board does not last long at the rate it sells.</summary>
public sealed record UndersuppliedItem(
    uint ItemId,
    double Velocity,
    int Listings,
    /// <summary>Recipe that makes it (the caller's preferred job wins ties); <c>null</c> when it is not craftable.</summary>
    uint? RecipeId,
    /// <summary>Days until the units on the board are sold at this velocity.</summary>
    double SaturationDays);

/// <summary>
/// Items that sell well and are not swamped with stock right now: <c>velocity &gt;= MinVelocity</c> and units for sale
/// cover at most <c>MaxStockDays</c> of sales, intersected with the craftable set. Stock is judged against sales and not
/// by a listing count: on a data centre everything that sells several times a day also has many listings, so a fixed
/// "at most 2 listings" matched nothing. Velocity is the NQ+HQ daily sale velocity. Ordered by velocity desc.
/// </summary>
public sealed class UndersuppliedFinder
{
    private readonly IGameData _data;
    private readonly RecipeGraph _graph;

    public UndersuppliedFinder(IGameData data, RecipeGraph graph)
    {
        _data = data;
        _graph = graph;
    }

    public double MinVelocity { get; init; } = 3;
    public double MaxStockDays { get; init; } = 7;

    /// <summary>
    /// Scan <paramref name="candidates"/> (normally the craftable result items, already priced).
    /// <paramref name="craftableOnly"/> drops items with no recipe. Items with no quote are skipped.
    /// </summary>
    public IEnumerable<UndersuppliedItem> Find(IEnumerable<uint> candidates, IPriceSource prices, bool craftableOnly = true, uint? preferJob = null)
    {
        var hits = new List<UndersuppliedItem>();
        foreach (var itemId in candidates.Distinct())
        {
            if (!_data.IsMarketable(itemId)) continue;
            var q = prices.Get(itemId);
            if (q is null) continue;
            // SaneVelocity: NaN/Inf from a broken quote would pass "velocity < MinVelocity" (false for NaN) and be reported.
            var velocity = ProfitModel.SaneVelocity(q.VelocityNq) + ProfitModel.SaneVelocity(q.VelocityHq);
            // Unknown stock is not zero stock: without a unit count the item cannot be judged.
            if (velocity <= 0 || velocity < MinVelocity || q.UnitsForSale is not { } units) continue;
            var stockDays = units / velocity;
            if (stockDays > MaxStockDays) continue;
            var recipe = _graph.RecipeFor(itemId, preferJob)?.RecipeId;
            if (craftableOnly && recipe is null) continue;
            hits.Add(new UndersuppliedItem(itemId, velocity, q.ListingsCount, recipe, stockDays));
        }
        return hits.OrderByDescending(h => h.Velocity).ThenBy(h => h.Listings).ThenBy(h => h.ItemId);
    }

    /// <summary>Convenience: scan every craftable result item known to the graph.</summary>
    public IEnumerable<UndersuppliedItem> FindCraftable(IPriceSource prices, uint? preferJob = null) =>
        Find(_graph.RecipeIds.Select(id => _graph.Row(id)!.ResultItemId), prices, craftableOnly: true, preferJob);
}

