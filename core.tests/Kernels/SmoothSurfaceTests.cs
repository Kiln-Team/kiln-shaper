using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;
using Xunit;

namespace KilnShaper.Core.Tests.Kernels;

/// <summary>What Smooth does to the ground a player sees: bumps and steps go, dips fill, level ground stays, and there is
/// one partly filled cell between ground and air, as in the game's own ground.</summary>
public sealed class SmoothSurfaceTests(ITestOutputHelper output)
{
    private static readonly CellBox Box = new(-8, -8, -8, 24, 24, 24);
    private static readonly SinglePattern Ground = new(7);
    private static readonly CellMask Mask = new((_, p, _) => p.X >= 0 && p.Z != 8);

    /// <summary>Ground as the game leaves it: full cells, a partly filled one on top, and an empty one with the ground's
    /// material above. A height of 6.25 fills the cells below 6 and a quarter of cell 6.</summary>
    private static CellVolume Surface(Func<int, int, double> height)
    {
        var cells = new Cell[Box.Count];
        for (int z = Box.Z; z < Box.End.Z; z++)
        for (int x = Box.X; x < Box.End.X; x++)
        {
            double top = Math.Clamp(height(x, z), Box.Y + 1, Box.End.Y - 2);
            int full = (int)Math.Floor(top), part = (int)Math.Round((top - full) * 255);
            var material = (byte)(1 + (x & 1));
            for (int y = Box.Y; y < full; y++) cells[Box.Index(new(x, y, z))] = Cell.Of(material);
            if (part > 0) cells[Box.Index(new(x, full++, z))] = Cell.Of(material, (byte)part);
            cells[Box.Index(new(x, full, z))] = new Cell(material);
        }
        return new CellVolume(Box, cells);
    }

    /// <summary>How high a column's ground is: the sum of its fills, for ground without caves.</summary>
    private static double Height(CellVolume v, int x, int z)
    {
        double sum = 0;
        for (int y = Box.Y; y < Box.End.Y; y++) sum += v[new(x, y, z)] is { Class: MaterialClass.Terrain } c ? c.Fill / 255.0 : 0;
        return Box.Y + sum;
    }

    // The columns in the middle of what Pass reaches.
    private static IEnumerable<(int X, int Z)> Middle() => from x in Enumerable.Range(2, 5) from z in Enumerable.Range(2, 5) select (x, z);

    /// <summary>How far a column is from the mean of its four neighbours, on average: 0 for an even slope.</summary>
    private static double Bumps(CellVolume v) => Middle().Average(c => Math.Abs(Height(v, c.X - 1, c.Z) + Height(v, c.X + 1, c.Z)
        + Height(v, c.X, c.Z - 1) + Height(v, c.X, c.Z + 1) - 4 * Height(v, c.X, c.Z)) / 4);

    private static List<CellChange> Pass(CellVolume v, int top, string tool, double strength, CellMask? only = null)
    {
        var center = new CellPos(4, top, 4);
        var stroke = new BrushStroke(BrushKind.Smooth, center, 5.5, strength);
        double Soft(CellPos p)
        {
            var d = p - center;
            var t = Math.Clamp(1 - Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z) / stroke.Radius, 0, 1);
            return strength * t * t * (3 - 2 * t);
        }
        var mask = only ?? Mask;
        return tool switch
        {
            "area" => EditOperations.Smooth(v, Selection.Cuboid(new(-1, top - 5, -1, 11, 11, 11)), mask, Ground, strength),
            "firm" => BrushOperations.Stroke(v, mask, Ground, stroke),
            "soft" => BrushOperations.Stroke(v, mask, Ground, stroke, Soft),
            _ => throw new ArgumentException(tool),
        };
    }

    private static CellVolume Passes(CellVolume v, int top, string tool, double strength, int times, CellMask? only = null)
    {
        for (int i = 0; i < times; i++) v = v.Apply(Pass(v, top, tool, strength, only));
        return v;
    }

    public static TheoryData<string, double> LevelGround()
    {
        var data = new TheoryData<string, double>();
        foreach (string tool in new[] { "area", "firm", "soft" })
            // 8 is where a brick starts; a cell filled 3/255 or 0.45 is one the game's own ground has too.
            foreach (double top in new[] { 0, 6, 8, 6 + 3 / 255.0, 6.45, 6.8, 8 + 3 / 255.0, 8.2, 8.45, 8.8 }) data.Add(tool, top);
        return data;
    }

    [Theory]
    [MemberData(nameof(LevelGround))]
    public void LevelGroundKeepsEveryByte(string tool, double top)
    {
        var v = Surface((_, _) => top);
        foreach (double strength in new[] { 0, .01, .5, 1 }) Assert.Empty(Pass(v, (int)top, tool, strength));
    }

    [Theory]
    [InlineData("area", 6.0)]
    [InlineData("firm", 6.0)]
    [InlineData("soft", 6.0)]
    [InlineData("area", 8.2)]
    [InlineData("firm", 8.2)]
    [InlineData("soft", 8.2)]
    public void ABumpGoesAndTheGroundAroundItDoesNotSink(string tool, double level)
    {
        // Three cells high. From 1.5.2 to 1.15.0 a bump lost half a cell and stood.
        var start = Surface((x, z) => level + Math.Max(0, 3 - Math.Abs(x - 4) - Math.Abs(z - 4)));
        var v = start;
        for (int i = 1; i <= 60; i++)
        {
            v = v.Apply(Pass(v, (int)level + 1, tool, 1));
            if (i is 1 or 10 or 30 or 60) output.WriteLine($"{tool} {level} pass {i}: top {Height(v, 4, 4) - level:0.00} above the ground, all of it {(SumFill(v) - SumFill(start)) / 255.0:0.0} cells");
            for (int z = -2; z <= 10; z++)
            for (int x = -2; x <= 10; x++) Assert.True(Height(v, x, z) > level - 0.04, $"pass {i}: the ground at {x},{z} sank to {Height(v, x, z):0.00}");
            AssertOneSharpLayer(v);
        }
        Assert.InRange(Height(v, 4, 4) - level, 0, .45);
        Assert.InRange(Bumps(v), 0, .05);
    }

    [Theory]
    [InlineData("area", 1)]
    [InlineData("firm", 1)]
    [InlineData("firm", .5)]
    [InlineData("soft", 1)]
    public void ARoughSlopeGetsEven(string tool, double strength)
    {
        var random = new Random(484);
        var rough = Enumerable.Range(0, 24 * 24).Select(_ => 3 * random.NextDouble()).ToArray();
        var v = Surface((x, z) => 2 + (x + 8) * .5 + rough[(z + 8) * 24 + x + 8]);
        double before = Bumps(v), mean = Middle().Average(c => Height(v, c.X, c.Z));
        v = Passes(v, 9, tool, strength, 20);
        output.WriteLine($"{tool} {strength}: bumps {before:0.00} to {Bumps(v):0.00}, mean height {Middle().Average(c => Height(v, c.X, c.Z)) - mean:+0.00;-0.00}");
        Assert.True(Bumps(v) < before * .2, $"bumps {before:0.00} to {Bumps(v):0.00}");
        Assert.InRange(Middle().Average(c => Height(v, c.X, c.Z)) - mean, -.4, .4);
        // It still climbs as it did.
        Assert.InRange((Height(v, 6, 4) - Height(v, 2, 4)) / 4, .3, .7);
    }

    [Theory]
    [InlineData("area", 1, 2)]
    [InlineData("firm", 1, 2)]
    [InlineData("soft", 1, 2)]
    [InlineData("area", 2, 4)]
    [InlineData("firm", 2, 4)]
    [InlineData("soft", 2, 4)]
    [InlineData("firm", 3, 3)]
    public void StepsBecomeASlope(string tool, int high, int deep)
    {
        var v = Surface((x, z) => 5 + high * Math.Floor((x - 4) / (double)deep));
        double before = Bumps(v);
        v = Passes(v, 5, tool, 1, 20);
        double steepest = Enumerable.Range(1, 6).Max(x => Height(v, x + 1, 4) - Height(v, x, 4)), slope = (double)high / deep;
        output.WriteLine($"{tool} {high}:{deep}: bumps {before:0.00} to {Bumps(v):0.00}, the biggest step {steepest:0.00} on a slope of {slope:0.00}");
        Assert.True(steepest < slope * 1.5 + .1 && steepest < high, $"a step of {steepest:0.00} is left on a slope of {slope:0.00}");
        AssertOneSharpLayer(v);
    }

    [Theory]
    [InlineData("area")]
    [InlineData("firm")]
    [InlineData("soft")]
    public void AWallBecomesASlope(string tool)
    {
        // Eight cells straight up: from 1.5.2 to 1.15.0 nothing happened to it.
        var v = Surface((x, _) => x < 4 ? 1 : 9);
        double Steepest(CellVolume now) => Enumerable.Range(0, 8).Max(x => Height(now, x + 1, 4) - Height(now, x, 4));
        Assert.Equal(8, Steepest(v));
        v = Passes(v, 5, tool, 1, 40);
        output.WriteLine($"{tool}: the biggest step {Steepest(v):0.00} of 8");
        Assert.InRange(Steepest(v), .5, tool == "soft" ? 4.5 : 3.5);
    }

    [Theory]
    [InlineData("area", .5)]
    [InlineData("area", 1)]
    [InlineData("area", 2)]
    [InlineData("firm", .25)]
    [InlineData("firm", 1)]
    [InlineData("soft", .5)]
    public void AnEvenSlopeStaysWhereItIs(string tool, double slope)
    {
        var start = Surface((x, _) => 5 + (x - 4) * slope);
        var v = Passes(start, 5, tool, 1, 20);
        foreach (var (x, z) in Middle().Where(c => Math.Abs(Height(start, c.X, c.Z) - 5) < 4)) // not where it leaves the area
            Assert.True(Math.Abs(Height(v, x, z) - Height(start, x, z)) < .2, $"{x},{z}: {Height(start, x, z):0.00} to {Height(v, x, z):0.00}");
    }

    [Theory]
    [InlineData("area", false)]
    [InlineData("firm", false)]
    [InlineData("soft", false)]
    [InlineData("area", true)]
    [InlineData("firm", true)]
    [InlineData("soft", true)]
    public void PitsAndTrenchesFill(string tool, bool trench)
    {
        const int top = 6;
        var v = Surface((x, z) => (trench ? x == 4 : (x, z) == (4, 4)) ? top - 3 : top);
        v = Passes(v, top, tool, 1, 30);
        double left = top - Height(v, 4, 4);
        output.WriteLine($"{(trench ? "trench" : "pit")} {tool}: {left:0.00} of 3 deep");
        Assert.InRange(left, 0, trench ? 1 : .4);
        Assert.True(Enumerable.Range(Box.Y, top - 3 - Box.Y).All(y => v[new(4, y, 4)].Fill == 255), "nothing hollow under it");
        Assert.Empty(EditOperations.RepairGround(v, Selection.Cuboid(new(0, top - 4, 0, 8, 8, 8)), CellMask.All));
    }

    [Theory]
    [InlineData("firm")]
    [InlineData("soft")]
    public void AWeakBrushGetsOnToo(string tool)
    {
        var v = Surface((x, z) => 6 + ((x, z) == (4, 4) ? 1 : 0));
        double was = 7;
        foreach (int more in new[] { 20, 40, 80 })
        {
            v = Passes(v, 6, tool, .03, more);
            Assert.True(Height(v, 4, 4) < was - .05, $"after {more} more: {was:0.00} to {Height(v, 4, 4):0.00}");
            was = Height(v, 4, 4);
        }
    }

    [Fact]
    public void AMaskSaysWhichCellsMove()
    {
        var v = Surface((x, z) => 6 + ((x, z) == (4, 4) ? 1 : 0) - ((x, z) == (6, 4) ? 1 : 0));
        CellPos bump = new(4, 6, 4), dip = new(6, 5, 4);
        Assert.All(Pass(v, 6, "firm", 1, CellMask.Solid), c => Assert.True(!c.Before.IsAir && c.After.Fill < c.Before.Fill));
        Assert.All(Pass(v, 6, "firm", 1, CellMask.Air), c => Assert.True(c.Before.IsAir));
        Assert.Contains(Pass(v, 6, "firm", 1, CellMask.Solid), c => c.Position == bump);
        Assert.Contains(Pass(v, 6, "firm", 1, CellMask.Air), c => c.Position == dip && c.After.Material == 7);
        var both = Pass(v, 6, "firm", 1, CellMask.All);
        Assert.Contains(both, c => c.Position == bump);
        Assert.Contains(both, c => c.Position == dip);
    }

    [Fact]
    public void ACeilingAndAnOverhangGetEvenToo()
    {
        // A lump two cells deep hanging from a cave's roof, and one sticking out of a wall.
        foreach (bool roof in new[] { true, false })
        {
            CellPos At(int away) => roof ? new(4, 9 - away, 4) : new(9 - away, 5, 4);
            var cells = new Cell[Box.Count];
            foreach (var p in Selection.Cuboid(Box).Cells())
                if ((roof ? p.Y : p.X) >= 9 || p == At(1) || p == At(2)) cells[Box.Index(p)] = Cell.Of(1);
            var v = Passes(new CellVolume(Box, cells), 5, "area", 1, 20, CellMask.All);
            Assert.Equal(0, v[At(2)].Fill);
            Assert.InRange(v[At(1)].Fill, 0, 60);
            Assert.Equal(255, v[At(-1)].Fill);
        }
    }

    [Fact]
    public void GroundUnderAndBesideABuildingStays()
    {
        // A house's corner on level ground, half sunk into it, and a hole well away from it.
        var v = Surface((x, z) => 6.4);
        var cells = v.Cells.ToArray();
        foreach (var p in Selection.Cuboid(new(0, 5, 0, 4, 5, 4)).Cells()) cells[Box.Index(p)] = Cell.Of(143, 0);
        v = new CellVolume(Box, cells);
        Assert.Empty(Pass(v, 6, "area", 1));
        // Cut the ground away beside it: what carries the house stays.
        foreach (var p in Selection.Cuboid(new(4, 2, -8, 12, 6, 24)).Cells()) cells[Box.Index(p)] = Cell.Air;
        var cut = new CellVolume(Box, cells);
        var after = Passes(cut, 5, "area", 1, 20);
        foreach (var p in Selection.Cuboid(new(0, 4, 0, 4, 6, 4)).Cells()) Assert.Equal(cut[p], after[p]);
    }

    [Theory]
    [InlineData("area")]
    [InlineData("firm")]
    [InlineData("soft")]
    public void ABuildingsFloorTakesNoSoilFromTheGroundBesideIt(string tool)
    {
        foreach (double above in new[] { .2, .45, 1.3, 2 })
        {
            // A patio from x = 4 on, its top at 5, and the ground beside it a little or a lot higher.
            var cells = Surface((x, _) => x < 4 ? 5 + above : 4).Cells.ToArray();
            for (int z = Box.Z; z < Box.End.Z; z++)
            for (int x = 4; x < Box.End.X; x++)
            {
                cells[Box.Index(new(x, 4, z))] = Cell.Of(143, 0);
                cells[Box.Index(new(x, 5, z))] = Cell.Air;
            }
            var v = Passes(new CellVolume(Box, cells), 5, tool, 1, 40);
            foreach (var p in Selection.Cuboid(new(4, 5, Box.Z, 12, 8, 24)).Cells()) Assert.Equal(0, v[p].Fill);
            Assert.InRange(Height(v, 3, 4), 4.99, 5.01 + above * .6); // the ground's edge got round, not lower than the floor
        }
    }

    [Fact]
    public void SoilOnABuildingStaysLevel()
    {
        var cells = Surface((_, _) => 6.4).Cells.ToArray();
        foreach (var p in Selection.Cuboid(new(Box.X, Box.Y, Box.Z, 24, 14, 24)).Cells()) cells[Box.Index(p)] = Cell.Of(143, 0);
        Assert.Empty(Pass(new CellVolume(Box, cells), 6, "area", 1));
    }

    [Theory]
    [InlineData("area")]
    [InlineData("firm")]
    [InlineData("soft")]
    public void ACellarsRoofGetsNoHole(string tool)
    {
        foreach (double slope in new[] { 0, .15 })
        foreach (double thick in new[] { 1.2, 1.55, 1.8, 2 })
        foreach (double top in new[] { 6, 6.6 })
        {
            // A room seven cells wide right under the ground.
            double Top(int x) => top + slope * (x - 4);
            var cells = Surface((x, _) => Top(x)).Cells.ToArray();
            foreach (var p in Selection.Cuboid(new(1, 0, 1, 7, 8, 7)).Cells())
            {
                double left = Math.Clamp(Top(p.X) - p.Y, 0, 1) - Math.Clamp(Top(p.X) - thick - p.Y, 0, 1);
                int fill = (int)Math.Round(left * 255);
                if (p.Y < Top(p.X) - thick) cells[Box.Index(p)] = fill == 0 ? Cell.Air : Cell.Of(1, (byte)fill);
            }
            var v = new CellVolume(Box, cells);
            for (int i = 1; i <= 12; i++)
            {
                v = v.Apply(Pass(v, 6, tool, 1));
                foreach (var (x, z) in Middle())
                    Assert.True(Enumerable.Range(3, 6).Any(y => v[new(x, y, z)].Fill >= 128), $"pass {i}: a hole at {x},{z} in a roof {thick} thick at {top}, slope {slope}");
            }
        }
    }

    [Theory]
    [InlineData("soft", 1)]
    [InlineData("soft", .3)]
    [InlineData("firm", .2)]
    public void AWeakBrushLeavesNoThinCellsOnTopOfEachOther(string tool, double strength)
    {
        // Rough ground as the game's own often is: two or three partly filled cells on top of each other.
        var random = new Random(28);
        var rough = Enumerable.Range(0, 24 * 24).Select(_ => 5 * random.NextDouble()).ToArray();
        var cells = new Cell[Box.Count];
        foreach (var p in Selection.Cuboid(Box).Cells())
        {
            double top = 3 + (p.X + 8) * .3 + rough[(p.Z + 8) * 24 + p.X + 8];
            int fill = (int)Math.Round(255 * Math.Clamp((top - p.Y) / 1.6, 0, 1));
            if (fill > 0) cells[Box.Index(p)] = Cell.Of(1, (byte)fill);
        }
        var v = new CellVolume(Box, cells);
        for (int i = 1; i <= 40; i++)
        {
            var changes = Pass(v, 7, tool, strength);
            v = v.Apply(changes);
            foreach (var c in changes.Where(c => c.After is { Class: MaterialClass.Terrain, Fill: < 128 }))
                Assert.True(Selection.Cuboid(new(c.Position.X - 1, c.Position.Y - 1, c.Position.Z - 1, 3, 3, 3)).Cells().Any(q => v[q].Fill >= 128),
                    $"pass {i}: a loose thin cell at {c.Position} (fill {c.After.Fill})");
        }
    }

    [Theory]
    [InlineData("firm", .9)]
    [InlineData("soft", 1)]
    [InlineData("soft", .3)]
    public void HoldingABrushOnASpotComesToRest(string tool, double strength)
    {
        var random = new Random(6);
        var rough = Enumerable.Range(0, 24 * 24).Select(_ => 6 * random.NextDouble()).ToArray();
        var v = Surface((x, z) => 2 + (x + 8) * .3 + rough[(z + 8) * 24 + x + 8]);
        for (int i = 0; i < 1000; i++)
        {
            var changes = Pass(v, 6, tool, strength);
            if (changes.Count == 0) { output.WriteLine($"{tool} {strength}: at rest after {i}"); return; }
            v = v.Apply(changes);
        }
        Assert.Fail("still changing cells after 1000 passes");
    }

    [Fact]
    public void AThinPlaneAndItsUndersideAreStable()
    {
        var cells = new Cell[Box.Count];
        for (int z = Box.Z; z < Box.End.Z; z++)
        for (int x = Box.X; x < Box.End.X; x++)
        {
            cells[Box.Index(new(x, 5, z))] = Cell.Of(1);
            cells[Box.Index(new(x, 8, z))] = Cell.Of(1);
            cells[Box.Index(new(x, 9, z))] = Cell.Of(1);
        }
        Assert.Empty(Pass(new CellVolume(Box, cells), 6, "area", .5));
    }

    [Theory]
    [InlineData("area")]
    [InlineData("firm")]
    [InlineData("soft")]
    public void SlicedPassUsesTheSameOriginalSurfaceAcrossTheSeam(string tool)
    {
        var v = Surface((x, z) => 6 + (z == 3 ? 1 : z == 4 ? -1 : 0));
        var changes = Pass(v, 6, tool, .5);
        var parts = new List<CellChange>[2];
        Parallel.For(0, 2, i =>
        {
            using var slab = ComputeSlab.Open(new CellBox(-8, -8, i == 0 ? -8 : 4, 24, 24, 12));
            parts[i] = Pass(v, 6, tool, .5);
            Assert.Equal(1, slab.Calls);
        });
        Assert.NotEmpty(changes);
        Assert.Equal(changes, parts.SelectMany(x => x));
        Assert.All(changes, c => Assert.Equal(v[c.Position], c.Before));
    }

    [Fact]
    public void ThinFlatPlaneNextToBuildingWallRemainsStable()
    {
        var cells = new Cell[Box.Count];
        for (int z = Box.Z; z < Box.End.Z; z++)
        for (int x = Box.X; x < Box.End.X; x++)
        {
            cells[Box.Index(new(x, 5, z))] = x == 5
                ? (z % 2 == 0 ? Cell.Of(143, 0) : Cell.Of(151, 92))
                : Cell.Of(1);
        }
        var initial = new CellVolume(Box, cells);
        var v = initial;
        for (int i = 0; i < 30; i++)
        {
            var changes = Pass(v, 6, "area", .5);
            Assert.Empty(changes);
            v = v.Apply(changes);
        }
        Assert.Empty(Pass(initial, 6, "area", 1.0));
        Assert.True(initial.Cells.SequenceEqual(v.Cells));
    }

    [Theory]
    [InlineData("area", .5)]
    [InlineData("firm", 1.0)]
    [InlineData("soft", .5)]
    [InlineData("soft", 1.0)]
    public void BrickBoundaryTerracesWithBlocksAndHazeStayCleanAndMatchSliced(string tool, double strength)
    {
        var random = new Random(152);
        // Span brick seams x=8, y=8, z=8 with steep slopes, dips, building blocks and pre-existing haze.
        var v = Surface((x, z) => 5 + random.Next(0, 6));
        var cells = v.Cells.ToArray();
        cells[Box.Index(new(6, 8, 6))] = Cell.Of(143, 0);
        cells[Box.Index(new(7, 8, 6))] = Cell.Of(151, 92);
        // Add pre-existing flat haze at y=11..12 inside the brush across bricks (0,1,0) and (1,1,0).
        cells[Box.Index(new(2, 11, 2))] = Cell.Of(1, 50);
        cells[Box.Index(new(8, 11, 4))] = Cell.Of(2, 36);
        v = new CellVolume(Box, cells);

        for (int i = 1; i <= 30; i++)
        {
            var changes = Pass(v, 8, tool, strength);
            if (i is 1 or 10 or 30)
            {
                var parts = new List<CellChange>[2];
                Parallel.For(0, 2, s =>
                {
                    using var slab = ComputeSlab.Open(new CellBox(-8, -8, s == 0 ? -8 : 4, 24, 24, 12));
                    parts[s] = Pass(v, 8, tool, strength);
                    Assert.Equal(1, slab.Calls);
                });
                Assert.Equal(changes, parts.SelectMany(p => p));
            }
            v = v.Apply(changes);
            Assert.Equal(Cell.Of(143, 0), v[new(6, 8, 6)]);
            Assert.Equal(Cell.Of(151, 92), v[new(7, 8, 6)]);
            AssertNoHaze(v);
        }
        Assert.Equal(0, v[new(2, 11, 2)].Fill);
        Assert.Equal(0, v[new(8, 11, 4)].Fill);
    }

    [Theory]
    [InlineData(101, "area")]
    [InlineData(202, "firm")]
    [InlineData(303, "soft")]
    public void WildGroundAcrossBricksStaysCleanAndMatchesItsSlabs(int seed, string tool)
    {
        var rng = new Random(seed);
        var heights = new int[24, 24];
        for (int z = 0; z < 24; z++)
        for (int x = 0; x < 24; x++)
            heights[x, z] = 2 + rng.Next(0, 12); // heights 2..13 cross y=8 brick boundary and include 1..11-cell steps
        var v = Surface((x, z) => heights[x - Box.X, z - Box.Z]);
        for (int i = 1; i <= 15; i++)
        {
            var changes = Pass(v, 8, tool, i % 3 == 0 ? 1.0 : .5);
            if (i is 1 or 7 or 15)
            {
                var parts = new List<CellChange>[3];
                Parallel.For(0, 3, s =>
                {
                    using var slab = ComputeSlab.Open(new CellBox(-8, -8, -8 + s * 8, 24, 24, 8));
                    parts[s] = Pass(v, 8, tool, i % 3 == 0 ? 1.0 : .5);
                    Assert.Equal(1, slab.Calls);
                });
                Assert.Equal(changes, parts.SelectMany(p => p));
            }
            v = v.Apply(changes);
            foreach (var c in changes)
                if (c.After.Fill > 0) Assert.Equal(c.Before.IsAir ? (byte)7 : c.Before.Material, c.After.Material);
            Assert.All(Middle(), c => Assert.InRange(Height(v, c.X, c.Z), 1.99, 13.01));
            AssertNoHaze(v);
        }
    }

    private static long SumFill(CellVolume v)
    {
        long total = 0;
        foreach (var c in v.Cells) total += c.Fill;
        return total;
    }

    /// <summary>Under every partly filled cell of open ground lies a full one, and above it is nothing.</summary>
    private static void AssertOneSharpLayer(CellVolume v)
    {
        for (int z = 1; z <= 7; z++)
        for (int x = 1; x <= 7; x++)
        {
            int partly = Enumerable.Range(Box.Y, Box.SizeY).Count(y => v[new(x, y, z)].Fill is > 0 and < 255);
            Assert.True(partly <= 2, $"{partly} partly filled cells at {x},{z}");
        }
    }

    /// <summary>Every thin cell (fill 1–127) touches ground a player sees, or a building.</summary>
    private static void AssertNoHaze(CellVolume v)
    {
        foreach (var p in Selection.Cuboid(new(Box.X + 1, Box.Y + 1, Box.Z + 1, Box.SizeX - 2, Box.SizeY - 2, Box.SizeZ - 2)).Cells())
        {
            if (v[p] is not { Class: MaterialClass.Terrain, Fill: < 128 }) continue;
            bool touches = Selection.Cuboid(new(p.X - 1, p.Y - 1, p.Z - 1, 3, 3, 3)).Cells()
                .Any(q => v[q] is { Class: MaterialClass.Block } or { Class: MaterialClass.Terrain, Fill: >= 128 });
            Assert.True(touches, $"a loose thin cell at {p} (fill {v[p].Fill})");
        }
    }
}
