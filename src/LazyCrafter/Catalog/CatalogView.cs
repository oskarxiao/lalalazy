using LazyCrafter.Core;
using LazyCrafter.Core.Model;

namespace LazyCrafter.Catalog;

/// <summary>All: every recipe. LogCompletion: not crafted yet. Undersupplied: shown as "Best sellers".
/// Materials: a page of its own (<c>UI/MaterialsPage</c>), never part of a <see cref="ViewRequest"/>.</summary>
public enum CatalogTab { All, LogCompletion, Undersupplied, Materials }

public enum SortKey { Name, Level, MarginCash, MarginMarket, PerDay, Velocity, Saturation, Scrip, Desynth, CashCost, StockDays, ItemLevel }

/// <summary>How far the best-seller view is with quoting the market. <paramref name="Failed"/>: Universalis did not answer the last step.</summary>
public sealed record MarketScan(int Done, int Total, bool Failed);

/// <summary>
/// What the window wants to see. A value type so the service can tell "same request, nothing to do" from a real
/// change without the UI keeping any bookkeeping; every filter from Plan §Phase 4 task 2 is a field here.
/// </summary>
public sealed record ViewRequest(
    CatalogTab Tab,
    uint JobFilter,
    bool HqOnly,
    float MinVelocity,
    bool HideUntradeable,
    string Search,
    SortKey Sort,
    bool Descending,
    double UndersuppliedMinVelocity,
    double UndersuppliedMaxStockDays,
    bool ShowAboveLevel,
    bool HideLossMakers = true,
    ItemGroup Group = ItemGroup.Any,
    uint ItemType = 0,
    uint? Wearer = null)
{
    public static SortKey DefaultSort(CatalogTab tab) => tab switch
    {
        CatalogTab.LogCompletion => SortKey.CashCost,
        CatalogTab.Undersupplied => SortKey.PerDay,
        // Only what is on screen gets priced, so ranking thousands of recipes by gil would rank the few that happen to have a price.
        _ => SortKey.Level,
    };

    public static bool DefaultDescending(CatalogTab tab) => tab != CatalogTab.LogCompletion;
}

/// <summary>The rows for one <see cref="ViewRequest"/> against one snapshot generation. Immutable.</summary>
public sealed record CatalogView(ViewRequest Request, int Generation, IReadOnlyList<CatalogRow> Rows, IReadOnlyDictionary<uint, UndersuppliedItem>? Undersupplied)
{
    /// <summary>Items listed more than once because several jobs craft them; only these rows name their job.</summary>
    public IReadOnlySet<uint> SharedResults { get; init; } = new HashSet<uint>();

    /// <summary>Best sellers whose HQ version earns more than the NQ one: these recipes are shown and ranked as HQ.</summary>
    public IReadOnlySet<uint> BetterHq { get; init; } = new HashSet<uint>();

    /// <summary>Whether this row's money columns are about the HQ version.</summary>
    public bool IsHq(CatalogRow row) => Request.HqOnly || BetterHq.Contains(row.RecipeId);
    public ProfitEstimate? Est(CatalogRow row) => row.Est(IsHq(row));

    public static readonly CatalogView Empty = new(
        new ViewRequest(CatalogTab.All, 0, false, 0, false, "", SortKey.Level, true, 3, 7, false), -1, Array.Empty<CatalogRow>(), null);
}

/// <summary>Pure filter + sort. Runs off the framework thread; nothing here touches ImGui or the game.</summary>
public static class ViewBuilder
{
    public static CatalogView Build(CatalogSnapshot snap, ViewRequest req, IGameData data, RecipeGraph graph, IPriceSource prices)
    {
        IEnumerable<CatalogRow> rows = snap.Rows;
        IReadOnlyDictionary<uint, UndersuppliedItem>? under = null;

        switch (req.Tab)
        {
            case CatalogTab.LogCompletion: rows = rows.Where(r => !r.LogComplete); break;
            case CatalogTab.Undersupplied:
                var finder = new UndersuppliedFinder(data, graph) { MinVelocity = req.UndersuppliedMinVelocity, MaxStockDays = req.UndersuppliedMaxStockDays };
                var hits = finder.Find(snap.Rows.Select(r => r.ResultItemId), prices, craftableOnly: true)
                                 .GroupBy(h => h.ItemId).ToDictionary(g => g.Key, g => g.First());
                under = hits;
                rows = rows.Where(r => hits.ContainsKey(r.ResultItemId));
                break;
        }

        if (req.Group != ItemGroup.Any || req.ItemType != 0) rows = rows.Where(r => ItemGroups.Matches(r.ItemType, req.Group, req.ItemType));
        if (req.Wearer is { } wearer) rows = rows.Where(r => GearWearers.Includes(r.Wearers, wearer));
        if (req.JobFilter != 0) rows = rows.Where(r => r.JobId == req.JobFilter);
        // Scope §3.1: the recipe universe is the jobs you have at >= recipe level unless the toggle says otherwise.
        // When not logged in (no job levels at all) everything shows, so the window is still useful at the title screen.
        rows = rows.Where(r => InLevelRange(r, req, snap));
        if (req.HqOnly) rows = rows.Where(r => r.CanBeHq);
        if (req.HideUntradeable) rows = rows.Where(r => r.Marketable);
        if (req.MinVelocity > 0) rows = rows.Where(r => (r.Est(req.HqOnly)?.Velocity ?? 0) >= req.MinVelocity);
        if (!string.IsNullOrWhiteSpace(req.Search))
        {
            var s = req.Search.Trim();
            rows = rows.Where(r => r.Name.Contains(s, StringComparison.OrdinalIgnoreCase));
        }

        // A best seller is about the item: one row, for the job that is furthest past the recipe's level.
        if (under is not null)
            rows = rows.GroupBy(r => r.ResultItemId).Select(g => g.OrderByDescending(r => r.JobLevel - r.Level).ThenBy(r => r.RecipeId).First());

        var betterHq = new HashSet<uint>();
        if (under is not null)
        {
            rows = rows.ToList();
            if (!req.HqOnly) betterHq = rows.Where(r => EarnedPerDay(r.Hq) > Math.Max(0, EarnedPerDay(r.Nq) ?? 0)).Select(r => r.RecipeId).ToHashSet();
            if (req.HideLossMakers) rows = rows.Where(r => !LosesGil(r, req.HqOnly));
        }

        var list = rows.ToList();
        Sort(list, req, under, r => r.Est(req.HqOnly || betterHq.Contains(r.RecipeId)));
        var shared = list.GroupBy(r => r.ResultItemId).Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet();
        return new CatalogView(req, snap.Generation, list, under) { SharedResults = shared, BetterHq = betterHq };
    }

    /// <summary>The recipe is one the character can craft now, or the request does not care.</summary>
    public static bool InLevelRange(CatalogRow row, ViewRequest req, CatalogSnapshot snap) =>
        req.ShowAboveLevel || snap.Jobs.Count == 0 || (row.JobLevel > 0 && row.Level <= row.JobLevel);

    /// <summary>Cash margin times sales for one quality; <c>null</c> while its margin is unknown.</summary>
    private static double? EarnedPerDay(ProfitEstimate? e) => e?.MarginCashPerUnit * e?.Velocity;

    /// <summary>At least one quality has a known margin, and none that has one both sells and earns. An unknown margin is not a loss.</summary>
    private static bool LosesGil(CatalogRow row, bool hqOnly)
    {
        var known = (hqOnly ? [EarnedPerDay(row.Hq)] : new[] { EarnedPerDay(row.Nq), EarnedPerDay(row.Hq) }).Where(e => e is not null).ToList();
        return known.Count > 0 && known.All(e => e <= 0);
    }

    private static void Sort(List<CatalogRow> list, ViewRequest req, IReadOnlyDictionary<uint, UndersuppliedItem>? under, Func<CatalogRow, ProfitEstimate?> est)
    {
        var desc = req.Descending;
        // Numeric keys: nulls always sink to the bottom regardless of direction; ties by name for stability.
        int Cmp(double? a, double? b)
        {
            if (a is null && b is null) return 0;
            if (a is null) return 1;
            if (b is null) return -1;
            var c = a.Value.CompareTo(b.Value);
            return desc ? -c : c;
        }
        int CmpS(string a, string b) { var c = string.Compare(a, b, StringComparison.OrdinalIgnoreCase); return desc ? -c : c; }

        Comparison<CatalogRow> cmp = req.Sort switch
        {
            SortKey.Name => (x, y) => CmpS(x.Name, y.Name),
            // Dozens of recipes share a level, most of all at the cap; the better item comes first there.
            SortKey.Level => (x, y) => Cmp(x.Level, y.Level) is var level and not 0 ? level : Cmp(x.ItemLevel, y.ItemLevel),
            SortKey.ItemLevel => (x, y) => Cmp(x.HasItemLevel ? x.ItemLevel : null, y.HasItemLevel ? y.ItemLevel : null),
            SortKey.MarginCash => (x, y) => Cmp(est(x)?.MarginCash, est(y)?.MarginCash),
            SortKey.MarginMarket => (x, y) => Cmp(est(x)?.MarginMarket, est(y)?.MarginMarket),
            SortKey.PerDay => (x, y) => Cmp(PerDay(est(x)), PerDay(est(y))),
            SortKey.Velocity => (x, y) => Cmp(under is not null ? Under(under, x)?.Velocity : est(x)?.Velocity, under is not null ? Under(under, y)?.Velocity : est(y)?.Velocity),
            SortKey.Saturation => (x, y) => Cmp(Sat(est(x)), Sat(est(y))),
            SortKey.Scrip => (x, y) => Cmp(x.Scrip > 0 ? x.Scrip : null, y.Scrip > 0 ? y.Scrip : null),
            SortKey.Desynth => (x, y) => Cmp(x.Desynth, y.Desynth),
            SortKey.CashCost => (x, y) => Cmp(CashCost(est(x)), CashCost(est(y))),
            SortKey.StockDays => (x, y) => Cmp(under is not null ? Under(under, x)?.SaturationDays : null, under is not null ? Under(under, y)?.SaturationDays : null),
            _ => (x, y) => CmpS(x.Name, y.Name),
        };
        list.Sort((x, y) =>
        {
            var c = cmp(x, y);
            return c != 0 ? c : string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static UndersuppliedItem? Under(IReadOnlyDictionary<uint, UndersuppliedItem> d, CatalogRow r) => d.TryGetValue(r.ResultItemId, out var u) ? u : null;
    private static double? PerDay(ProfitEstimate? est) => est is { RevenueKnown: true } e ? e.PerDay : null;
    private static double? Sat(ProfitEstimate? est) => est is { } e && e.Velocity > 0 ? e.SaturationDays : null;
    /// <summary>Cost is only meaningful when every material was priced (or on hand); a lower bound sorts last.</summary>
    private static double? CashCost(ProfitEstimate? est) => est is { CostComplete: true } e ? e.CashCost : null;
}
