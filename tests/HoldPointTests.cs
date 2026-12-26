using Kiln;
using KilnShaper.Client;
using KilnShaper.Core.Schematics;
using KilnShaper.Panel;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>"Hold it by": a copy or Blueprint hangs on the crosshair, and goes onto a mark, by the point the player picked: the
/// middle of a side, the middle of the floor, a corner, or a point of its own chosen where it was built.</summary>
public sealed class HoldPointTests
{
    // ---- the server: the point of its own ----

    // A floor of six different blocks, three wide and two deep.
    private static readonly CellPos Low = new(20, 0, 20);

    private static async Task<ClipboardFixture> Floor()
    {
        var f = new ClipboardFixture();
        await f.Select(Low.X, 0, Low.Z, Low.X + 2, 0, Low.Z + 1);
        for (int x = 0; x < 3; x++) for (int z = 0; z < 2; z++) f.World.Cells[new(Low.X + x, 0, Low.Z + z)] = Voxel.Of((byte)(140 + x + 3 * z), 255);
        return f;
    }

    // What a bare //paste builds: it goes by the player's cell, which is 0,0,0 here.
    private static async Task<Dictionary<CellPos, Voxel>> Pasted(ClipboardFixture f)
    {
        f.World.Cells.Clear();
        var pasted = await f.Run("paste");
        Assert.True(pasted.Ok, pasted.Text);
        return f.World.Cells.Where(c => !c.Value.IsAir).ToDictionary(c => c.Key, c => c.Value);
    }

    // The floor's blocks as they lie seen from a cell, turned about it.
    private static Dictionary<CellPos, Voxel> Seen(CellPos from, Func<int, int, (int X, int Z)>? turned = null)
    {
        var seen = new Dictionary<CellPos, Voxel>();
        for (int x = 0; x < 3; x++) for (int z = 0; z < 2; z++)
        {
            var (tx, tz) = (turned ?? ((a, b) => (a, b)))(Low.X + x - from.X, Low.Z + z - from.Z);
            seen[new(tx, -from.Y, tz)] = Voxel.Of((byte)(140 + x + 3 * z), 255);
        }
        return seen;
    }

    private static string Hold(CellPos p) => $"hold={p.X},{p.Y},{p.Z}";

    [Theory]
    [InlineData(21, 0, 20)] // a block of the build
    [InlineData(22, 0, 21)] // its far corner
    [InlineData(17, 0, 23)] // beside the marked area
    public async Task The_point_stays_on_the_players_cell_through_every_turn_and_mirror(int x, int y, int z)
    {
        var f = await Floor();
        var point = new CellPos(x, y, z);
        Assert.True((await f.Run("copy", Hold(point))).Ok);
        Func<int, int, (int X, int Z)> turn = (a, b) => (a, b);
        for (int quarters = 0; quarters <= 4; quarters++)
        {
            Assert.Equal(Seen(point, turn), await Pasted(f));
            Assert.True((await f.Run("rotate", "90")).Ok);
            var before = turn;
            turn = (a, b) => { var (c, d) = before(a, b); return (d, -c); };
        }
        // one quarter on from where it began; a mirror each way, about the same cell
        Assert.True((await f.Run("rotate", "270")).Ok);
        Assert.True((await f.Run("flip", "east-west")).Ok);
        Assert.Equal(Seen(point, (a, b) => (-a, b)), await Pasted(f));
        Assert.True((await f.Run("flip", "north-south")).Ok);
        Assert.Equal(Seen(point, (a, b) => (-a, -b)), await Pasted(f));
    }

    [Fact]
    public async Task Without_hold_a_copy_is_measured_from_the_player_as_before()
    {
        var f = await Floor();
        Assert.True((await f.Run("copy")).Ok);
        Assert.Equal(Seen(default), await Pasted(f));
    }

    [Theory]
    [InlineData("hold=here")]
    [InlineData("hold=20,0")]
    [InlineData("hold=-240,0,20")] // 260 cells before the area
    [InlineData("hold=20,300,20")]
    [InlineData("hold=2147483647,0,20")]
    public async Task A_point_that_cannot_be_read_or_is_too_far_is_refused_and_nothing_is_cut(string word)
    {
        var f = await Floor();
        var was = f.World.Cells.ToDictionary(c => c.Key, c => c.Value);
        foreach (string op in new[] { "copy", "cut" }) Assert.False((await f.Run(op, word)).Ok);
        Assert.False((await f.Run("schem", "save", "floor", word)).Ok);
        Assert.Equal(was, f.World.Cells);
    }

    private static (CellPos Anchor, bool Chosen) Saved(ClipboardFixture f, string name)
    {
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, name, out var bytes));
        return (Schematic.Read(new MemoryStream(bytes)).Anchor, SchematicHeaders.Read(new MemoryStream(bytes)).Shaper!.HoldPoint);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_saved_Blueprint_keeps_its_point_and_gives_it_back(bool fromCopy)
    {
        var f = await Floor();
        var point = new CellPos(22, 0, 20);
        if (fromCopy)
        {
            Assert.True((await f.Run("copy", Hold(point))).Ok);
            Assert.True((await f.Run("schem", "save", "porch", "clipboard=1")).Ok);
        }
        else Assert.True((await f.Run("schem", "save", "porch", Hold(point))).Ok);
        // Kiln's Anchor: where the low corner is from the point, the other way round
        Assert.Equal((new CellPos(point.X - Low.X, 0, point.Z - Low.Z), true), Saved(f, "porch"));
        Assert.True((await f.Run("schem", "load", "porch")).Ok);
        Assert.Equal(Seen(point), await Pasted(f));
        // and the loaded one, saved again, still has it
        Assert.True((await f.Run("schem", "save", "again", "clipboard=1")).Ok);
        Assert.Equal(Saved(f, "porch"), Saved(f, "again"));
    }

    [Fact]
    public async Task A_Blueprint_saved_without_a_point_has_none()
    {
        var f = await Floor();
        Assert.True((await f.Run("schem", "save", "plain")).Ok);
        Assert.False(Saved(f, "plain").Chosen);
    }

    // Ground west of a building: leaving the ground out cuts the box down to the building.
    private static async Task<ClipboardFixture> House()
    {
        var f = new ClipboardFixture();
        await f.Select(20, 0, 20, 25, 0, 20);
        for (int x = 20; x < 23; x++) f.World.Cells[new(x, 0, 20)] = Voxel.Of(1, 255);
        for (int x = 23; x < 26; x++) f.World.Cells[new(x, 0, 20)] = Voxel.Of((byte)(140 + x), 255);
        return f;
    }

    [Theory]
    [InlineData(24)] // on the building
    [InlineData(21)] // on the ground that is left out
    public async Task Without_the_ground_the_point_stays_on_the_same_spot(int x)
    {
        var f = await House();
        Assert.True((await f.Run("copy", $"hold={x},0,20")).Ok);
        Assert.True((await f.Run("schem", "save", "house", "clipboard=1", "terrain=no")).Ok);
        Assert.Equal((new CellPos(x - 23, 0, 0), true), Saved(f, "house"));
        Assert.True((await f.Run("schem", "load", "house")).Ok);
        Assert.Equal(Voxel.Of(163, 255), (await Pasted(f))[new(23 - x, 0, 0)]);
    }

    [Fact]
    public async Task A_point_left_too_far_from_what_is_saved_goes_and_it_says_so()
    {
        var f = await House();
        var saved = await f.Run("schem", "save", "house", "hold=-236,0,20", "terrain=no");
        Assert.True(saved.Ok, saved.Text);
        Assert.False(Saved(f, "house").Chosen);
        Assert.Contains("saved without one", saved.Text);
    }

    [Fact]
    public async Task A_file_with_a_point_far_away_is_held_as_if_it_had_none()
    {
        var f = new ClipboardFixture();
        var plain = new Schematic(1, 1, 1, [Voxel.Of(150, 255)], [], new CellPos(0, 100_000, 0), .5).ToBytes();
        var output = new MemoryStream();
        SchematicHeaders.Write(new MemoryStream(plain), output, new ShaperMetadata { HoldPoint = true });
        output.Position = 0;
        Assert.False(SchematicHeaders.Read(output).Shaper!.HoldPoint);
        f.Services.Library = new SchemTestLibrary { Bytes = output.ToArray() };
        Assert.True((await f.Run("schem", "load", "tower")).Ok);
        Assert.Equal(new CellPos(0, 0, 0), Assert.Single(await Pasted(f)).Key); // at the player, not 100 km below
        Assert.True((await f.Run("schem", "save", "towercopy", "clipboard=1")).Ok);
        Assert.False(Saved(f, "towercopy").Chosen);
    }

    // ---- the rule ----

    private static readonly CellBox Size = new(0, 0, 0, 7, 3, 4);
    private static readonly CellPos Aim = new(100, 5, 200);

    [Theory]
    [InlineData(HoldBy.Side, 0, 97, 5, 200)]  // the near side's middle: the player is south of it
    [InlineData(HoldBy.Side, 1, 94, 5, 199)]  // the one on their right, east
    [InlineData(HoldBy.Side, 2, 97, 5, 197)]  // the far one
    [InlineData(HoldBy.Side, 3, 100, 5, 199)] // the one on their left
    [InlineData(HoldBy.Middle, 0, 97, 5, 199)]
    [InlineData(HoldBy.Corner, 0, 100, 5, 200)]
    [InlineData(HoldBy.Own, 0, 99, 4, 198)]
    public void Each_choice_puts_its_point_on_the_aimed_cell(HoldBy by, int side, int x, int y, int z)
    {
        var shape = AimShape.OfCopy(Size, ShaperFace.South, 0, by, new(1, 1, 2), side);
        var box = shape.Box(Aim)!.Value;
        Assert.Equal(new CellBox(x, y, z, 7, 3, 4), box);
        Assert.Equal(Aim, shape.PointAt(box));
        // lifted, the point goes up with it
        var lifted = AimShape.OfCopy(Size, ShaperFace.South, 3, by, new(1, 1, 2), side);
        Assert.Equal(Aim with { Y = Aim.Y + 3 }, lifted.PointAt(lifted.Box(Aim)!.Value));
    }

    [Theory]
    [InlineData(ShaperFace.North)]
    [InlineData(ShaperFace.South)]
    [InlineData(ShaperFace.East)]
    [InlineData(ShaperFace.West)]
    public void Side_goes_round_toward_you_right_away_and_left(ShaperFace look)
    {
        string[] sides = ["towards", "right", "away", "left"];
        for (int step = 0; step < 4; step++)
            Assert.Equal(SideChoice.Side(sides[step], look), AimShape.OfCopy(Size, look, 0, HoldBy.Side, side: step).Front);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void The_four_sides_and_the_middle_of_a_round_build_are_its_outermost_points_and_its_centre(int across)
    {
        var round = new HashSet<(int X, int Z)>();
        double centre = (across - 1) / 2.0, radius = across / 2.0;
        for (int x = 0; x < across; x++) for (int z = 0; z < across; z++)
            if ((x - centre) * (x - centre) + (z - centre) * (z - centre) <= radius * radius) round.Add((x, z));
        int middle = (across - 1) / 2; // half a cell for an even width: always toward the low side
        var size = new CellBox(0, 0, 0, across, 3, across);
        foreach (var same in new[] { round, round.Select(c => (c.Z, across - 1 - c.X)).ToHashSet(), round.Select(c => (across - 1 - c.X, c.Z)).ToHashSet() })
        {
            // after R and M it is the same circle in the same box
            Assert.True(same.SetEquals(round));
            var points = Enumerable.Range(0, 4).Select(step => AimShape.OfCopy(size, ShaperFace.South, 0, HoldBy.Side, side: step).PointIn(across, across))
                .ToArray();
            Assert.Equal([new(middle, 0, 0), new(across - 1, 0, middle), new(middle, 0, across - 1), new CellPos(0, 0, middle)], points);
            Assert.All(points, p => Assert.Contains((p.X, p.Z), same));
            Assert.Equal(new CellPos(middle, 0, middle), AimShape.OfCopy(size, ShaperFace.South, 0, HoldBy.Middle).PointIn(across, across));
        }
    }

    // ---- the panel ----

    private sealed class Rig : IDisposable
    {
        public readonly PanelSessionTests.Session Session;
        public readonly ShaperPanel Panel;
        public readonly List<string> Said = [], Refused = [];
        public long Now = 1_000;
        public Rig(CellBox? copy, HoldBy by = HoldBy.Side, CopyHold? held = null, ShaperSelectionState? marked = null)
        {
            Session = new() { Copy = copy, HoldBy = by, CopyHold = held };
            if (marked is not null) Session.Selection = marked;
            Panel = new(Session)
            {
                Clock = () => Now, EscapeToast = Said.Add, WedgeLook = () => ShaperFace.South, SideMenuOpen = () => false, MenuOpen = () => false,
                Say = Refused.Add,
            };
            Panel.SetGrid(.5, default);
        }
        public void Dispose() => Panel.Dispose();
        public void OpenPaste()
        {
            Assert.True(Panel.Choose("copy", "copy.paste"));
            Panel.OpenJob("copy");
        }
        public IShaperTool Tool => Panel.ArmedTool!;
        public AimShape Ghost => ((IAimLookTool)Tool).AimLook.Shape!.Value;
        public CellPos SentAt => ShaperArgs.TryParseCell(Session.Sent[^1].Args.GetString("at"), out var at) ? at : throw new InvalidOperationException("no at=");
        public CellBox? Standing => Panel.PreviewInHand is { OfHand: true, Box: { } box } ? box : null;
        public void Click(CellPos at) => Tool.Primary(new(at, false, KeyMods.None, false));
        public void Answer()
        {
            var last = Session.Sent[^1];
            Session.Surface(last.Id, 1);
            Session.AnswerWith(last.Id, last.Op, "Ready", new ShaperArgs().Set("preview.token", "plan-" + last.Id));
            Panel.Tick();
            Now += 1_000;
        }
    }

    private static ShaperSelectionState Marked(CellPos first, CellPos second)
    {
        var box = CellBox.FromCorners(first, second);
        return new(3, new(SelectionShape.Cuboid, box, 1, []), first, second, box.Count);
    }

    private static ShaperSelectionState OneCorner(CellPos at) => new(2, null, at, null, 0);

    [Theory]
    [InlineData(HoldBy.Side)]
    [InlineData(HoldBy.Middle)]
    [InlineData(HoldBy.Corner)]
    [InlineData(HoldBy.Own)]
    public void A_click_sends_what_the_ghost_shows(HoldBy by)
    {
        using var rig = new Rig(Size, by == HoldBy.Own ? HoldBy.Side : by, by == HoldBy.Own ? new(1, new(1, 0, 2)) : null);
        rig.OpenPaste();
        Assert.Equal(by, rig.Panel.HeldBy);
        var aim = new CellPos(400, 7, 400);
        var box = rig.Ghost.Box(aim)!.Value;
        rig.Click(aim);
        Assert.Equal(box.Min, rig.SentAt);
        Assert.Equal(box, rig.Standing);
        Assert.Equal(aim, rig.Ghost.PointAt(box));
    }

    [Theory] // the marked area is 11 across and 21 deep, the copy 5 by 4
    [InlineData(HoldBy.Side, 23, 4, 50)]   // the middle of the near side on the middle of the area's near side
    [InlineData(HoldBy.Middle, 23, 4, 59)] // middle on middle, the half cell always the same way
    [InlineData(HoldBy.Corner, 20, 4, 50)]
    [InlineData(HoldBy.Own, 19, 3, 48)]    // its own point on the area's lowest corner
    public void On_a_marked_area_the_point_goes_to_the_same_spot_of_the_area(HoldBy by, int x, int y, int z)
    {
        var copy = new CellBox(0, 0, 0, 5, 3, 4);
        using var rig = new Rig(copy, by == HoldBy.Own ? HoldBy.Side : by, by == HoldBy.Own ? new(1, new(1, 1, 2)) : null,
            Marked(new(30, 9, 70), new(20, 4, 50)));
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        Assert.Equal(new CellPos(x, y, z), rig.SentAt);
        Assert.Equal(copy with { X = x, Y = y, Z = z }, rig.Standing);
        rig.Answer();
        Assert.True(rig.Tool.TryWheel(3, KeyMods.None, vertical: true));
        Assert.Equal(new CellPos(x, y + 3, z), rig.SentAt);
    }

    [Theory]
    [InlineData(HoldBy.Side, 25, 4, 50)]
    [InlineData(HoldBy.Middle, 25, 4, 60)]
    [InlineData(HoldBy.Own, 20, 4, 50)]
    public void On_a_marked_area_a_click_on_the_lowest_corner_far_from_the_copy_is_no_click_on_the_copy(HoldBy by, int x, int y, int z)
    {
        using var rig = new Rig(new(0, 0, 0, 5, 3, 4), by == HoldBy.Own ? HoldBy.Side : by, by == HoldBy.Own ? new(1, new(1, 1, 2)) : null,
            Marked(new(30, 9, 70), new(20, 4, 50)));
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        // the cell its point is on counts as the copy, also after Q + wheel; the area's corner only where that is this cell
        Assert.True(rig.Tool.TryWheel(40, KeyMods.None, vertical: true));
        Assert.Equal(new CellPos(x, y, z), rig.Panel.PreviewInHand.SetDownAt);
        Assert.Equal(by == HoldBy.Own, rig.Panel.PreviewInHand.IsAimedAt(new(20, 4, 50), null, new(.5, default)));
    }

    [Fact]
    public void Another_choice_moves_the_lines_on_a_marked_area_at_once_to_where_the_next_preview_stands()
    {
        var copy = new CellBox(0, 0, 0, 5, 3, 4);
        using var rig = new Rig(copy, marked: Marked(new(30, 9, 70), new(20, 4, 50)));
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        rig.Answer();
        // quicker than a preview is asked for: the lines go ahead of it, and only what was stopped at is asked for
        int asked = rig.Session.Sent.Count;
        foreach (var by in new[] { HoldBy.Middle, HoldBy.Corner, HoldBy.Side, HoldBy.Side })
        {
            rig.Panel.PickHold(by);
            var (rule, at) = ((IAimLookTool)rig.Tool).AimLook.Down!.Value;
            var drawn = rule.Box(at)!.Value;
            Assert.Equal(rule.PointIn(11, 21) with { Y = 4 }, new CellPos(at.X - 20, at.Y, at.Z - 50)); // on that point of the area's floor
            Assert.Equal(at, rule.PointAt(drawn));
        }
        Assert.Equal(asked + 1, rig.Session.Sent.Count);
        var stopped = ((IAimLookTool)rig.Tool).AimLook.Down!.Value;
        rig.Now += 1_000;
        rig.Panel.Tick();
        Assert.Equal(stopped.Item1.Box(stopped.Item2)!.Value.Min, rig.SentAt);
        Assert.Equal(new CellPos(26, 4, 59), rig.SentAt); // the side on the player's right: x 30 is the area's last, z 60 its middle
    }

    [Theory]
    [InlineData(HoldBy.Side, -2, 0)]
    [InlineData(HoldBy.Middle, -2, -1)]
    [InlineData(HoldBy.Corner, 0, 0)]
    public void With_one_corner_marked_the_point_goes_on_it_and_a_turn_keeps_it_there(HoldBy by, int dx, int dz)
    {
        var mark = new CellPos(100, 7, 200);
        using var rig = new Rig(new(0, 0, 0, 5, 3, 4), by, marked: OneCorner(mark));
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        Assert.Equal(new CellPos(mark.X + dx, mark.Y, mark.Z + dz), rig.SentAt);
        Assert.Contains(Operations.ShaperText.Cell(mark), Assert.Single(rig.Said));
        rig.Answer();
        // turned a quarter, the server says its new size: the same point of it is on the mark
        rig.Session.Copy = new(0, 0, 0, 4, 3, 5);
        Assert.True(rig.Panel.ClipboardTurned());
        var turned = rig.SentAt;
        Assert.Equal(mark, rig.Ghost.PointAt(new(turned.X, turned.Y, turned.Z, 4, 3, 5)));
    }

    [Fact]
    public void A_new_copy_of_the_same_size_uses_its_own_point_even_while_the_first_preview_is_on_its_way()
    {
        var mark = new CellPos(400, 7, 400);
        using var rig = new Rig(Size, held: new(1, new(1, 0, 2)), marked: OneCorner(mark));
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        Assert.Equal(new CellPos(399, 7, 398), rig.SentAt);
        rig.Session.CopyHold = new(2, new(2, 1, 0));
        rig.Answer(); // the first answer arrives too late
        Assert.False(rig.Panel.Apply());
        Assert.Equal(new CellPos(398, 6, 400), rig.SentAt);
        rig.Answer();
        Assert.True(rig.Panel.Apply());
    }

    [Fact]
    public void Enter_waits_when_the_setting_changed_before_the_panels_next_tick()
    {
        using var rig = new Rig(Size);
        rig.OpenPaste();
        rig.Click(new(400, 7, 400));
        rig.Answer();
        rig.Session.HoldBy = HoldBy.Corner;
        Assert.False(rig.Panel.Apply());
        Assert.Single(rig.Session.Sent);
        rig.Session.HoldBy = HoldBy.Side;
        Assert.True(rig.Panel.Apply());
    }

    [Fact]
    public void Side_again_goes_one_side_on_and_builds_the_preview_again_at_the_same_spot()
    {
        using var rig = new Rig(Size);
        rig.OpenPaste();
        var aim = new CellPos(400, 7, 400);
        rig.Click(aim);
        rig.Answer();
        int[][] low = [[394, 399], [397, 397], [400, 399], [397, 400]]; // right, far, left, toward again
        for (int i = 0; i < 4; i++)
        {
            rig.Panel.PickHold(HoldBy.Side);
            Assert.Equal((i + 1) % 4, rig.Panel.HoldSide);
            Assert.Equal(new CellPos(low[i][0], 7, low[i][1]), rig.SentAt);
            rig.Answer();
        }
        // another point and back: the side toward the player again
        rig.Panel.PickHold(HoldBy.Side);
        rig.Answer();
        rig.Panel.PickHold(HoldBy.Middle);
        Assert.Equal(new CellPos(397, 7, 399), rig.SentAt);
        Assert.Equal(HoldBy.Middle, rig.Session.HoldBy);
        rig.Answer();
        rig.Panel.PickHold(HoldBy.Side);
        Assert.Equal(0, rig.Panel.HoldSide);
        Assert.Equal(new CellPos(397, 7, 400), rig.SentAt);
    }

    [Fact]
    public void A_copy_with_a_point_of_its_own_is_held_by_it_until_another_is_picked_for_it()
    {
        using var rig = new Rig(Size, HoldBy.Corner, new(1, new(1, 0, 2)));
        Assert.Equal(HoldBy.Own, rig.Panel.HeldBy);
        rig.Panel.PickHold(HoldBy.Middle);
        Assert.Equal(HoldBy.Middle, rig.Panel.HeldBy);
        Assert.Equal(HoldBy.Corner, rig.Session.HoldBy); // the remembered one is not changed
        rig.Session.CopyHold = new(2, new(1, 0, 2));     // the next copy with a point
        Assert.Equal(HoldBy.Own, rig.Panel.HeldBy);
        rig.Session.CopyHold = new(3, null);             // and one without
        Assert.Equal(HoldBy.Corner, rig.Panel.HeldBy);
        rig.Panel.PickHold(HoldBy.Own);
        Assert.Equal(HoldBy.Corner, rig.Panel.HeldBy);
        rig.Session.CopyHold = new(4, new(100_000, 0, 0)); // a server is not taken at its word
        Assert.Equal(HoldBy.Corner, rig.Panel.HeldBy);
    }

    [Fact]
    public void An_older_server_holds_by_the_corner_and_takes_no_point()
    {
        using var rig = new Rig(null, HoldBy.Middle);
        rig.Session.ServerCan = ServerCan.None;
        Assert.Equal(HoldBy.Corner, rig.Panel.HeldBy);
        rig.Panel.PickHold(HoldBy.Side);
        Assert.Equal(HoldBy.Middle, rig.Session.HoldBy);
        Assert.False(rig.Panel.ChoosePoint());
    }

    [Fact]
    public void A_server_that_keeps_no_points_is_sent_none_and_offers_no_button()
    {
        using var rig = new Rig(Size);
        rig.Session.ServerCan = ServerCan.All & ~ServerCan.HoldPoint;
        rig.Panel.PickHold(HoldBy.Middle);
        Assert.Equal(HoldBy.Middle, rig.Panel.HeldBy);
        Assert.False(rig.Panel.ChoosePoint());
        Assert.Null(rig.Panel.WithHoldPoint("copy", null, rig.Session.Selection.Selection));
    }

    // ---- choosing the point ----

    private static ShaperToolClick On(CellPos solid, CellPos air) =>
        new(air, false, KeyMods.None, false) { Ray = new(default, default, solid, air) };

    [Fact]
    public void The_client_attaches_the_point_to_copy_and_cut_but_leaves_an_already_prepared_save_alone() => ModeToolPickingTests.Run(r =>
    {
        r.Client.OnSelection(Marked(new(20, 4, 50), new(30, 9, 70)));
        var area = r.Client.Selection.Selection!;
        var save = r.Client.WithHoldPoint("schem", new ShaperArgs().Set("action", "save").Set("clipboard", false), area);
        r.Panel.OpenJob("copy");
        Assert.True(r.Panel.ChoosePoint());
        r.Panel.ArmedTool!.Primary(On(new(22, 4, 52), new(22, 5, 52)));
        foreach (string op in new[] { "copy", "cut" })
        {
            r.Client.Send(op);
            Assert.Equal("22,4,52", r.Transport.Sent[^1].Args.Get("hold"));
        }
        r.Client.Send("schem", save, selection: area);
        Assert.Null(r.Transport.Sent[^1].Args.Get("hold"));
    });

    [Fact]
    public void The_next_click_sets_the_point_on_the_block_it_meets_and_copy_cut_and_save_take_it()
    {
        using var rig = new Rig(Size, marked: Marked(new(20, 4, 50), new(30, 9, 70)));
        var area = rig.Session.Selection.Selection!;
        rig.Panel.OpenJob("copy");
        Assert.True(rig.Panel.ChoosePoint());
        Assert.False(rig.Panel.State.Open); // the world is the player's
        rig.Tool.Primary(On(new(22, 4, 52), new(22, 5, 52)));
        Assert.Equal(new CellPos(22, 4, 52), rig.Panel.PointSet);
        Assert.Null(rig.Panel.ArmedTool);
        Assert.True(rig.Panel.State.Open);

        foreach (string op in new[] { "copy", "cut" })
            Assert.Equal("22,4,52", rig.Panel.WithHoldPoint(op, null, area)!.Get("hold"));
        Assert.Equal("22,4,52", rig.Panel.WithHoldPoint("schem", new ShaperArgs().Set("action", "save").Set("clipboard", false), area)!.Get("hold"));
        // the copy saved as it is keeps its own; nothing else carries it
        Assert.Null(rig.Panel.WithHoldPoint("schem", new ShaperArgs().Set("action", "save").Set("clipboard", true), area)!.Get("hold"));
        Assert.Null(rig.Panel.WithHoldPoint("schem", new ShaperArgs().Set("action", "load"), area)!.Get("hold"));
        Assert.Null(rig.Panel.WithHoldPoint("paste", null, area));
        Assert.Null(rig.Panel.WithHoldPoint("copy", null, Marked(new(0, 0, 0), new(1, 1, 1)).Selection));

        // another area forgets it, and the first one again does not bring it back
        rig.Session.Selection = Marked(new(0, 0, 0), new(1, 1, 1));
        rig.Session.Changed();
        rig.Panel.Tick();
        rig.Session.Selection = Marked(new(20, 4, 50), new(30, 9, 70));
        rig.Session.Changed();
        rig.Panel.Tick();
        Assert.Null(rig.Panel.PointSet);
    }

    /// <summary>The Height slider beside the point, the wheel and Q + wheel change the area without marking another one.</summary>
    [Theory] // the area is 20,4,50 to 30,9,70
    [InlineData(22, 4, 52, "20,4,50", "30,20,70", true)]  // taller
    [InlineData(22, 4, 52, "18,2,48", "32,11,72", true)]  // bigger all round
    [InlineData(22, 4, 52, "20,4,50", "30,5,70", true)]   // lower, the point still in it
    [InlineData(22, 9, 52, "20,4,50", "30,5,70", false)]  // lower than the point: it was on a part that is gone
    [InlineData(22, 4, 52, "21,4,50", "31,9,70", true)]   // moved a cell
    [InlineData(20, 4, 50, "21,4,50", "31,9,70", false)]  // moved off the point
    [InlineData(17, 4, 50, "21,4,50", "31,9,70", true)]   // one beside the area was never in it, and stays
    [InlineData(22, 4, 52, "31,4,50", "41,9,70", false)]  // as big, but nowhere on the old one: another area
    [InlineData(22, 4, 52, "22,4,52", "40,9,80", false)]  // over a corner of it: another area
    public void The_point_goes_on_with_an_area_that_is_only_changed(int x, int y, int z, string low, string high, bool stays)
    {
        static CellPos Cell(string text) => ShaperArgs.TryParseCell(text, out var at) ? at : throw new ArgumentException(text);
        using var rig = new Rig(Size, marked: Marked(new(20, 4, 50), new(30, 9, 70)));
        Assert.True(rig.Panel.ChoosePoint());
        rig.Click(new(x, y, z));
        var point = new CellPos(x, y, z);
        Assert.Equal(point, rig.Panel.PointSet);
        rig.Session.Selection = Marked(Cell(low), Cell(high));
        // a copy sent before the panel's tick has heard of it
        Assert.Equal(stays ? $"{x},{y},{z}" : null, rig.Panel.WithHoldPoint("copy", null, rig.Session.Selection.Selection)?.Get("hold"));
        rig.Session.Changed();
        rig.Panel.Tick();
        Assert.Equal(stays ? point : null, rig.Panel.PointSet);
    }

    [Fact]
    public void The_same_area_in_a_round_shape_keeps_the_point_and_no_area_forgets_it()
    {
        using var rig = new Rig(Size, marked: Marked(new(20, 4, 50), new(30, 9, 70)));
        Assert.True(rig.Panel.ChoosePoint());
        rig.Click(new(25, 4, 60));
        var area = rig.Session.Selection;
        rig.Session.Selection = area with { Selection = area.Selection! with { Shape = SelectionShape.Cylinder } };
        rig.Session.Changed();
        rig.Panel.Tick();
        Assert.Equal(new CellPos(25, 4, 60), rig.Panel.PointSet);
        // longer at one end, then shorter at the other: each step is the same area still
        foreach (var next in new[] { Marked(new(20, 4, 50), new(40, 9, 70)), Marked(new(23, 4, 50), new(40, 9, 70)) })
        {
            rig.Session.Selection = next;
            rig.Session.Changed();
            rig.Panel.Tick();
        }
        Assert.Equal(new CellPos(25, 4, 60), rig.Panel.PointSet);
        rig.Session.Selection = OneCorner(new(20, 4, 50)); // the first corner of the next area
        rig.Session.Changed();
        rig.Panel.Tick();
        rig.Session.Selection = area;
        rig.Session.Changed();
        rig.Panel.Tick();
        Assert.Null(rig.Panel.PointSet);
    }

    [Fact]
    public void Ground_outside_the_area_chooses_the_cell_on_top_of_it()
    {
        using var rig = new Rig(Size, marked: Marked(new(20, 4, 50), new(30, 9, 70)));
        // the ground under a build that has no floor, and the ground beside it
        foreach (var x in new[] { 22, 40 })
        {
            Assert.True(rig.Panel.ChoosePoint());
            rig.Tool.Primary(On(new(x, 3, 52), new(x, 4, 52)));
            Assert.Equal(new CellPos(x, 4, 52), rig.Panel.PointSet);
        }
        // a floor or wall of the build is the block itself
        Assert.True(rig.Panel.ChoosePoint());
        rig.Tool.Primary(On(new(20, 6, 52), new(19, 6, 52)));
        Assert.Equal(new CellPos(20, 6, 52), rig.Panel.PointSet);
    }

    [Fact]
    public void A_point_too_far_is_refused_in_words_and_a_right_click_leaves_without_one()
    {
        using var rig = new Rig(Size, marked: Marked(new(20, 4, 50), new(30, 9, 70)));
        Assert.True(rig.Panel.ChoosePoint());
        rig.Click(new(400, 4, 50));
        Assert.Contains("256", Assert.Single(rig.Refused));
        Assert.Null(rig.Panel.PointSet);
        Assert.NotNull(rig.Panel.ArmedTool); // still choosing
        Assert.True(rig.Tool.Secondary(new(new(22, 4, 52), false, KeyMods.None, false)));
        Assert.Null(rig.Panel.ArmedTool);
        Assert.Null(rig.Panel.PointSet);
    }

    // ---- a Blueprint's page ----

    private static BlueprintCard Card(bool point) => new("pc:x", BlueprintSource.ThisPc, "x", "", "", "", [], 0) { HasOwnPoint = point };

    [Fact]
    public void The_one_button_of_a_Paste_page_short_of_room_steps_through_every_choice_of_the_copy()
    {
        foreach (bool own in new[] { false, true })
        {
            using var rig = new Rig(Size);
            if (own) rig.Session.CopyHold = new(7, new(1, 0, 1));
            var seen = new List<(HoldBy, int)> { (rig.Panel.HeldBy, rig.Panel.HoldSide) };
            for (int i = 0; i < (own ? 7 : 6); i++)
            {
                rig.Panel.StepCopyHold();
                seen.Add((rig.Panel.HeldBy, rig.Panel.HoldSide));
            }
            var round = new List<(HoldBy, int)> { (HoldBy.Side, 0), (HoldBy.Side, 1), (HoldBy.Side, 2), (HoldBy.Side, 3), (HoldBy.Middle, 0), (HoldBy.Corner, 0) };
            if (own) round.Add((HoldBy.Own, 0));
            // a copy with a point of its own starts there
            int start = own ? round.Count - 1 : 0;
            Assert.Equal(Enumerable.Range(0, seen.Count).Select(i => round[(start + i) % round.Count]), seen);
        }
    }

    [Fact]
    public void A_Blueprints_one_button_steps_through_every_choice()
    {
        using var rig = new Rig(Size);
        var card = Card(point: true);
        var seen = new List<(HoldBy, int)>();
        for (int i = 0; i < 8; i++)
        {
            var by = rig.Panel.CardHold(card);
            seen.Add((by, by == HoldBy.Side ? rig.Panel.HoldSide : 0));
            rig.Panel.StepHold(card);
        }
        // from its own point, which it is held by from the start
        Assert.Equal([(HoldBy.Own, 0), (HoldBy.Side, 0), (HoldBy.Side, 1), (HoldBy.Side, 2), (HoldBy.Side, 3), (HoldBy.Middle, 0), (HoldBy.Corner, 0),
            (HoldBy.Own, 0)], seen);
        Assert.Equal(HoldBy.Side, rig.Session.HoldBy); // nothing of that was remembered
    }

    /// <summary>Such a server gives the Blueprint back without its point, so the page must not promise it.</summary>
    [Fact]
    public void On_a_server_that_keeps_no_points_a_Blueprints_page_says_what_it_will_be_held_by()
    {
        using var rig = new Rig(Size, HoldBy.Middle);
        rig.Session.ServerCan = ServerCan.All & ~ServerCan.HoldPoint;
        Assert.Equal(HoldBy.Middle, rig.Panel.CardHold(Card(point: true)));
        rig.Panel.StepHold(Card(point: true));
        rig.Panel.StepHold(Card(point: true));
        Assert.Equal(HoldBy.Side, rig.Panel.CardHold(Card(point: true))); // Corner, then round again without "Own point"
        Assert.Equal(HoldBy.Side, rig.Session.HoldBy);
    }

    [Fact]
    public void For_a_Blueprint_without_a_point_the_button_changes_the_remembered_choice()
    {
        using var rig = new Rig(Size, HoldBy.Middle);
        rig.Panel.StepHold(Card(point: false));
        Assert.Equal(HoldBy.Corner, rig.Session.HoldBy);
        rig.Panel.StepHold(Card(point: false));
        Assert.Equal(HoldBy.Side, rig.Session.HoldBy);
        rig.Panel.PickHold(HoldBy.Middle);
        Assert.Equal(HoldBy.Middle, rig.Panel.CardHold(Card(point: false)));
    }

    [Fact]
    public void Replacing_a_Blueprint_without_its_point_also_changes_what_the_page_offers()
    {
        using var rig = new Rig(Size, HoldBy.Middle);
        for (int i = 0; i < 7; i++) rig.Panel.StepHold(Card(point: true));
        Assert.Equal(HoldBy.Own, rig.Panel.CardHold(Card(point: true)));
        Assert.Equal(HoldBy.Middle, rig.Panel.CardHold(Card(point: false)));
    }
}
