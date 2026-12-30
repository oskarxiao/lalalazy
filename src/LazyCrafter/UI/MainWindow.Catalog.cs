// The Catalog page of the main window: view row, filter bar, table and recipe details. The shell is in MainWindow.cs.
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LalaUiKit;
using LazyCrafter.Adapters;
using LazyCrafter.Catalog;

namespace LazyCrafter.UI;

public sealed partial class MainWindow
{
    /// <summary>View row: radio pills, or one full-width field with a menu when they do not fit.</summary>
    private float DrawBucketBar(Vector2 winPos, float winWidth, float gutter, float top, CatalogSnapshot snap)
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
                x += sizes[i].X + gap;
            }
        }
        return top + barHeight + 1;
    }

    private const float TrailingGap = CrafterChrome.Gap - 8f;

    private bool _railScrolls;

    private void DrawCatalogSection(CatalogService svc, CatalogSnapshot snap)
    {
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

    private void DrawFilterBar(CatalogSnapshot snap)
    {
        var svc = _plugin.Catalog;
        var draw = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var width = CrafterChrome.Avail();
        const float gap = 3 * Theme.Unit;
        const float rowGap = 2 * Theme.Unit;
        var h = CrafterChrome.ControlHeight;
        float x = 0, y = 0;

        void Place(float itemWidth)
        {
            if (x > 0 && x + itemWidth > width + 0.5f)
            {
                x = 0;
                y += h + rowGap;
            }
            ImGui.SetCursorScreenPos(origin + new Vector2(x, y));
            x += itemWidth + gap;
        }

        var searchWidth = MathF.Min(240, width);
        Place(searchWidth);
        ImGui.SetNextItemWidth(searchWidth);
        ImGui.InputTextWithHint("##crafter_recipe_search", "Search recipe names...", ref _search, 64);

        var jobs = PlayerState.CrafterJobs;
        var current = _jobFilter;
        const float jobWidth = 150;
        Place(jobWidth);
        var preview = current == 0 ? "All jobs" : JobLabel(current, snap);
        var comboOpen = CrafterChrome.BeginCombo("##crafter_job", preview, jobWidth);
        if (comboOpen)
        {
            if (ImGui.Selectable("All jobs", current == 0))
                _jobFilter = 0;
            foreach (var job in jobs)
                if (ImGui.Selectable(JobLabel(job, snap), current == job))
                    _jobFilter = job;
        }
        CrafterChrome.EndCombo(comboOpen);

        Place(CrafterChrome.CheckWidth("HQ"));
        CrafterChrome.Check("hq", "HQ", ref _hqOnly);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Price and rank by the HQ row; hide recipes whose result cannot be HQ.");
        Place(CrafterChrome.CheckWidth("Hide untradeable"));
        CrafterChrome.Check("untradeable", "Hide untradeable", ref _hideUntradeable);

        const float velocityField = 88;
        const string velocityLabel = "min /day";
        Place(velocityField + 8 + CrafterChrome.TextWidth(velocityLabel));
        var fieldPos = ImGui.GetCursorScreenPos();
        ImGui.SetNextItemWidth(velocityField);
        ImGui.InputFloat("##crafter_velocity", ref _minVelocity, 0, 0, "%.1f");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Hide results that sell fewer than this many units per day at the current scope.");
        if (_minVelocity < 0)
            _minVelocity = 0;
        CrafterChrome.DrawText(draw, fieldPos + new Vector2(velocityField + 8, (h - CrafterChrome.LineHeight()) / 2f), velocityLabel, Theme.TextSecondary);

        Place(CrafterChrome.CheckWidth("Above level"));
        var showAbove = _plugin.Config.ShowAboveLevel;
        if (CrafterChrome.Check("above", "Above level", ref showAbove))
        {
            _plugin.Config.ShowAboveLevel = showAbove;
            _plugin.SaveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Also show recipes above the current job level and for jobs not unlocked.");

        Place(CrafterChrome.ButtonWidth("Refresh"));
        if (CrafterChrome.Button("refresh", "Refresh"))
        {
            _plugin.Inventory.Invalidate();
            svc.RefreshPrices();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Recount inventory and re-fetch stale prices for the visible catalog.");

        // The status line takes what is left of the row, or a row of its own when it does not fit whole.
        var status = svc.Status;
        var lastRowHeight = h;
        if (status.Length > 0)
        {
            var statusScale = Theme.SecondaryScale;
            const float dot = 14f;
            var statusWidth = dot + CrafterChrome.TextWidth(status, statusScale);
            var statusHeight = h;
            if (x > 0 && x + MathF.Min(statusWidth, 240) > width)
            {
                x = 0;
                y += h + 4;
                statusHeight = CrafterChrome.LineHeight(statusScale) + (2 * Theme.Unit);
                y += 0;
            }
            lastRowHeight = statusHeight;
            var room = width - x;
            var pos = origin + new Vector2(x, y);
            var markColor = Copy.MarkColor(svc.Busy ? UiState.Running : UiState.Idle);
            draw.AddCircleFilled(pos + new Vector2(Theme.DotRadius, statusHeight / 2f), Theme.DotRadius, Theme.Pack(markColor));
            var textPos = pos + new Vector2(dot, (statusHeight - CrafterChrome.LineHeight(statusScale)) / 2f);
            var shown = CrafterChrome.Fit(status, room - dot, statusScale);
            CrafterChrome.DrawText(draw, textPos, shown, Theme.TextSecondary, statusScale);
            if (ImGui.IsMouseHoveringRect(pos, pos + new Vector2(room, statusHeight)))
            {
                if (snap.ComputedAt != DateTime.MinValue)
                    ImGui.SetTooltip($"{status}\nComputed {snap.ComputedAt:HH:mm:ss}; scope {_plugin.Prices.Scope}; {_plugin.Prices.CacheSize} quotes cached; {_plugin.Prices.RequestsMade} Universalis requests ({_plugin.Prices.Failures} failed).");
                else if (shown != status)
                    ImGui.SetTooltip(status);
            }
        }
        CrafterChrome.Advance(origin, width, y + lastRowHeight, 3 * Theme.Unit);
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
        _ => tab.ToString(),
    };
}
