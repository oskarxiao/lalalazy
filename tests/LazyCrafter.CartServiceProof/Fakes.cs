using System.Diagnostics;
using LazyCrafter.Core;
using LazyCrafter.Core.Model;

// NOTE: this file deliberately compiles into namespaces the real CatalogService.cs imports, so the
// plugin source file builds UNMODIFIED in this plain-net10 harness. If CatalogService.cs grows a new
// Dalamud-facing dependency, grow the matching fake here. Block namespaces because one file feeds three.

namespace Dalamud.Plugin.Services
{
    public interface IPluginLog
    {
        void Debug(string message);
        void Debug(Exception ex, string message);
        void Debug(string template, params object[] values);
        void Debug(Exception ex, string template, params object[] values);
        void Information(string message);
        void Information(Exception ex, string message);
        void Information(string template, params object[] values);
        void Information(Exception ex, string template, params object[] values);
        void Warning(string message);
        void Warning(Exception ex, string message);
        void Warning(string template, params object[] values);
        void Warning(Exception ex, string template, params object[] values);
        void Error(string message);
        void Error(Exception ex, string message);
        void Error(string template, params object[] values);
        void Error(Exception ex, string template, params object[] values);
    }

    public interface IFramework
    {
        Task RunOnFrameworkThread(Action action);
        Task RunOnFrameworkThread(Func<Task> action);
        Task<T> RunOnFrameworkThread<T>(Func<T> func);
    }
}

namespace LazyCrafter.Adapters
{
    using Dalamud.Plugin.Services;

    public sealed class FakeFramework : IFramework
    {
        /// <summary>Runs the body synchronously on the CALLING thread (the offline stand-in for the framework hop).</summary>
        public Task RunOnFrameworkThread(Action action) { Measure(action); return Task.CompletedTask; }
        public Task RunOnFrameworkThread(Func<Task> action) { Measure(() => action()); return Task.CompletedTask; }
        public Task<T> RunOnFrameworkThread<T>(Func<T> func)
        {
            var sw = Stopwatch.StartNew();
            T t = func();
            Observe(sw.Elapsed.TotalMilliseconds);
            return Task.FromResult(t);
        }

        /// <summary>t_410dee8a: the longest any single framework-hop body took. The gather hitch was ~145 ms;
        /// the counts-pass hop must be microscopic. In the real client this hop runs with the renderer waiting,
        /// so its duration IS the stutter the card is about.</summary>
        public double MaxInFlightFrameworkBodyMs;
        private void Measure(Action a)
        {
            var sw = Stopwatch.StartNew();
            a();
            Observe(sw.Elapsed.TotalMilliseconds);
        }
        private void Observe(double ms) { if (ms > MaxInFlightFrameworkBodyMs) MaxInFlightFrameworkBodyMs = ms; }
    }

    /// <summary>
    /// The plugin as CatalogService sees it: config (cart + basis), player state, inventory, prices, game data.
    /// </summary>
    public sealed class FakePluginAdapter
    {
        public Configuration Config = new();
        public FakePlayerState Player = new();
        public FakeAllaganInventory Inventory = new();
        public FakeUniversalis Prices = new();
        public FakeFramework Framework = new();
        public LuminaGameData? GameData;
        public Task GameDataLoad = Task.CompletedTask;
        public bool SavePluginConfig(Configuration config) { config.Saves++; return true; }
    }

    public sealed class FakePlayerState
    {
        public bool LoggedIn = true;
        public IReadOnlyDictionary<uint, int> Jobs = new Dictionary<uint, int> { [10] = 90 };
        public HashSet<uint> Complete = new();
        public IReadOnlyList<RetainerStats> Retainers = Array.Empty<RetainerStats>();
        public IReadOnlySet<uint>? GatheredItems;
        /// <summary>t_410dee8a probe: how many times IsRecipeComplete was asked. One sweep over N recipes = N calls.</summary>
        public int IsRecipeCompleteCalls;
        public bool IsRecipeComplete(uint id) { IsRecipeCompleteCalls++; return Complete.Contains(id); }
        public IReadOnlyDictionary<uint, int> UnlockedJobs() => Jobs;
    }

    /// <summary>
    /// The harness's stand-in for AllaganInventory: count snapshot + degraded flag + the memo-drop that replaced
    /// the raising Invalidate on the dispatch path.
    /// </summary>
    public sealed class FakeAllaganInventory
    {
        public bool Degraded;
        public Func<IEnumerable<uint>, Dictionary<uint, int>> Counts = _ => new Dictionary<uint, int>();
        public int DropMemoCount;
        public Dictionary<uint, int> Snapshot(IEnumerable<uint> itemIds) => Counts(itemIds);
        public void DropMemo() => DropMemoCount++;
        public void Invalidate() { DropMemo(); Changed?.Invoke(); }
        public event Action? Changed;
    }

    /// <summary>
    /// Prices as the cart path exercises them. The 2m45s freeze window is simulated with <see cref="PrimeBlock"/>:
    /// while the real worker is inside Universalis rounds, the fake blocks inside IsStale so the worker cannot
    /// take another turn.
    /// </summary>
    public sealed class FakeUniversalis
    {
        public string Scope = "dc";
        public double Tax = 5;
        public Dictionary<uint, PriceQuote> Quotes = new();
        public ManualResetEventSlim? PrimeBlock;
        public Func<uint, bool>? IsStaleOverride;
        /// <summary>Answers a prime with quotes; <c>null</c> (the default) is a market that never answers.</summary>
        public Func<IReadOnlyList<uint>, IEnumerable<PriceQuote>>? Answer;
        /// <summary>Ids the market's own list does not know, once it has answered.</summary>
        public HashSet<uint> NotOnMarket = new();
        public List<int> Primes = new();
        public int Prime(IReadOnlyList<uint> ids)
        {
            lock (Primes) Primes.Add(ids.Count);
            var quotes = Answer?.Invoke(ids).Where(q => !NotOnMarket.Contains(q.ItemId)).ToList() ?? [];
            foreach (var q in quotes) Quotes[q.ItemId] = q;
            return quotes.Count;
        }
        public PriceQuote? Get(uint itemId) => Quotes.TryGetValue(itemId, out var q) ? q : null;
        public bool IsStale(uint itemId)
        {
            PrimeBlock?.Wait();   // simulates being stuck inside the Universalis round
            return IsStaleOverride is { } f ? f(itemId) : false;
        }
    }

    /// <summary>The adapter CatalogService actually reaches through: forwards to the fakes.</summary>
    public sealed class PlayerState(FakePluginAdapter owner)
    {
        public bool IsLoggedIn => owner.Player.LoggedIn;
        public IReadOnlyDictionary<uint, int> UnlockedJobs() => owner.Player.UnlockedJobs();
        public bool IsRecipeComplete(uint id) => owner.Player.IsRecipeComplete(id);
        public IReadOnlyList<RetainerStats> Retainers => owner.Player.Retainers;
        public IReadOnlySet<uint>? GatheredItems => owner.Player.GatheredItems;
    }

    public sealed class AllaganInventory(FakePluginAdapter owner)
    {
        public bool Degraded => owner.Inventory.Degraded;
        public Dictionary<uint, int> Snapshot(IEnumerable<uint> ids) => owner.Inventory.Snapshot(ids);
        public void DropMemo() => owner.Inventory.DropMemo();
    }

    public sealed class UniversalisClient(FakePluginAdapter owner) : IPriceSource
    {
        public string Scope => owner.Prices.Scope;
        public double BestTaxPct => owner.Prices.Tax;
        public PriceQuote? Get(uint id) => owner.Prices.Get(id);
        public bool IsStale(uint id) => owner.Prices.IsStale(id);
        public int RequestsMade => 0;
        public bool NeedsScan(uint id, double minSoldPerDay, double maxStockDays) => owner.Prices.Get(id) is null;
        public Task<int> PrimeSellersAsync(IEnumerable<uint> itemIds, double minSoldPerDay, double maxStockDays, CancellationToken ct = default) => PrimeAsync(itemIds, ct);
        public bool? IsMarketable(uint id) => owner.Prices.Primes.Count == 0 ? null : !owner.Prices.NotOnMarket.Contains(id);
        public Task<int> PrimeAsync(IEnumerable<uint> itemIds, CancellationToken ct = default) => Task.FromResult(owner.Prices.Prime(itemIds.ToList()));
    }

    /// <summary>
    /// Real LuminaGameData only wraps an IGameData plus names; the subset CatalogService's cart path touches is
    /// small, so forward to the fake game data. All members read-only (the real one is filled before the catalog
    /// worker starts and never mutated afterwards).
    /// </summary>
    public sealed class LuminaGameData : IGameData
    {
        private readonly IGameData _data;
        public LuminaGameData(IGameData data) => _data = data;

        public string ItemName(uint itemId) => $"#{itemId}";
        public bool CanBeHq(uint itemId) => false;
        public IEnumerable<uint> GatheredItems => [990_010, 990_020, 990_021];
        public string? NameOrNull(uint itemId) => ItemName(itemId);
        public uint ItemType(uint itemId) => 0;
        public ulong Wearers(uint itemId) => 0;
        public (int Item, int Equip) ItemLevels(uint itemId) => default;
        public bool IsDesynthable(uint itemId) => false;
        public string JobAbbr(uint jobId) => jobId.ToString();
        public IEnumerable<RecipeRow> Recipes() => _data.Recipes();
        public bool IsGilVendor(uint itemId, out uint gil) { if (itemId != 990_021) return _data.IsGilVendor(itemId, out gil); gil = 5; return true; }
        public bool IsSpecialShop(uint itemId) => _data.IsSpecialShop(itemId);
        /// <summary>990_010 and up: nodes of a miner the fake character does not have; 990_021 is sold by a vendor too.</summary>
        public GatherInfo? Gather(uint itemId) => itemId >= 990_000 ? new GatherInfo(16, 50, NodeType.Regular, false, false) : _data.Gather(itemId);
        public bool IsFish(uint itemId) => _data.IsFish(itemId);
        public IEnumerable<VentureRow> Ventures() => _data.Ventures();
        public bool IsMarketable(uint itemId) => itemId >= 990_000 || _data.IsMarketable(itemId);
        public bool IsDrop(uint itemId) => _data.IsDrop(itemId);
        public CollectableInfo? Collectable(uint itemId) => _data.Collectable(itemId);
        public IReadOnlyList<DesynthResult> Desynth(uint itemId) => _data.Desynth(itemId);
    }
}

namespace LazyCrafter
{
    using LazyCrafter.Adapters;

    public sealed class Configuration
    {
        public RevenueBasis RevenueBasis { get; set; } = RevenueBasis.MinListing;
        public List<CartEntry> Cart { get; set; } = new();
        public sealed class CartEntry { public uint RecipeId; public int Crafts; }
        public List<MaterialEntry> CartMaterials { get; set; } = new();
        public sealed class MaterialEntry { public uint ItemId; public int Quantity; }

        // The real config persists through the plugin interface; the harness records saves so a test can
        // assert the cart survives a "restart".
        public int Saves;
    }

    public sealed class Plugin
    {
        // The real entry point is heavily Dalamud; the harness's CatalogService uses it only for
        // Pi.SavePluginConfig and property forwarding. One static bridge to the current fake plugin.
        public static FakePluginAdapter? Pi;
        public Configuration Config => Pi!.Config;
        public PlayerState Player => new(Pi!);
        public AllaganInventory Inventory => new(Pi!);
        public UniversalisClient Prices => new(Pi!);
        public LuminaGameData? GameData => Pi!.GameData;
        public Task GameDataLoad => Pi!.GameDataLoad;
        public static bool SavePluginConfig(Configuration config) { config.Saves++; return true; }
    }
}
