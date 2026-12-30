// The Catalog page of the main window: view row, filter bar, table and recipe details. The shell is in MainWindow.cs.
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LalaUiKit;
using LazyCrafter.Adapters;
using LazyCrafter.Catalog;

namespace LazyCrafter.UI;

public sealed partial class MainWindow
{
    /// <summary>View row: radio pills with the live count at the right end, or one full-width field with a menu when they do not fit.</summary>
    private float DrawBucketBar(Vector2 winPos, float winWidth, float gutter, float top, CatalogSnapshot snap, string count)
    {
        var draw = ImGui.GetWindowDrawList();
        var inner = winWidth - (2 * gutter);
        const float gap = 3 * Theme.Unit;
        const float padY = 3 * Theme.Unit;
        const float pillHeight = 8 * Theme.Unit;
        var tabs = Enum.GetValues<CatalogTab>();
        var labels = tabs.Select(tab => BucketLabel(tab, snap)).ToArray();
        var sizes = labels.Select(label => new Vector2(CrafterChrome.FeatureWidth(label), pillHeight)).ToArray();
        var total = sizes.Sum(size => size.X) + ((tabs.Length - 1) * gap);
        float barHeight;
        if (total > inner)
        {
            barHeight = padY + CrafterChrome.ControlHeight + padY;
            DrawBar(draw, winPos, winWidth, top, barHeight);
            var fieldPos = winPos + new Vector2(gutter, top + padY);
            var fieldSize = new Vector2(inner, CrafterChrome.ControlHeight);
            ImGui.SetCursorScreenPos(fieldPos);
            var open = ImGui.InvisibleButton("##crafter_bucket_menu", fieldSize);
            var hovered = ImGui.IsItemHovered();
            draw.AddRectFilled(fieldPos, fieldPos + fieldSize, Theme.Pack(Theme.Accent with { W = 0.14f }), CrafterChrome.Radius);
            draw.AddRect(fieldPos, fieldPos + fieldSize, Theme.Pack(hovered ? Theme.Accent : Theme.Accent with { W = 0.6f }), CrafterChrome.Radius);
            var current = Array.IndexOf(tabs, _tab);
            CrafterChrome.DrawFitted(draw, fieldPos + new Vector2(CrafterChrome.Gap, (fieldSize.Y - CrafterChrome.LineHeight()) / 2f),
                "View · " + labels[Math.Max(0, current)], inner - (4 * CrafterChrome.Gap), Theme.Accent);
            CrafterChrome.Chevron(draw, fieldPos + new Vector2(inner - CrafterChrome.Gap - 4, fieldSize.Y / 2f), Theme.Accent);
            if (open)
                ImGui.OpenPopup("##crafterBucketMenu");
            ImGui.SetNextWindowPos(fieldPos + new Vector2(0, fieldSize.Y + Theme.Unit));
            ImGui.SetNextWindowSize(new Vector2(inner, 0));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(2 * Theme.Unit, 2 * Theme.Unit));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(2 * Theme.Unit, Theme.Unit));
            if (ImGui.BeginPopup("##crafterBucketMenu"))
            {
                for (var i = 0; i < tabs.Length; i++)
                    if (ImGui.Selectable(labels[i] + "##bucket_" + tabs[i], _tab == tabs[i], ImGuiSelectableFlags.None, new Vector2(0, CrafterChrome.ControlHeight - 8)))
                        OnTabChanged(tabs[i]);
                ImGui.EndPopup();
            }
            ImGui.PopStyleVar(2);
        }
        else
        {
            barHeight = padY + pillHeight + padY;
            DrawBar(draw, winPos, winWidth, top, barHeight);
            var x = gutter;
            for (var i = 0; i < tabs.Length; i++)
            {
                if (CrafterChrome.FeatureButton(draw, tabs[i].ToString(), labels[i], winPos + new Vector2(x, top + padY), sizes[i], _tab == tabs[i]))
                    OnTabChanged(tabs[i]);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(Destinations.First(d => d.Section == Section.Catalog && d.Tab == tabs[i]).Description);
                x += sizes[i].X + gap;
            }
            DrawLiveCount(draw, winPos + new Vector2(winWidth - gutter, top + padY + (pillHeight / 2f)), winWidth - gutter - x, count, snap);
        }
        return top + barHeight + 1;
    }

    /// <summary>The count, right-aligned; the dot before it is lit while the worker is busy, and hovering tells what it does.</summary>
    private void DrawLiveCount(ImDrawListPtr draw, Vector2 rightMiddle, float room, string count, CatalogSnapshot snap)
    {
        const float dot = 14f;
        if (room < 120)
            return;
        var svc = _plugin.Catalog;
        var height = CrafterChrome.LineHeight(Theme.SecondaryScale);
        var width = MathF.Min(room - dot, CrafterChrome.TextWidth(count, Theme.SecondaryScale));
        var min = rightMiddle - new Vector2(width + dot, height / 2f);
        draw.AddCircleFilled(new Vector2(min.X + Theme.DotRadius, rightMiddle.Y), Theme.DotRadius, Theme.Pack(Copy.MarkColor(svc.Busy ? UiState.Running : UiState.Idle)));
        CrafterChrome.DrawFittedRight(draw, rightMiddle.X, min.Y, count, width, Theme.TextSecondary, Theme.SecondaryScale);
        if (!ImGui.IsMouseHoveringRect(min, rightMiddle + new Vector2(0, height / 2f)))
            return;
        var details = snap.ComputedAt == DateTime.MinValue ? "" : $"\nComputed {snap.ComputedAt:HH:mm:ss}; scope {_plugin.Prices.Scope}; {_plugin.Prices.CacheSize} quotes cached; {_plugin.Prices.RequestsMade} Universalis requests ({_plugin.Prices.Failures} failed).";
        ImGui.SetTooltip(svc.Status + details);
    }

    private const float TrailingGap = CrafterChrome.Gap - 8f;

    private bool _railScrolls;

    private void DrawCatalogSection(CatalogService svc, CatalogSnapshot snap)
    {
        if (_tab == CatalogTab.Materials)
        {
            _materials.Draw(snap);
            return;
        }
        _types.Draw(_plugin.GameData);
        DrawFilterBar(snap);
        var view = svc.View;
        var width = CrafterChrome.Avail();
        void ApplySort((SortKey Sort, bool Descending) result)
        {
            if (result.Sort == _sort && result.Descending == _descending)
                return;
            _sort = result.Sort;
            _descending = result.Descending;
        }

        void Details(float minHeight)
        {
            if (_selectedRecipe != 0 && snap.ByRecipe.TryGetValue(_selectedRecipe, out var row))
            {
                svc.Pin(_selectedRecipe);
                _tree.Draw(row, snap, view, _hqOnly || view.IsHq(row));
            }
            else
            {
                CrafterChrome.Card("recipe_empty", () =>
                {
                    CrafterChrome.Section("Recipe details");
                    CrafterChrome.EmptyState("Select a recipe", "Choose a row to inspect its ingredients, costs and fulfil actions.");
                }, minHeight: minHeight > 0 ? minHeight - TrailingGap : 0);
            }
        }

        if (width < 860)
        {
            ApplySort(_table.Draw(view, snap, _tab, ref _selectedRecipe, _sort, _descending, 0));
            Details(0);
            return;
        }

        // Wide: the table card fills the page height and scrolls on its own; the detail rail scrolls as one column.
        var origin = ImGui.GetCursorScreenPos();
        var height = MathF.Max(260, ImGui.GetContentRegionAvail().Y);
        var railWidth = Math.Clamp(width * 0.28f, 300, 360);
        var mainWidth = width - CrafterChrome.Gap - railWidth;
        CrafterChrome.PushRight(origin.X + mainWidth);
        ApplySort(_table.Draw(view, snap, _tab, ref _selectedRecipe, _sort, _descending, height - TrailingGap));
        CrafterChrome.PopRight();

        var railOrigin = origin + new Vector2(mainWidth + CrafterChrome.Gap, 0);
        ImGui.SetCursorScreenPos(railOrigin);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, 0u);
        var railHeight = height - TrailingGap;
        var populated = _selectedRecipe != 0 && snap.ByRecipe.ContainsKey(_selectedRecipe);
        // The empty card never scrolls; a populated rail scrolls as one column and ends level with the table card.
        // The child reaches into the page margin by the scrollbar width, so a scrollbar sits beside the card, not over it.
        var lane = MathF.Min(2 * Theme.Unit + 2, MathF.Max(0, CrafterChrome.Gutter(ImGui.GetWindowWidth()) - 2));
        ImGui.BeginChild("##crafter_rail", new Vector2(railWidth + lane, railHeight), false,
            populated ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Theme.WindowPadding);
        // The scrollbar lane trims the child's clip; the card border at the card's edge is drawn inside the full child.
        ImGui.PushClipRect(ImGui.GetWindowPos(), ImGui.GetWindowPos() + ImGui.GetWindowSize(), false);
        CrafterChrome.PushRight(railOrigin.X + railWidth);
        Details(height);
        CrafterChrome.PopRight();
        ImGui.PopClipRect();
        _railScrolls = populated && ImGui.GetScrollMaxY() > 0;
        if (_railScrolls && ImGui.GetScrollY() < ImGui.GetScrollMaxY() - 1)
        {
            var railPos = ImGui.GetWindowPos();
            CrafterChrome.FadeBottom(ImGui.GetWindowDrawList(), railPos, railPos + new Vector2(railWidth, railHeight), ImGui.GetColorU32(ImGuiCol.WindowBg));
        }
        ImGui.PopStyleVar();
        ImGui.EndChild();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
        ImGui.SetCursorScreenPos(origin + new Vector2(0, height));
        ImGui.Dummy(new Vector2(width, 0));
    }

    /// <summary>Search, crafter, the seldom used filters behind one menu, and refresh: one row at every window size.</summary>
    private void DrawFilterBar(CatalogSnapshot snap)
    {
        var origin = ImGui.GetCursorScreenPos();
        var width = CrafterChrome.Avail();
        const float gap = 2 * Theme.Unit;
        const float jobWidth = 150, filterWidth = 146;
        var refreshWidth = CrafterChrome.ButtonWidth("Refresh");
        float x = 0;

        void Place(float itemWidth)
        {
            ImGui.SetCursorScreenPos(origin + new Vector2(x, 0));
            x += itemWidth + gap;
        }

        var searchWidth = Math.Clamp(width - jobWidth - filterWidth - refreshWidth - (3 * gap), 120, 320);
        Place(searchWidth);
        ImGui.SetNextItemWidth(searchWidth);
        ImGui.InputTextWithHint("##crafter_recipe_search", "Search recipe names...", ref _search, 64);

        Place(jobWidth);
        var current = _jobFilter;
        var comboOpen = CrafterChrome.BeginCombo("##crafter_job", current == 0 ? "All crafters" : JobLabel(current, snap), jobWidth);
        if (comboOpen)
        {
            if (ImGui.Selectable("All crafters", current == 0))
                _jobFilter = 0;
            foreach (var job in PlayerState.CrafterJobs)
                if (ImGui.Selectable(JobLabel(job, snap), current == job))
                    _jobFilter = job;
        }
        CrafterChrome.EndCombo(comboOpen);

        Place(filterWidth);
        DrawMoreFilters(filterWidth);

        Place(refreshWidth);
        if (CrafterChrome.Button("refresh", "Refresh"))
        {
            _plugin.Inventory.Invalidate();
            _plugin.Catalog.RefreshPrices();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Recount inventory and re-fetch stale prices for the visible catalog.");
        CrafterChrome.Advance(origin, width, CrafterChrome.ControlHeight, 3 * Theme.Unit);
    }

    /// <summary>The button says how many are on, so a shortened list never goes unexplained.</summary>
    private void DrawMoreFilters(float width)
    {
        var showAbove = _plugin.Config.ShowAboveLevel;
        var active = (showAbove ? 1 : 0) + (_hqOnly ? 1 : 0) + (_hideUntradeable ? 1 : 0) + (_minVelocity > 0 ? 1 : 0);
        var open = CrafterChrome.BeginCombo("##crafter_filters", active == 0 ? "Filters" : $"Filters ({active})", width, ImGuiComboFlags.HeightLargest);
        if (open)
        {
            if (CrafterChrome.Check("above", "Above level", ref showAbove))
            {
                _plugin.Config.ShowAboveLevel = showAbove;
                _plugin.SaveConfig();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Also show recipes above the current job level and for jobs not unlocked.");
            CrafterChrome.Check("hq", "HQ", ref _hqOnly);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Price and rank by the HQ row; hide recipes whose result cannot be HQ.");
            CrafterChrome.Check("untradeable", "Hide untradeable", ref _hideUntradeable);
            const float velocityField = 64;
            ImGui.SetNextItemWidth(velocityField);
            ImGui.InputFloat("##crafter_velocity", ref _minVelocity, 0, 0, "%.1f");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Hide results that sell fewer than this many units per day at the current scope.");
            if (_minVelocity < 0)
                _minVelocity = 0;
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.TextSecondary, "sold per day, at least");
        }
        CrafterChrome.EndCombo(open);
    }

    private string JobLabel(uint jobId, CatalogSnapshot snap)
    {
        var abbreviation = _plugin.GameData?.JobAbbr(jobId) ?? jobId.ToString();
        return snap.Jobs.TryGetValue(jobId, out var level) ? $"{abbreviation} {level}" : abbreviation;
    }

    private static string BucketLabel(CatalogTab tab, CatalogSnapshot snap) => tab switch
    {
        CatalogTab.All => "All recipes",
        CatalogTab.LogCompletion => $"Not crafted ({snap.NotYetCrafted})",
        CatalogTab.Undersupplied => "Best sellers",
        CatalogTab.Materials => "Materials",
        _ => tab.ToString(),
    };
}
