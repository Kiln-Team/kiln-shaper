using KilnShaper.Client;
using KilnShaper.CommandLine;
using KilnShaper.Core.Ops;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Kiln;
using Xunit;
using Rig = KilnShaper.Tests.ModeToolPickingTests.Rig;

namespace KilnShaper.Tests;

/// <summary>Shift + the height key + wheel makes what is in the hand taller or flatter, and a floor is as thick as set: the card,
/// the ghost, the click's area and the server's cells agree.</summary>
[Collection("PanelBrushFactory")]
public sealed class ShapeHeightTests
{
    private static readonly CellPos At = new(40, 30, 50);
    private const string BoxFloor = "shapes.masonry.BoxFloor", RoundFloor = "shapes.masonry.RoundFloor";

    public static TheoryData<string> Shapes()
    {
        var data = new TheoryData<string>();
        foreach (var v in ShaperJobs.ById("shapes")!.Variants) data.Add(v.Id);
        return data;
    }

    public static TheoryData<string, int> Floors()
    {
        var data = new TheoryData<string, int>();
        foreach (var id in new[] { BoxFloor, RoundFloor })
            foreach (int thick in new[] { 1, 3, 32 }) data.Add(id, thick);
        return data;
    }

    // ---- the wheel ----

    [Theory, MemberData(nameof(Shapes))]
    public void The_wheel_changes_the_height_or_the_thickness_and_anything_else_is_lifted_as_before(string id)
    {
        var v = Variant(id);
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session);
        Assert.True(panel.Choose("shapes", id));
        var tool = panel.ArmedTool!;
        bool floor = id is BoxFloor or RoundFloor;
        bool tall = !floor && id is not ("shapes.sphere" or "shapes.hollowsphere" or "shapes.line");

        Assert.True(tool.TryWheel(2, KeyMods.Shift, vertical: true));

        var hand = tool.InHand!.Value;
        Assert.Equal(tall || floor, (hand.Keys & HandKeys.Tall) != 0);
        Assert.Equal((tall ? 10 : null, floor ? 3 : (int?)null, tall || floor ? 0 : 2), (hand.Height, hand.Thickness, hand.Lift));
        // the card's slider follows
        var card = panel.DraftFor(v).Parameters!;
        Assert.Equal((tall ? "10" : "8", floor ? "3" : null), (card["height"], card.GetValueOrDefault(ShaperToolIds.FloorThickness)));
        // the height key without Shift lifts it, as it always did; Shift without the height key is still its size
        Assert.True(tool.TryWheel(1, KeyMods.None, vertical: true));
        Assert.Equal(tall || floor ? 1 : 3, tool.InHand!.Value.Lift);
    }

    [Theory]
    [InlineData("shapes.cyl", 256)]
    [InlineData("shapes.ellipsoid", 256)]
    [InlineData(BoxFloor, 32)]
    [InlineData(RoundFloor, 32)]
    public void The_wheel_stops_where_the_card_s_slider_stops(string id, int most)
    {
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session);
        Assert.True(panel.Choose("shapes", id));
        var tool = panel.ArmedTool!;
        int Value() => tool.InHand!.Value.Height ?? tool.InHand!.Value.Thickness!.Value;

        Assert.True(tool.TryWheel(1000, KeyMods.Shift, vertical: true));
        Assert.Equal(most, Value());
        Assert.True(tool.TryWheel(-1000, KeyMods.Shift, vertical: true));
        Assert.Equal(1, Value());
    }

    [Theory]
    [InlineData("clearcube")]
    [InlineData("paste")]
    public void A_clear_cube_and_a_copy_are_lifted_with_Shift_too(string op)
    {
        var session = new PanelSessionTests.Session { Copy = new CellBox(0, 0, 0, 3, 3, 3) };
        using var panel = Panel(session);
        Assert.True(panel.ArmTool(new(op, Parameters: new Dictionary<string, string> { ["size"] = "5" })));

        Assert.True(panel.ArmedTool!.TryWheel(2, KeyMods.Shift, vertical: true));

        var hand = panel.ArmedTool!.InHand!.Value;
        Assert.Equal((2, false), (hand.Lift, (hand.Keys & HandKeys.Tall) != 0));
    }

    [Theory]
    [InlineData("shapes.cyl", 8, 10)]
    [InlineData("shapes.ellipsoid", 8, 10)]
    [InlineData("shapes.masonry.BoxSolid", 8, 10)]
    [InlineData(BoxFloor, 1, 3)]
    [InlineData(RoundFloor, 1, 3)]
    public void A_set_down_shape_is_built_again_where_it_stands(string id, int before, int after)
    {
        var v = Variant(id);
        long now = 1000;
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session, () => now);
        Assert.True(panel.Choose("shapes", id));
        var tool = panel.ArmedTool!;
        tool.Primary(new(At, false, KeyMods.None, false));
        var first = session.Sent.Last(s => s.Op == v.Op);
        session.Surface(first.Id, 1);
        session.AnswerWith(first.Id, v.Op, "Ready", ShaperArgs.Empty);
        panel.Tick();
        Assert.Equal(PreviewPhase.Ready, panel.State.Phase);

        Assert.True(tool.TryWheel(2, KeyMods.Shift, vertical: true));
        now += 1000;
        panel.Tick();

        var again = session.Sent.Last(s => s.Op == v.Op);
        Assert.NotEqual(first.Id, again.Id);
        CellBox a = first.Selection!.Bounds, b = again.Selection!.Bounds;
        Assert.Equal((before, after), (a.SizeY, b.SizeY));
        Assert.Equal((a.X, a.Z, a.SizeX, a.SizeZ), (b.X, b.Z, b.SizeX, b.SizeZ));
        // the foot stays; the Oval grows round its middle, as with its slider
        Assert.Equal(v.Op == "ellipsoid" ? a.Y - 1 : a.Y, b.Y);
    }

    [Fact]
    public async Task A_fast_wheel_keeps_Enter_off_the_previous_floor_until_the_last_thickness_is_ready()
    {
        long now = 1000;
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session, () => now);
        Assert.True(panel.Choose("shapes", BoxFloor));
        var tool = panel.ArmedTool!;
        tool.Primary(new(At, false, KeyMods.None, false));
        Assert.True(tool.TryWheel(2, KeyMods.Shift, vertical: true));
        var first = session.Sent[^1];
        Assert.Equal(3, first.Selection!.Bounds.SizeY);
        Assert.True(tool.TryWheel(1, KeyMods.Shift, vertical: true));
        session.Surface(first.Id, 1);
        session.AnswerWith(first.Id, first.Op, "Ready", ShaperArgs.Empty);
        panel.Tick();
        Assert.Equal(PreviewPhase.Ready, panel.State.Phase);
        Assert.False(panel.Apply());

        now += 1000;
        panel.Tick();
        var last = session.Sent[^1];
        Assert.NotEqual(first.Id, last.Id);
        Assert.Equal(4, last.Selection!.Bounds.SizeY);
        session.Surface(last.Id, 1);
        session.AnswerWith(last.Id, last.Op, "Ready", ShaperArgs.Empty);
        panel.Tick();
        Assert.Equal(PreviewPhase.Ready, panel.State.Phase);
        Assert.True(panel.Apply());
        var sent = session.Sent[^1];
        Assert.Equal(last.Selection, sent.Selection);
        Assert.False(sent.Flags.HasFlag(RequestFlags.Preview));
        var cells = await Build(false, new ShaperRequest(1, sent.Op, sent.Selection, sent.Args, sent.Flags, sent.Seed));
        AssertRows(cells, At.Y, 4, 81);
    }

    // ---- a thick floor ----

    [Theory, MemberData(nameof(Floors))]
    public async Task An_aimed_floor_is_as_thick_as_set_in_the_ghost_the_preview_and_the_world(string id, int thick)
    {
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session);
        Assert.True(panel.Choose("shapes", id));
        var tool = panel.ArmedTool!;
        if (thick > 1) Assert.True(tool.TryWheel(thick - 1, KeyMods.Shift, vertical: true));
        var ghost = ((IAimLookTool)tool).AimLook.Shape!.Value.Box(At);

        tool.Primary(new(At, false, KeyMods.None, false));

        var sent = session.Sent.Last(s => s.Op == "masonry");
        var box = sent.Selection!.Bounds;
        Assert.Equal((ghost, ghost), (box, panel.PreviewInHand.Box!.Value));
        // the first row stays on the aimed cell: it grows upward
        Assert.Equal((At.Y, thick, 9, 9), (box.Y, box.SizeY, box.SizeX, box.SizeZ));
        var cells = await Build(false, new ShaperRequest(1, sent.Op, sent.Selection, sent.Args, RequestFlags.None, sent.Seed));
        AssertRows(cells, box.Y, thick, id == BoxFloor ? 81 : null);
    }

    [Theory]
    [InlineData(BoxFloor, 3, 3)]
    [InlineData(BoxFloor, 32, 4)]
    [InlineData(RoundFloor, 1, 1)]
    [InlineData(RoundFloor, 32, 4)]
    public async Task In_a_marked_area_a_floor_is_its_lowest_rows_and_never_more_than_the_area(string id, int thick, int rows)
    {
        var area = new CellBox(20, 10, 20, 9, 4, 9);
        long now = 1000;
        var session = new PanelSessionTests.Session { Selection = new(2, new(SelectionShape.Cuboid, area, 1, []), new(20, 10, 20), new(28, 13, 28), 324) };
        using var panel = Panel(session, () => now);
        Assert.True(panel.Choose("shapes", id));
        if (thick > 1) Assert.True(panel.ArmedTool!.TryWheel(thick - 1, KeyMods.Shift, vertical: true));
        panel.FitMarkedArea(true);
        Assert.True(panel.Choose("shapes", id));
        now += 1000;
        panel.Tick();

        var sent = session.Sent.Last(s => s.Op == "masonry");
        Assert.Equal(area, sent.Selection!.Bounds);
        var cells = await Build(false, new ShaperRequest(1, sent.Op, sent.Selection, sent.Args, RequestFlags.None, sent.Seed));
        AssertRows(cells, area.Y, rows, id == BoxFloor ? 81 : null);
        // the card says why it isn't as thick as set
        Assert.Equal(thick > rows ? 4 : null, panel.FloorStopsAt(Variant(id)));
        panel.FitMarkedArea(false);
        Assert.Null(panel.FloorStopsAt(Variant(id)));
    }

    [Theory]
    [InlineData("BoxFloor")]
    [InlineData("RoundFloor")]
    public async Task A_card_of_before_sends_a_height_and_a_thickness_and_still_gets_one_row(string kind)
    {
        var box = new CellBox(36, 30, 46, 9, 6, 9);
        var cells = await Build(false, new ShaperRequest(1, "masonry", new(SelectionShape.Cuboid, box, 1, []),
            new ShaperArgs().Set("material", 9).Set("kind", kind).Set("radius", 4).Set("height", 8).Set("thickness", 5), RequestFlags.None, 1));
        AssertRows(cells, box.Y, 1, kind == "BoxFloor" ? 81 : null);
    }

    [Theory]
    [InlineData("floor", "9", "thickness=3")]
    [InlineData("masonry", "9", "floor", "thickness=3")]
    public async Task A_typed_floor_takes_a_thickness(params string[] words)
    {
        var typed = ShaperCommandLine.Parse(words, null, false, out _);
        Assert.NotNull(typed);
        ShaperRequest Corner(uint id, string op, CellPos at) => new(id, op, null, new ShaperArgs().Set("pos", at), RequestFlags.None, 0);

        var cells = await Build(true, Corner(1, "pos1", new(0, 10, 0)), Corner(2, "pos2", new(8, 15, 8)),
            new(3, typed.Op, null, typed.Args, typed.Flags, 1));

        AssertRows(cells, 10, 3, 81);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("33")]
    [InlineData("2000000000")]
    [InlineData("tall")]
    public async Task A_thickness_outside_the_slider_is_refused_and_nothing_is_built(string asked)
    {
        var (pipe, world) = Server();
        var outcome = await pipe.Submit(new ShaperCaller(new EntityId(5), "root"), new ShaperRequest(1, "masonry",
            new(SelectionShape.Cuboid, new(0, 0, 0, 3, 3, 3), 1, []), new ShaperArgs().Set("material", 9).Set("kind", "BoxFloor").Set(ShaperToolIds.FloorThickness, asked),
            RequestFlags.None, 1));

        Assert.False(outcome.Ok);
        Assert.Contains(ShaperLocale.Get("ops.numbers.thickness"), outcome.Text);
        Assert.Empty(world.Written);
    }

    [Fact]
    public void A_server_of_before_gets_no_slider_no_thickness_and_one_row()
    {
        var session = new PanelSessionTests.Session { ServerCan = ServerCan.All & ~ServerCan.ThickFloors };
        using var panel = Panel(session);
        var v = Variant(BoxFloor);
        Assert.False(ShaperPanel.ShapeRows.Of(v, false, true, floors: false).Thickness);
        Assert.True(panel.Choose("shapes", BoxFloor));
        var tool = panel.ArmedTool!;

        Assert.True(tool.TryWheel(3, KeyMods.Shift, vertical: true));

        var hand = tool.InHand!.Value;
        Assert.Equal((null, false, 3), (hand.Thickness, (hand.Keys & HandKeys.Tall) != 0, hand.Lift));
        Assert.False(panel.DraftFor(v).Parameters!.ContainsKey(ShaperToolIds.FloorThickness));
        Assert.Equal(1, ((IAimLookTool)tool).AimLook.Shape!.Value.Box(At)!.Value.SizeY);
    }

    [Fact]
    public void A_floor_s_thickness_is_its_own()
    {
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session);
        Assert.True(panel.Choose("shapes", BoxFloor));
        Assert.True(panel.ArmedTool!.TryWheel(4, KeyMods.Shift, vertical: true));

        foreach (var other in new[] { RoundFloor, "shapes.hollowsphere", "shapes.arch", "shapes.line" })
        {
            Assert.True(panel.Choose("shapes", other));
            var p = panel.DraftFor(Variant(other)).Parameters!;
            Assert.Equal("1", other == RoundFloor ? p[ShaperToolIds.FloorThickness] : p["thickness"]);
        }
        Assert.True(panel.Choose("shapes", BoxFloor));
        Assert.Equal(5, panel.ArmedTool!.InHand!.Value.Thickness);
    }

    // ---- the player finds it ----

    [Theory]
    [InlineData("shapes.cyl", "hints.taller_flatter")]
    [InlineData("shapes.wedge", "hints.taller_flatter")]
    [InlineData(BoxFloor, "panel.row.thickness")]
    [InlineData("shapes.sphere", null)]
    [InlineData("shapes.line", null)]
    public void The_hint_row_names_the_keys_where_the_shape_has_them(string id, string? words) => ModeToolPickingTests.Run(r =>
    {
        r.Client.Shortcuts.Register();
        Assert.True(r.Panel.Choose("shapes", id));
        r.Panel.Close();
        r.Tick();

        var hints = r.Hints.Top!.Hints;
        var named = hints.Where(h => h.Input == ShaperHintInput.Wheel && h.Key.Contains('+')).ToArray();
        if (words is null) Assert.Empty(named);
        else
        {
            var hint = Assert.Single(named);
            Assert.Equal((ShaperLocale.Get(words), "Shift + Q"), (hint.Label, hint.Key));
            // it stands beside the size's, and a full row keeps it over the tools' key
            var kept = ShaperHintBoard.Lay(new(hints), 4000, 1080, 1, (text, size) => text.Length * size / 2);
            Assert.Contains(kept, p => p.Text == hint.Label);
            Assert.Contains(kept, p => p.Text == ShaperLocale.Get("hints.size"));
        }
    });

    [Fact]
    public void The_keys_reach_the_shape_in_the_hand_and_a_changed_key_is_named() => ModeToolPickingTests.Run(r =>
    {
        r.Client.Shortcuts.Register();
        Assert.True(r.Panel.Choose("shapes", "shapes.cyl"));
        r.Panel.Close();
        r.Input.Key(new(ShaperInput.Q, 0, KeyMods.None, true, false, false, false));
        r.Input.Options.OnWheel!(new(1, false, KeyMods.Shift));
        r.Tick();
        Assert.Equal((9, 0), (r.Client.Hand!.Tool.Height, r.Client.Hand.Tool.Lift));
        r.Input.Key(new(ShaperInput.Q, 0, KeyMods.None, false, false, false, false));

        Assert.True(KeyBindings.Rebind("kiln-shaper.tool.height", "V"));
        r.Tick();
        Assert.Contains(r.Hints.Top!.Hints, h => h is { Input: ShaperHintInput.Wheel, Key: "Shift + V" });
        r.Input.Press(0x56, KeyMods.Shift);
        r.Input.Options.OnWheel!(new(1, false, KeyMods.Shift));
        r.Tick();
        Assert.Equal((10, 0), (r.Client.Hand.Tool.Height, r.Client.Hand.Tool.Lift));
        r.Input.Release(0x56);

        Assert.True(KeyBindings.Rebind("kiln-shaper.tool.grow", "J"));
        Assert.True(KeyBindings.Rebind("kiln-shaper.tool.shrink", "K"));
        r.Tick();
        Assert.Contains(r.Hints.Top!.Hints, h => h is { Input: ShaperHintInput.Key, Key: "V + J / K" });
        r.Input.Press(0x56);
        r.Input.Press(0x4A);
        r.Tick();
        Assert.Equal(11, r.Client.Hand.Tool.Height);
        r.Input.Release(0x4A);
        r.Input.Release(0x56);
    });

    // ---- helpers ----

    private static JobVariant Variant(string id) => ShaperJobs.ById("shapes")!.Variants.Single(v => v.Id == id);

    private static ShaperPanel Panel(PanelSessionTests.Session session, Func<long>? clock = null)
    {
        var panel = new ShaperPanel(session) { Clock = clock ?? (() => 1000), EscapeToast = _ => { } };
        panel.SetMaterials([new(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4))]);
        panel.SetGrid(.5, default);
        panel.SetMaterial(9);
        return panel;
    }

    // Filled rows from y up, each the same, and nothing else.
    private static void AssertRows(List<CellPos> cells, int y, int rows, int? perRow)
    {
        var layers = cells.GroupBy(c => c.Y).OrderBy(g => g.Key).ToArray();
        Assert.Equal(Enumerable.Range(y, rows), layers.Select(g => g.Key));
        var first = layers[0].Select(c => (c.X, c.Z)).ToHashSet();
        Assert.All(layers, g => Assert.True(first.SetEquals(g.Select(c => (c.X, c.Z)))));
        if (perRow is { } count) Assert.Equal(count, first.Count);
        else Assert.InRange(first.Count, 40, 80); // round: less than its square
    }

    private static (RequestPipeline Pipe, FakeWorld World) Server()
    {
        var world = new FakeWorld();
        var perms = new FakePermissions();
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        perms.Grant(new EntityId(5), ShaperNodes.Admin);
        return (new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies()), world);
    }

    // The cells the real server operation builds.
    private static async Task<List<CellPos>> Build(bool typed, params ShaperRequest[] requests)
    {
        var (pipe, world) = Server();
        foreach (var request in requests)
        {
            var outcome = await pipe.Submit(new ShaperCaller(new EntityId(5), "root", FromCommand: typed), request);
            Assert.True(outcome.Ok, outcome.Text);
        }
        return world.Written.Where(c => c.Value.Fill != 0 || c.Value.IsBuilding).Select(c => c.Key).ToList();
    }
}
