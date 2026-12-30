namespace LazyCrafter.Core;

/// <summary>Who gathers it, as the filter buttons of the Materials page show it.</summary>
public enum MaterialGroup { Any, Mining, Botany, Fishing }

public enum MaterialSort { Name, Source, Level, Price, SoldPerDay, StockDays, GilPerDay }

/// <param name="Source">Where it comes from, in a word or two: "timed node".</param>
/// <param name="Level">Gathering level; 0 when unknown, as for fishing holes.</param>
/// <param name="UsedIn">Recipes that take it directly.</param>
/// <param name="SoldByVendor">A vendor sells it for gil, too.</param>
public sealed record MaterialRow(uint ItemId, string Name, MaterialGroup Group, string Source, int Level, int UsedIn, bool SoldByVendor = false);

/// <summary>
/// The Materials page's list: what the gathering jobs bring in, and nothing else. What a crafting job makes is found under
/// the recipes, also when it is only a step on the way to something else; drops and bought things are nobody's to gather.
/// </summary>
public static class MaterialList
{
    public static IReadOnlyList<MaterialRow> Build(IGameData data, RecipeGraph graph, IEnumerable<uint> gathered, Func<uint, string?> name)
    {
        var usedIn = graph.RecipeIds.SelectMany(id => graph.Row(id)!.Ingredients.Select(i => i.ItemId).Distinct())
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        var rows = new List<MaterialRow>();
        foreach (var id in gathered.Distinct())
        {
            if (!CanGather(id, data, graph) || name(id) is not { Length: > 0 } text) continue;
            var node = data.Gather(id);
            var group = node?.JobId switch { 16 => MaterialGroup.Mining, 17 => MaterialGroup.Botany, _ => MaterialGroup.Fishing };
            var source = node is null ? "fishing" : node.Timed || node.NodeType != NodeType.Regular ? "timed node" : "node";
            rows.Add(new MaterialRow(id, text, group, source, node?.Level ?? 0, usedIn.GetValueOrDefault(id), data.IsGilVendor(id, out _)));
        }
        return rows;
    }

    /// <summary>
    /// Gathered and not crafted. Gathered collectables are out: the client's item count leaves them out, so a run asked
    /// for more of them could not tell that it got any.
    /// </summary>
    public static bool CanGather(uint itemId, IGameData data, RecipeGraph graph) =>
        !graph.IsCraftable(itemId) && (data.Gather(itemId) is { } node ? !node.Collectable : data.IsFish(itemId));

    /// <param name="sale">Needed for the sorts by money and sales. Rows it has nothing on go last either way.</param>
    public static IReadOnlyList<MaterialRow> Filter(IEnumerable<MaterialRow> rows, MaterialGroup group, string search, MaterialSort sort, bool descending, Func<MaterialRow, GatherSale?>? sale = null)
    {
        var text = search.Trim();
        var hits = rows.Where(r => (group == MaterialGroup.Any || r.Group == group)
            && (text.Length == 0 || r.Name.Contains(text, StringComparison.OrdinalIgnoreCase)));
        IOrderedEnumerable<MaterialRow> By<T>(Func<MaterialRow, T> key) => descending ? hits.OrderByDescending(key) : hits.OrderBy(key);
        // An item nobody bought in days has a wish for a price, not a price: a single listing at 99,999 would top the list.
        IOrderedEnumerable<MaterialRow> BySale(Func<GatherSale, double?> key)
        {
            var missing = descending ? double.NegativeInfinity : double.PositiveInfinity;
            return By(r => (sale?.Invoke(r) is { SoldPerDay: > 0 } s ? key(s) : null) ?? missing);
        }
        var ordered = sort switch
        {
            MaterialSort.Source => By(r => r.Source),
            MaterialSort.Level => By(r => r.Level),
            MaterialSort.Price => BySale(s => s.Price),
            MaterialSort.SoldPerDay => BySale(s => s.SoldPerDay),
            MaterialSort.StockDays => BySale(s => s.StockDays),
            MaterialSort.GilPerDay => BySale(s => s.GilPerDay),
            _ => descending ? hits.OrderByDescending(r => r.Name, StringComparer.OrdinalIgnoreCase) : hits.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
        };
        return ordered.ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
