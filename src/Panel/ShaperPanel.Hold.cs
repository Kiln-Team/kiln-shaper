using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Panel;

/// <summary>"Hold it by": which point of the copy or Blueprint goes to the crosshair's cell and onto the mark, and the point of its
/// own that a player chooses on the marked area for the next copy.</summary>
public sealed partial class ShaperPanel
{
    // How many sides the Side choice has gone on from the one toward the player, 0 to 3. Never saved.
    private int holdSide;
    // A choice made for one copy that has a point of its own (the copy's number): it never changes the remembered one.
    private (long Made, HoldBy By)? copyPick;
    // The same, made on a Blueprint's page before it is in hand (the card's key).
    private (string Card, HoldBy? By)? cardPick; // null choice follows the setting until the server reports the point
    // The card of the Blueprint in hand.
    private string? heldCard;

    /// <summary>The copy's own point, counted from its low corner, and that copy's number. Null without one. A server is not taken at
    /// its word: a point out of reach of the copy is none.</summary>
    private (CellPos Point, long Made)? OwnOfCopy => ServerHoldsByPoint && session.CopyHold is { Point: { } p } held && session.Copy is { } copy &&
        ClipboardArgs.PointInReach(p.X, p.Y, p.Z, copy.SizeX, copy.SizeY, copy.SizeZ) ? (p, held.Made) : null;

    private HoldBy Remembered => session.HoldBy is var by && by == HoldBy.Own ? HoldBy.Side : by;

    /// <summary>What the copy in hand is held by.</summary>
    internal HoldBy HeldBy
    {
        get
        {
            // Such a server puts the low corner on the cell it gets, whatever was asked for.
            if (!AimsShapes) return HoldBy.Corner;
            if (OwnOfCopy is not { } own) return Remembered;
            return copyPick is { } pick && pick.Made == own.Made ? pick.By : HoldBy.Own;
        }
    }

    internal int HoldSide => holdSide;

    /// <summary>A press of one of the choices. Side, pressed while it is chosen, goes one side on.</summary>
    internal void PickHold(HoldBy by)
    {
        lock (gate)
        {
            var own = OwnOfCopy;
            if (!AimsShapes || by == HoldBy.Own && own is null) return;
            if (by != HeldBy) holdSide = 0;
            else if (by == HoldBy.Side) holdSide = (holdSide + 1) % 4;
            else return;
            if (own is { } copy) copyPick = (copy.Made, by);
            else Remember(by);
            HoldChanged();
        }
    }

    /// <summary>The setting's key in <c>kiln-shaper-client.json</c>.</summary>
    internal const string HoldSettingKey = "holdBy";

    private void Remember(HoldBy by)
    {
        if (by == session.HoldBy) return;
        session.HoldBy = by;
        SaveOnTick((out string error) =>
        {
            if (!SaveHoldBy(Config.Find("kiln-shaper-client"), by, out error)) return false;
            // Let the session retire this pick even if the card closes before another frame reads it.
            _ = session.HoldBy;
            return true;
        }, ShaperLocale.Get("panel.settings.not_saved"));
    }

    internal static bool SaveHoldBy(ConfigFile? config, HoldBy by, out string error)
    {
        if (config is null) { error = ShaperLocale.Get("panel.settings.file_not_loaded"); return false; }
        return config.TrySet(HoldSettingKey, HoldChoice.Word(by), out error);
    }

    // A preview that is set down is built again where it stands, as after the wheel and R: on the client thread, as every preview is.
    private void HoldChanged()
    {
        if (started && Environment.CurrentManagedThreadId != clientThread) incoming.Enqueue(HoldChanged);
        else (armedTool as PanelTool)?.HeldChanged();
    }

    // ---- the words ----

    /// <summary>The choice's own word; Side says which side once it has gone on.</summary>
    private static string HoldWord(HoldBy by, int side) => by switch
    {
        HoldBy.Middle => ShaperLocale.Get("panel.hold.middle"),
        HoldBy.Corner => ShaperLocale.Get("panel.hold.corner"),
        HoldBy.Own => ShaperLocale.Get("panel.hold.own"),
        _ => side switch
        {
            1 => ShaperLocale.Get("panel.hold.side_right"),
            2 => ShaperLocale.Get("panel.hold.side_far"),
            3 => ShaperLocale.Get("panel.hold.side_left"),
            _ => ShaperLocale.Get("panel.hold.side"),
        },
    };

    /// <summary>The point the choice means, in a few words.</summary>
    private static string HoldPoint(HoldBy by, int side) => by switch
    {
        HoldBy.Middle => ShaperLocale.Get("panel.hold.what.middle"),
        HoldBy.Corner => ShaperLocale.Get("panel.hold.what.corner"),
        HoldBy.Own => ShaperLocale.Get("panel.hold.what.own"),
        _ => side switch
        {
            1 => ShaperLocale.Get("panel.hold.what.side_right"),
            2 => ShaperLocale.Get("panel.hold.what.side_far"),
            3 => ShaperLocale.Get("panel.hold.what.side_left"),
            _ => ShaperLocale.Get("panel.hold.what.side"),
        },
    };

    private static string HoldTip(HoldBy by, int side) => ShaperLocale.Get("panel.hold.tip", HoldPoint(by, side));

    // The row's four tips, made again when the words, the side, the copy or the server is another one.
    private ((int Words, int Side, bool Own, ServerCan Can) For, string[] Tips)? holdTips;
    private string[] HoldTips(int side, bool own)
    {
        var now = (footerWords, side, own, session.ServerCan);
        if (holdTips is { } kept && kept.For == now) return kept.Tips;
        string[] tips = !AimsShapes ? [.. Enumerable.Repeat(ShaperLocale.Get("panel.hold.old_server"), 4)] :
        [
            HoldTip(HoldBy.Side, side) + " " + ShaperLocale.Get("panel.hold.press_side"), HoldTip(HoldBy.Middle, 0), HoldTip(HoldBy.Corner, 0),
            own ? HoldTip(HoldBy.Own, 0) : ShaperLocale.Get(ServerHoldsByPoint ? "panel.hold.no_own" : "panel.hold.keeps_none"), // text-keys: panel.hold.no_own, panel.hold.keeps_none
        ];
        holdTips = (now, tips);
        return tips;
    }

    /// <summary>The "Hold it by" row of the Paste page.</summary>
    private void DrawHold(UiDraw ui, UiKit k)
    {
        var by = HeldBy;
        int side = by == HoldBy.Side ? holdSide : 0;
        bool old = !AimsShapes, own = OwnOfCopy is not null;
        string[] tips = HoldTips(side, own);
        int pick = ButtonRow(ui, k, "copy.hold",
        [
            new(ChipLabel(HoldWord(HoldBy.Side, side), "hold.side"), by == HoldBy.Side, Disabled: old, Hint: tips[0]),
            new(ChipLabel(HoldWord(HoldBy.Middle, 0), "hold.middle"), by == HoldBy.Middle, Disabled: old, Hint: tips[1]),
            new(ChipLabel(HoldWord(HoldBy.Corner, 0), "hold.corner"), by == HoldBy.Corner, Hint: tips[2]),
            new(ChipLabel(HoldWord(HoldBy.Own, 0), "hold.own"), by == HoldBy.Own, Disabled: old || !own, Hint: tips[3]),
        ], ShaperLocale.Get("panel.hold.label"), version: side);
        if (pick >= 0) PickHold((HoldBy)pick);
    }

    // The same as one button that steps through the choices: a Blueprint's page, and the Paste page of a card short of room.

    private float holdRowTall; // what the row of choices took when it was last drawn

    /// <summary>The order one button steps through: the four sides, the middle, the corner and, where there is one, its own point.</summary>
    private static HoldBy NextHold(HoldBy by, bool own) => by switch
    {
        HoldBy.Side => HoldBy.Middle,
        HoldBy.Middle => HoldBy.Corner,
        HoldBy.Corner when own => HoldBy.Own,
        _ => HoldBy.Side,
    };

    // That button's words and tip, made again when one of these changes.
    private ((int Words, HoldBy By, int Side, bool Old) For, string Label, string Tip)? stepWords;
    private (string Label, string Tip) HoldStepWords(HoldBy by, int side)
    {
        var now = (footerWords, by, side, !AimsShapes);
        if (stepWords is not { } kept || kept.For != now)
            stepWords = kept = (now, ShaperLocale.Get("panel.hold.card", HoldWord(by, side)), AimsShapes
                ? HoldTip(by, side) + " " + ShaperLocale.Get("panel.hold.press_next") : ShaperLocale.Get("panel.hold.old_server"));
        return (kept.Label, kept.Tip);
    }

    private RowButton HoldStepper()
    {
        var by = HeldBy;
        var (label, tip) = HoldStepWords(by, by == HoldBy.Side ? holdSide : 0);
        return new(ChipLabel(label, "hold.step"), Disabled: !AimsShapes, Hint: tip);
    }

    /// <summary>A press of that button for the copy in hand.</summary>
    internal void StepCopyHold()
    {
        var by = HeldBy;
        PickHold(by == HoldBy.Side && holdSide < 3 ? by : NextHold(by, OwnOfCopy is not null));
    }

    // ---- a Blueprint's page ----

    private bool InHandIs(BlueprintCard card) => armedTool is PanelTool { IsBlueprint: true } && heldCard == card.Key;

    // A server that keeps no points gives a Blueprint back without its own.
    private bool OwnPointOf(BlueprintCard card) => card.HasOwnPoint && ServerHoldsByPoint;

    /// <summary>What a Blueprint's page shows it is held by: what is in hand, else the player's pick for it, else its own point, else
    /// the remembered choice.</summary>
    internal HoldBy CardHold(BlueprintCard card) => InHandIs(card) ? HeldBy : !AimsShapes ? HoldBy.Corner
        : !OwnPointOf(card) ? Remembered : cardPick is { } pick && pick.Card == card.Key ? pick.By ?? Remembered : HoldBy.Own;

    /// <summary>A press of the one button of a Blueprint's page (<see cref="NextHold"/>'s order).</summary>
    internal void StepHold(BlueprintCard card)
    {
        lock (gate)
        {
            if (!AimsShapes) return;
            bool inHand = InHandIs(card);
            var by = CardHold(card);
            var own = inHand ? OwnOfCopy : null;
            bool hasOwn = inHand ? own is not null : OwnPointOf(card);
            if (by == HoldBy.Side && holdSide < 3) holdSide++;
            else
            {
                holdSide = 0;
                by = NextHold(by, hasOwn);
            }
            cardPick = (card.Key, hasOwn ? by : null);
            if (own is { } copy) copyPick = (copy.Made, by);
            else if (!hasOwn) Remember(by);
            HoldChanged();
        }
    }

    /// <summary>The Blueprint of <paramref name="card"/> is in hand, newly loaded: what was picked on its page goes for this copy.</summary>
    private void TakeCardPick(string? card)
    {
        heldCard = card;
        if (cardPick is { } pick && pick.Card == card && OwnOfCopy is { } own) copyPick = (own.Made, pick.By ?? Remembered);
    }

    // ---- the point of its own ----

    private sealed record ChosenSpot(CellPos Cell, CellBox Area);
    private volatile ChosenSpot? chosenSpot;

    /// <summary>The point set on the area marked now; null without one.</summary>
    internal CellPos? PointSet => PointOn(session.Selection.Selection);

    private CellPos? PointOn(SelectionWire? area) => area is not null && chosenSpot is { } spot && StaysOn(spot, area.Bounds) ? spot.Cell : null;

    /// <summary>Whether <paramref name="now"/> is the area the point was chosen on, though it grew, shrank, moved a little or has another
    /// shape by now, and the point is still on it. One chosen beside the area stays while it is near enough.</summary>
    private static bool StaysOn(ChosenSpot spot, in CellBox now)
    {
        var was = spot.Area;
        if (was == now) return true;
        if (!BoxMath.Overlaps(was, now)) return false;
        var both = BoxMath.Union(was, now);
        bool moved = (was.SizeX, was.SizeY, was.SizeZ) == (now.SizeX, now.SizeY, now.SizeZ);
        return (moved || both == was || both == now) && (now.Contains(spot.Cell) || !was.Contains(spot.Cell) && InReach(spot.Cell, now));
    }

    private static bool InReach(CellPos cell, in CellBox b) =>
        ClipboardArgs.PointInReach((long)cell.X - b.X, (long)cell.Y - b.Y, (long)cell.Z - b.Z, b.SizeX, b.SizeY, b.SizeZ);

    /// <summary>The marked area changed: the point goes on with it, or is forgotten when it was another area's. Panel lock held.</summary>
    private void ForgetPointElsewhere(SelectionWire? area)
    {
        if (chosenSpot is { } spot) chosenSpot = PointOn(area) is null ? null : spot with { Area = area!.Bounds };
    }

    private bool ServerHoldsByPoint => (session.ServerCan & ServerCan.HoldPoint) != 0;

    /// <summary>The next click in the world chooses the point.</summary>
    internal bool ChoosePoint()
    {
        lock (gate)
        {
            if (disposed || !session.Connected || !session.Grant.CanUse || !ServerHoldsByPoint || session.Selection.Selection is null || Job.Active) return false;
            session.PutOtherToolsAway();
            SyncArmedSettings();
            Drop();
            debounce.Cancel();
            armedTool = new PointTool(this); armedTab = ShaperTabs.Clipboard; toolRequested = false; armedFor = null;
            Close();
            Signals.Raise(UiSignal.ToolArmed, Clock(), ShaperLocale.Get("panel.hold.point"));
            Message = ShaperLocale.Get("panel.hold.point_click");
            return true;
        }
    }

    internal void ClearPoint()
    {
        lock (gate)
        {
            if (chosenSpot is null) return;
            chosenSpot = null;
            Drop(); Changed(); // a Cut's preview was asked for with it
        }
    }

    private void TakePoint(CellPos cell)
    {
        lock (gate)
        {
            if (disposed || armedTool is not PointTool) return;
            if (session.Selection.Selection is not { } area) { Disarm(); return; }
            if (!InReach(cell, area.Bounds))
            {
                Message = ShaperLocale.Get("panel.hold.point_far", SchemOperation.MaxFileOffsetReach);
                Say?.Invoke(Message);
                return;
            }
            chosenSpot = new(cell, area.Bounds);
            Disarm();
            OpenPanel();
            Changed();
            Message = ShaperLocale.Get("panel.hold.point_taken");
            EscapeToast(Message);
        }
    }

    /// <inheritdoc/>
    public ShaperArgs? WithHoldPoint(string op, ShaperArgs? args, SelectionWire? area)
    {
        // No lock: a brush's dab is sent from inside the dab gate's own.
        if (PointOn(area) is not { } point || args?.Get(ClipboardArgs.HoldKey) is not null) return args;
        bool takes = op is "copy" or "cut" || op == "schem" && args?.Get("action") == "save" && args.Get("clipboard") == "0";
        return takes && ServerHoldsByPoint ? (args ?? new ShaperArgs()).Set(ClipboardArgs.HoldKey, point) : args;
    }

    /// <summary>The point's row on the Copy and Cut pages: chosen in the world for the copy the marked area makes next.</summary>
    private void DrawPointRow(UiDraw ui, UiKit k)
    {
        if (!ServerHoldsByPoint) return;
        bool marked = session.Selection.Selection is not null;
        string tip = marked ? ShaperLocale.Get("panel.hold.point_hint") : ShaperLocale.Get("panel.hold.point_needs_area");
        if (PointSet is null)
        {
            if (ButtonRow(ui, k, "copy.point",
                [new(ChipLabel(ShaperLocale.Get("panel.hold.point_set_it"), "point.set"), Disabled: !marked, Hint: tip)],
                ShaperLocale.Get("panel.hold.point")) == 0) ChoosePoint();
            return;
        }
        int pick = ButtonRow(ui, k, "copy.point.set",
        [
            new(ChipLabel(ShaperLocale.Get("panel.hold.point_again"), "point.again"), Hint: tip),
            new(ChipLabel(ShaperLocale.Get("panel.hold.point_clear"), "point.clear"), Hint: ShaperLocale.Get("panel.hold.point_clear_hint")),
        ], ShaperLocale.Get("panel.hold.point_is_set"));
        if (pick == 0) ChoosePoint();
        else if (pick == 1) ClearPoint();
    }

    /// <summary>The same row among the Save Blueprint rows, for a Blueprint saved from the marked area.</summary>
    private void DrawPointSaveRow(UiDraw ui, UiKit k, float column)
    {
        bool set = PointSet is not null;
        CardRows.Label(ui, k, ShaperLocale.Get(set ? "panel.hold.point_is_set" : "panel.hold.point"), over: false, column, field: true); // text-keys: panel.hold.point_is_set, panel.hold.point
        if (CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get(set ? "panel.hold.point_again" : "panel.hold.point_set_it"), "save.point.set"), beside: true)) // text-keys: panel.hold.point_again, panel.hold.point_set_it
            ChoosePoint();
        if (ui.LastItem.Hovered) Hint(ShaperLocale.Get("panel.hold.point_hint"));
        if (!set) return;
        if (CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.hold.point_clear"), "save.point.clear"), beside: true)) ClearPoint();
        if (ui.LastItem.Hovered) Hint(ShaperLocale.Get("panel.hold.point_clear_hint"));
    }

    /// <summary>The next click chooses the point of the marked area; a right click or Esc leaves without one.</summary>
    private sealed class PointTool(ShaperPanel panel) : IShaperTool, IAimLookTool
    {
        private AimShape Spot => new(AimShapeKind.Point) { Chooses = panel.session.Selection.Selection?.Bounds };
        public string Name => ShaperLocale.Get("panel.hold.point");
        public string ClickHint => ShaperLocale.Get("panel.hold.point_click");
        public HandTool? InHand => new HandTool(HandKind.Shape, "", Name) { Click = ClickHint, State = ClickHint };
        public AimToolState AimLook => AimToolState.ForShape(Spot);
        public void Primary(ShaperToolClick click) => panel.TakePoint(Spot.Anchor(click.Cell, click.Ray));
        public bool Secondary(ShaperToolClick click) { panel.Disarm(); return true; }
        private (string Language, IReadOnlyList<ShaperHint> Words)? hints;
        public IReadOnlyList<ShaperHint>? Hints
        {
            get
            {
                string language = HandWords.Language;
                if (hints is not { } kept || kept.Language != language)
                    hints = kept = (language, [ShaperHint.Left(ShaperLocale.Get("hints.point.set")), ShaperHint.Right(ShaperLocale.Get("hints.point.leave"))]);
                return kept.Words;
            }
        }
    }
}
