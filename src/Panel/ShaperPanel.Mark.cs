using KilnShaper.Operations;
using KilnShaper.Preview;
using Kiln;

namespace KilnShaper.Panel;

/// <summary>"Put it on the mark": a blueprint or the copy is set down with the point it is held by exactly on the mark, to be looked
/// at and made with Enter, for a player who can't aim at that cell from where they see the whole of it.</summary>
public sealed partial class ShaperPanel
{
    /// <summary>The marked cell: the marked area's lowest corner (the one <c>//paste at=</c> and <c>//shift</c> name), else the one
    /// corner marked so far. With an area marked, where the point goes is found from all of it (<see cref="MarkedArea"/>).</summary>
    private CellPos? MarkedCorner => session.Selection.Selection is { } area ? area.Bounds.Min : session.Selection.Pos1 ?? session.Selection.Pos2;

    private CellBox? MarkedArea => session.Selection.Selection?.Bounds;

    /// <summary>Why nothing can be set down on the mark now, or null.</summary>
    private string? WhyNotOnMark() => Job.Active ? ShaperLocale.Get("toasts.still_making", ShaperLocale.Key("back"))
        : MarkedCorner is null ? ShaperLocale.Get("panel.copy.on_mark_nothing") : null;

    /// <summary>The Paste page button's words and its tip: which point goes where, and on a marked area where on it.</summary>
    private (string Label, string Tip) OnMarkWords()
    {
        var by = HeldBy;
        int side = by == HoldBy.Side ? HoldSide : 0;
        var now = (footerWords, by, side, MarkedArea is not null);
        if (onMarkWords is { } kept && kept.For == now) return (kept.Label, kept.Tip);
        string label = by switch
        {
            HoldBy.Middle => ShaperLocale.Get("panel.copy.on_mark_button_middle"),
            HoldBy.Corner => ShaperLocale.Get("panel.copy.on_mark_button_corner"),
            HoldBy.Own => ShaperLocale.Get("panel.copy.on_mark_button_own"),
            _ => ShaperLocale.Get("panel.copy.on_mark_button_side"),
        };
        string tip = ShaperLocale.Get("panel.copy.on_mark_hint", ShaperLocale.Key("confirm"), HoldPoint(by, side)) + AreaNote(by);
        onMarkWords = (now, label, tip);
        return (label, tip);
    }
    private ((int Words, HoldBy By, int Side, bool Area) For, string Label, string Tip)? onMarkWords;

    // Said while an area is marked: its point is not the one corner the words above are about.
    private string AreaNote(HoldBy by) => MarkedArea is null ? ""
        : " " + (by is HoldBy.Corner or HoldBy.Own ? ShaperLocale.Get("panel.hold.area_corner") : ShaperLocale.Get("panel.hold.area_same"));

    /// <summary>The Paste page's button: the copy, picked up as picking Paste does, and set down on the mark.</summary>
    internal bool PasteOnMark()
    {
        lock (gate)
        {
            if (!session.Connected || !session.Grant.CanUse) return false;
            if (WhyNotOnMark() is { } why) { Message = why; return false; }
            var mark = MarkedCorner!.Value;
            var area = MarkedArea;
            var copy = ShaperJobs.ById("copy")!;
            if (!Choose(copy, copy.Variants.First(v => v.Op == "paste")) || armedTool is not PanelTool tool) return false;
            tool.PutOnMark(mark, area, cell => ShaperLocale.Get("panel.copy.on_mark", ShaperText.Cell(cell), ShaperLocale.Key("confirm"),
                HoldPoint(HeldBy, HeldBy == HoldBy.Side ? HoldSide : 0)));
            return true;
        }
    }

    /// <summary>The Blueprints card's small button: the chosen blueprint, taken in hand as "Place it" does, and set down on what is
    /// marked now, however long it takes to load.</summary>
    internal bool PlaceOnMark()
    {
        lock (gate)
        {
            if (blueprints.Selected is not { } card) return false;
            var actions = ActiveSchematicActions;
            if ((BlueprintActionUnavailable(BlueprintAction.Place, card, actions) ?? WhyNotOnMark()) is { } why) { blueprintStatus = why; return false; }
            RunBlueprintAction(BlueprintAction.Place, card, actions, (MarkedCorner!.Value, MarkedArea));
            return true;
        }
    }

    /// <summary>The small button beside "Place it": a box in a corner.</summary>
    private void DrawOnMark(UiDraw ui, UiKit k, BlueprintDetailLayout layout, BlueprintCard card, ISchematicPanelActions? actions)
    {
        var b = layout.OnMark;
        string? why = BlueprintActionUnavailable(BlueprintAction.Place, card, actions) ?? WhyNotOnMark();
        var tile = FeelDraw.Tile(k, "##blueprint.on_mark" + card.Key, b.X, b.Y, b.Right, b.Bottom, false, why is not null, Clock());
        var ink = k.TokenColor(tile.Cream ? UiToken.FocusInk : why is not null ? UiToken.Muted : UiToken.Ink);
        float side = Math.Min(tile.Width, tile.Height), width = Math.Max(1.5f, side * .07f);
        float X(float part) => tile.X0 + (tile.Width - side) / 2 + side * part;
        float Y(float part) => tile.Y0 + (tile.Height - side) / 2 + side * part;
        void Line(float x0, float y0, float x1, float y1) => FeelDraw.Stroke(ui, X(x0), Y(y0), X(x1), Y(y1), width, ink);
        // the marked corner and the box standing in it
        Line(.2f, .18f, .2f, .8f); Line(.2f, .8f, .82f, .8f);
        Line(.36f, .34f, .66f, .34f); Line(.66f, .34f, .66f, .64f); Line(.66f, .64f, .36f, .64f); Line(.36f, .64f, .36f, .34f);
        float dot = side * .09f;
        ui.DrawRect(UiLayer.Window, X(.2f) - dot, Y(.8f) - dot, X(.2f) + dot, Y(.8f) + dot, why is null ? FeelLook.Gold : ink);
        FeelDraw.TileFront(k, tile);
        if (tile.Item.Hovered || tile.Item.Focused)
        {
            var by = CardHold(card);
            string tip = why ?? ShaperLocale.Get("panel.blueprints.on_mark_hint", ShaperLocale.Key("confirm"),
                HoldPoint(by, by == HoldBy.Side ? HoldSide : 0)) + AreaNote(by);
            k.Tip(b.X, b.Bottom + k.U(2), tip, layout.Area.Right);
            if (tile.Item.Hovered) Hint(tip);
        }
        if (tile.Clicked && why is null) PlaceOnMark();
    }
}
