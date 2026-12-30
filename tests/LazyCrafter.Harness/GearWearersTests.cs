using LazyCrafter.Core;

namespace LazyCrafter.Harness;

/// <summary>Whose gear a piece is. The same rule over the real sheets is checked by LazyCrafter.Probe.</summary>
internal static class GearWearersTests
{
    private const uint Crp = 8, Min = 16, Pld = 19, Whm = 24, Blm = 25;
    private static readonly Dictionary<uint, GearStats> Jobs = new()
    {
        [Crp] = GearStats.Crafting, [Min] = GearStats.Gathering, [Pld] = GearStats.Strength, [Whm] = GearStats.Mind, [Blm] = GearStats.Intelligence,
    };
    private static readonly ulong All = Jobs.Keys.Aggregate(0UL, (mask, job) => mask | GearWearers.Bit(job));

    private static bool For(ulong wearers, params uint[] jobs) => wearers == jobs.Aggregate(0UL, (mask, job) => mask | GearWearers.Bit(job));

    public static readonly List<(string Name, Func<bool> Check)> Tests = new()
    {
        ("an all-classes ring with mind is for the healer, not for everyone who can equip it", () =>
            For(GearWearers.Of(All, true, GearStats.Mind, Jobs), Whm)),
        ("low-level cloth with intelligence and mind is for both", () =>
            For(GearWearers.Of(All, true, GearStats.Mind | GearStats.Intelligence, Jobs), Whm, Blm)),
        ("a job stat does not open gear the job cannot equip", () =>
            For(GearWearers.Of(GearWearers.Bit(Pld), false, GearStats.Strength | GearStats.Mind, Jobs), Pld)),
        ("crafting and gathering gear goes to the hand and the land", () =>
            For(GearWearers.Of(All, true, GearStats.Crafting, Jobs), Crp) && For(GearWearers.Of(All, true, GearStats.Gathering, Jobs), Min)),
        ("no job stat: glamour when every class can equip it, else for whoever can", () =>
            For(GearWearers.Of(All, true, GearStats.None, Jobs), GearWearers.Glamour)
            && For(GearWearers.Of(GearWearers.Bit(Whm) | GearWearers.Bit(Blm), false, GearStats.None, Jobs), Whm, Blm)),
        ("the job menu fits the group: no crafters for weapons, no healers for tools, nobody for food", () =>
            GearWearers.Offers(ItemGroup.Weapons, Whm) && !GearWearers.Offers(ItemGroup.Weapons, Crp)
            && GearWearers.Offers(ItemGroup.Tools, Crp) && !GearWearers.Offers(ItemGroup.Tools, Whm)
            && GearWearers.Offers(ItemGroup.Armor, GearWearers.Glamour) && !GearWearers.Offers(ItemGroup.Weapons, GearWearers.Glamour)
            && GearWearers.RolesFor(ItemGroup.Food).Count == 0),
    };
}
