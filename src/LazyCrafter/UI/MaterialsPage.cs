// The Materials page of the catalog: what the gathering jobs bring in and what it sells for; pick one, say how many more,
// add it to the same cart as the recipes.
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LalaUiKit;
using LazyCrafter.Catalog;
using LazyCrafter.Core;

namespace LazyCrafter.UI;

/// <summary>Search and filter over <see cref="CatalogService.MaterialRows"/>, a table, and a card to add the selected one.</summary>
internal sealed class MaterialsPage(Plugin plugin)
{
    private const float TrailingGap = CrafterChrome.Gap - 8f;

    private MaterialGroup _group = MaterialGroup.Any;
    private string _search = "";
    /// <summary>Dearest first: the page answers "what should I gather".</summary>
    private (MaterialSort Key, bool Descending) _sort = (MaterialSort.Price, true);
    private uint _selected;
    private int _quantity = 99;

    private IReadOnlyList<MaterialRow> _rows = [];
    private (IReadOnlyList<MaterialRow>? All, MaterialGroup Group, string Search, (MaterialSort, bool) Sort, bool Sellers, bool AboveLevel, int Prices) _shown;
    private bool _toTop;

    public int Count => _rows.Count;

    /// <summary>Only what sells well; see <see cref="GatherSales"/>.</summary>
    public bool BestSellers { get; set; }

    /// <summary>What the worker should keep numbers of while the page is open.</summary>
    public GatherScanRequest Scan =>
        new(plugin.Config.UndersuppliedMinVelocity, plugin.Config.UndersuppliedMaxStockDays, plugin.Config.ShowAboveLevel);

    public void Select(uint itemId) => _selected = itemId;

    /// <summary>What selling it brings; null without numbers, and for anything a vendor sells: that price says nothing about gathering.</summary>
    private GatherSale? Sale(MaterialRow row) =>
        GatherSales.Counts(row) ? GatherSales.Of(plugin.Prices.LatestQuote(row.ItemId), plugin.Config.RevenueBasis, plugin.Prices.BestTaxPct) : null;

    public void Draw(CatalogSnapshot snap)
    {
        DrawFilters();
        Refresh(snap);
        var width = CrafterChrome.Avail();
        if (width < 860)
        {
            DrawTable(0);
            DrawDetails(snap, 0);
            return;
        }
        // Same split as the recipe views: the table card fills the page and scrolls on its own, the card sits beside it.
        var origin = ImGui.GetCursorScreenPos();
        var height = MathF.Max(260, ImGui.GetContentRegionAvail().Y);
        var railWidth = Math.Clamp(width * 0.28f, 300, 360);
        var mainWidth = width - CrafterChrome.Gap - railWidth;
        CrafterChrome.PushRight(origin.X + mainWidth);
        DrawTable(height - TrailingGap);
        CrafterChrome.PopRight();
        // The group keeps the card's lines at the rail's left edge.
        ImGui.SetCursorScreenPos(origin + new Vector2(mainWidth + CrafterChrome.Gap, 0));
        ImGui.BeginGroup();
        DrawDetails(snap, height - TrailingGap);
        ImGui.EndGroup();
        ImGui.SetCursorScreenPos(origin + new Vector2(0, height));
        ImGui.Dummy(new Vector2(width, 0));
    }

    private void Refresh(CatalogSnapshot snap)
    {
        var all = plugin.Catalog.MaterialRows;
        // Every step of the scan publishes a new snapshot; nothing else changes the numbers the list is sorted by.
        var wanted = (all, _group, _search, _sort, BestSellers, plugin.Config.ShowAboveLevel, snap.Generation);
        if (_shown == wanted) return;
        _toTop |= _shown.Group != _group || _shown.Search != _search || _shown.Sellers != BestSellers;
        _shown = wanted;
        if (all is null)
        {
            _rows = [];
            return;
        }
        var config = plugin.Config;
        var rows = all.Where(row => config.ShowAboveLevel || GatherSales.InLevelRange(row, snap.Jobs)).ToList();
        var sales = rows.ToDictionary(row => row.ItemId, Sale);
        _rows = MaterialList.Filter(
            BestSellers ? rows.Where(row => sales[row.ItemId] is { } sale && GatherSales.IsBestSeller(sale, config.UndersuppliedMinVelocity, config.UndersuppliedMaxStockDays)) : rows,
            _group, _search, _sort.Key, _sort.Descending, row => sales[row.ItemId]);
    }

    private void DrawFilters()
    {
        var draw = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var width = CrafterChrome.Avail();
        var h = CrafterChrome.ControlHeight;
        float x = 0;
        foreach (var group in Enum.GetValues<MaterialGroup>())
        {
            var label = group == MaterialGroup.Any ? "All jobs" : group.ToString();
            var size = new Vector2(CrafterChrome.TextWidth(label) + (6 * Theme.Unit), h);
            if (CrafterChrome.FlatButton(draw, "matgroup_" + group, label, origin + new Vector2(x, 0), size, _group == group))
                _group = group;
            x += size.X + Theme.Unit;
        }
        CrafterChrome.Advance(origin, width, h, 2 * Theme.Unit);

        origin = ImGui.GetCursorScreenPos();
        const float searchWidth = 320, gap = 4 * Theme.Unit;
        ImGui.SetNextItemWidth(searchWidth);
        ImGui.InputTextWithHint("##crafter_material_search", "Search material names...", ref _search, 64);
        x = searchWidth + gap;
        ImGui.SetCursorScreenPos(origin + new Vector2(x, 0));
        var sellers = BestSellers;
        if (CrafterChrome.Check("gather_sellers", "Best sellers", ref sellers))
            BestSellers = sellers;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Only what sells every day and whose stock on the market runs out soon.\nItems a vendor sells for gil are left out. The limits are the ones for Best sellers in the settings.");
        x += CrafterChrome.CheckWidth("Best sellers") + gap;
        ImGui.SetCursorScreenPos(origin + new Vector2(x, 0));
        var above = plugin.Config.ShowAboveLevel;
        if (CrafterChrome.Check("gather_above", "Above level", ref above))
        {
            plugin.Config.ShowAboveLevel = above;
            plugin.SaveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Also show items above the level of the gathering job, and those of a job not unlocked.");
        CrafterChrome.Advance(origin, width, h, 3 * Theme.Unit);
    }

    private void DrawTable(float cardHeight) => CrafterChrome.Card("material_table", () =>
    {
        if (_rows.Count == 0)
        {
            if (plugin.Catalog.MaterialRows is null)
                CrafterChrome.EmptyState("Reading the materials", "The list appears with the first catalog computation.");
            else if (BestSellers && plugin.Catalog.GatherScan is { } scan)
                CrafterChrome.EmptyState(scan.Failed ? "The market did not answer" : "Checking the market",
                    $"{scan.Done:N0} of {scan.Total:N0} gathered items checked. " + (scan.Failed ? "Universalis is asked again within a minute." : "Matches appear here as they are found."));
            else if (BestSellers)
                CrafterChrome.EmptyState("Nothing sells well enough", "No gathered item matches. The limits for Best sellers are in the settings; Above level shows more.");
            else
                CrafterChrome.EmptyState("No materials match", "Clear the search, pick another job or enable Above level. What is crafted is under All recipes.");
            return;
        }
        var top = ImGui.GetCursorScreenPos().Y - CrafterChrome.CardPadding;
        var height = cardHeight > 0 ? MathF.Max(120, top + cardHeight - CrafterChrome.CardPadding - ImGui.GetCursorScreenPos().Y) : 300;
        if (plugin.Catalog.GatherScan is { } running)
        {
            var pos = ImGui.GetCursorScreenPos();
            CrafterChrome.DrawFitted(ImGui.GetWindowDrawList(), pos, $"Asking the market · {running.Done:N0} of {running.Total:N0} items done"
                + (running.Failed ? " · the market did not answer, retrying within a minute" : ""), CrafterChrome.Avail(), Theme.TextSecondary, Theme.SecondaryScale);
            var line = CrafterChrome.LineHeight(Theme.SecondaryScale) + (2 * Theme.Unit);
            CrafterChrome.Advance(pos, CrafterChrome.Avail(), CrafterChrome.LineHeight(Theme.SecondaryScale), 2 * Theme.Unit);
            height -= line;
        }
        var flags = ImGuiTableFlags.Sortable | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit;
        if (!ImGui.BeginTable("##crafter_gathered", Columns.Length + 1, flags, new Vector2(CrafterChrome.Avail(), height)))
            return;
        if (_toTop)
            ImGui.SetScrollY(0);
        _toTop = false;

        ImGui.TableSetupScrollFreeze(0, 1);
        foreach (var column in Columns)
            SetupColumn(column);
        // Keeps the last numbers off the scrollbar. No narrower than a column can get: ImGui takes the difference out of the one before it.
        ImGui.TableSetupColumn("##pad", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoSort, MathF.Max(1, ImGui.GetStyle().FramePadding.X));
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        for (var i = 0; i < Columns.Length; i++)
            if (ImGui.TableSetColumnIndex(i))
                CrafterChrome.NativeHeaderCell(i, Columns[i].Header, i > 1, Columns[i].Sort == _sort.Key ? (_sort.Descending ? -1 : 1) : 0);
        var specs = ImGui.TableGetSortSpecs();
        if (!specs.IsNull && specs.SpecsDirty && specs.SpecsCount > 0)
        {
            _sort = ((MaterialSort)(specs.Specs.ColumnUserID - 1), specs.Specs.SortDirection == ImGuiSortDirection.Descending);
            specs.SpecsDirty = false;
        }

        var clipper = ImGui.ImGuiListClipper();
        clipper.Begin(_rows.Count, ImGui.GetTextLineHeight() + (3 * Theme.Unit));
        while (clipper.Step())
            for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                DrawRow(_rows[i]);
        clipper.End();
        clipper.Destroy();
        ImGui.EndTable();
    }, minHeight: cardHeight > 0 ? cardHeight : 0);

    /// <param name="Sample">Sizes the column; the item column takes what is left.</param>
    private sealed record Column(string Header, MaterialSort Sort, string Sample);

    private static readonly Column[] Columns =
    [
        new("Item", MaterialSort.Name, ""), new("Source", MaterialSort.Source, "timed node"), new("Lvl", MaterialSort.Level, "100"), new("Price", MaterialSort.Price, "8,888,888"),
        new("Sold/day", MaterialSort.SoldPerDay, "88,888"), new("Stock", MaterialSort.StockDays, "88.8 d"), new("Gil/day", MaterialSort.GilPerDay, "88,888,888"),
    ];

    private void SetupColumn(Column column)
    {
        var flags = column.Sample.Length == 0 ? ImGuiTableColumnFlags.WidthStretch : ImGuiTableColumnFlags.WidthFixed;
        if (column.Sort == _sort.Key)
            flags |= ImGuiTableColumnFlags.DefaultSort | (_sort.Descending ? ImGuiTableColumnFlags.PreferSortDescending : ImGuiTableColumnFlags.PreferSortAscending);
        else if (column.Sort is not (MaterialSort.Name or MaterialSort.Source or MaterialSort.StockDays))
            flags |= ImGuiTableColumnFlags.PreferSortDescending;
        var width = column.Sample.Length == 0 ? 0 : MathF.Max(CrafterChrome.TextWidth(column.Header) + CrafterChrome.SortArrowReserve, CrafterChrome.TextWidth(column.Sample));
        ImGui.TableSetupColumn(column.Header, flags, width, (uint)column.Sort + 1);
    }

    private void DrawRow(MaterialRow row)
    {
        ImGui.TableNextRow();
        ImGui.PushID((int)row.ItemId);
        ImGui.TableNextColumn();
        var inCart = plugin.Catalog.Materials.Quantity(row.ItemId);
        var suffix = inCart > 0 ? $"  +{inCart:N0} in cart" : "";
        var name = CrafterChrome.Fit(row.Name, ImGui.GetContentRegionAvail().X - 4 - CrafterChrome.TextWidth(suffix));
        if (ImGui.Selectable(name + suffix + "##select", _selected == row.ItemId, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap))
            _selected = row.ItemId;
        if (ImGui.BeginPopupContextItem("##material_context"))
        {
            if (ImGui.MenuItem($"Add {_quantity:N0} more to cart"))
                plugin.Catalog.Materials.Add(row.ItemId, _quantity);
            if (inCart > 0 && ImGui.MenuItem("Remove from cart"))
                plugin.Catalog.Materials.Set(row.ItemId, 0);
            if (ImGui.MenuItem("Copy name"))
                ImGui.SetClipboardText(row.Name);
            ImGui.EndPopup();
        }
        ImGui.TableNextColumn();
        ImGui.TextColored(Theme.TextSecondary, row.Source);
        ImGui.TableNextColumn();
        Number(row.Level);
        ImGui.TableNextColumn();
        var sale = Sale(row);
        // Nobody bought it in days: the listing is a wish, shown but not lit, and sorted below everything that sells.
        Number(sale?.Price ?? 0, sale is { SoldPerDay: > 0 });
        if (row.SoldByVendor && ImGui.IsItemHovered())
            ImGui.SetTooltip("Vendors sell it, so its market price says nothing about gathering.");
        ImGui.TableNextColumn();
        if (sale is { SoldPerDay: > 0 and < 10 })
            CrafterChrome.CellRight(PerDay(sale.SoldPerDay), Theme.TextPrimary);   // one every other day is not "none"
        else
            Number((long)Math.Round(sale?.SoldPerDay ?? 0));
        ImGui.TableNextColumn();
        CrafterChrome.CellRight(sale?.StockDays is { } days ? days < 100 ? $"{days:0.#} d" : "99+ d" : "-", sale?.StockDays is null ? Theme.TextSecondary : Theme.TextPrimary);
        ImGui.TableNextColumn();
        Number((long)Math.Round(sale?.GilPerDay ?? 0));
        ImGui.PopID();
    }

    private static string PerDay(double sold) => sold < 0.1 ? "<0.1" : sold < 10 ? $"{sold:0.#}" : $"{sold:N0}";

    private static void Number(long value, bool lit = true) =>
        CrafterChrome.CellRight(value > 0 ? Fmt.Gil(value) : "-", value > 0 && lit ? Theme.TextPrimary : Theme.TextSecondary);

    private void DrawDetails(CatalogSnapshot snap, float minHeight) => CrafterChrome.Card("material_details", () =>
    {
        if (plugin.Catalog.MaterialRows?.FirstOrDefault(r => r.ItemId == _selected) is not { } row)
        {
            CrafterChrome.Section("Material");
            CrafterChrome.EmptyState("Select a material", "Then say how many more to gather and add them to the cart.");
            return;
        }
        CrafterChrome.Section(row.Name);
        CrafterChrome.KeyValue("Source", row.Level > 0 ? $"{row.Group} {row.Level} · {row.Source}" : row.Source, false);
        CrafterChrome.KeyValue("Owned", plugin.Inventory.Count(row.ItemId).ToString("N0"));
        if (row.SoldByVendor)
            CrafterChrome.KeyValue("Price", plugin.Catalog.UnitCost(row.ItemId) is { } cost ? $"vendors sell it · {Fmt.Gil(cost)} gil" : "vendors sell it");
        else
        {
            var sale = Sale(row);
            CrafterChrome.KeyValue("Price", sale is null ? "-" : Fmt.Gil(sale.Price) + " gil each");
            CrafterChrome.KeyValue("Sold per day", sale is not { SoldPerDay: > 0 } ? $"none in {Core.SalesCheck.Days} days"
                : PerDay(sale.SoldPerDay) + (sale.StockDays is { } days ? $" · stock for {days:0.#} days" : ""));
            if (sale is { SoldPerDay: > 0 })
                CrafterChrome.KeyValue("Market gil per day", Fmt.Gil((long)Math.Round(sale.GilPerDay)) + " after tax");
        }
        CrafterChrome.KeyValue("Used in", row.UsedIn == 1 ? "1 recipe" : $"{row.UsedIn:N0} recipes");
        var materials = plugin.Catalog.Materials;
        var inCart = materials.Quantity(row.ItemId);
        if (inCart > 0)
            CrafterChrome.KeyValue("In cart", $"{inCart:N0} more", true, Theme.Accent);

        ImGui.Dummy(new Vector2(0, Theme.Unit));
        ImGui.SetNextItemWidth(150);   // four digits beside the two step buttons
        ImGui.InputInt("##crafter_material_quantity", ref _quantity, 1, 10);
        _quantity = Math.Clamp(_quantity, 1, MaterialCart.MaxQuantity);
        CrafterChrome.WrapNext(CrafterChrome.ButtonWidth("Add to cart"));
        if (CrafterChrome.Button("add_material", "Add to cart", CrafterChrome.ButtonKind.Primary))
            materials.Add(row.ItemId, _quantity);
        if (inCart > 0)
        {
            CrafterChrome.WrapNext(CrafterChrome.ButtonWidth("Remove"));
            if (CrafterChrome.Button("remove_material", "Remove"))
                materials.Set(row.ItemId, 0);
        }
        CrafterChrome.Paragraph("This many more, on top of what you own and what the recipes in the cart use.");
    }, minHeight: minHeight);
}
