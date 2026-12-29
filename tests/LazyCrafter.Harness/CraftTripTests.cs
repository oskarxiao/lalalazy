using LazyCrafter.Core;
using static LazyCrafter.Core.CraftTripPolicy;

namespace LazyCrafter.Harness;

/// <summary>"Craft in the nearest city" (Core/CraftTripPolicy): the city choice and the hold before the craft queue.</summary>
internal static class CraftTripTests
{
    public static readonly List<(string Name, Func<bool> Check)> Tests = new()
    {
        ("nearest city = lowest teleport fee, ties by aetheryte id, none -> null", () =>
            Nearest([new(8, 129, 900), new(216, 1185, 240), new(217, 1186, 310)]) is { AetheryteId: 216 }
            && Nearest([new(9, 1, 100), new(2, 2, 100)]) is { AetheryteId: 2 }
            && Nearest([]) is null),
        ("already in a city, house or inn -> craft here at once, no teleport", () =>
            Go(inField: false) == Step.CraftHere),
        ("in the field -> teleport once, then wait for it to start", () =>
            Go(inField: true) == Step.Teleport && Go(inField: true, tries: 1, sinceTry: 5) == Step.Wait),
        ("loading screen -> wait, however long it takes", () =>
            Go(inField: true, zoning: true) == Step.Wait
            && Go(inField: true, zoning: true, tries: MaxTries, sinceTry: 300) == Step.Wait
            && Go(inField: false, zoning: true, travelled: true, tries: 1, sinceTry: 300, sinceArrival: 300) == Step.Wait),
        ("ticket prompt open or cast running -> wait, never a failed try and never crafting", () =>
            Go(inField: true, pending: true, tries: 1, sinceTry: 300) == Step.Wait
            && Go(inField: true, pending: true, tries: MaxTries, sinceTry: 300) == Step.Wait
            && Go(inField: true, pending: true) == Step.Wait),      // a re-plan while the first teleport still casts
        ("arrived -> a short settle, then craft, also when an earlier wave started the trip", () =>
            Go(inField: false, travelled: true, tries: 1, sinceArrival: 1) == Step.Wait
            && Go(inField: false, travelled: true, tries: 0, sinceArrival: 1) == Step.Wait
            && Go(inField: false, travelled: true, tries: 1, sinceArrival: 3) == Step.CraftHere),
        ("refused or interrupted teleports -> retry, then give up and craft on the spot", () =>
            Go(inField: true, tries: 1, sinceTry: 15) == Step.Teleport
            && Go(inField: true, tries: MaxTries, sinceTry: 5) == Step.Wait
            && Go(inField: true, tries: MaxTries, sinceTry: 15) == Step.GiveUp),
        ("window left open in the field -> wait up to the craft gate's cap, then stop the run", () =>
            Go(inField: true, pending: true, tries: 1, blockedFor: 299) == Step.Wait
            && Go(inField: true, pending: true, tries: 1, blockedFor: 300) == Step.TimedOut
            && Go(inField: true, pending: true, blockedFor: 300) == Step.TimedOut),
        ("materials missing from the bags -> no teleport, first try or retry", () =>
            Go(inField: true, materials: false) == Step.NothingToCraft
            && Go(inField: true, tries: 1, sinceTry: 15, materials: false) == Step.NothingToCraft),
        ("the bags are read only when a teleport is due, never while zoning or waiting", () =>
        {
            var reads = 0;
            Step At(bool zoning, bool pending, int tries) => Next(true, zoning, pending, false, tries, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, () => { reads++; return true; });
            return At(true, false, 0) == Step.Wait && At(false, true, 0) == Step.Wait && At(false, false, 1) == Step.Wait && reads == 0
                && At(false, false, 0) == Step.Teleport && reads == 1;
        }),
    };

    private static Step Go(bool inField, bool zoning = false, bool pending = false, bool travelled = false, int tries = 0, int sinceTry = 0, int sinceArrival = 0,
        int blockedFor = 0, bool materials = true) =>
        Next(inField, zoning, pending, travelled, tries, TimeSpan.FromSeconds(sinceTry), TimeSpan.FromSeconds(sinceArrival),
            TimeSpan.FromSeconds(blockedFor), () => materials);
}
