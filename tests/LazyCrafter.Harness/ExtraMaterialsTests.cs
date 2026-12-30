using LazyCrafter.Core;
using LazyCrafter.Core.Model;

namespace LazyCrafter.Harness;

/// <summary>
/// "N more of this material" in the cart, through the real loop, tiering and plan. The promise under test: a run ends with
/// N more than the recipes would have left, whatever was owned before and however the units arrive.
/// </summary>
internal static class ExtraMaterialsTests
{
    private sealed class Rig
    {
        private readonly FakeGameData _data = World.BuildLoop();
        private readonly RecipeGraph _graph;
        private readonly VentureResolver _ventures;
        private readonly Tiering _tiering;
        private ExtraTargets _extras = new([]);
        public readonly LoopTests.WaveInventory Inv;
        /// <summary>What the planner sees; the bags themselves unless a test puts something in between.</summary>
        public IInventory View;

        public Rig()
        {
            _graph = new RecipeGraph(_data);
            _ventures = new VentureResolver(_data);
            _tiering = new Tiering(_graph, new SourceClassifier(_data, _graph, _ventures, []));
            View = Inv = new LoopTests.WaveInventory(_graph);
        }

        public DispatchLoop Loop((uint Recipe, int Crafts)[] lines, params (uint Item, int Quantity)[] extras)
        {
            _extras = new ExtraTargets(extras.Select(e => new ExtraMaterial(e.Item, e.Quantity)));
            return new DispatchLoop(lines.Select(l => new DispatchLoop.CartLine(l.Recipe, _graph.Row(l.Recipe)!.ResultItemId, l.Crafts)), Replan,
                ids => string.Join("|", ids.OrderBy(i => i).Select(i => $"{i}:{Inv.CountInBags(i)}")), hasExtras: true);
        }

        private DispatchPlan.Plan Replan(IReadOnlyList<DispatchLoop.CartLine> remaining)
        {
            var recipes = _tiering.AssessCart(remaining.Select(l => (l.RecipeId, l.Crafts)), View);
            var assessed = _tiering.WithExtras(recipes, _extras.Outstanding(recipes, View));
            return DispatchPlan.Build(recipes.Lines.Select(a => new DispatchPlan.Line(a, remaining.First(r => r.RecipeId == a.RecipeId).Crafts)).ToList(),
                assessed.Totals, _graph, _ventures, [], null, View);
        }

        /// <summary>One wave as the executor plays it. <paramref name="delivered"/>: how much of each gather arrives.</summary>
        public void Play(DispatchLoop loop, DispatchPlan.Plan plan, Func<int, int>? delivered = null)
        {
            foreach (var r in plan.Retrievals) Inv.Fetch(r.ItemId, r.Quantity);
            foreach (var g in plan.Gathers) Inv.Gathered(g.ItemId, delivered?.Invoke(g.Quantity) ?? g.Quantity);
            foreach (var c in plan.Crafts.OrderBy(c => -c.Depth))
            {
                Inv.Craft(c.RecipeId, c.Crafts);
                if (c.Depth == 0) loop.CraftDone(c.RecipeId, c.Crafts);
            }
        }
    }

    /// <summary>The bag total an addon reports late: it stays at what it was when the run began.</summary>
    private sealed class LateCount(LoopTests.WaveInventory live, uint item) : IInventory
    {
        private readonly int _before = live.Count(item);
        public int Count(uint itemId) => itemId == item ? _before : live.Count(itemId);
        public int CountInBags(uint itemId) => live.CountInBags(itemId);
        public IReadOnlyList<StoredElsewhere> StoredWhere(uint itemId) => live.StoredWhere(itemId);
    }

    private static int Gathered(DispatchPlan.Plan plan, uint item) => plan.Gathers.Where(g => g.ItemId == item).Sum(g => g.Quantity);

    public static readonly List<(string Name, Func<bool> Check)> Tests = new()
    {
        ("50 more with 30 owned: gathers 50, ends with 80, done", () =>
        {
            var rig = new Rig();
            rig.Inv.Set(World.Ore, 30);
            var loop = rig.Loop([], (World.Ore, 50));
            var d = loop.Begin();
            if (d.Outcome != DispatchLoop.Outcome.Wave || Gathered(d.Plan, World.Ore) != 50 || d.Plan.Crafts.Count != 0) return false;
            rig.Play(loop, d.Plan);
            return loop.Next(true).Outcome == DispatchLoop.Outcome.Done && rig.Inv.CountInBags(World.Ore) == 80;
        }),
        ("on top of a recipe that is short: gathers its missing part plus 50, and 50 are left after crafting", () =>
        {
            var rig = new Rig();
            rig.Inv.Set(World.Ore, 5).Set(World.Coal, 10);
            var loop = rig.Loop([(World.IngotBsm, 10)], (World.Ore, 50));   // uses 20 ore
            var d = loop.Begin();
            if (Gathered(d.Plan, World.Ore) != 65) return false;
            rig.Play(loop, d.Plan);
            return loop.Next(true).Outcome == DispatchLoop.Outcome.Done && rig.Inv.CountInBags(World.Ore) == 50 && rig.Inv.CountInBags(World.Ingot) == 10;
        }),
        ("on top of a recipe that stock covers: the spare stock is kept, 50 come on top", () =>
        {
            var rig = new Rig();
            rig.Inv.Set(World.Ore, 30).Set(World.Coal, 10);
            var loop = rig.Loop([(World.IngotBsm, 10)], (World.Ore, 50));
            var d = loop.Begin();
            if (Gathered(d.Plan, World.Ore) != 50) return false;
            rig.Play(loop, d.Plan);
            return loop.Next(true).Outcome == DispatchLoop.Outcome.Done && rig.Inv.CountInBags(World.Ore) == 60;
        }),
        ("a round that delivers part of it asks for the rest only", () =>
        {
            var rig = new Rig();
            var loop = rig.Loop([], (World.Ore, 50));
            rig.Play(loop, loop.Begin().Plan, _ => 20);
            var second = loop.Next(true);
            if (second.Outcome != DispatchLoop.Outcome.Wave || Gathered(second.Plan, World.Ore) != 30) return false;
            rig.Play(loop, second.Plan);
            return loop.Next(true).Outcome == DispatchLoop.Outcome.Done && rig.Inv.CountInBags(World.Ore) == 50;
        }),
        ("a round that delivers nothing ends blocked instead of trying forever", () =>
        {
            var rig = new Rig();
            var loop = rig.Loop([], (World.Ore, 50));
            rig.Play(loop, loop.Begin().Plan, _ => 0);
            return loop.Next(false) is { Outcome: DispatchLoop.Outcome.Blocked };
        }),
        ("a material that can only be bought stops with a shopping list; Resume after buying is done", () =>
        {
            var rig = new Rig();
            rig.Inv.Set(World.MarketOnly, 4);
            var loop = rig.Loop([], (World.MarketOnly, 6));
            var d = loop.Begin();
            if (d.Outcome != DispatchLoop.Outcome.Blocked || d.Plan.Market.Single() is not { ItemId: World.MarketOnly, Quantity: 6 }) return false;
            rig.Inv.Buy(World.MarketOnly, 2);
            if (loop.Resume().Plan.Market.Single().Quantity != 4) return false;
            rig.Inv.Buy(World.MarketOnly, 4);
            return loop.Resume().Outcome == DispatchLoop.Outcome.Done;
        }),
        ("an extra that has to be bought does not hold back a craft whose own materials are in the bags", () =>
        {
            var rig = new Rig();
            rig.Inv.Set(World.Ore, 2).Set(World.Coal, 1);
            var d = rig.Loop([(World.IngotBsm, 1)], (World.Coal, 20)).Begin();
            return d.Plan.Crafts.Single().RecipeId == World.IngotBsm && d.Plan.Deferred.Count == 0
                && d.Plan.Vendor.Single() is { ItemId: World.Coal, Quantity: 20 };
        }),
        ("stock on a retainer neither counts toward the 50 nor is fetched for them", () =>
        {
            var rig = new Rig();
            rig.Inv.SetElsewhere(World.Ore, 40, "retainer Cid");
            var loop = rig.Loop([], (World.Ore, 50));
            var d = loop.Begin();
            if (Gathered(d.Plan, World.Ore) != 50 || d.Plan.Retrievals.Count != 0) return false;
            rig.Play(loop, d.Plan);
            return loop.Next(true).Outcome == DispatchLoop.Outcome.Done;
        }),
        ("an owned total that lags behind the gather does not send the run out twice", () =>
        {
            var rig = new Rig();
            rig.Inv.Set(World.Ore, 30);
            rig.View = new LateCount(rig.Inv, World.Ore);
            var loop = rig.Loop([], (World.Ore, 50));
            rig.Play(loop, loop.Begin().Plan);
            return loop.Next(true).Outcome == DispatchLoop.Outcome.Done;
        }),
        ("the same material twice in the cart is one request for the sum", () =>
            new ExtraTargets([new(World.Ore, 20), new(World.Ore, 30), new(World.Coal, 0)]).Items.Single() is { ItemId: World.Ore, Quantity: 50 }),
        ("the list has what is gathered and nothing that is crafted, dropped or bought", () =>
        {
            var data = World.BuildLoop().Gatherable(9001, new GatherInfo(World.Min, 90, NodeType.Unspoiled, Timed: true, Collectable: true))
                .Gatherable(World.Nugget, new GatherInfo(World.Min, 1, NodeType.Regular, false, false)).GilVendor(World.RareOre, 40);
            var graph = new RecipeGraph(data);
            // Everything is offered: only the rule may keep things out. 9001 is a collectable, the nugget has a recipe as well.
            uint[] all = [World.Ore, World.RareOre, World.Trout, World.Coal, World.Hide, World.MarketOnly, World.Ingot, World.Nugget, 9001];
            var rows = MaterialList.Build(data, graph, all, id => $"item {id}").ToDictionary(r => r.ItemId);
            return rows.Count == 3 && rows[World.Ore] is { Group: MaterialGroup.Mining, Source: "node", Level: 10, SoldByVendor: false }
                && rows[World.RareOre] is { Source: "timed node", SoldByVendor: true } && rows[World.Trout].Group == MaterialGroup.Fishing;
        }),
        ("filter and sort: group, name, then level with the name as tie-breaker", () =>
        {
            MaterialRow Row(uint id, string name, MaterialGroup group, int level) => new(id, name, group, "node", level, 0);
            MaterialRow[] all = [Row(1, "Iron Ore", MaterialGroup.Mining, 10), Row(2, "Cobalt Ore", MaterialGroup.Mining, 50), Row(3, "Ash Log", MaterialGroup.Botany, 50), Row(4, "Adamantite Ore", MaterialGroup.Mining, 50)];
            return MaterialList.Filter(all, MaterialGroup.Mining, " ore ", MaterialSort.Level, true).Select(r => r.ItemId).SequenceEqual([4u, 2u, 1u])
                && MaterialList.Filter(all, MaterialGroup.Any, "", MaterialSort.Name, false).Select(r => r.ItemId).SequenceEqual([4u, 3u, 2u, 1u]);
        }),
    };
}
