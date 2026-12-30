using LazyCrafter.Core;

namespace LazyCrafter.Harness;

/// <summary>The catalog's item type buttons. Whether the table covers the real recipes is checked by LazyCrafter.Probe.</summary>
internal static class ItemGroupsTests
{
    private const uint Meal = 46, Medicine = 44, Head = 34, Ring = 43, Unlisted = 9999;

    public static readonly List<(string Name, Func<bool> Check)> Tests = new()
    {
        ("every group but Any lists types, and each type maps back to its group", () =>
            Enum.GetValues<ItemGroup>().All(g => ItemGroups.TypesOf(g).Count > 0 == (g != ItemGroup.Any)
                && ItemGroups.TypesOf(g).All(t => ItemGroups.Of(t) == g))),
        ("a type the table does not know lands in Other, never nowhere", () =>
            ItemGroups.Of(Unlisted) == ItemGroup.Other && ItemGroups.Matches(Unlisted, ItemGroup.Other, 0) && ItemGroups.Matches(Unlisted, ItemGroup.Any, 0)),
        ("a group passes its own types only", () =>
            ItemGroups.Matches(Meal, ItemGroup.Food, 0) && !ItemGroups.Matches(Medicine, ItemGroup.Food, 0)
            && ItemGroups.Matches(Head, ItemGroup.Armor, 0) && !ItemGroups.Matches(Ring, ItemGroup.Armor, 0)),
        ("one exact type narrows the group", () =>
            ItemGroups.Matches(Head, ItemGroup.Armor, Head) && !ItemGroups.Matches(35, ItemGroup.Armor, Head)),
    };
}
