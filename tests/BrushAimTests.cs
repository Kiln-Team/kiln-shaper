using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.PlanView;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Owner bug 12-04: "brushes appear to count your cameras distance from what it is brushing, it should apply the
/// stroke and effects on what it lands on". A dab follows the camera ray to the first ground or block (server side,
/// Kiln.Queries' voxel ray, at most <see cref="BrushAim.ReachMetres"/>), never a point in the air at the camera's distance.</summary>
public sealed class BrushAimTests
{
    private static readonly EntityId Root = new(5);
    private readonly FakeWorld world = new();
    private readonly FakeReplies replies = new();
    private readonly ShaperServerSettings settings = new();
    private readonly RequestPipeline pipeline;
    private uint nextId;

    public BrushAimTests()
    {
        var registry = new OperationRegistry();
        var permissions = new FakePermissions();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        pipeline = new(services, new ShaperPolicy(permissions, () => settings), replies, () => 0);
        permissions.Grant(Root, ShaperNodes.Admin);
    }

    private Task<OperationOutcome> Dab(params string[] args)
    {
        var a = new ShaperArgs();
        foreach (string word in args)
        {
            int eq = word.IndexOf('=');
            a.Set(word[..eq], word[(eq + 1)..]);
        }
        return pipeline.Submit(new ShaperCaller(Root, "tester"), new ShaperRequest(++nextId, "brush", null, a, RequestFlags.None, 72));
    }

    private static string Ray(double ox, double oy, double oz, double tx, double ty, double tz)
    {
        var d = Vector3.Normalize(new Vector3((float)(tx - ox), (float)(ty - oy), (float)(tz - oz)));
        return BrushAim.FormatRay(new WorldPosition(ox, oy, oz), d);
    }

    /// <summary>The dab's centre, from the box the kernel read (the centre ± size + 1).</summary>
    private CellPos LastCentre(int size)
    {
        var read = world.Reads[^1];
        return new CellPos(read.X + size + 1, read.Y + size + 1, read.Z + size + 1);
    }

    // Ground: every cell below world y = 0 is solid as far as the ray looks; real cells near where the tests aim.
    private void FlatGround()
    {
        world.Solid = c => c.Y < 0;
        foreach (int cz in new[] { 0, 200 })
        for (int x = -4; x <= 4; x++)
        for (int z = cz - 4; z <= cz + 4; z++)
        for (int y = -3; y <= -1; y++)
            world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
    }

    [Fact]
    public async Task A_crosshair_miss_at_long_range_still_lands_on_the_surface_cell()
    {
        FlatGround();
        // About 102 m away: far past the game crosshair's 7-31 m reach.
        var r = await Dab("kind=dig", "size=1", $"ray={Ray(0.25, 20, 0.1, 0.25, 0, 100.1)}");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(new CellPos(0, -1, 200), LastCentre(1)); // the ground cell the ray met, not a point in the air
        Assert.Single(world.Rays);
    }

    [Fact]
    public async Task The_centre_does_not_change_with_camera_distance()
    {
        FlatGround();
        var dir = Vector3.Normalize(new Vector3(0, -20, 100));
        var far = new WorldPosition(0.25, 20, 0.1);
        var near = new WorldPosition(far.X + dir.X * 60, far.Y + dir.Y * 60, far.Z + dir.Z * 60);
        Assert.True((await Dab("kind=dig", "size=1", "ray=" + BrushAim.FormatRay(far, dir))).Ok);
        var fromFar = LastCentre(1);
        FlatGround(); // the second dab meets the same untouched ground
        Assert.True((await Dab("kind=dig", "size=1", "ray=" + BrushAim.FormatRay(near, dir))).Ok);
        Assert.Equal(fromFar, LastCentre(1));
    }

    [Fact]
    public async Task No_hit_within_reach_makes_no_dab_and_says_aim_at_the_ground()
    {
        FlatGround();
        var sky = await Dab("kind=add", "size=1", "material=9", $"ray={Ray(0, 2, 0, 0, 50, 10)}");
        Assert.False(sky.Ok);
        Assert.Equal(RefusalCode.Nothing, sky.Code);
        Assert.Equal(BrushAim.NothingHit, sky.Text);
        // Ground 150 m away is past the brush's reach.
        var far = await Dab("kind=add", "size=1", "material=9", $"ray={Ray(0, 1, 0, 0, -0.01, 150)}");
        Assert.Equal(RefusalCode.Nothing, far.Code);
        Assert.Empty(world.Reads);
        world.AssertUntouched();
    }

    [Theory]
    [InlineData("dig", -1)]
    [InlineData("smooth", -1)]
    [InlineData("paint", -1)]
    [InlineData("replace", -1)]
    [InlineData("flatten", -1)]
    [InlineData("add", 0)] // Add builds on the cell in front of the face it hit
    public async Task Each_brush_centres_on_its_own_cell(string kind, int y)
    {
        FlatGround();
        var r = await Dab($"kind={kind}", "size=1", "material=9", "from=5", $"ray={Ray(0.25, 10, 0.25, 0.25, 0, 0.25)}");
        Assert.NotEqual(BrushAim.NothingHit, r.Text); // flat ground may give smooth and flatten nothing to change
        Assert.Equal(new CellPos(0, y, 0), LastCentre(1));
    }

    [Fact]
    public async Task Add_takes_the_cell_in_front_of_the_face_it_hit_on_a_wall()
    {
        world.Solid = c => c.X >= 10; // a wall facing -x at world x = 5
        var r = await Dab("kind=add", "size=1", "material=9", $"ray={Ray(0, 1.25, 0.25, 20, 1.25, 0.25)}");
        Assert.NotEqual(BrushAim.NothingHit, r.Text);
        Assert.Equal(new CellPos(9, 2, 0), LastCentre(1));
        await Dab("kind=dig", "size=1", $"ray={Ray(0, 1.25, 0.25, 20, 1.25, 0.25)}");
        Assert.Equal(new CellPos(10, 2, 0), LastCentre(1));
    }

    [Fact]
    public async Task Lift_moves_a_landed_dab_up_or_down()
    {
        FlatGround();
        await Dab("kind=dig", "size=1", "lift=3", $"ray={Ray(0.25, 10, 0.25, 0.25, 0, 0.25)}");
        Assert.Equal(new CellPos(0, 2, 0), LastCentre(1));
    }

    [Fact]
    public async Task Flatten_keeps_the_height_of_the_first_landing_for_the_whole_stroke()
    {
        for (int x = -4; x <= 14; x++)
        for (int z = -4; z <= 4; z++)
        for (int y = -2; y <= -1; y++)
            world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        for (int y = 0; y <= 3; y++) world.Cells[new(10, y, 0)] = Voxel.Of(5, 255); // a pillar
        string ground = Ray(0.25, 10, 0.25, 0.25, 0, 0.25), pillar = Ray(5.25, 10, 0.25, 5.25, 0, 0.25);
        // Flat ground already is level: those dabs change nothing, but they set the stroke's height.
        await Dab("kind=flatten", "size=1", "stroke=7", "ray=" + ground);
        await Dab("kind=flatten", "size=1", "stroke=8", "ray=" + pillar); // a new stroke: its own height
        Assert.Equal(255, world.Cells[new(10, 3, 0)].Fill);
        await Dab("kind=flatten", "size=1", "stroke=9", "ray=" + ground);
        Assert.True((await Dab("kind=flatten", "size=1", "stroke=9", "ray=" + pillar)).Ok); // same stroke: the first height
        Assert.Equal(0, world.Cells.GetValueOrDefault(new(10, 3, 0)).Fill);
    }

    [Fact]
    public async Task Without_the_server_ray_a_dab_uses_the_crosshair_cell_and_otherwise_makes_no_change()
    {
        FlatGround();
        world.RaysKnown = false;
        Assert.True((await Dab("kind=dig", "size=1", "at=4,-1,4", $"ray={Ray(0.25, 10, 0.25, 0.25, 0, 0.25)}")).Ok);
        Assert.Equal(new CellPos(4, -1, 4), LastCentre(1));
        int reads = world.Reads.Count;
        var none = await Dab("kind=dig", "size=1", $"ray={Ray(0.25, 10, 0.25, 0.25, 0, 0.25)}");
        Assert.False(none.Ok);
        Assert.Equal(reads, world.Reads.Count);
    }

    [Theory]
    [InlineData("1,2,3")]
    [InlineData("1,2,3,0,0,0")]
    [InlineData("1,2,NaN,0,-1,0")]
    [InlineData("1,2,3,0,-Infinity,0")]
    public async Task A_bad_ray_is_refused_before_anything_is_read(string ray)
    {
        FlatGround();
        var r = await Dab("kind=dig", "size=1", "ray=" + ray);
        Assert.Equal(RefusalCode.BadArguments, r.Code);
        Assert.Empty(world.Rays);
        Assert.Empty(world.Reads);
    }

    // ---- the client ----

    private static ShaperArgs Settings(string kind) => new ShaperArgs().Set("kind", kind).Set("radius", 2).Set("strength", .5).Set("pattern", "9");

    private static BrushDabTool Tool(IShaperSession session, string kind) =>
        new(session, new PanelDraft("brush", Parameters: Settings(kind).Items.ToDictionary()));

    [Fact]
    public void A_dab_sends_the_camera_ray_and_the_crosshair_cell_that_fits_its_brush()
    {
        var session = new PanelSessionTests.Session();
        var ray = new AimRay(new WorldPosition(1, 2, 3), Vector3.UnitZ, Solid: new CellPos(4, -1, 6), Outside: new CellPos(4, 0, 6));
        Tool(session, "dig").Primary(new ShaperToolClick(new CellPos(4, 0, 6), false, KeyMods.None, false) { Ray = ray });
        Tool(session, "add").Primary(new ShaperToolClick(new CellPos(4, -1, 6), false, KeyMods.None, false) { Ray = ray });
        Assert.Equal("4,-1,6", session.Sent[0].Args.Get("at"));
        Assert.Equal("4,0,6", session.Sent[1].Args.Get("at"));
        Assert.True(BrushAim.TryParseRay(session.Sent[0].Args.Get(BrushAim.RayKey), out var origin, out var dir));
        Assert.Equal(new WorldPosition(1, 2, 3), origin);
        Assert.Equal(Vector3.UnitZ, dir);
    }

    [Fact]
    public void Past_the_crosshair_s_reach_a_dab_sends_only_the_ray_never_the_air_point()
    {
        var session = new PanelSessionTests.Session();
        var ray = new AimRay(new WorldPosition(1, 2, 3), Vector3.UnitZ);
        Tool(session, "dig").Primary(new ShaperToolClick(new CellPos(9, 9, 9), true, KeyMods.None, false) { Ray = ray });
        var sent = Assert.Single(session.Sent);
        Assert.NotNull(sent.Args.Get(BrushAim.RayKey));
        Assert.Null(sent.Args.Get("at"));
        Assert.Null(sent.Args.Get("center"));
    }

    [Fact]
    public void No_hit_and_no_ray_sends_no_dab()
    {
        var session = new PanelSessionTests.Session();
        Tool(session, "add").Primary(new ShaperToolClick(new CellPos(9, 9, 9), true, KeyMods.None, false));
        Assert.Empty(session.Sent);
    }

    [Fact]
    public void A_press_starts_a_new_stroke_and_its_repeats_keep_it()
    {
        var session = new PanelSessionTests.Session();
        var tool = Tool(session, "flatten");
        var click = new ShaperToolClick(new CellPos(0, 0, 0), false, KeyMods.None, false);
        tool.Primary(click);
        tool.Primary(click with { Repeat = true });
        tool.Primary(click);
        long first = session.Sent[0].Args.GetLong(BrushAim.StrokeKey), repeat = session.Sent[1].Args.GetLong(BrushAim.StrokeKey);
        Assert.NotEqual(0, first);
        Assert.Equal(first, repeat);
        Assert.NotEqual(first, session.Sent[2].Args.GetLong(BrushAim.StrokeKey));
    }

    [Fact]
    public void Q_and_the_wheel_lift_a_landed_dab()
    {
        var session = new PanelSessionTests.Session();
        var tool = Tool(session, "dig");
        Assert.True(tool.TryWheel(2, KeyMods.None, vertical: true));
        var ray = new AimRay(new WorldPosition(1, 2, 3), Vector3.UnitZ, Solid: new CellPos(4, -1, 6), Outside: new CellPos(4, 0, 6));
        tool.Primary(new ShaperToolClick(new CellPos(4, 0, 6), false, KeyMods.None, false) { Ray = ray });
        Assert.Equal("4,1,6", session.Sent[0].Args.Get("at"));
        Assert.Equal(2, session.Sent[0].Args.GetInt(BrushAim.LiftKey));
    }

    [Fact]
    public void The_brush_ray_starts_at_the_character_so_near_and_far_cameras_cast_the_same_ray()
    {
        var f = Vector3.Normalize(new Vector3(0, -1, 2));
        var pivot = new WorldPosition(10, 5, 10);
        WorldPosition Camera(double d) => new(pivot.X - f.X * d, pivot.Y - f.Y * d, pivot.Z - f.Z * d);
        var near = ShaperAim.BrushRayOrigin(Camera(2), f, 2);
        var far = ShaperAim.BrushRayOrigin(Camera(9), f, 9);
        Assert.Equal(pivot.X, near.X, 4); Assert.Equal(pivot.Y, near.Y, 4); Assert.Equal(pivot.Z, near.Z, 4);
        Assert.Equal(near.X, far.X, 4); Assert.Equal(near.Y, far.Y, 4); Assert.Equal(near.Z, far.Z, 4);
        // A missing or silly camera distance never moves the start far from the camera.
        Assert.Equal(Camera(9), ShaperAim.BrushRayOrigin(Camera(9), f, double.NaN));
        var capped = ShaperAim.BrushRayOrigin(Camera(9), f, 1000);
        Assert.InRange(Math.Abs(capped.Z - Camera(9).Z), 0, ShaperAim.MaxCameraSkipMetres + 0.01);
    }

    [Fact]
    public void The_crosshair_s_ground_cells_are_the_cell_hit_and_the_one_in_front_of_its_face()
    {
        var g = ShaperGrid.Default;
        // The game moves its point 1 cm either way: both give the same cells.
        foreach (double y in new[] { 1.99, 2.01 })
        {
            var (solid, outside) = ShaperAim.GroundCells(g, new WorldPosition(1.2, y, 1.2), Vector3.UnitY);
            Assert.Equal(new CellPos(2, 3, 2), solid);
            Assert.Equal(new CellPos(2, 4, 2), outside);
        }
    }

    [Fact]
    public void The_aim_at_the_ground_hint_shows_once_per_stroke()
    {
        var hint = new HintOnce(quietMs: 1500);
        Assert.True(hint.Show("Aim at the ground to brush.", 0));
        Assert.False(hint.Show("Aim at the ground to brush.", 100));
        Assert.False(hint.Show("Aim at the ground to brush.", 1400)); // still the same held stroke
        Assert.True(hint.Show("Aim at the ground to brush.", 3000));  // a quiet gap: a new stroke
        Assert.True(hint.Show("Something else.", 3100));
    }

    [Fact]
    public async Task Held_dig_stops_when_the_next_thing_behind_is_much_farther_away()
    {
        // A foreground wall at z = 20..22 (10..11 m) and a tower far behind at z = 80..86 (40..43 m).
        for (int z = 20; z <= 22; z++)
        for (int x = -2; x <= 2; x++)
        for (int y = -2; y <= 2; y++)
            world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        for (int z = 80; z <= 86; z++)
        for (int x = -2; x <= 2; x++)
        for (int y = -2; y <= 2; y++)
            world.Cells[new(x, y, z)] = Voxel.Of(9, 255);
        string along = Ray(0.25, 0.25, 0.25, 0.25, 0.25, 60);
        string sky = Ray(0.25, 0.25, 0.25, 0.25, 50, 0.25);

        // Dab 1 hits the wall at 10 m and clears it (radius 2 = 1 m -> cells z=18..22).
        var first = await Dab("kind=dig", "size=2", "stroke=42", "ray=" + along);
        Assert.True(first.Ok, first.Text);
        // An intermediate sky miss keeps the stroke's distance, so sweeping back onto the tower still stops.
        var miss = await Dab("kind=dig", "size=2", "stroke=42", "ray=" + sky);
        Assert.Equal(RefusalCode.Nothing, miss.Code);
        Assert.Null(miss.Data?.Get(BrushAim.StoppedKey));
        // Dab 2's ray now reaches the tower at 40 m (+30 m > limit 7 m): stops without touching the tower.
        var stopped = await Dab("kind=dig", "size=2", "stroke=42", "ray=" + along);
        Assert.False(stopped.Ok);
        Assert.Equal(RefusalCode.Nothing, stopped.Code);
        Assert.Equal("1", stopped.Data?.Get(BrushAim.StoppedKey));
        Assert.Equal(BrushAim.DigGap, stopped.Text);
        Assert.Equal(255, world.Cells[new(0, 0, 80)].Fill);
        // Further repeats of the same stroke are also stopped, even if aimed closer again.
        world.Cells[new(0, 0, 20)] = Voxel.Of(5, 255);
        var again = await Dab("kind=dig", "size=2", "stroke=42", "ray=" + along);
        Assert.False(again.Ok);
        Assert.Equal("1", again.Data?.Get(BrushAim.StoppedKey));
        Assert.Equal(255, world.Cells[new(0, 0, 20)].Fill);
        // Releasing and pressing again (a new stroke) digs the tower normally.
        world.Cells.Remove(new(0, 0, 20));
        Assert.True((await Dab("stroke.end=1", "stroke=42")).Ok);
        var fresh = await Dab("kind=dig", "size=2", "stroke=43", "ray=" + along);
        Assert.True(fresh.Ok, fresh.Text);
        Assert.Equal(0, world.Cells.GetValueOrDefault(new(0, 0, 80)).Fill);
    }

    [Fact]
    public async Task Held_dig_tunnels_smoothly_and_previews_or_other_brushes_are_not_stopped()
    {
        // Continuous solid rock from z = 20 to z = 60 (10 m to 30 m): tunneling advances ~1-2 m per dab.
        for (int z = 20; z <= 60; z++)
        for (int x = -3; x <= 3; x++)
        for (int y = -3; y <= 3; y++)
            world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        string along = Ray(0.25, 0.25, 0.25, 0.25, 0.25, 60);
        for (int step = 0; step < 5; step++)
            Assert.True((await Dab("kind=dig", "size=2", "stroke=50", "ray=" + along)).Ok);

        // A hologram preview at a far spot never trips or alters a running Dig stroke.
        for (int z = 120; z <= 122; z++) world.Cells[new(6, 0, z)] = Voxel.Of(5, 255);
        string pastTunnel = Ray(3.25, 0.25, 0.25, 3.25, 0.25, 80);
        var previewArgs = new ShaperArgs().Set("kind", "dig").Set("size", "2").Set("stroke", "50").Set("ray", pastTunnel);
        var preview = await pipeline.Submit(new ShaperCaller(Root, "tester"),
            new ShaperRequest(++nextId, "brush", null, previewArgs, RequestFlags.Preview, 72));
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(new CellPos(6, 0, 120), preview.Data?.GetCell(BrushAim.LandedKey));
        // The real stroke still digs at the tunnel front.
        Assert.True((await Dab("kind=dig", "size=2", "stroke=50", "ray=" + along)).Ok);

        // Other brushes (e.g. Paint) are not stopped by a distance jump.
        world.Cells.Clear();
        world.Cells[new(0, 0, 20)] = Voxel.Of(5, 255);
        world.Cells[new(0, 0, 100)] = Voxel.Of(5, 255);
        Assert.True((await Dab("kind=paint", "size=1", "material=9", "stroke=60", "ray=" + along)).Ok);
        world.Cells.Remove(new(0, 0, 20));
        Assert.True((await Dab("kind=paint", "size=1", "material=9", "stroke=60", "ray=" + along)).Ok);
    }

    [Fact]
    public async Task Held_dig_in_plan_view_stops_at_a_drop_even_when_zoomed_far_out()
    {
        var session = new PanelSessionTests.Session();
        var tool = Tool(session, "dig");
        var ray = new CameraPickRay(new(.25, 200, .25), new(0, -1, 0), .1, 500, 1, 1);
        async Task<OperationOutcome> Dig(int y, bool repeat)
        {
            var solid = new CellPos(0, y, 0);
            var outside = new CellPos(0, y + 1, 0);
            world.Cells[solid] = Voxel.Of(5, 255);
            var target = new PlanTargetSnapshot(PlanTargetKind.OutsideFace, PlanBlockReason.None, null, outside, solid, outside,
                new(.25, (y + 1) * .5, .25), Vector3.UnitY, ray, null, default, 1, 1);
            var click = target.ToShaperTarget().ToToolClick(repeat: repeat)!.Value;
            tool.Primary(SessionFallbackPlanActionSink.AdjustForBrush(tool, click, isBrushOverheadSafe: true));
            var sent = session.Sent[^1];
            Assert.False(sent.Args.Has(BrushAim.RayKey)); // the server checks reach at the chosen cell
            Assert.Equal(solid, sent.Args.GetCell("at"));
            return await pipeline.Submit(new ShaperCaller(Root, "tester"), new ShaperRequest(sent.Id, sent.Op, null, sent.Args, sent.Flags, sent.Seed));
        }
        Assert.True((await Dig(80, false)).Ok);
        Assert.True((await Dig(78, true)).Ok);
        var stopped = await Dig(20, true);
        Assert.Equal("1", stopped.Data?.Get(BrushAim.StoppedKey));
        Assert.Equal(255, world.Cells[new(0, 20, 0)].Fill);
    }

    [Fact]
    public async Task A_lift_outside_the_brush_range_is_a_bad_argument_even_at_the_smallest_integer()
    {
        var result = await Dab("kind=dig", "stroke=42", "lift=-2147483648", "at=0,0,20", "ray=0,0,0,0,0,1");
        Assert.Equal(RefusalCode.BadArguments, result.Code);
        Assert.Empty(world.Rays);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(-60)]
    public async Task A_lifted_dig_the_server_can_no_longer_follow_is_not_a_gap(int lift)
    {
        world.Cells[new(0, 0, 20)] = Voxel.Of(5, 255);
        string along = Ray(0.25, 0.25, 0.25, 0.25, 0.25, 60);
        // The game's own cell includes the lift, 30 m up or down.
        Task<OperationOutcome> At(int z) => Dab("kind=dig", "size=2", "stroke=70", $"lift={lift}", $"at=0,{lift},{z}", "ray=" + along);
        Assert.Null((await At(20)).Data?.Get(BrushAim.StoppedKey));
        world.RaysKnown = false;
        Assert.Null((await At(20)).Data?.Get(BrushAim.StoppedKey));
        var far = await At(80);
        Assert.Equal("1", far.Data?.Get(BrushAim.StoppedKey));
    }

    private sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) { }
        public void Cancel(uint id) { }
    }

    [Fact]
    public void Every_stroke_that_stops_at_a_gap_says_so_and_missing_the_ground_says_it_once()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        var config = kiln.Run(() => Config.Register<ShaperClientSettings>(ConfigKind.Client, "dig-gap"));
        var toasts = new List<string>();
        var client = kiln.Run(() => new ShaperClient(null!, new Transport(), config) { Say = _ => { }, Alert = toasts.Add, Post = a => a() });
        try
        {
            // Two strokes within a moment: the gate lets one such answer through for each.
            for (uint id = 1; id <= 2; id++)
                client.OnRefusal(new(id, "brush", RefusalCode.Nothing, BrushAim.DigGap, Data: new ShaperArgs().Set(BrushAim.StoppedKey, "1")));
            Assert.Equal([BrushAim.DigGap, BrushAim.DigGap], toasts);
            toasts.Clear();
            for (uint id = 3; id <= 5; id++) client.OnRefusal(new(id, "brush", RefusalCode.Nothing, BrushAim.NothingHit));
            Assert.Equal([BrushAim.NothingHit], toasts);
        }
        finally { kiln.Run(client.Dispose); }
    }

    [Fact]
    public void A_release_queued_before_the_gap_reply_also_clears_the_stopped_stroke()
    {
        var session = new PanelSessionTests.Session();
        using var gate = new BrushDabGate(session, () => 0, null);
        var args = Settings("dig").Set(BrushAim.StrokeKey, 42).Set("at", "0,0,20");
        uint id = gate.Send("brush", args);
        gate.Send("brush", new ShaperArgs().Set(BrushAim.EndKey, "1").Set(BrushAim.StrokeKey, 42));
        session.RefuseAs(id, "brush", RefusalCode.Nothing, BrushAim.DigGap, new ShaperArgs().Set(BrushAim.StoppedKey, "1"));
        Assert.Equal("1", session.Sent[^1].Args.Get(BrushAim.EndKey));
        Assert.NotEqual(0u, gate.Send("brush", args));
    }

    [Fact]
    public void Brush_gate_stops_sending_repeats_after_a_dig_gap_until_release()
    {
        var session = new PanelSessionTests.Session();
        long now = 1000;
        var refused = new List<ShaperRefusal>();
        using var gate = new BrushDabGate(session, () => now, refused.Add);
        var tool = Tool(gate, "dig");
        var click = new ShaperToolClick(new CellPos(0, 0, 0), false, KeyMods.None, false);

        tool.Primary(click);
        Assert.Single(session.Sent);
        long stroke = session.Sent[0].Args.GetLong(BrushAim.StrokeKey);
        session.Answer(session.Sent[0].Id);

        // Second dab of the same stroke comes back stopped at a gap.
        tool.Primary(click with { Repeat = true });
        Assert.Equal(2, session.Sent.Count);
        session.RefuseAs(session.Sent[1].Id, "brush", RefusalCode.Nothing, BrushAim.DigGap,
            new ShaperArgs().Set(BrushAim.StoppedKey, "1"));
        Assert.Single(refused);

        // Further repeats while still held send nothing.
        tool.Primary(click with { Repeat = true });
        tool.Primary(click with { Repeat = true });
        Assert.Equal(2, session.Sent.Count);

        // Release still closes the stroke, and the next press starts a fresh stroke that sends normally.
        tool.Released();
        Assert.Equal(3, session.Sent.Count);
        Assert.Equal("1", session.Sent[2].Args.Get(BrushAim.EndKey));
        Assert.Equal(stroke, session.Sent[2].Args.GetLong(BrushAim.StrokeKey));

        tool.Primary(click);
        Assert.Equal(4, session.Sent.Count);
        Assert.NotEqual(stroke, session.Sent[3].Args.GetLong(BrushAim.StrokeKey));
    }
}
