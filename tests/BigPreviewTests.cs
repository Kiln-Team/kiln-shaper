using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using Xunit;
using CoreCell = KilnShaper.Core.Cell;

namespace KilnShaper.Tests;

/// <summary>The preview of a big paste, from the server's plan to the faces the player's game gets.</summary>
public sealed class BigPreviewTests
{
    // A copy of 98 x 105 x 95 cells: rough ground with a tower on it, pasted into the air over some ground.
    internal static KernelPlan Tower(params (CellPos At, CoreCell Cell)[] odd)
    {
        var rng = new Random(7);
        var changes = new List<KilnShaper.Core.CellChange>();
        for (int z = 0; z < 95; z++)
        for (int x = 0; x < 98; x++)
        {
            int ground = 20 + rng.Next(0, 6);
            for (int y = 0; y < 105; y++)
            {
                bool wall = x is >= 30 and < 60 && z is >= 30 and < 60 && (x % 6 == 0 || z % 6 == 0 || y % 8 == 0);
                var after = y <= ground ? CoreCell.Of((byte)rng.Next(1, 20), (byte)rng.Next(1, 256)) : wall ? CoreCell.Of(140, 0) : CoreCell.Air;
                if (after.IsAir) continue;
                var before = y < 3 ? CoreCell.Of(4) : CoreCell.Air;
                changes.Add(new(new(x - 40, y + 1489, z + 900), before, after));
            }
        }
        foreach (var (at, cell) in odd) changes.Add(new(new(at.X, at.Y, at.Z), CoreCell.Air, cell));
        return KernelPlan.From(changes, new(-40, 1489, 900, 98, 106, 95));
    }

    internal static Dictionary<PreviewKind, ShaperPreview> Arrives(KernelPlan plan, List<string> errors, out PreviewBatch batch)
    {
        batch = ProposedSurface.Build(ProposedSurface.Thinned(plan, 50_000, TestContext.Current.CancellationToken), 9, .5, new(100, 0, 200), touched: true);
        return Assemble(batch, errors);
    }

    private static Dictionary<PreviewKind, ShaperPreview> Assemble(PreviewBatch batch, List<string> errors)
    {
        var assembler = new PreviewAssembler();
        var got = new Dictionary<PreviewKind, ShaperPreview>();
        foreach (var page in batch.Pages)
        {
            if (assembler.Add(page, out var error) is { } done) got.Add(done.Kind, done);
            if (error is not null) errors.Add(error);
        }
        return got;
    }

    [Fact]
    public void A_big_copy_arrives_whole()
    {
        using var plan = Tower();
        var errors = new List<string>();
        var got = Arrives(plan, errors, out var batch);
        Assert.True(plan.Count > 200_000 && batch.Pages.Count > 5, $"{plan.Count} cells, {batch.Pages.Count} pages");
        Assert.Empty(errors);
        Assert.Equal(batch.Sent.OrderBy(s => s.Key), got.ToDictionary(g => g.Key, g => g.Value.Faces.Count).OrderBy(s => s.Key));
    }

    [Fact]
    public void One_cell_with_fill_and_no_material_does_not_take_the_shape_away()
    {
        // On top of the box, so its sides are never thinned out in this plan.
        using var plan = Tower([.. Enumerable.Range(0, 30).Select(i => (new CellPos(i, 1489 + 105, 920), new CoreCell(200 << 8)))]);
        var errors = new List<string>();
        var got = Arrives(plan, errors, out var batch);
        Assert.Empty(errors);
        Assert.Equal(batch.Sent.OrderBy(s => s.Key), got.ToDictionary(g => g.Key, g => g.Value.Faces.Count).OrderBy(s => s.Key));
    }

    [Fact]
    public void A_removed_object_and_the_ground_at_its_foot_share_the_same_red_faces()
    {
        var at = new CellPos(1, 2, 3);
        var markers = ProposedSurface.ObjectMarkers([at]);
        using var plan = KernelPlan.From([new KilnShaper.Core.CellChange(new(1, 2, 3), CoreCell.Of(5), CoreCell.Air)], new(1, 2, 3, 1, 1, 1));
        var thinned = ProposedSurface.Thinned(plan, 50_000, TestContext.Current.CancellationToken, markers);
        var batch = ProposedSurface.Build(thinned, 9, .5, default);
        var errors = new List<string>();
        var got = Assemble(batch, errors);
        Assert.Empty(errors);
        var red = got[PreviewKind.Removed];
        Assert.Equal(markers.Count + 1, red.Faces.Count); // only the ground's top isn't on the post already
        Assert.False(red.Thinned);
        Assert.Equal(red.Faces.Count, red.Faces.DistinctBy(f => (f.Cell, f.Direction)).Count());
        var sparse = ProposedSurface.Faces(new Dictionary<CellPos, PlannedCell> { [at] = new(CoreCell.Of(5), CoreCell.Air) });
        ProposedSurface.AddRemoved(sparse, markers);
        Assert.Equal(sparse[PreviewKind.Removed], red.Faces);
    }

    [Fact]
    public void Small_colours_never_push_a_preview_over_its_limit()
    {
        Assert.Equal([49_998, 1, 1, 0], ProposedSurface.Keep([300_000, 2, 2, 0], 50_000));
        Assert.Equal([1, 1, 49_998, 0], ProposedSurface.Keep([2, 2, 300_000, 0], 50_000));
        Assert.Equal([30, 2, 0, 1], ProposedSurface.Keep([30, 2, 0, 1], 50_000));
        Assert.Equal(2, ProposedSurface.Keep([10, 10, 10, 10], 2).Sum());
        Assert.All(ProposedSurface.Keep([10, 10, 10, 10], 2), n => Assert.True(n >= 0));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(30)]
    public void A_few_cells_of_another_colour_arrive_beside_a_big_one(int few)
    {
        var faces = new Dictionary<PreviewKind, List<BuildSurfaceFace>>
        {
            [PreviewKind.Added] = [.. Enumerable.Range(0, 3_000_000).Select(i =>
                new BuildSurfaceFace(new(i / 6 % 1000, 0, i / 6000), (BuildFaceDirection)(i % 6), 5, BuildBlockKind.Terrain))],
            [PreviewKind.Repainted] = ProposedSurface.Faces(Enumerable.Range(0, few).ToDictionary(x => new CellPos(x, 9, 9),
                _ => new PlannedCell(CoreCell.Of(4), CoreCell.Of(5))))[PreviewKind.Repainted],
        };
        var batch = ProposedSurface.Build(ProposedSurface.Thin(faces, 50_000), 9, .5, default, touched: true);
        var errors = new List<string>();
        var got = Assemble(batch, errors);
        Assert.Empty(errors);
        Assert.Equal([PreviewKind.Added, PreviewKind.Touched], got.Keys.Order());
        Assert.True(got[PreviewKind.Touched].Thinned);
        Assert.Equal(batch.Faces, got.Values.Sum(g => g.Faces.Count));
        Assert.InRange(batch.Faces, 49_990, 50_000);
    }

    private sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) { }
        public void Cancel(uint id) { }
    }

    [Fact]
    public void A_page_that_cannot_be_read_is_in_the_log_once_per_session()
    {
        using var kiln = new KilnHarness();
        var config = kiln.Run(() => Config.Register<ShaperClientSettings>(ConfigKind.Client, "big-preview"));
        var said = new List<string>();
        var client = kiln.Run(() => new ShaperClient(null!, new Transport(), config) { Say = _ => { }, WarnLine = said.Add, Post = a => a() });
        try
        {
            for (int world = 0; world < 2; world++)
            {
                kiln.Run(client.OnReady);
                client.OnWelcome(new(ShaperProtocol.Version, new PanelSessionTests.Session().Grant, .5));
                said.Clear();
                for (int page = 0; page < 3; page++) client.OnPreview(new ShaperPreviewPage(1, page, 3, .5, default, PreviewKind.Added, [1, 2, 3]));
                Assert.Contains("preview", Assert.Single(said));
            }
        }
        finally { kiln.Run(client.Dispose); }
    }
}
