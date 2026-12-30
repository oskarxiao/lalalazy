// The catalog's item type row: group buttons, then who wears it (gear) and the finer type of the picked group.
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LalaUiKit;
using LazyCrafter.Adapters;
using LazyCrafter.Core;

namespace LazyCrafter.UI;

/// <summary>
/// One click on a group lists every recipe of it. The menus sit on the same row, so picking a group never moves the
/// table. The job is kept when the group changes: pick WHM once, then go through Weapons, Armor and Accessories.
/// </summary>
internal sealed class ItemTypeFilter
{
    private const float Gap = 2 * Theme.Unit;
    private const float ButtonGap = Theme.Unit;
    private const float WideMenu = 210;
    private const float NarrowMenu = 160;

    private uint? _wearer;

    public ItemGroup Group { get; private set; } = ItemGroup.Any;
    /// <summary>One exact type (<c>ItemUICategory</c>) of the group, 0 for all of them.</summary>
    public uint ItemType { get; private set; }
    /// <summary>The picked job, <see cref="GearWearers.Glamour"/>, or null; null too while the group does not offer the picked one.</summary>
    public uint? Wearer => _wearer is { } job && GearWearers.Offers(Group, job) ? job : null;

    public void Select(ItemGroup group, uint itemType = 0)
    {
        if (Group != group || itemType != 0)
            ItemType = itemType;
        Group = group;
    }

    public void SelectWearer(uint? job) => _wearer = job;

    public void Draw(LuminaGameData? data)
    {
        var draw = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var width = CrafterChrome.Avail();
        var h = CrafterChrome.ControlHeight;
        var groups = Enum.GetValues<ItemGroup>();
        var widths = groups.Select(group => CrafterChrome.TextWidth(Label(group)) + (6 * Theme.Unit)).ToArray();
        var hasJobs = data is not null && GearWearers.RolesFor(Group).Count > 0;
        var hasTypes = data is not null && HasTypeMenu(Group);
        var menuWidth = hasJobs && hasTypes ? NarrowMenu : WideMenu;
        float x = 0;
        // The room for two menus is always counted, so the buttons do not turn into a menu when a group is picked.
        if (widths.Sum() + (groups.Length * ButtonGap) + Gap + (2 * NarrowMenu) + Gap > width)
        {
            var menus = (hasJobs ? 1 : 0) + (hasTypes ? 1 : 0);
            x = width - (menus * (menuWidth + Gap)) + Gap;
            var open = CrafterChrome.BeginCombo("##crafter_group", "Type · " + Label(Group), x - Gap);
            if (open)
                foreach (var group in groups)
                    if (ImGui.Selectable(Label(group), Group == group))
                        Select(group);
            CrafterChrome.EndCombo(open);
        }
        else
        {
            for (var i = 0; i < groups.Length; i++)
            {
                if (CrafterChrome.FlatButton(draw, "itemgroup_" + groups[i], Label(groups[i]), origin + new Vector2(x, 0), new Vector2(widths[i], h), Group == groups[i]))
                    Select(groups[i]);
                x += widths[i] + ButtonGap;
            }
            x += Gap;
        }
        if (hasJobs)
        {
            ImGui.SetCursorScreenPos(origin + new Vector2(x, 0));
            DrawJobMenu(data!, menuWidth);
            x += menuWidth + Gap;
        }
        if (hasTypes)
        {
            ImGui.SetCursorScreenPos(origin + new Vector2(x, 0));
            DrawTypeMenu(data!, menuWidth);
        }
        CrafterChrome.Advance(origin, width, h, 2 * Theme.Unit);
    }

    /// <summary>The types of weapons and tools are the jobs over again; the job menu covers them.</summary>
    private static bool HasTypeMenu(ItemGroup group) =>
        group is not (ItemGroup.Weapons or ItemGroup.Tools) && ItemGroups.TypesOf(group).Count > 1;

    /// <summary>Every job at once, a line per role.</summary>
    private void DrawJobMenu(LuminaGameData data, float width)
    {
        const float roleWidth = 76, jobWidth = 40;
        var preview = Wearer switch { null => "For any job", GearWearers.Glamour => "Glamour", { } job => "For " + data.JobAbbr(job) };
        var open = CrafterChrome.BeginCombo("##crafter_wearer", preview, width, ImGuiComboFlags.HeightLargest);
        if (open)
        {
            if (ImGui.Selectable("For any job", Wearer is null))
                _wearer = null;
            if (GearWearers.Offers(Group, GearWearers.Glamour) && ImGui.Selectable("Glamour · any class, no job stats", Wearer == GearWearers.Glamour))
                _wearer = GearWearers.Glamour;
            foreach (var role in GearWearers.RolesFor(Group))
            {
                var left = ImGui.GetCursorPosX();
                ImGui.TextColored(Theme.TextSecondary, role.Name);
                for (var i = 0; i < role.Jobs.Count; i++)
                {
                    ImGui.SameLine(left + roleWidth + (i * (jobWidth + Gap)));
                    if (ImGui.Selectable($"{data.JobAbbr(role.Jobs[i])}##wearer_{role.Jobs[i]}", Wearer == role.Jobs[i], ImGuiSelectableFlags.None, new Vector2(jobWidth, 0)))
                        _wearer = role.Jobs[i];
                }
            }
        }
        CrafterChrome.EndCombo(open);
    }

    /// <summary>The game's own, finer types of the group: Armor by slot, Housing by kind.</summary>
    private void DrawTypeMenu(LuminaGameData data, float width)
    {
        var all = $"All {Label(Group).ToLowerInvariant()}";
        var open = CrafterChrome.BeginCombo("##crafter_type", ItemType == 0 ? all : data.ItemTypeName(ItemType), width, ImGuiComboFlags.HeightLarge);
        if (open)
        {
            if (ImGui.Selectable(all, ItemType == 0))
                ItemType = 0;
            foreach (var type in ItemGroups.TypesOf(Group))
                if (ImGui.Selectable($"{data.ItemTypeName(type)}##type_{type}", ItemType == type))
                    ItemType = type;
        }
        CrafterChrome.EndCombo(open);
    }

    private static string Label(ItemGroup group) => group == ItemGroup.Any ? "All types" : group.ToString();
}
