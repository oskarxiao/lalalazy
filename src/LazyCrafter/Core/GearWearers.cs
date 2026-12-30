namespace LazyCrafter.Core;

/// <summary>The stats that tell whose gear a piece is. Gathering covers Gathering/Perception/GP, Crafting covers Craftsmanship/Control/CP.</summary>
[Flags]
public enum GearStats { None = 0, Strength = 1, Dexterity = 2, Intelligence = 4, Mind = 8, Gathering = 16, Crafting = 32 }

/// <summary>
/// Which jobs a piece of gear is for, as a bit per <c>ClassJob</c> row id. "Can equip" alone is not an answer: most gear
/// below level 60 and all glamour clothing can be equipped by every class, so a healer would be offered strength rings.
/// A piece is for a job when the job can equip it and the piece carries the job's own stat. Gear every class can equip
/// and that carries none of these stats is <see cref="Glamour"/>.
/// </summary>
public static class GearWearers
{
    /// <summary>Stands for "any class, no job stat" where a job id is expected (row 0 of <c>ClassJob</c> is no job).</summary>
    public const uint Glamour = 0;

    public sealed record Role(string Name, IReadOnlyList<uint> Jobs);

    private static readonly Role[] Combat =
    [
        new("Tank", [19, 21, 32, 37]),
        new("Healer", [24, 28, 33, 40]),
        new("Melee", [20, 22, 30, 34, 39, 41]),
        new("Ranged", [23, 31, 38]),
        new("Caster", [25, 27, 35, 42]),
    ];

    // Blue mage and beastmaster have no craftable weapon, but share armor with the casters and the strikers.
    private static readonly Role Limited = new("Limited", [36, 43]);

    private static readonly Role[] HandAndLand =
    [
        new("Crafter", [8, 9, 10, 11, 12, 13, 14, 15]),
        new("Gatherer", [16, 17, 18]),
    ];

    private static readonly Role[] Everyone = [.. Combat, Limited, .. HandAndLand];

    /// <summary>The jobs to choose from for a group of items; empty when the group is not gear.</summary>
    public static IReadOnlyList<Role> RolesFor(ItemGroup group) => group switch
    {
        ItemGroup.Weapons => Combat,
        ItemGroup.Armor or ItemGroup.Accessories => Everyone,
        ItemGroup.Tools => HandAndLand,
        _ => [],
    };

    /// <summary>Whether <paramref name="job"/> (or <see cref="Glamour"/>) is a choice for this group.</summary>
    public static bool Offers(ItemGroup group, uint job) =>
        job == Glamour ? group is ItemGroup.Armor or ItemGroup.Accessories : RolesFor(group).Any(r => r.Jobs.Contains(job));

    /// <param name="equippableBy">Bit per job that can equip the piece.</param>
    /// <param name="everyClass">The piece is open to every class ("All Classes").</param>
    /// <param name="stats">The job stats on the piece.</param>
    /// <param name="jobStats">Each job's own stat.</param>
    public static ulong Of(ulong equippableBy, bool everyClass, GearStats stats, IReadOnlyDictionary<uint, GearStats> jobStats)
    {
        if (stats == GearStats.None)
            return everyClass ? Bit(Glamour) : equippableBy & ~Bit(Glamour);
        ulong wearers = 0;
        foreach (var (job, own) in jobStats)
            if ((equippableBy & Bit(job)) != 0 && (own & stats) != 0)
                wearers |= Bit(job);
        return wearers;
    }

    public static bool Includes(ulong wearers, uint job) => (wearers & Bit(job)) != 0;

    public static ulong Bit(uint job) => 1UL << (int)job;
}
