using System.Net;
using System.Net.Http;
using System.Text;
using LazyCrafter.Adapters;
using LazyCrafter.Core.Model;

namespace LazyCrafter.Harness;

/// <summary>
/// The 0.1.7.9 Universalis log-level fix (card t-plugerr-06b09cbcf75d): 429/5xx/timeout retries are
/// the client's designed, handled response and must log at Debug; only giving up after all attempts
/// (quotes left stale) is a Warning. Pinned here against a scripted HTTP transport so the real
/// retry loop, Retry-After honouring, batch parsing and disk-cache paths all run. Also pins the
/// 60s request timeout (20s cancelled slow-but-alive aggregated queries mid-flight) and the
/// log-text summarizer that keeps hundred-item id lists out of log lines.
/// </summary>
internal static class UniversalisClientTests
{
    public const uint Iron = 5099, Coke = 5100;

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Queue<Func<HttpResponseMessage>>> _routes = new();

        public List<string> Paths { get; } = new();

        public ScriptedHandler Route(string path, params Func<HttpResponseMessage>[] responses)
        {
            _routes[path] = new Queue<Func<HttpResponseMessage>>(responses);
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            path = path.StartsWith("api/v2/", StringComparison.Ordinal) ? path["api/v2/".Length..] : path;
            Paths.Add(path);
            if (!_routes.TryGetValue(path, out var q) || q.Count == 0)
                throw new InvalidOperationException($"no scripted response for {path}");
            return Task.FromResult(q.Dequeue()());
        }
    }

    private static Func<HttpResponseMessage> Json(int status, string body) =>
        () => new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

    private static Func<HttpResponseMessage> Retryable(int status, double seconds) => () =>
    {
        var r = new HttpResponseMessage((HttpStatusCode)status);
        r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        return r;
    };

    private static Func<HttpResponseMessage> Timeout() =>
        () => throw new OperationCanceledException(
            "The request was canceled due to the configured HttpClient.Timeout of 20 seconds elapsing.");

    private const string AggOk =
        """{"results":[{"itemId":5099,"nq":{"minListing":{"dc":{"price":100}},"averageSalePrice":{"dc":{"price":150}},"dailySaleVelocity":{"dc":{"quantity":2}}}}]}""";
    private const string CurOk =
        """{"items":{"5099":{"listingsCount":3,"lastUploadTime":1700000000000}}}""";

    private static (UniversalisClient Client, List<string> Warn, List<string> Debug, ScriptedHandler Handler) Make(
        ScriptedHandler handler, string? configDir = null)
    {
        var warn = new List<string>();
        var debug = new List<string>();
        var dir = configDir ?? Path.Combine(Path.GetTempPath(), "lcz-uc-" + Guid.NewGuid().ToString("N"));
        var client = new UniversalisClient(dir, "0.1.7.9-test",
            line => warn.Add(line), line => debug.Add(line), handler);
        return (client, warn, debug, handler);
    }

    public static readonly List<(string Name, Func<bool> Check)> Tests = new()
    {
        ("uc: the HTTP timeout is 60s - 20s cancelled slow aggregated queries mid-flight",
            () => UniversalisClient.RequestTimeout == TimeSpan.FromSeconds(60)),

        ("uc: Describe summarizes id lists and passes other URLs through",
            () => UniversalisClient.Describe("aggregated/Hyperion/5099,5100,5098") == "aggregated/Hyperion/3 ids"
               && UniversalisClient.Describe("Hyperion/5099,5100?entries=0&fields=x") == "Hyperion/2 ids?entries=0&fields=x"
               && UniversalisClient.Describe("marketable") == "marketable"
               && UniversalisClient.Describe("tax-rates?world=Hyperion") == "tax-rates?world=Hyperion"),

        ("uc: a 504 with retries that then succeeds logs at Debug only, and still parses the quote",
            () =>
            {
                var h = new ScriptedHandler()
                    .Route("marketable", Json(200, "[5099,5100]"))
                    .Route($"aggregated/Hyperion/{Iron},{Coke}",
                        Retryable(504, 1), Retryable(504, 1), Json(200, AggOk))
                    .Route($"Hyperion/{Iron},{Coke}", Json(200, CurOk));
                var (c, warn, debug, _) = Make(h);
                c.SetScope("Hyperion", isWorld: false);
                var n = c.PrimeAsync(new uint[] { Iron, Coke }).GetAwaiter().GetResult();
                var q = c.Get(Iron);
                return n == 2
                    && warn.Count == 0
                    && debug.Count(l => l.Contains("-> 504") && l.Contains("retry 1/4")) == 1
                    && debug.Count(l => l.Contains("-> 504") && l.Contains("retry 2/4")) == 1
                    && !debug.Any(l => l.Contains("retry 3/4"))
                    && q is not null && q.MinListingNq == 100 && q.ListingsCount == 3 && q.VelocityNq == 2
                    && c.Get(Coke) is not null;   // unknown to Universalis -> empty quote, not refetch loop
            }),

        ("uc: a mid-retry timeout attempt logs at Debug only",
            () =>
            {
                var h = new ScriptedHandler()
                    .Route("marketable", Json(200, $"[{Iron}]"))
                    .Route($"aggregated/Hyperion/{Iron}", Timeout(), Json(200, AggOk))
                    .Route($"Hyperion/{Iron}", Json(200, CurOk));
                var (c, warn, debug, _) = Make(h);
                c.SetScope("Hyperion", isWorld: false);
                c.PrimeAsync(new uint[] { Iron }).GetAwaiter().GetResult();
                return warn.Count == 0
                    && debug.Any(l => l.Contains("attempt 1 failed") && l.Contains("HttpClient.Timeout"))
                    && c.Get(Iron)?.MinListingNq == 100;
            }),

        ("uc: giving up after all four attempts warns exactly once, retries stay Debug",
            () =>
            {
                var h = new ScriptedHandler()
                    .Route("marketable", Json(200, $"[{Iron}]"))
                    .Route($"aggregated/Hyperion/{Iron}",
                        Retryable(504, 1), Retryable(504, 1), Retryable(504, 1), Retryable(504, 1));
                var (c, warn, debug, _) = Make(h);
                c.SetScope("Hyperion", isWorld: false);
                c.PrimeAsync(new uint[] { Iron }).GetAwaiter().GetResult();
                return warn.Count == 1 && warn[0].Contains("gave up after 4 attempts")
                    && debug.Count(l => l.Contains("-> 504")) == 3       // the fourth attempt retries nothing
                    && c.Get(Iron) is null;                              // nothing cached: next prime asks again
            }),

        ("uc: units for sale are read, and stay unknown when the listing request fails",
            () =>
            {
                static PriceQuote? Units(params Func<HttpResponseMessage>[] current)
                {
                    var h = new ScriptedHandler().Route("marketable", Json(200, $"[{Iron}]"))
                        .Route($"aggregated/Hyperion/{Iron}", Json(200, AggOk))
                        .Route($"Hyperion/{Iron}", current);
                    var (c, _, _, _) = Make(h);
                    c.SetScope("Hyperion", isWorld: false);
                    c.PrimeAsync(new uint[] { Iron }).GetAwaiter().GetResult();
                    return c.Get(Iron);
                }
                return Units(Json(200, """{"items":{"5099":{"listingsCount":3,"unitsForSale":120,"lastUploadTime":1700000000000}}}""")) is { ListingsCount: 3, UnitsForSale: 120 }
                    && Units(Json(400, "")) is { UnitsForSale: null };
            }),

        ("uc: changing the scope drops the old scope's quotes, and reads the world's own numbers",
            () =>
            {
                const string both = """{"results":[{"itemId":5099,"nq":{"minListing":{"dc":{"price":100},"world":{"price":180}},"dailySaleVelocity":{"dc":{"quantity":90},"world":{"quantity":9}}}}]}""";
                var h = new ScriptedHandler().Route("marketable", Json(200, $"[{Iron}]"))
                    .Route($"aggregated/Hyperion/{Iron}", Json(200, both)).Route($"Hyperion/{Iron}", Json(200, CurOk))
                    .Route($"aggregated/Crystal/{Iron}", Json(200, both)).Route($"Crystal/{Iron}", Json(200, CurOk));
                var (c, _, _, _) = Make(h);
                c.SetScope("Crystal", isWorld: false);
                c.PrimeAsync(new uint[] { Iron }).GetAwaiter().GetResult();
                var dc = c.Get(Iron) is { MinListingNq: 100, VelocityNq: 90 };
                c.SetScope("Crystal", isWorld: false);          // same scope again (every login): nothing is lost
                var kept = c.Get(Iron) is not null;
                c.SetScope("Hyperion", isWorld: true);
                var dropped = c.Get(Iron) is null && c.NeedsScan(Iron);
                c.PrimeAsync(new uint[] { Iron }).GetAwaiter().GetResult();
                return dc && kept && dropped && c.Get(Iron) is { MinListingNq: 180, VelocityNq: 9 };
            }),

        ("uc: an answer for the old scope that arrives after the change is not stored",
            () =>
            {
                UniversalisClient? c = null;
                var h = new ScriptedHandler().Route("marketable", Json(200, $"[{Iron}]"))
                    .Route($"aggregated/Crystal/{Iron}", Json(200, AggOk))
                    .Route($"Crystal/{Iron}", () => { c!.SetScope("Hyperion", isWorld: true); return Json(200, CurOk)(); });
                c = Make(h).Client;
                c.SetScope("Crystal", isWorld: false);
                return c.PrimeAsync(new uint[] { Iron }).GetAwaiter().GetResult() == 0 && c.Get(Iron) is null;
            }),

        ("uc: the market scan reuses a quote for an hour, unless its stock count is missing",
            () =>
            {
                static bool Needs(int minutesOld, string units)
                {
                    var dir = Path.Combine(Path.GetTempPath(), "lcz-uc-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "prices.json"),
                        $$"""{"Version":2,"Scope":"Hyperion","Entries":[{"Quote":{"ItemId":5099,"VelocityNq":2{{units}}},"FetchedAt":"{{DateTime.UtcNow.AddMinutes(-minutesOld):o}}"}]}""");
                    return Make(new ScriptedHandler(), dir).Client.NeedsScan(Iron);
                }
                const string known = ",\"UnitsForSale\":4";
                return !Needs(30, known) && Needs(61, known) && !Needs(5, "") && Needs(30, "");
            }),

        ("uc: asked for one item, the market answers with the item itself; its stock count is read all the same",
            () =>
            {
                var h = new ScriptedHandler().Route("marketable", Json(200, $"[{Iron}]"))
                    .Route($"aggregated/Hyperion/{Iron}", Json(200, AggOk))
                    .Route($"Hyperion/{Iron}", Json(200, """{"itemID":5099,"listingsCount":3,"unitsForSale":120,"lastUploadTime":1700000000000}"""));
                var (c, _, _, _) = Make(h);
                c.SetScope("Hyperion", isWorld: false);
                c.PrimeAsync(new uint[] { Iron }).GetAwaiter().GetResult();
                return c.Get(Iron) is { ListingsCount: 3, UnitsForSale: 120 };
            }),

        ("uc: the scan reads price, sales and stock from one quick request, and remembers them across a restart",
            () =>
            {
                var dir = Path.Combine(Path.GetTempPath(), "lcz-uc-" + Guid.NewGuid().ToString("N"));
                // Average per unit: (10 x 100 + 30 x 200) / 40 = 175, not the 150 of the two prices. Coke is missing: nothing on the market.
                var h = new ScriptedHandler().Route("marketable", Json(200, $"[{Iron},{Coke}]"))
                    .Route($"Hyperion/{Iron},{Coke}", Json(200, """{"items":{"5099":{"listingsCount":2,"unitsForSale":12,"nqSaleVelocity":10,"hqSaleVelocity":0,"minPriceNQ":180,"minPriceHQ":0,"recentHistory":[{"hq":false,"pricePerUnit":100,"quantity":10},{"hq":false,"pricePerUnit":200,"quantity":30}]}}}"""));
                var (c, _, _, _) = Make(h, dir);
                c.SetScope("Hyperion", isWorld: false);
                var open = c.NeedsScan(Iron, 3, 7) && c.NeedsScan(Coke, 3, 7);
                var answered = c.PrimeSellersAsync([Iron, Coke], 3, 7).GetAwaiter().GetResult() == 2;
                bool Known(UniversalisClient x) => !x.NeedsScan(Iron, 3, 7) && !x.NeedsScan(Coke, 3, 7)
                    && x.LatestQuote(Iron) is { MinListingNq: 180, MinListingHq: null, AvgSaleNq: 175, VelocityNq: 10, UnitsForSale: 12, ListingsCount: 2 } && x.LatestQuote(Coke) is { MinListingNq: null, UnitsForSale: 0 };
                var known = Known(c) && c.Get(Iron) is { AvgSaleNq: 175 } && h.Paths.Count == 2;
                c.Dispose();
                return open && answered && known && Known(Make(new ScriptedHandler(), dir).Client);
            }),

        ("uc: more sales than fit in the quick answer: the price query has the last word on that item",
            () =>
            {
                var sales = string.Join(",", Enumerable.Repeat("""{"hq":false,"pricePerUnit":100,"quantity":1}""", 100));
                var h = new ScriptedHandler().Route("marketable", Json(200, $"[{Iron}]"))
                    .Route($"Hyperion/{Iron}", Json(200, $$"""{"unitsForSale":500,"nqSaleVelocity":25,"minPriceNQ":100,"recentHistory":[{{sales}}]}"""), Json(200, """{"listingsCount":3,"unitsForSale":500}"""))
                    .Route($"aggregated/Hyperion/{Iron}", Json(200, AggOk));
                var (c, _, _, _) = Make(h);
                c.SetScope("Hyperion", isWorld: false);
                c.PrimeSellersAsync([Iron], 3, 7).GetAwaiter().GetResult();
                return h.Paths.Count == 4 && c.Get(Iron) is { VelocityNq: 2, UnitsForSale: 500 } && c.LatestQuote(Iron)!.VelocityNq == 2 && !c.NeedsScan(Iron, 3, 7);
            }),

        ("uc: a scan the market does not answer leaves everything open, and a new scope forgets the checks",
            () =>
            {
                var h = new ScriptedHandler().Route("marketable", Json(200, $"[{Iron}]"))
                    .Route($"Hyperion/{Iron}", Json(400, ""), Json(200, """{"unitsForSale":1,"nqSaleVelocity":0,"hqSaleVelocity":0}"""));
                var (c, _, _, _) = Make(h);
                c.SetScope("Hyperion", isWorld: false);
                var silent = c.PrimeSellersAsync([Iron], 3, 7).GetAwaiter().GetResult() == 0 && c.NeedsScan(Iron, 3, 7);
                var ruledOut = c.PrimeSellersAsync([Iron], 3, 7).GetAwaiter().GetResult() == 1 && !c.NeedsScan(Iron, 3, 7);
                c.SetScope("Crystal", isWorld: false);
                return silent && ruledOut && c.NeedsScan(Iron, 3, 7);
            }),

        ("uc: the disk-cache load line logs at Debug, not Warning",
            () =>
            {
                var dir = Path.Combine(Path.GetTempPath(), "lcz-uc-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                var fetched = DateTime.UtcNow.AddMinutes(-1).ToString("o");
                File.WriteAllText(Path.Combine(dir, "prices.json"),
                    $$"""{"Version":2,"Scope":"Hyperion","Entries":[{"Quote":{"ItemId":5099,"MinListingNq":100,"VelocityNq":2},"FetchedAt":"{{fetched}}"}]}""");
                var h = new ScriptedHandler();
                var (c, warn, debug, _) = Make(h, dir);
                return warn.Count == 0
                    && debug.Any(l => l.Contains("disk cache: 1 fresh quotes loaded"))
                    && c.Get(Iron)?.MinListingNq == 100;
            }),
    };
}
