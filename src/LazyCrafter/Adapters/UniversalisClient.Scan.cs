// The best-seller scan of the price client: listings and recent sales of everything in quick requests; see SalesCheck.
using System.Text.Json;
using LazyCrafter.Core;
using LazyCrafter.Core.Model;

namespace LazyCrafter.Adapters;

public sealed partial class UniversalisClient
{
    private static readonly string[] CheckFields =
    [
        "listingsCount", "unitsForSale", "lastUploadTime", "nqSaleVelocity", "hqSaleVelocity", "minPriceNQ", "minPriceHQ",
        "recentHistory.hq", "recentHistory.pricePerUnit", "recentHistory.quantity",
    ];

    private readonly Dictionary<uint, SalesCheck> _checks = new();

    /// <summary>True when the scan still has to ask about this item: it has no usable quote, and no recent check settled it.</summary>
    public bool NeedsScan(uint itemId, double minSoldPerDay, double maxStockDays)
    {
        if (!NeedsScan(itemId)) return false;
        lock (_lock) return FreshCheck(itemId, minSoldPerDay, maxStockDays) is not { AtLeast: false };
    }

    /// <summary>
    /// The newest numbers for an item, however old: a quote, or what a scan learned within the last day. For pages that
    /// show and sort thousands of items; <see cref="Get"/> stays the source for anything that calculates.
    /// </summary>
    public PriceQuote? LatestQuote(uint itemId)
    {
        lock (_lock)
        {
            _cache.TryGetValue(itemId, out var quote);
            return _checks.TryGetValue(itemId, out var check) && (quote is null || (!check.AtLeast && check.At > quote.FetchedAt)) ? check.Quote : quote?.Quote;
        }
    }

    /// <summary>
    /// Fetch quotes for <paramref name="itemIds"/> the quick way; only what sells too fast for it is asked for again with
    /// <see cref="PrimeAsync"/>. An item that clearly misses these limits is not asked for again for a day.
    /// Returns how many items got an answer; 0 means Universalis did not answer.
    /// </summary>
    public async Task<int> PrimeSellersAsync(IEnumerable<uint> itemIds, double minSoldPerDay, double maxStockDays, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(Scope)) return 0;
        var marketable = await MarketableAsync(ct).ConfigureAwait(false);
        var ids = itemIds.Distinct().Where(marketable.Contains).ToList();
        List<uint> open;
        lock (_lock) open = ids.Where(id => FreshCheck(id, minSoldPerDay, maxStockDays) is null).ToList();
        var answered = (await Task.WhenAll(open.Chunk(BatchSize).Select(batch => CheckBatchAsync(batch, ct))).ConfigureAwait(false)).Sum();

        List<uint> fast;
        lock (_lock) fast = ids.Where(id => FreshCheck(id, minSoldPerDay, maxStockDays) is { AtLeast: true }).ToList();
        var priced = await PrimeAsync(fast, ct).ConfigureAwait(false);
        if (priced == 0 && answered > 0) FlushDisk(force: false);
        return answered + priced;
    }

    private SalesCheck? FreshCheck(uint itemId, double minSoldPerDay, double maxStockDays) =>
        _checks.TryGetValue(itemId, out var check) && check.IsFresh(DateTime.UtcNow, minSoldPerDay, maxStockDays) ? check : null;

    private async Task<int> CheckBatchAsync(uint[] ids, CancellationToken ct)
    {
        string scope;
        bool isWorld;
        lock (_lock) (scope, isWorld) = (Scope, ScopeIsWorld);
        var span = TimeSpan.FromDays(SalesCheck.Days);
        // Sales older than the span would count into the averages; statsWithin (ms) is for the velocities, entriesWithin (s) for the sales.
        var query = $"entries={SalesCheck.Entries}&statsWithin={(long)span.TotalMilliseconds}&entriesWithin={(long)span.TotalSeconds}";
        var items = await CurrentDataAsync(scope, ids, query, CheckFields, ct).ConfigureAwait(false);
        if (items is null) return 0;
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            if (Scope != scope || ScopeIsWorld != isWorld) return 0;
            foreach (var id in ids)
            {
                // An item the market has nothing on is missing from the answer.
                var check = items.TryGetValue(id, out var item) ? ParseCheck(id, item, now)
                    : new SalesCheck(new PriceQuote(id, null, null, null, null, null, null, 0, 0, 0, null, 0), false, now);
                _checks[id] = check;
                if (!check.AtLeast) _cache[id] = new CachedQuote(check.Quote, now);
            }
            _dirty = true;
        }
        LastFetch = now;
        return ids.Length;
    }

    private static SalesCheck ParseCheck(uint id, JsonElement item, DateTime now)
    {
        double Number(string field) => item.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        long? Price(string field) => Number(field) is > 0 and var p ? (long)p : null;   // 0 stands for "none listed"
        var sales = 0;
        var (nqGil, nqUnits, hqGil, hqUnits) = (0d, 0d, 0d, 0d);
        if (item.TryGetProperty("recentHistory", out var history) && history.ValueKind == JsonValueKind.Array)
            foreach (var sale in history.EnumerateArray())
            {
                sales++;
                var units = sale.TryGetProperty("quantity", out var q) && q.TryGetDouble(out var n) ? n : 0;
                var gil = units * (sale.TryGetProperty("pricePerUnit", out var p) && p.TryGetDouble(out var each) ? each : 0);
                if (sale.TryGetProperty("hq", out var hq) && hq.ValueKind == JsonValueKind.True) (hqGil, hqUnits) = (hqGil + gil, hqUnits + units);
                else (nqGil, nqUnits) = (nqGil + gil, nqUnits + units);
            }
        // Per unit sold, not per sale: that is what the aggregated query reports.
        static long? Average(double gil, double units) => units > 0 ? (long)Math.Round(gil / units) : null;
        int? stock = item.TryGetProperty("unitsForSale", out var forSale) && forSale.TryGetInt32(out var count) ? count : null;
        var upload = (long)Number("lastUploadTime");
        return new SalesCheck(new PriceQuote(id, Price("minPriceNQ"), Price("minPriceHQ"), null, null, Average(nqGil, nqUnits), Average(hqGil, hqUnits),
            Number("nqSaleVelocity"), Number("hqSaleVelocity"), (int)Number("listingsCount"),
            upload > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(upload) : null, stock), sales >= SalesCheck.Entries, now);
    }

    /// <summary>
    /// The given fields of the current-data endpoint per item; <c>null</c> when it did not answer. Asked for one item it
    /// answers with that item itself instead of a list of items, and takes the field names without their prefix.
    /// </summary>
    private async Task<Dictionary<uint, JsonElement>?> CurrentDataAsync(string scope, uint[] ids, string query, string[] fields, CancellationToken ct)
    {
        var names = ids.Length == 1 ? fields : fields.Select(f => "items." + f).Append("unresolvedItems");
        using var doc = await GetJsonAsync($"{Uri.EscapeDataString(scope)}/{string.Join(',', ids)}?{query}&fields={string.Join(',', names)}", ct).ConfigureAwait(false);
        if (doc is null) return null;
        var result = new Dictionary<uint, JsonElement>();
        if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in items.EnumerateObject())
                if (uint.TryParse(p.Name, out var id) && p.Value.ValueKind == JsonValueKind.Object) result[id] = p.Value.Clone();
        }
        else if (ids.Length == 1 && doc.RootElement.ValueKind == JsonValueKind.Object)
            result[ids[0]] = doc.RootElement.Clone();
        return result;
    }
}
