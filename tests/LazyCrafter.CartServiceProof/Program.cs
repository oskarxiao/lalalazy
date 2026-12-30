using System.Diagnostics;
using LazyCrafter.Catalog;
using LazyCrafter.Core;
using LazyCrafter.Core.Model;
using LazyCrafter.Adapters;
using LazyCrafter;
using Dalamud.Plugin.Services;

namespace LazyCrafter.CartServiceProof;

/// <summary>
/// Proofs for the catalog service (t_9f646f4c + t_410dee8a), against the REAL CatalogService.cs compiled
/// against fakes. t_410dee8a acceptance, as the card states it:
/// (1) an inventory event does NOT trigger the crafting-log scan - the 13,892-flag sweep runs once per
///     invalidated cache (login / settings / Refresh), then never on the counts path;
/// (2) a counts pass still refreshes rows from fresh inventory numbers;
/// (3) a first-craft patches the cached log set for that recipe only and the row follows - no relog,
///     no full pass, no second sweep.
/// Plus the t_9f646f4c regression set: instant cart edits mid-pass, live-cart dispatch reads, no
/// post-run recompute, and the concurrent-edit hammer.
/// </summary>
internal static class Program
{
    private static int _failures;

    private static void Check(bool cond, string name, string detail = "")
    {
        Console.WriteLine($"{(cond ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  " + detail : "")}");
        if (!cond) _failures++;
    }

    // ---- a small world: N recipes, each 2 materials ----
    private const uint ResultBase = 10_000, MatA = 20_000, MatB = 20_001;

    private sealed class BigGameData : IGameData
    {
        private readonly List<RecipeRow> _recipes = new();
        public HashSet<uint> Marketable = new();

        public BigGameData(int count)
        {
            for (uint i = 0; i < count; i++)
                _recipes.Add(new RecipeRow(ResultBase + i, ResultBase + i, 1, 10, 100, new[] { (MatA, 2), (MatB, 1) }));
            Marketable.Add(MatA);
        }
        public IEnumerable<RecipeRow> Recipes() => _recipes;
        public bool IsGilVendor(uint itemId, out uint gil) { gil = 0; return false; }
        public bool IsSpecialShop(uint itemId) => false;
        public GatherInfo? Gather(uint itemId) => null;
        public bool IsFish(uint itemId) => false;
        public IEnumerable<VentureRow> Ventures() => Array.Empty<VentureRow>();
        public bool IsMarketable(uint itemId) => Marketable.Contains(itemId);
        public bool IsDrop(uint itemId) => false;
        public CollectableInfo? Collectable(uint itemId) => null;
        public IReadOnlyList<DesynthResult> Desynth(uint itemId) => Array.Empty<DesynthResult>();
    }

    private static (CatalogService svc, FakePluginAdapter plugin) Build(int recipes, bool sellable = false)
    {
        var data = new BigGameData(recipes);
        if (sellable) for (uint i = 0; i < recipes; i++) data.Marketable.Add(ResultBase + i);
        var plugin = new FakePluginAdapter
        {
            GameData = new LuminaGameData(data),
            Prices = { Scope = "dc" },
        };
        Plugin.Pi = plugin;
        var svc = new CatalogService(new Plugin(), plugin.Framework, new NullLog());   // SAME instance the tests measure
        svc.Invalidate();   // what the real plugin does on login (OnLogin) / first window Request - wakes the worker
        return (svc, plugin);
    }

    private sealed class NullLog : IPluginLog
    {
        public void Debug(string m) { }
        public void Debug(Exception e, string m) { }
        public void Debug(string t, params object[] v) { }
        public void Debug(Exception e, string t, params object[] v) { }
        public void Information(string m) { }
        public void Information(Exception e, string m) { }
        public void Information(string t, params object[] v) { }
        public void Information(Exception e, string t, params object[] v) { }
        public void Warning(string m) => Console.WriteLine("   [wrn] " + m);
        public void Warning(Exception e, string m) => Console.WriteLine("   [wrn] " + e.Message + ": " + m);
        public void Warning(string t, params object[] v) { }
        public void Warning(Exception e, string t, params object[] v) => Console.WriteLine("   [wrn] " + (e?.Message ?? "") + ": " + t);
        public void Error(string m) => Console.WriteLine("   [err] " + m);
        public void Error(Exception e, string m) => Console.WriteLine("   [err] " + m);
        public void Error(string t, params object[] v) { }
        public void Error(Exception e, string t, params object[] v) { }
    }

    private static void Main()
    {
        Console.WriteLine("== LazyCrafter CatalogServiceProof (t_9f646f4c + t_410dee8a) ==");

        // ------------------------------------------------------------------ test 1
        Console.WriteLine("\n[1] cart edit is visible IMMEDIATELY while a full pass is in flight (the freeze)");
        var gate = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var (svc, plugin) = Build(300);
        SpinWait.SpinUntil(() => svc.Snapshot.Generation > 0, 20_000);
        Check(svc.Snapshot.Generation > 0, "first full pass published (gen > 0)");
        var g0 = svc.Snapshot.Generation;

        // Hang the NEXT full pass inside the Universalis round: everything stale + a blocking IsStale.
        plugin.Prices.PrimeBlock = release;
        plugin.Prices.IsStaleOverride = _ => true;
        plugin.Inventory.Counts = ids => { gate.Set(); return new Dictionary<uint, int> { [MatA] = 5, [MatB] = 5 }; };
        svc.Invalidate();   // full pass: prologue -> compute -> hang inside PrimeAndRefine on `release`
        Check(gate.Wait(10_000), "full pass reached the inventory snapshot (in flight)");
        Thread.Sleep(200);  // let it get into the price round

        // THE assertion: while the pass is hung, a cart edit lands NOW.
        var sw = Stopwatch.StartNew();
        svc.AddToCart(ResultBase + 7, 3);
        var editMs = sw.Elapsed.TotalMilliseconds;
        var cart = svc.Snapshot.Cart;
        Check(cart.Any(l => l.RecipeId == ResultBase + 7 && l.Crafts == 3), "cart edit visible in the snapshot DURING the pass", $"line count {cart.Count}");
        Check(editMs < 250, "cart edit returned in < 250 ms", $"{editMs:F1} ms");
        Check(svc.Snapshot.Generation > g0, "snapshot generation advanced by the cart-only republish", $"gen {g0} -> {svc.Snapshot.Generation}");

        // And dispatch would see it: LiveCart is what DispatchCart reads.
        var live = svc.LiveCart();
        Check(live.Lines.Any(l => l.RecipeId == ResultBase + 7 && l.Crafts == 3), "LiveCart() returns the just-typed line (what Dispatch acts on)");

        release.Set();   // let the hung pass finish
        SpinWait.SpinUntil(() => !svc.Busy, 20_000);
        Check(!svc.Busy, "full pass completed after release");

        // post-pass stability: worker publish read the live cart too
        Check(svc.Snapshot.Cart.Any(l => l.RecipeId == ResultBase + 7 && l.Crafts == 3), "worker's own publish kept the edited line (live cart read under lock)");
        svc.Dispose();

        // ------------------------------------------------------------------ test 2
        Console.WriteLine("\n[2] a finished run no longer queues a full catalog pass");
        var (svc2, plugin2) = Build(300);
        SpinWait.SpinUntil(() => svc2.Snapshot.Generation > 0, 20_000);
        var genBefore = svc2.Snapshot.Generation;

        // What Finish() does now: DropMemo() and NO Catalog.Invalidate() (not degraded). Nothing pokes the
        // worker, so no pass may start. The 1-minute price timer is disabled by waiting well under a minute.
        System.Threading.Thread.Sleep(600);
        Check(svc2.Snapshot.Generation == genBefore, "no recompute happens without an invalidate (post-run path pokes nothing)", $"gen {genBefore} -> {svc2.Snapshot.Generation}");
        Check(!svc2.Busy, "worker stayed idle");
        svc2.Dispose();

        // ------------------------------------------------------------------ test 3
        Console.WriteLine("\n[3] SetCartQuantity / ClearCart are also instant, and the cart persists");
        var (svc3, plugin3) = Build(300);
        SpinWait.SpinUntil(() => svc3.Snapshot.Generation > 0, 20_000);
        svc3.AddToCart(ResultBase + 1, 2);
        svc3.AddToCart(ResultBase + 2, 5);
        sw.Restart();
        svc3.SetCartQuantity(ResultBase + 1, 9);
        var setMs = sw.Elapsed.TotalMilliseconds;
        Check(svc3.Snapshot.Cart.Single(l => l.RecipeId == ResultBase + 1).Crafts == 9, "SetCartQuantity visible immediately");
        Check(setMs < 250, "SetCartQuantity < 250 ms", $"{setMs:F1} ms");
        sw.Restart();
        svc3.ClearCart();
        Check(svc3.Snapshot.Cart.Count == 0, "ClearCart visible immediately");
        Check(sw.Elapsed.TotalMilliseconds < 250, "ClearCart < 250 ms", $"{sw.Elapsed.TotalMilliseconds:F1} ms");
        Check(plugin3.Config.Saves >= 3, "cart persisted to config on every mutation", $"{plugin3.Config.Saves} saves");
        svc3.Dispose();

        // ------------------------------------------------------------------ test 3b
        Console.WriteLine("\n[3b] materials without a recipe: instant, persisted, in the totals, cleared with the cart");
        var (svc3b, plugin3b) = Build(300);
        SpinWait.SpinUntil(() => svc3b.Snapshot.Generation > 0, 20_000);
        svc3b.Materials.Add(MatA, 40);
        svc3b.Materials.Add(MatA, 10);
        Check(svc3b.Snapshot.CartMaterials.SingleOrDefault() is { ItemId: MatA, Quantity: 50 }, "adding twice sums up and is visible immediately");
        Check(svc3b.Snapshot.CartTotals.Missing.SingleOrDefault(l => l.ItemId == MatA)?.Missing == 50, "all 50 are missing whatever is owned");
        svc3b.AddToCart(ResultBase + 1, 1);
        var before3b = svc3b.LiveCart().Totals;
        svc3b.Materials.Set(MatA, 60);
        Check(svc3b.LiveCart().Totals.Totals.Single(l => l.ItemId == MatA).Need == before3b.Totals.Single(l => l.ItemId == MatA).Need + 10, "beside a recipe that uses it, both needs add up");
        Check(plugin3b.Config.CartMaterials.SingleOrDefault() is { ItemId: MatA, Quantity: 60 }, "saved to the config");
        svc3b.Invalidate();
        SpinWait.SpinUntil(() => !svc3b.Busy && svc3b.Snapshot.CartMaterials.Count == 1, 20_000);
        Check(svc3b.Snapshot.CartMaterials.Count == 1, "a full pass keeps them");
        Check(new MaterialCart(plugin3b.Config.CartMaterials.Select(m => new ExtraMaterial(m.ItemId, m.Quantity)), () => { }).Quantity(MatA) == 60, "restored from the config after a restart");
        svc3b.ClearCart();
        Check(svc3b.Snapshot.CartCount == 0 && plugin3b.Config.CartMaterials.Count == 0, "ClearCart removes recipes and materials");
        svc3b.Materials.Add(MatA, 5);
        svc3b.Materials.Set(MatA, 0);
        Check(svc3b.Snapshot.CartMaterials.Count == 0, "a quantity of 0 removes the material");
        svc3b.Dispose();

        // ------------------------------------------------------------------ test 4
        Console.WriteLine("\n[4] hammer: 20 UI-thread edits vs a hung refine - no exceptions, no lost edits");
        var release4 = new ManualResetEventSlim(false);
        var (svc4, plugin4) = Build(400);
        SpinWait.SpinUntil(() => svc4.Snapshot.Generation > 0, 20_000);
        plugin4.Prices.PrimeBlock = release4;
        plugin4.Prices.IsStaleOverride = _ => true;
        svc4.RefreshPrices();   // hangs the worker in PrimeAndRefine (a real refine mutates _rows in place)
        Thread.Sleep(200);      // let it get in there

        var errors = 0;
        var made = 0;
        var t1 = new Thread(() => { try { for (var i = 0; i < 20; i++) { svc4.AddToCart(ResultBase + (uint)i, i + 1); made++; } } catch (Exception e) { errors++; Console.WriteLine("   [exc] " + e.GetType().Name + ": " + e.Message); } });
        t1.Start();
        t1.Join();
        release4.Set();
        SpinWait.SpinUntil(() => !svc4.Busy, 20_000);
        Check(errors == 0, "no exceptions during concurrent edits vs refine", $"{errors} errors");
        Check(svc4.Snapshot.Cart.Count == made, "every concurrent edit survived the racing worker publish", $"{svc4.Snapshot.Cart.Count}/{made}");
        var last = svc4.LiveCart();
        Check(last.Lines.Count == 20 && last.Totals.Lines.Count == 20, "LiveCart agrees after the race");
        svc4.Dispose();

        // ------------------------------------------------------------------ test 5  (t_410dee8a)
        Console.WriteLine("\n[5] t_410dee8a: an inventory event does NOT re-trigger the crafting-log scan");
        var (svc5, plugin5) = Build(300);
        SpinWait.SpinUntil(() => svc5.Snapshot.Generation > 0, 20_000);
        var sweeps5 = plugin5.Player.IsRecipeCompleteCalls;
        Check(sweeps5 > 0, "first full pass performed the log sweep", $"{sweeps5} IsRecipeComplete calls");
        Check(plugin5.Framework.MaxInFlightFrameworkBodyMs < 50, "no framework body took anywhere near hitch territory during the first pass", $"max {plugin5.Framework.MaxInFlightFrameworkBodyMs:F1} ms");

        // The gather scenario: a burst of inventory changes, one per node, a couple of seconds apart.
        var stock = 5;
        for (var i = 0; i < 5; i++)
        {
            stock += 3;
            var s = stock;
            plugin5.Inventory.Counts = ids => new Dictionary<uint, int> { [MatA] = s, [MatB] = 500 };   // plenty of B, or HowMany stops at B and the wait below times out
            svc5.InvalidateCounts();       // what the debounced AllaganTools event now calls
            // deterministically wait for THIS pass to land: HowMany = min(MatA/2, MatB) = s/2
            SpinWait.SpinUntil(() => svc5.Snapshot.Rows.First(r => r.RecipeId == ResultBase).HowMany >= s / 2, 20_000);
        }
        Thread.Sleep(200);   // let any tail work settle before reading the counters
        var sweepsAfter = plugin5.Player.IsRecipeCompleteCalls;
        Check(sweepsAfter == sweeps5, "inventory-driven passes performed ZERO crafting-log reads", $"{sweeps5} -> {sweepsAfter}");
        Check(plugin5.Framework.MaxInFlightFrameworkBodyMs < 50, "every counts-pass framework hop stayed in microseconds", $"max {plugin5.Framework.MaxInFlightFrameworkBodyMs:F1} ms");
        Check(svc5.Snapshot.Rows.First(r => r.RecipeId == ResultBase).HowMany >= 2, "rows were still rebuilt with the fresh counts", $"HowMany={svc5.Snapshot.Rows.First(r => r.RecipeId == ResultBase).HowMany}");

        // ...but a REAL invalidate (login / settings / Refresh button) does resweep.
        svc5.Invalidate();
        SpinWait.SpinUntil(() => plugin5.Player.IsRecipeCompleteCalls > sweepsAfter, 20_000);   // not !Busy: the worker may not have woken yet
        Check(plugin5.Player.IsRecipeCompleteCalls > sweepsAfter, "a full Invalidate() re-reads the crafting log (Refresh still refreshes)", $"{sweepsAfter} -> {plugin5.Player.IsRecipeCompleteCalls}");
        svc5.Dispose();

        // ------------------------------------------------------------------ test 6  (t_410dee8a)
        Console.WriteLine("\n[6] t_410dee8a: a first craft patches the cached log set - row updates, no sweep, no full pass");
        var (svc6, plugin6) = Build(300);
        SpinWait.SpinUntil(() => svc6.Snapshot.Generation > 0, 20_000);
        var firstId = ResultBase + 3;
        Check(!svc6.Snapshot.ByRecipe[firstId].LogComplete, "recipe starts as not-crafted");
        var sweeps6 = plugin6.Player.IsRecipeCompleteCalls;

        plugin6.Player.Complete.Add(firstId);      // the game flips the flag
        svc6.NoteCraftCompleted(firstId);          // what WaitCraftEnd now calls
        SpinWait.SpinUntil(() => svc6.Snapshot.ByRecipe[firstId].LogComplete, 20_000);
        Check(svc6.Snapshot.ByRecipe[firstId].LogComplete, "LogComplete updated WITHOUT a relog or manual refresh");
        Thread.Sleep(300);
        Check(plugin6.Player.IsRecipeCompleteCalls == sweeps6 + 1, "exactly ONE extra log read for the crafted recipe (no sweep)", $"{sweeps6} -> {plugin6.Player.IsRecipeCompleteCalls}");
        Check(svc6.Snapshot.NotYetCrafted == 299, "not-yet-crafted counter followed the flip", $"{svc6.Snapshot.NotYetCrafted}");
        svc6.Dispose();

        // ------------------------------------------------------------------ test 7  (t_410dee8a)
        Console.WriteLine("\n[7] t_410dee8a: the counts pass publishes even while a full pass hangs elsewhere");
        var release7 = new ManualResetEventSlim(false);
        var gate7 = new ManualResetEventSlim(false);
        var (svc7, plugin7) = Build(300);
        SpinWait.SpinUntil(() => svc7.Snapshot.Generation > 0, 20_000);
        // hang a refine
        plugin7.Prices.PrimeBlock = release7;
        plugin7.Prices.IsStaleOverride = _ => true;
        svc7.RefreshPrices();
        Thread.Sleep(200);
        plugin7.Inventory.Counts = ids => { gate7.Set(); return new Dictionary<uint, int> { [MatA] = 11, [MatB] = 5 }; };
        // while the worker is hung in the refine, an inventory event arrives:
        svc7.InvalidateCounts();
        // The counts pass queues behind the hung refine (same worker) - it must complete once released,
        // still without any log reads.
        var sweeps7 = plugin7.Player.IsRecipeCompleteCalls;
        release7.Set();
        SpinWait.SpinUntil(() => !svc7.Busy && svc7.Snapshot.Rows.First(r => r.RecipeId == ResultBase).HowMany >= 5, 20_000);
        Check(svc7.Snapshot.Rows.First(r => r.RecipeId == ResultBase).HowMany >= 5, "counts pass landed after the hung refine released (HowMany reflects 11 units)", $"HowMany={svc7.Snapshot.Rows.First(r => r.RecipeId == ResultBase).HowMany}");
        Check(plugin7.Player.IsRecipeCompleteCalls == sweeps7, "still zero log reads on the queued counts pass", $"{sweeps7} -> {plugin7.Player.IsRecipeCompleteCalls}");
        svc7.Dispose();

        // ------------------------------------------------------------------ test 8
        Console.WriteLine("\n[8] the market scan behind the undersupplied view");
        ViewRequest Under(string search = "") => new(CatalogTab.Undersupplied, 0, false, 0, false, search, SortKey.Velocity, true, 3, 7, true);
        // Every tenth item sells 100 a day with 200 units listed (2 days of stock); the rest never sells.
        static PriceQuote Quote(uint id) => new(id, 100, null, 100, null, 100, null, id % 10 == 0 ? 100 : 0, 0, 40, null, 200);
        const int Count = 1200;

        var (svc8, plugin8) = Build(Count, sellable: true);
        svc8.ScanStep = 500;
        var hold = new SemaphoreSlim(0);
        plugin8.Prices.NotOnMarket.Add(ResultBase + 7);
        plugin8.Prices.Answer = ids => { hold.Wait(); return ids.Select(Quote); };
        SpinWait.SpinUntil(() => svc8.Snapshot.Generation > 0, 20_000);
        svc8.Request(Under());
        SpinWait.SpinUntil(() => svc8.Scan is { Done: 0 }, 20_000);
        Check(svc8.Scan is { Done: 0, Total: Count, Failed: false }, "the view says how far the scan is before anything is found", $"{svc8.Scan}");
        hold.Release();
        SpinWait.SpinUntil(() => svc8.View.Rows.Count > 0, 20_000);
        Check(svc8.View.Rows.Count == 50 && svc8.Scan is not null, "matches show after the first step, with the scan still running", $"{svc8.View.Rows.Count} rows, {svc8.Scan}");
        hold.Release(100);
        SpinWait.SpinUntil(() => svc8.Scan is null && !svc8.Busy, 20_000);
        Check(svc8.View.Rows.Count == 120 && svc8.Scan is null, "the finished scan lists every match", $"{svc8.View.Rows.Count} rows");
        var twin = svc8.View.Rows[0];
        var both = svc8.Snapshot with { Rows = [.. svc8.Snapshot.Rows, twin with { RecipeId = 1, JobId = 11, Job = "ARM", Level = twin.Level - 5 }] };
        CatalogView With(CatalogTab tab) => ViewBuilder.Build(both, Under() with { Tab = tab }, plugin8.GameData!, new RecipeGraph(plugin8.GameData!), new UniversalisClient(plugin8));
        Check(With(CatalogTab.Undersupplied) is { Rows.Count: 120, SharedResults.Count: 0 } one && one.Rows.Single(r => r.ResultItemId == twin.ResultItemId).Job == "ARM",
            "a best seller two jobs can craft is one row, for the job with more levels to spare");
        Check(With(CatalogTab.All) is { SharedResults.Count: 1 } all && all.Rows.Count(r => r.ResultItemId == twin.ResultItemId) == 2, "the full list keeps both recipes and marks them for their job name");
        // Losses: judged by the better quality, and only once a margin is known.
        CatalogRow Row(int i, long? nq, long? hq, double hqSales = 10) => svc8.View.Rows[i] with
        {
            Nq = twin.Nq! with { MarginCash = nq, Units = 1, Velocity = 10 }, Hq = twin.Nq! with { MarginCash = hq, Units = 1, Velocity = hqSales, Hq = true },
        };
        var mixed = svc8.Snapshot with { Rows = [Row(0, 50, 40), Row(1, -50, 40), Row(2, -50, -40), Row(3, null, null), Row(4, -50, 40, hqSales: 0), Row(5, -50, null)] };
        string Shown(bool hide, bool hqOnly = false)
        {
            var v = ViewBuilder.Build(mixed, Under() with { HideLossMakers = hide, HqOnly = hqOnly, Sort = SortKey.MarginCash }, plugin8.GameData!, new RecipeGraph(plugin8.GameData!), new UniversalisClient(plugin8));
            return string.Join(" ", v.Rows.Select(r => mixed.Rows.ToList().IndexOf(r) + (v.BetterHq.Contains(r.RecipeId) ? "hq" : "") + ":" + v.Est(r)?.MarginCash));
        }
        Check(Shown(hide: true) == "0:50 1hq:40 3:", "best sellers leave out losses, show HQ where only HQ earns, and keep unknown margins", Shown(hide: true));
        Check(Shown(hide: false).Split(' ').Length == 6, "the setting brings the losses back", Shown(hide: false));
        Check(!Shown(hide: true, hqOnly: true).Contains("hq"), "with the HQ filter on, no row needs the HQ mark", Shown(hide: true, hqOnly: true));
        Check(plugin8.Prices.Primes.Count(n => n > 1) == 3, "an item the market does not know is not asked for again", $"steps {string.Join(",", plugin8.Prices.Primes)}");
        svc8.Dispose();

        var (svc9, plugin9) = Build(Count, sellable: true);
        svc9.ScanStep = 500;
        SpinWait.SpinUntil(() => svc9.Snapshot.Generation > 0, 20_000);
        svc9.Request(Under());
        SpinWait.SpinUntil(() => svc9.Scan is { Failed: true }, 20_000);
        Check(svc9.Scan is { Failed: true } && plugin9.Prices.Primes.Count == 1, "a market that does not answer is reported, not hammered", $"{plugin9.Prices.Primes.Count} requests");
        plugin9.Prices.Answer = ids => ids.Select(Quote);
        svc9.RefreshPrices();   // what the one-minute timer does
        SpinWait.SpinUntil(() => svc9.Scan is null && svc9.View.Rows.Count == 120, 20_000);
        Check(svc9.View.Rows.Count == 120, "the next try picks the scan up", $"{svc9.View.Rows.Count} rows");
        svc9.Dispose();

        var (svc10, plugin10) = Build(Count, sellable: true);
        svc10.ScanStep = 500;
        var hold10 = new SemaphoreSlim(0);
        plugin10.Prices.Answer = ids => { hold10.Wait(); return ids.Select(Quote); };
        SpinWait.SpinUntil(() => svc10.Snapshot.Generation > 0, 20_000);
        svc10.Request(Under());
        SpinWait.SpinUntil(() => svc10.Scan is not null, 20_000);
        var other = Under() with { Tab = CatalogTab.LogCompletion };
        svc10.Request(other);
        hold10.Release();
        SpinWait.SpinUntil(() => svc10.View.Request == other, 5_000);
        Check(svc10.View.Request == other && svc10.View.Rows.Count == Count, "another view is served after one step, not after the whole scan", $"{svc10.View.Request.Tab}");
        hold10.Release(1000);
        svc10.Dispose();

        // ------------------------------------------------------------------ test 11
        Console.WriteLine("\n[11] the scan behind the Materials page");
        var (svc11, plugin11) = Build(300);
        var asked = new List<uint>();
        plugin11.Prices.Answer = ids => { lock (asked) asked.AddRange(ids); return ids.Select(Quote); };
        SpinWait.SpinUntil(() => svc11.Snapshot.Generation > 0 && !svc11.Busy, 20_000);
        Check(svc11.MaterialRows!.Count == 3, "the list holds the gathered items and no ingredient that is not gathered");
        lock (asked) asked.Clear();
        svc11.ScanGathered(new GatherScanRequest(3, 7, AboveLevel: false));
        Thread.Sleep(400);
        SpinWait.SpinUntil(() => !svc11.Busy, 20_000);
        lock (asked) Check(!asked.Any(id => id >= 990_000), "nothing is asked for a job the character does not have", string.Join(",", asked));
        svc11.ScanGathered(new GatherScanRequest(3, 7, AboveLevel: true));
        SpinWait.SpinUntil(() => { lock (asked) return asked.Contains(990_010); }, 20_000);
        SpinWait.SpinUntil(() => !svc11.Busy && svc11.GatherScan is null, 20_000);
        lock (asked) Check(asked.Contains(990_010) && asked.Contains(990_020) && !asked.Contains(990_021), "above level: every gathered item but the one a vendor sells", string.Join(",", asked));
        Check(svc11.GatherScan is null && svc11.Scan is null, "the finished scan is reported as finished, and the recipe scan did not run");
        svc11.ScanGathered(null);
        svc11.Dispose();

        Console.WriteLine($"\n{(_failures == 0 ? "OK" : "FAILED")}");
        Environment.ExitCode = _failures == 0 ? 0 : 1;
    }
}
