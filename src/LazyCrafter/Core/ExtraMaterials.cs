using LazyCrafter.Core.Model;

namespace LazyCrafter.Core;

/// <summary>A material the player put in the cart by itself: this many MORE, on top of what is owned and what the recipes use.</summary>
public sealed record ExtraMaterial(uint ItemId, int Quantity);

/// <summary>
/// How cart materials without a recipe take part in a run. They are extra demand on the cart's shared item totals, so every
/// channel that fetches a recipe's material (GBR, WahTools, Knightshopper, the shopping list) fetches them the same way.
/// Stock is never credited to them: owning 30 and asking for 50 more ends with 80, and 50 more on top of a recipe that
/// uses 40 ends with 50 left after crafting.
/// </summary>
public static class ExtraMaterials
{
    /// <summary>
    /// Units in the bags as the client counts them, plus what sits in places a run can fetch from. Not
    /// <see cref="IInventory.Count"/>: that lags behind a gather that just ended, and leaves the bags out when the
    /// player switched that source off - either would send the run out for the same units again.
    /// </summary>
    public static int Owned(IInventory inv, uint itemId) =>
        Math.Max(0, inv.CountInBags(itemId)) + inv.StoredWhere(itemId).Where(place => place.Fetchable).Sum(place => place.Quantity);
}

/// <summary>
/// The materials of one run, and how many are still to get. The first call fixes the stock each item has to end with:
/// what the recipes leave over, plus the requested amount. Later calls compare against that, so it does not matter which
/// channel delivered, how many rounds it took, or that crafts used up some of the item in between.
/// </summary>
public sealed class ExtraTargets
{
    private readonly Dictionary<uint, int> _spare = new();

    public ExtraTargets(IEnumerable<ExtraMaterial> items) =>
        Items = items.Where(i => i.Quantity > 0).GroupBy(i => i.ItemId).Select(g => new ExtraMaterial(g.Key, g.Sum(i => i.Quantity))).ToList();

    public IReadOnlyList<ExtraMaterial> Items { get; }

    /// <param name="recipes">The remaining recipe lines, assessed against the same inventory just now.</param>
    public IReadOnlyList<ExtraMaterial> Outstanding(CartAssessment recipes, IInventory inv)
    {
        var used = recipes.Totals.ToDictionary(t => t.ItemId, t => t.Have);
        var left = new List<ExtraMaterial>();
        foreach (var (itemId, quantity) in Items)
        {
            var spare = Math.Max(0, ExtraMaterials.Owned(inv, itemId) - used.GetValueOrDefault(itemId));
            if (!_spare.TryGetValue(itemId, out var wanted)) _spare[itemId] = wanted = spare + quantity;
            if (wanted > spare) left.Add(new ExtraMaterial(itemId, wanted - spare));
        }
        return left;
    }
}
