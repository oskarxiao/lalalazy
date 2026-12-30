using System.Numerics;
using Dalamud.Bindings.ImGui;
using LalaUiKit;
using LazyCrafter.Catalog;
using LazyCrafter.Core;
using LazyCrafter.Core.Model;

namespace LazyCrafter.UI;

/// <summary>Virtualized, worker-sorted catalog table with recipe selection and the existing context actions.</summary>
public sealed class CatalogTable
{
    private readonly Plugin _plugin;

    /// <summary>The table width and column count each view's item column was last fitted to.</summary>
    private readonly Dictionary<CatalogTab, (float Width, int Shown)> _fitted = new();
    private const float MinItemWidth = 120;

    /// <summary>The item type filter the table last showed; another one starts at the top of its list.</summary>
    private (ItemGroup Group, uint ItemType, uint? Wearer) _shownType;

    // Header text, sort key, kind of column and the sample text that sizes it. Priority 0 is always shown; higher
    // numbers are dropped first when the card is too narrow, so no column is ever cut in half.
    private enum Col
    {
        Item,
        Lvl,
        ItemLvl,
        MarginCash,
        MarginMarket,
        PerDay,
        Vel,
        Sat,
        Scrip,
        Desynth,
        Extra,
    }

    private sealed record ColumnSpec(Col Id, string Header, SortKey Key, string Sample, int Priority, ImGuiTableColumnFlags Extra = 0)
    {
        /// <summary>Numeric columns draw right-aligned values, so their header is right-aligned too.</summary>
        public bool Right => Id is not Col.Item;
    }

    private static readonly ColumnSpec[] Columns =
    [
        new(Col.Item, "Item", SortKey.Name, "", 0),
        new(Col.Lvl, "Lvl", SortKey.Level, "100", 2),
        new(Col.ItemLvl, "iLvl", SortKey.ItemLevel, "888", 2, ImGuiTableColumnFlags.PreferSortDescending),
        new(Col.MarginCash, "Margin", SortKey.MarginCash, "<-888,888", 2),
        new(Col.MarginMarket, "Mkt margin", SortKey.MarginMarket, "<-888,888", 6),
        new(Col.PerDay, "/day", SortKey.PerDay, "8,888,888", 1, ImGuiTableColumnFlags.PreferSortDescending),
        new(Col.Vel, "Vel", SortKey.Velocity, "8,888", 7),
        new(Col.Sat, "Sat", SortKey.Saturation, "18.8", 8),
        new(Col.Scrip, "Scrip", SortKey.Scrip, "888", 10),
        new(Col.Desynth, "Desynth", SortKey.Desynth, "~88,888", 9),
    ];

    public CatalogTable(Plugin plugin) => _plugin = plugin;

    private static float RowHeight => ImGui.GetTextLineHeight() + (3 * Theme.Unit);

    /// <summary>
    ///     Draws visible rows and returns any sort change requested through the column headers. A cardHeight above 0 makes
    ///     the card exactly that tall (the table scrolls inside it); 0 sizes it to its rows, with a cap.
    /// </summary>
    public (SortKey Sort, bool Descending) Draw(CatalogView view, CatalogSnapshot snap, CatalogTab tab, ref uint selected, SortKey sort, bool descending, float cardHeight)
    {
        var rows = view.Rows;
        var selectedRecipe = selected;
        var extra = tab switch { CatalogTab.LogCompletion => "Cost", CatalogTab.Undersupplied => "Stock", _ => null };
        var minHeight = cardHeight > 0 ? cardHeight : rows.Count == 0 ? 240 : 0;
        CrafterChrome.Card("catalog_table", () =>
        {
            if (view.Generation != snap.Generation && rows.Count == 0)
            {
                if (snap.Generation == 0)
                    CrafterChrome.EmptyState("Computing the catalog", "The first catalog computation has not published rows yet.");
                else
                    CrafterChrome.EmptyState("Applying filters", "Applying the new filters to the current catalog.");
                return;
            }
            // The scan covers thousands of items; until it is through, an empty list means "not yet", not "nothing".
            if (rows.Count == 0 && tab == CatalogTab.Undersupplied && _plugin.Catalog.Scan is { } scan)
            {
                if (scan.Failed)
                    CrafterChrome.EmptyState("The market did not answer", $"{scan.Done:N0} of {scan.Total:N0} items checked. Universalis is asked again within a minute.");
                else
                    CrafterChrome.EmptyState("Checking the market", $"{scan.Done:N0} of {scan.Total:N0} items checked. Matches appear here as they are found.");
                return;
            }
            if (rows.Count == 0)
            {
                CrafterChrome.EmptyState("No recipes match", "No recipes match this search and filter set. Clear the search or a filter, or enable Above level.");
                return;
            }

            var cardTop = ImGui.GetCursorScreenPos().Y - CrafterChrome.CardPadding;
            // The number of recipes stands in the view row above; only an unfinished market scan needs words here.
            if (tab == CatalogTab.Undersupplied && _plugin.Catalog.Scan is { } running)
            {
                var caption = $"{rows.Count:N0} recipes so far · {running.Done:N0} of {running.Total:N0} items checked{(running.Failed ? " · the market did not answer, retrying within a minute" : "")}";
                var captionPos = ImGui.GetCursorScreenPos();
                var captionWidth = CrafterChrome.Avail();
                CrafterChrome.DrawFitted(ImGui.GetWindowDrawList(), captionPos, caption, captionWidth, Theme.TextSecondary, Theme.SecondaryScale);
                CrafterChrome.Advance(captionPos, captionWidth, CrafterChrome.LineHeight(Theme.SecondaryScale), 2 * Theme.Unit);
            }

            var tableWidth = CrafterChrome.Avail();
            var specs = BuildSpecs(tab, extra);
            var visible = VisibleColumns(rows, tab, extra, sort, tableWidth);

            var rowsHeight = (rows.Count * RowHeight) + RowHeight + (2 * Theme.Unit);
            float height;
            if (cardHeight > 0)
                height = MathF.Max(120, cardTop + cardHeight - CrafterChrome.CardPadding - ImGui.GetCursorScreenPos().Y);
            else
                height = MathF.Min(rowsHeight, 440);

            // Every column has its own fixed width, so dragging a divider changes that one column and moves the rest. With a
            // stretching item column on the left, ImGui takes the difference out of the next column on the right instead.
            // Saved column settings go by table id and column index: change the id when the column set changes. Built-in header
            // behaviour: sorting, resizing, reordering and the right-click menu that shows and hides columns.
            var flags = ImGuiTableFlags.Sortable | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY
                      | ImGuiTableFlags.Resizable | ImGuiTableFlags.Reorderable | ImGuiTableFlags.Hideable
                      | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit;
            // Resizable columns draw a divider between every column; keep those quieter than the row rules.
            ImGui.PushStyleColor(ImGuiCol.TableBorderLight, Theme.SurfaceBorder with { W = 0.4f });
            if (!ImGui.BeginTable($"##crafter_catalog_v4_{tab}", specs.Count, flags, new Vector2(tableWidth, height)))
            {
                ImGui.PopStyleColor();
                return;
            }

            var type = (view.Request.Group, view.Request.ItemType, view.Request.Wearer);
            if (_shownType != type)
            {
                _shownType = type;
                ImGui.SetScrollY(0);
            }
            ImGui.TableSetupScrollFreeze(1, 1);
            for (var i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                var effectiveFlags = spec.Extra | ImGuiTableColumnFlags.WidthFixed;
                if (spec.Id == Col.Item)
                    effectiveFlags |= ImGuiTableColumnFlags.NoHide;
                if (spec.Key == sort)
                    effectiveFlags = (effectiveFlags & ~ImGuiTableColumnFlags.PreferSortDescending) | (descending ? ImGuiTableColumnFlags.PreferSortDescending : ImGuiTableColumnFlags.PreferSortAscending)
                                      | ImGuiTableColumnFlags.DefaultSort;
                // Columns that do not fit beside the item name start hidden; the column menu shows them again.
                if (!visible[i])
                    effectiveFlags |= ImGuiTableColumnFlags.DefaultHide;
                ImGui.TableSetupColumn(spec.Header, effectiveFlags, spec.Id == Col.Item ? MinItemWidth : ColumnWidth(spec), (uint)spec.Key + 1);
            }
            FitItemColumn(tab, tableWidth);

            // Built-in header cells (sort clicks, drag to resize or reorder, right-click column menu); the label and the
            // sort arrow are drawn over them so numeric columns line up with their right-aligned values.
            ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
            for (var i = 0; i < specs.Count; i++)
            {
                if (!ImGui.TableSetColumnIndex(i))
                    continue;
                var spec = specs[i];
                CrafterChrome.NativeHeaderCell(i, spec.Header, spec.Right, spec.Key == sort ? (descending ? -1 : 1) : 0);
            }

            var sortSpecs = ImGui.TableGetSortSpecs();
            if (!sortSpecs.IsNull && sortSpecs.SpecsDirty && sortSpecs.SpecsCount > 0)
            {
                var sortSpec = sortSpecs.Specs;
                sort = (SortKey)(sortSpec.ColumnUserID - 1);
                descending = sortSpec.SortDirection == ImGuiSortDirection.Descending;
                sortSpecs.SpecsDirty = false;
            }

            var clipper = ImGui.ImGuiListClipper();
            clipper.Begin(rows.Count, RowHeight);
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    var row = rows[i];
                    ImGui.TableNextRow();
                    ImGui.PushID((int)row.RecipeId);
                    DrawRow(row, view, tab, ref selectedRecipe);
                    ImGui.PopID();
                }
            }
            clipper.End();
            clipper.Destroy();
            var fade = ImGui.GetScrollMaxY() > 0 && ImGui.GetScrollY() < ImGui.GetScrollMaxY() - 1;
            var fadeMin = ImGui.GetWindowPos();
            var fadeMax = fadeMin + ImGui.GetWindowSize() - new Vector2(ImGui.GetScrollMaxY() > 0 ? 2 * Theme.Unit + 2 : 0,
                ImGui.GetScrollMaxX() > 0 ? ImGui.GetStyle().ScrollbarSize : 0);   // the fade stays off both scrollbars
            var table = ImGuiP.GetCurrentTable();
            ImGui.EndTable();
            EndAtLastColumn(table);
            ImGui.PopStyleColor();
            if (fade)
                CrafterChrome.FadeBottom(ImGui.GetForegroundDrawList(), fadeMin, fadeMax, Theme.Pack(Theme.Surface));
        }, minHeight: minHeight);
        selected = selectedRecipe;
        return (sort, descending);
    }

    private static List<ColumnSpec> BuildSpecs(CatalogTab tab, string? extra)
    {
        // Best sellers has its own stock column, counted in units; the listing-based one beside it would contradict it.
        var list = Columns.Where(c => c.Id != Col.Sat || tab != CatalogTab.Undersupplied).ToList();
        if (extra is not null)
        {
            var key = tab == CatalogTab.LogCompletion ? SortKey.CashCost : SortKey.StockDays;
            // The view's own column sits next to the item and is the last one dropped.
            list.Insert(1, new ColumnSpec(Col.Extra, extra, key, extra == "Stock" ? "88.8 d" : "88,888", 1));
        }
        return list;
    }

    // ImGui adds the cell padding (2 x 8 px) to a fixed column's content width; ColumnWidth is the content only.
    private const float CellPad = 4 * Theme.Unit;

    /// <summary>
    /// Kept free right of the last column: the vertical scrollbar, which would otherwise cover the column when it
    /// appears, and one cell padding. ImGui cuts the outer padding of the last column, so without it the numbers touch
    /// the scrollbar, the closing divider is missing, and the table looks cut off.
    /// </summary>
    private static float RightMargin => ImGui.GetStyle().ScrollbarSize + CellPad;

    private static float ColumnWidth(ColumnSpec spec)
        => MathF.Max(CrafterChrome.TextWidth(spec.Header) + CrafterChrome.SortArrowReserve, CrafterChrome.TextWidth(spec.Sample));

    /// <summary>Columns that fit beside a readable item name, by priority; the sorted column always stays.</summary>
    private static bool[] VisibleColumns(IReadOnlyList<CatalogRow> rows, CatalogTab tab, string? extra, SortKey sort, float tableWidth)
    {
        var specs = BuildSpecs(tab, extra);
        var visible = new bool[specs.Count];
        var longest = 0f;
        for (var i = 0; i < Math.Min(rows.Count, 150); i++)
            longest = MathF.Max(longest, CrafterChrome.TextWidth(rows[i].Name));
        var itemWidth = Math.Clamp(longest + (4 * Theme.Unit), 160, 260);
        var budget = tableWidth - RightMargin - itemWidth;
        visible[0] = true;
        // Always-visible set: the item, the extra column of this view and the column the table is sorted by.
        for (var i = 1; i < specs.Count; i++)
            if (specs[i].Key == sort || specs[i].Id == Col.Extra)
            {
                visible[i] = true;
                budget -= ColumnWidth(specs[i]) + CellPad;
            }
        foreach (var index in Enumerable.Range(1, specs.Count - 1).Where(i => !visible[i]).OrderBy(i => specs[i].Priority))
        {
            var spec = specs[index];
            var cost = ColumnWidth(spec) + CellPad;
            if (budget - cost < 0)
                continue;
            visible[index] = true;
            budget -= cost;
        }
        return visible;
    }

    /// <summary>
    /// Give the item column the width the others leave free: when the view first opens, when the window changes size and
    /// when a column is shown or hidden. Never in between, so a dragged divider stays where it was put.
    /// </summary>
    private unsafe void FitItemColumn(CatalogTab tab, float tableWidth)
    {
        var table = ImGuiP.GetCurrentTable();
        var given = table.ColumnsGivenWidth;   // the previous frame's layout, padding included; 0 before the first one
        var now = (tableWidth, (int)table.ColumnsEnabledCount);
        if (given <= 0 || (_fitted.TryGetValue(tab, out var last) && last == now))
            return;
        _fitted[tab] = now;
        var free = tableWidth - RightMargin - given;
        ImGuiP.TableSetColumnWidth(0, MathF.Max(MinItemWidth, table.Columns.Data->WidthGiven + free));
    }

    /// <summary>
    /// ImGui paints row backgrounds and rules across the whole table, also right of the last column, which reads as one
    /// more, empty column. Paint that strip over, so the table visibly ends at its last divider.
    /// </summary>
    private static unsafe void EndAtLastColumn(ImGuiTablePtr table)
    {
        if (table.RightMostEnabledColumn < 0)
            return;
        var window = table.InnerWindow;
        var min = new Vector2(table.Columns.Data[table.RightMostEnabledColumn].MaxX + 1, window.InnerRect.Min.Y);
        var max = window.InnerRect.Max;   // without the scrollbars
        if (min.X >= max.X)
            return;
        // The table's own list, after its content: above the rows, below popups such as the column menu.
        window.DrawList.PushClipRect(min, max, false);
        window.DrawList.AddRectFilled(min, max, Theme.Pack(Theme.Surface with { W = 1 }));
        window.DrawList.PopClipRect();
    }

    private void DrawRow(CatalogRow row, CatalogView view, CatalogTab tab, ref uint selected)
    {
        var estimate = view.Est(row);
        var isSelected = selected == row.RecipeId;

        bool Next(Col col)
        {
            // Must match BuildSpecs: the extra column only exists in the views that have one, Sat everywhere but Best sellers.
            if (col == Col.Extra && tab is not (CatalogTab.LogCompletion or CatalogTab.Undersupplied))
                return false;
            if (col == Col.Sat && tab == CatalogTab.Undersupplied)
                return false;
            return ImGui.TableNextColumn();
        }

        ImGui.TableNextColumn();
        if (row.AboveLevel)
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextSecondary);
        // The HQ mark only says something where the rows are mixed.
        var suffix = (view.SharedResults.Contains(row.ResultItemId) ? $" ({row.Job})" : "") + (view.BetterHq.Contains(row.RecipeId) ? " [HQ]" : "");
        var label = CrafterChrome.Fit(row.Name, ImGui.GetContentRegionAvail().X - 4 - (suffix.Length > 0 ? CrafterChrome.TextWidth(suffix) : 0)) + suffix;
        if (ImGui.Selectable(label + "##select", isSelected, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap))
            selected = row.RecipeId;
        if (row.AboveLevel)
            ImGui.PopStyleColor();
        if (ImGui.IsItemHovered())
        {
            var tooltip = $"{row.Name} · {row.Job} {row.Level} recipe";
            if (row.HasItemLevel)
                tooltip += $"\nItem level {row.ItemLevel}" + (row.IsGear ? $" · equip level {row.EquipLevel}" : "");
            if (view.BetterHq.Contains(row.RecipeId))
                tooltip += "\nHQ earns more than NQ; the numbers are for HQ";
            if (!row.Marketable)
                tooltip += "\nUntradeable";
            if (row.AboveLevel)
                tooltip += $"\nNeeds {row.Job} {row.Level} (current: {row.JobLevel})";
            if (estimate is { IgnoredListing: { } listed })
                tooltip += $"\nThe cheapest listing asks {Fmt.Gil(listed)} gil, far above what it sells for; margins use the average sale price";
            if (estimate is { CostComplete: false })
                tooltip += "\nSome materials are unpriced; costs are a lower bound";
            if (row.MissingSummary.Length > 0)
                tooltip += "\nMissing: " + row.MissingSummary;
            ImGui.SetTooltip(tooltip + "\nRight-click for cart actions");
        }
        if (ImGui.BeginPopupContextItem("##recipe_context"))
        {
            if (ImGui.MenuItem("Add 1 to cart"))
                _plugin.Catalog.AddToCart(row.RecipeId, 1);
            if (row.HowMany > 0 && ImGui.MenuItem($"Add all craftable ({row.HowMany}) to cart"))
                _plugin.Catalog.AddToCart(row.RecipeId, Math.Max(1, row.HowMany / row.ResultAmount));
            if (ImGui.MenuItem("Copy name"))
                ImGui.SetClipboardText(row.Name);
            ImGui.EndPopup();
        }

        if (Next(Col.Extra))
        {
            switch (tab)
            {
                case CatalogTab.LogCompletion:
                    if (estimate is { CostComplete: true })
                        RightNumber(estimate.CashCost, Theme.TextPrimary);
                    else if (estimate is not null)
                    {
                        RightNumber(estimate.CashCost, Theme.TextSecondary, ">");
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip("Some materials are unpriced; lower bound.");
                    }
                    else
                    {
                        RightText("-", Theme.TextSecondary);
                    }
                    break;
                default:
                    if (view.Undersupplied is { } items && items.TryGetValue(row.ResultItemId, out var item))
                    {
                        RightText($"{item.SaturationDays:0.#} d");
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip($"The market has stock for {item.SaturationDays:0.#} days at {item.Velocity:0.#} sold per day ({item.Listings} listings).");
                    }
                    else
                        RightText("-", Theme.TextSecondary);
                    break;
            }
        }
        if (Next(Col.Lvl))
            RightText(row.Level.ToString());
        if (Next(Col.ItemLvl))
            RightText(row.HasItemLevel ? row.ItemLevel.ToString() : "-", row.HasItemLevel ? Theme.TextPrimary : Theme.TextSecondary);
        if (Next(Col.MarginCash))
            Gil(estimate?.MarginCash, estimate);
        if (Next(Col.MarginMarket))
            Gil(estimate?.MarginMarket, estimate);
        if (Next(Col.PerDay))
        {
            if (estimate is { RevenueKnown: true })
                RightNumber((long)Math.Round(estimate.PerDay), estimate.PerDay > 0 ? Theme.TextPrimary : Theme.TextSecondary);
            else
                RightText("-", Theme.TextSecondary);
        }
        if (Next(Col.Vel))
        {
            var velocity = tab == CatalogTab.Undersupplied && view.Undersupplied is { } undersupplied && undersupplied.TryGetValue(row.ResultItemId, out var under)
                ? under.Velocity
                : estimate?.Velocity;
            if (velocity is { } value && estimate is not null)
                            {
                if (value >= 100)
                    RightNumber((long)Math.Round(value), Theme.TextPrimary);
                else
                    RightText(value.ToString("0.#"));
            }
            else
                RightText("-", Theme.TextSecondary);
        }
        if (Next(Col.Sat))
        {
            if (estimate is { Velocity: > 0 })
                RightText(double.IsInfinity(estimate.SaturationDays) ? "inf" : estimate.SaturationDays.ToString("0.#"), estimate.SaturationDays > 7 ? Theme.StateAmber : Theme.TextPrimary);
            else
                RightText("-", Theme.TextSecondary);
        }
        if (Next(Col.Scrip))
            RightText(row.Scrip > 0 ? row.Scrip.ToString() : "-", Theme.TextSecondary);
        if (Next(Col.Desynth))
        {
            if (row.Desynth is { } desynth && desynth > 0)
            {
                RightNumber((long)desynth, Theme.TextPrimary, "~");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Estimated desynth value: sum of drop chance multiplied by market price.");
            }
            else
            {
                RightText("-", Theme.TextSecondary);
            }
        }
    }

    private static void Gil(long? value, ProfitEstimate? estimate)
    {
        if (value is null)
        {
            RightText("-", Theme.TextSecondary);
            return;
        }
        var color = value < 0 ? Theme.StateRed : Theme.TextPrimary;
        RightNumber(value.Value, color, estimate is { CostComplete: false } ? "<" : "");
    }

    /// <summary>
    /// A number that is never cut: too long for its column it is shortened ("1.2M", the full number on hover). A cell
    /// clipped at its edge would lose the last digits and read as a much smaller number.
    /// </summary>
    private static void RightNumber(long value, Vector4 color, string prefix = "")
    {
        var full = prefix + Fmt.Gil(value);
        var fits = ImGui.CalcTextSize(full).X <= ImGui.GetContentRegionAvail().X;
        RightText(fits ? full : prefix + Fmt.Short(value), color);
        if (!fits && ImGui.IsItemHovered())
            ImGui.SetTooltip(full);
    }

    private static void RightText(string text) => RightText(text, Theme.TextPrimary);

    private static void RightText(string text, Vector4 color)
    {
        var width = ImGui.CalcTextSize(text).X;
        var available = ImGui.GetContentRegionAvail().X;
        if (available > width)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + available - width);
        else if (width > available + 0.5f)
            text = "..";   // no room even for the short form
        ImGui.TextColored(color, text);
    }
}

/// <summary>Shared formatting for LazyCrafter UI files.</summary>
public static class Fmt
{
    public static string Gil(long value) => value.ToString("N0");

    /// <summary>Three digits or so: 950, 9.5K, 95K, 1.2M, 120M.</summary>
    public static string Short(long value)
    {
        var size = Math.Abs((double)value);
        var (unit, suffix) = size >= 999_500_000 ? (1e9, "B") : size >= 999_500 ? (1e6, "M") : size >= 1_000 ? (1e3, "K") : (1d, "");
        return (value / unit).ToString(unit > 1 && size / unit < 9.95 ? "0.#" : "0") + suffix;
    }

    public static string SourceName(SourceKind kind) => kind switch
    {
        SourceKind.OnHand => "on hand",
        SourceKind.SubCraft => "craft",
        SourceKind.GilVendor => "vendor",
        SourceKind.SpecialShop => "special shop",
        SourceKind.RegularNode => "gather",
        SourceKind.TimedNode => "timed node",
        SourceKind.Fish => "fish",
        SourceKind.Venture => "venture",
        SourceKind.Market => "market",
        SourceKind.Drop => "drop",
        _ => "unknown",
    };
}
