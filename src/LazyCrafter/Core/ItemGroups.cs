namespace LazyCrafter.Core;

/// <summary>What a crafted item is, as the catalog's type buttons show it. The order is the order on screen.</summary>
public enum ItemGroup { Any, Food, Medicine, Weapons, Armor, Accessories, Tools, Materials, Housing, Other }

/// <summary>
/// Sorts the game's own item types (<c>ItemUICategory</c> row ids, the type line of an item tooltip) into the
/// catalog's groups. Ids checked against the results of all 13,892 recipes on 2026-12-30. A type that is not listed
/// here, such as one a later patch adds, counts as <see cref="ItemGroup.Other"/>, so no recipe can drop out of every group.
/// </summary>
public static class ItemGroups
{
    /// <summary>Types per group, in the order the game sorts them. Only types some recipe makes, so no menu entry is empty.</summary>
    private static readonly Dictionary<ItemGroup, uint[]> Types = new()
    {
        [ItemGroup.Food] = [46],
        [ItemGroup.Medicine] = [44],
        [ItemGroup.Weapons] = [2, 3, 87, 106, 5, 108, 1, 96, 84, 110, 4, 88, 107, 6, 7, 10, 97, 111, 8, 9, 98, 89, 109],
        [ItemGroup.Armor] = [11, 34, 35, 37, 36, 38],
        [ItemGroup.Accessories] = [41, 40, 42, 43],
        [ItemGroup.Tools] = [12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33],
        [ItemGroup.Materials] = [45, 48, 49, 50, 51, 52, 54, 55, 56, 60],
        [ItemGroup.Housing] = [65, 66, 67, 68, 69, 70, 71, 72, 73, 74, 75, 76, 57, 77, 78, 79, 80, 82],
        [ItemGroup.Other] = [61, 85, 81, 63, 94],
    };

    private static readonly Dictionary<uint, ItemGroup> ByType =
        Types.SelectMany(g => g.Value.Select(type => (type, g.Key))).ToDictionary(x => x.type, x => x.Key);

    public static ItemGroup Of(uint itemType) => ByType.GetValueOrDefault(itemType, ItemGroup.Other);

    /// <summary>The listed types of a group; empty for <see cref="ItemGroup.Any"/>.</summary>
    public static IReadOnlyList<uint> TypesOf(ItemGroup group) => Types.TryGetValue(group, out var types) ? types : [];

    /// <summary>Whether an item type passes the filter: one exact type when set, else the group, else everything.</summary>
    public static bool Matches(uint itemType, ItemGroup group, uint onlyType) =>
        onlyType != 0 ? itemType == onlyType : group == ItemGroup.Any || Of(itemType) == group;
}
