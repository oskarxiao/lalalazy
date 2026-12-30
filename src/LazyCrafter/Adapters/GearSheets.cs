using LazyCrafter.Core;
using Lumina;
using Lumina.Excel.Sheets;

namespace LazyCrafter.Adapters;

/// <summary>Reads who each piece of gear is for from the game sheets; the rule itself is <see cref="GearWearers"/>.</summary>
internal static class GearSheets
{
    /// <summary><c>ClassJobCategory</c> row "All Classes".</summary>
    private const uint AllClasses = 1;

    // The sheet definitions have no name for the beastmaster column yet. Looked up by name, because a rename in a Dalamud
    // update would otherwise fail the whole game data load; without the column only beastmaster gear is missing.
    private static readonly System.Reflection.PropertyInfo? Beastmaster =
        typeof(ClassJobCategory).GetProperty("BST") ?? typeof(ClassJobCategory).GetProperty("Unknown0");

    /// <summary>itemId -&gt; bit per job, for every item with a class restriction or an equip slot.</summary>
    public static Dictionary<uint, ulong> LoadWearers(GameData data)
    {
        var jobStats = data.GetExcelSheet<ClassJob>()!.Where(j => j.RowId is > 0 and < 64)
            .ToDictionary(j => j.RowId, j => j.RowId switch
            {
                >= 8 and <= 15 => GearStats.Crafting,
                >= 16 and <= 18 => GearStats.Gathering,
                _ => Stat(j.PrimaryStat),
            });
        var categories = data.GetExcelSheet<ClassJobCategory>()!.ToDictionary(c => c.RowId, Jobs);
        var wearers = new Dictionary<uint, ulong>();
        foreach (var item in data.GetExcelSheet<Item>()!)
        {
            var category = item.ClassJobCategory.RowId;
            if (category == 0 || !categories.TryGetValue(category, out var jobs)) continue;
            var stats = GearStats.None;
            for (var i = 0; i < item.BaseParam.Count && i < item.BaseParamValue.Count; i++)
                if (item.BaseParamValue[i] != 0) stats |= Stat(item.BaseParam[i].RowId);
            wearers[item.RowId] = GearWearers.Of(jobs, category == AllClasses, stats, jobStats);
        }
        return wearers;
    }

    /// <summary><c>BaseParam</c> row id to job stat; vitality is on everyone's gear and says nothing.</summary>
    private static GearStats Stat(uint baseParam) => baseParam switch
    {
        1 => GearStats.Strength,
        2 => GearStats.Dexterity,
        4 => GearStats.Intelligence,
        5 => GearStats.Mind,
        10 or 72 or 73 => GearStats.Gathering,
        11 or 70 or 71 => GearStats.Crafting,
        _ => GearStats.None,
    };

    private static ulong Jobs(ClassJobCategory c)
    {
        // In ClassJob row order, starting at 1.
        ReadOnlySpan<bool> flags =
        [
            c.GLA, c.PGL, c.MRD, c.LNC, c.ARC, c.CNJ, c.THM, c.CRP, c.BSM, c.ARM, c.GSM, c.LTW, c.WVR, c.ALC, c.CUL, c.MIN, c.BTN, c.FSH,
            c.PLD, c.MNK, c.WAR, c.DRG, c.BRD, c.WHM, c.BLM, c.ACN, c.SMN, c.SCH, c.ROG, c.NIN, c.MCH, c.DRK, c.AST, c.SAM, c.RDM, c.BLU,
            c.GNB, c.DNC, c.RPR, c.SGE, c.VPR, c.PCT, Beastmaster?.GetValue(c) is true,
        ];
        ulong jobs = 0;
        for (var i = 0; i < flags.Length; i++)
            if (flags[i]) jobs |= GearWearers.Bit((uint)i + 1);
        return jobs;
    }
}
