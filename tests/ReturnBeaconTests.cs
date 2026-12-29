using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using Xunit;
using static KilnShaper.Tests.PropsClearTests;

namespace KilnShaper.Tests;

/// <summary>A furnished tower was copied with the Return Beacon beside it (player report): the copy did nothing, and its owner had no way
/// to take it down. A copy leaves the beacon out and says so, and a copy that stands already can be removed. The game's own can't: an undo
/// put it back as such a copy.</summary>
public sealed class ReturnBeaconTests
{
    private static readonly PropTemplate Beacon = new(Guid.Parse("1c2e09d6-1050-4a9e-9311-de18563581bf"), "Prop_OpenWorld_SavePoint", "Open World Save Point", "Decorations");
    private const string LeftOut = "1 Return Beacon was left out: a copy of it wouldn't work.";
    private const string Kept = "1 Return Beacon stayed where it is: it wouldn't work anywhere else.";
    private static readonly EntityId Chair = new(31), Stands = new(32);

    private static async Task<(ClipboardFixture F, PropsBackendFake Props)> Room()
    {
        var props = new PropsBackendFake { Catalogue = Known(Beacon) };
        var f = new ClipboardFixture();
        foreach (var op in new IShaperOperation[] { new SetOperation(props), new CopyOperation(props), new CutOperation(props), new PasteOperation(props),
            new StackOperation(props), new MoveOperation(props), new SchemOperation(props), new DeletePropsOperation(props), new DuplicatePropsOperation(props) })
            f.Services.Registry.Register(op);
        await f.Select(0, 0, 0, 1, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        props.Live[Chair] = PropsFixture.Chair(Chair, new(.25, .25, .25));
        props.Live[Stands] = Object(32, Beacon, new(.75, .25, .25));
        return (f, props);
    }

    private static PropCatalogue Known(PropTemplate beacon) => new([PropsCatalogueTests.Chair, beacon], () => []);

    // What an earlier Shaper copied: it knew the beacon as any other object.
    private static async Task CopyAsBefore(ClipboardFixture f, PropsBackendFake props)
    {
        props.Catalogue = Known(Beacon with { Name = "Prop_Deco_Lamp" });
        Assert.EndsWith("2 objects.", (await f.Run("copy")).Text);
        props.Catalogue = Known(Beacon);
    }

    [Fact]
    public async Task A_copy_leaves_it_out_and_says_so()
    {
        var (f, props) = await Room();
        var copy = await f.Run("copy");
        Assert.EndsWith("1 objects. " + LeftOut, copy.Text);
        var paste = await f.Run("paste", "at=8,0,0");
        Assert.True(paste.Ok, paste.Text);
        Assert.DoesNotContain("Beacon", paste.Text);
        Assert.Equal([PropsCatalogueTests.Chair.Id], props.PlacedTemplates);
        Assert.Contains(LeftOut, (await f.Run("stack", "1", "up")).Text);
        Assert.Equal([PropsCatalogueTests.Chair.Id, PropsCatalogueTests.Chair.Id], props.PlacedTemplates);
        Assert.Empty(props.Removed);
    }

    [Theory]
    [InlineData("cut")]
    [InlineData("move", "4", "east")]
    public async Task Cut_and_move_leave_it_where_it_is(params string[] words)
    {
        var (f, props) = await Room();
        var result = await f.Run(words[0], words[1..]);
        Assert.True(result.Ok, result.Text);
        Assert.Contains(Kept, result.Text);
        Assert.Equal([Chair], props.Removed);
        Assert.DoesNotContain(Beacon.Id, props.PlacedTemplates);
    }

    [Theory]
    [InlineData("prop-delete")]
    [InlineData("set", "air")]
    public async Task Removing_takes_one_that_was_copied_before(params string[] words)
    {
        var (f, props) = await Room();
        var result = await f.Run(words[0], words[1..]);
        Assert.True(result.Ok, result.Text);
        Assert.DoesNotContain("Beacon", result.Text);
        Assert.Equal([Chair, Stands], props.Removed.OrderBy(e => e.Value));
    }

    [Theory]
    [InlineData("prop-delete")]
    [InlineData("set", "air")]
    [InlineData("prop-delete", "confirm")]
    public async Task Removing_leaves_the_games_own(params string[] words)
    {
        const string stays = "1 Return Beacon stayed where it is: Undo couldn't bring it back working.";
        var (f, props) = await Room();
        props.WorldsOwn.UnionWith([Chair, Stands]);
        var result = await f.Run(words[0], words[1..]);
        Assert.True(result.Ok, result.Text);
        Assert.Contains(stays, result.Text);
        Assert.Equal([Chair], props.Removed); // any other object of the world goes
        var aimed = await f.Run("prop-delete", "entity=32");
        Assert.False(aimed.Ok);
        Assert.Contains(stays, aimed.Text);
        Assert.Equal([Chair], props.Removed);
    }

    [Fact]
    public async Task The_one_under_the_crosshair_can_be_removed_and_not_copied()
    {
        var (f, props) = await Room();
        var copy = await f.Run("prop-duplicate", "entity=32", "dx=4");
        Assert.False(copy.Ok);
        Assert.EndsWith(LeftOut, copy.Text);
        var gone = await f.Run("prop-delete", "entity=32");
        Assert.True(gone.Ok, gone.Text);
        Assert.Equal([Stands], props.Removed);
    }

    [Fact]
    public async Task A_paste_of_an_older_copy_leaves_it_out_too()
    {
        var (f, props) = await Room();
        await CopyAsBefore(f, props);
        var preview = await f.RunFlags("paste", RequestFlags.Preview, "at=8,0,0");
        Assert.Contains("and 1 objects.", preview.Text);
        Assert.Contains(LeftOut, preview.Text);
        var paste = await f.Run("paste", "at=8,0,0");
        Assert.True(paste.Ok, paste.Text);
        Assert.Contains(LeftOut, paste.Text);
        Assert.Equal([PropsCatalogueTests.Chair.Id], props.PlacedTemplates);

        // left out with all the others: that is said alone
        var bare = await f.Run("paste", "at=16,0,0", "props=0");
        Assert.Contains("Its 2 objects are left out", bare.Text);
        Assert.DoesNotContain("Beacon", bare.Text);
    }

    [Fact]
    public async Task A_blueprint_saved_before_leaves_it_out_when_placed()
    {
        var (f, props) = await Room();
        f.Services.Schematics.Accept(ClipboardFixture.Player, "tower", new Schematic(2, 1, 1, [Voxel.Of(9), Voxel.Of(9)],
            [new(PropsCatalogueTests.Chair.Id, "Prop_Chair", new(.25f, .25f, .25f), Quaternion.Identity, uint.MaxValue),
             new(Beacon.Id, Beacon.Name, new(.75f, .25f, .25f), Quaternion.Identity, uint.MaxValue)]).ToBytes());
        var direct = await f.Run("schem", "paste", "tower", "at=8,0,0");
        Assert.True(direct.Ok, direct.Text);
        Assert.Contains(LeftOut, direct.Text);
        Assert.Equal([PropsCatalogueTests.Chair.Id], props.PlacedTemplates);
        Assert.True((await f.Run("schem", "load", "tower")).Ok);
        Assert.Contains(LeftOut, (await f.Run("paste", "at=16,0,0")).Text);
        Assert.Equal([PropsCatalogueTests.Chair.Id, PropsCatalogueTests.Chair.Id], props.PlacedTemplates);
    }

    [Fact]
    public async Task A_paste_fitted_to_the_ground_leaves_it_out_too()
    {
        var f = new Site.SitePlacementTests.SiteFixture();
        await f.CopyCottageWithYardApron(includeChair: true);
        f.FillSlopedGarden(50, 30, 50);
        f.Props.Catalogue = new([new(Site.SitePropsBackendFake.ChairGuid, Beacon.Name, Beacon.DisplayName, Beacon.Category)], () => []);
        var paste = await f.Run("paste", "site=yes", "site.support=perimeter", "site.drop=6", "site.material=2", "at=50,30,50");
        Assert.True(paste.Ok, paste.Text);
        Assert.Contains(LeftOut, paste.Text);
        Assert.Empty(f.Props.Placements);
        Assert.NotEmpty(f.World.Written);
    }
}
