using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Site;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>copies of coasters, plates and other displays with what they show.</summary>
public sealed class DisplayItemsTests
{
    private static readonly Guid CoasterId = Guid.Parse("5b0d9c1e-6d0f-4c8b-9a0f-0f2f7d1c4a11");
    private static readonly Guid ChestId = Guid.Parse("5b0d9c1e-6d0f-4c8b-9a0f-0f2f7d1c4a12");
    private static readonly EntityId Coaster = new(31), Chest = new(32);
    private static readonly StoredItem Potion = new(0, 500, 1), Food = new(1, 501, 5);
    private static readonly StoredItem Sword = new(3, 502, 1, new StoredGear(28, 3, 2, true));

    private static (ClipboardFixture F, PropsBackendFake Props) Setup(params StoredItem[] holds)
    {
        var props = new PropsBackendFake
        {
            Catalogue = new([new PropTemplate(CoasterId, "Prop_Collection_Coaster", "Coaster", "Furniture", 200),
                new PropTemplate(ChestId, "Prop_Storage_Chest", "Chest", "Storage", 201)], () => []),
        };
        var f = new ClipboardFixture();
        foreach (var op in new ClipboardOperation[] { new CopyOperation(props), new CutOperation(props), new PasteOperation(props),
            new RotateClipboardOperation(props), new FlipClipboardOperation(props), new StackOperation(props), new MoveOperation(props), new SchemOperation(props) })
            f.Services.Registry.Register(op);
        f.World.CellHistory = new(f.World);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        props.Shelves.Kinds.Add(CoasterId);
        props.Live[Coaster] = PropsFixture.Chair(Coaster, new(.25, .25, .25)) with { Template = CoasterId, TemplateName = "Prop_Collection_Coaster" };
        if (holds.Length == 0) holds = [Potion, Food, Sword];
        props.Shelves.Add(Coaster, holds);
        props.ItemsIn[Coaster] = holds.Length;
        return (f, props);
    }

    private static async Task Copy(ClipboardFixture f)
    {
        await f.Select(0, 0, 0, 1, 1, 1);
        var copy = await f.Run("copy");
        Assert.True(copy.Ok, copy.Text);
    }

    // The new displays: everything placed, in order.
    private static EntityId[] Placed(PropsBackendFake props) => [.. props.Live.Keys.Where(k => k != Coaster && k != Chest).OrderBy(k => k.Value)];

    private static CellClipboard Clip(ClipboardFixture f) => ((ClipboardStore)f.Pipe.StateOf(ClipboardFixture.Player).Clipboard!).Value!;

    [Fact]
    public async Task An_object_without_items_needs_no_extra_inventory_reads()
    {
        var (f, props) = Setup();
        props.ItemsIn[Coaster] = 0;
        await Copy(f);
        Assert.Equal(0, props.Shelves.Asks);
    }

    [Fact]
    public async Task A_paste_puts_the_same_items_into_the_new_display_and_the_chest()
    {
        var (f, props) = Setup();
        props.Live[Chest] = PropsFixture.Chair(Chest, new(.75, .25, .25)) with { Template = ChestId, TemplateName = "Prop_Storage_Chest" };
        props.ItemsIn[Chest] = 2;
        props.Shelves.Kinds.Add(ChestId);
        props.Shelves.Add(Chest, Food, Potion with { Slot = 13 });
        await f.Select(0, 0, 0, 1, 1, 1);
        var copy = await f.Run("copy");
        Assert.True(copy.Ok, copy.Text);
        Assert.DoesNotContain("and displays", copy.Text);
        var paste = await f.Run("paste", "at=8,0,0");
        Assert.True(paste.Ok, paste.Text);
        var made = Placed(props);
        Assert.Equal(2, made.Length);
        var coaster = made.Single(id => props.Live[id].Template == CoasterId);
        Assert.Equal([Potion, Food, Sword], props.Shelves.Holds(coaster));
        Assert.Equal([Food, Potion with { Slot = 13 }], props.Shelves.Holds(made.Single(id => id != coaster)));
        Assert.Contains("Gear keeps its level, rarity and upgrades.", paste.Text);
        Assert.Equal([Potion, Food, Sword], props.Shelves.Holds(Coaster)); // the original keeps its own

        // pasted again elsewhere: the same once more
        var again = await f.Run("paste", "at=16,0,0");
        Assert.True(again.Ok, again.Text);
        Assert.Equal(2, props.Live.Keys.Count(id => id != Coaster && props.Shelves.IsDisplay(id) && props.Shelves.Holds(id).Length == 3));
    }

    [Fact]
    public async Task A_copy_of_displays_alone_says_nothing_about_empty_containers()
    {
        var (f, _) = Setup();
        await f.Select(0, 0, 0, 1, 1, 1);
        var copy = await f.Run("copy");
        Assert.DoesNotContain("copied empty", copy.Text);
    }

    [Fact]
    public async Task Move_transfers_the_original_stacks_without_confirm_and_links_the_piece()
    {
        var (f, props) = Setup();
        props.Live[Coaster] = props.Live[Coaster] with { ItemId = 200 };
        await f.Select(0, 0, 0, 1, 1, 1);
        var move = await f.Run("move", "6", "east");
        Assert.True(move.Ok, move.Text);
        var placed = Assert.Single(props.Live.Values);
        Assert.Equal(200u, placed.ItemId);
        Assert.Equal([Potion, Food, Sword], props.Shelves.Holds(placed.Entity));
        Assert.Empty(props.Shelves.Holds(Coaster));
        Assert.Equal(Coaster, Assert.Single(props.Moves).Before.Entity);
    }

    [Fact]
    public async Task Turning_and_mirroring_keep_what_the_displays_show()
    {
        var (f, props) = Setup();
        await Copy(f);
        Assert.True((await f.Run("rotate", "90")).Ok);
        Assert.True((await f.Run("flip")).Ok);
        Assert.True((await f.Run("paste", "at=8,0,0")).Ok);
        Assert.Equal([Potion, Food, Sword], props.Shelves.Holds(Assert.Single(Placed(props))));
    }

    [Fact]
    public async Task A_repeat_fills_every_copy()
    {
        var (f, props) = Setup();
        await f.Select(0, 0, 0, 1, 1, 1);
        var repeat = await f.Run("stack", "2", "east");
        Assert.True(repeat.Ok, repeat.Text);
        var made = Placed(props);
        Assert.Equal(2, made.Length);
        Assert.All(made, id => Assert.Equal([Potion, Food, Sword], props.Shelves.Holds(id)));
    }

    [Fact]
    public async Task A_cut_with_confirm_brings_the_items_to_its_paste()
    {
        var (f, props) = Setup();
        await f.Select(0, 0, 0, 1, 1, 1);
        var cut = await f.Run("cut", "confirm");
        Assert.True(cut.Ok, cut.Text);
        Assert.False(props.Live.ContainsKey(Coaster));
        Assert.True((await f.Run("paste", "at=8,0,0")).Ok);
        Assert.Equal([Potion, Food, Sword], props.Shelves.Holds(Assert.Single(props.Live.Keys)));
    }

    [Fact]
    public async Task A_blueprint_never_holds_the_items()
    {
        var (f, props) = Setup();
        await Copy(f);
        var saved = await f.Run("schem", "save", "shelf", "clipboard=yes");
        Assert.True(saved.Ok, saved.Text);
        var loaded = await f.Run("schem", "load", "shelf");
        Assert.True(loaded.Ok, loaded.Text);
        Assert.All(Clip(f).Props.ToArray(), p => Assert.Null(p.Contents));
        var paste = await f.Run("paste", "at=8,0,0");
        Assert.True(paste.Ok, paste.Text);
        Assert.Empty(props.Shelves.Holds(Assert.Single(Placed(props))));
    }

    [Fact]
    public async Task What_cannot_be_put_in_is_counted()
    {
        var (f, props) = Setup();
        props.Shelves.Refused.Add(Food.Item);
        await Copy(f);
        var paste = await f.Run("paste", "at=8,0,0");
        Assert.True(paste.Ok, paste.Text);
        Assert.Contains("5 items couldn't be placed.", paste.Text);
        props.Shelves.Refused.Add(Potion.Item);
        props.Shelves.Refused.Remove(Food.Item);
        Assert.Contains("1 item couldn't be placed.", (await f.Run("paste", "at=16,0,0")).Text);
    }

    [Fact]
    public async Task A_display_that_cannot_be_read_is_named()
    {
        var (f, props) = Setup();
        props.Shelves.Unreadable.Add(Coaster);
        await f.Select(0, 0, 0, 1, 1, 1);
        var copy = await f.Run("copy");
        Assert.Contains("1 container couldn't be read. Its copy is empty.", copy.Text);
    }

    [Fact]
    public async Task Undo_takes_the_new_display_away_with_what_was_put_in_and_redo_brings_nothing_back()
    {
        var (f, props) = Setup();
        await Copy(f);
        Assert.True((await f.Run("paste", "at=8,0,0")).Ok);
        var made = Assert.Single(Placed(props));
        for (int round = 0; round < 2; round++)
        {
            var undo = await f.Run("undo");
            Assert.True(undo.Ok, undo.Text);
            Assert.Empty(props.Shelves.Holds(made)); // empty, so Kiln takes it away with the paste
            var redo = await f.Run("redo");
            Assert.True(redo.Ok, redo.Text);
            Assert.Contains("Containers come back empty.", redo.Text);
            Assert.Empty(props.Shelves.Holds(made));
        }
        // what a player puts into that number's display afterwards is theirs, also when it looks like what was pasted
        props.Shelves.Add(made, Potion);
        Assert.True((await f.Run("undo")).Ok);
        Assert.Equal([Potion], props.Shelves.Holds(made));
        Assert.Equal([Potion, Food, Sword], props.Shelves.Holds(Coaster));
    }

    [Theory]
    [InlineData("swapped")]
    [InlineData("added")]
    [InlineData("more of one")]
    [InlineData("gem")]
    public async Task Undo_leaves_a_display_that_holds_something_else(string change)
    {
        var (f, props) = Setup();
        await Copy(f);
        Assert.True((await f.Run("paste", "at=8,0,0")).Ok);
        var made = Assert.Single(Placed(props));
        switch (change)
        {
            case "swapped": props.Shelves.Swap(made, 0, new(0, 777, 1)); break;
            case "added": props.Shelves.Swap(made, 5, new(5, 777, 1)); break;
            case "more of one": props.Shelves.Swap(made, 1, Food with { Count = 6 }); break;
            default: props.Shelves.Gemmed.Add((made, Sword.Slot)); break;
        }
        var before = props.Shelves.Holds(made);
        Assert.True((await f.Run("undo")).Ok);
        Assert.Equal(before, props.Shelves.Holds(made)); // nothing of it goes: not the player's item, and not the others
    }

    [Fact]
    public async Task Undo_after_a_player_took_an_item_takes_the_rest()
    {
        var (f, props) = Setup();
        await Copy(f);
        Assert.True((await f.Run("paste", "at=8,0,0")).Ok);
        var made = Assert.Single(Placed(props));
        props.Shelves.Swap(made, Potion.Slot, null);
        Assert.True((await f.Run("undo")).Ok);
        Assert.Empty(props.Shelves.Holds(made));
    }

    [Fact]
    public async Task A_paste_fitted_to_the_ground_fills_its_displays()
    {
        var f = new SitePlacementTests.SiteFixture();
        f.Props.Shelves.Kinds.Add(SitePropsBackendFake.ChairGuid);
        f.Props.ItemCounts[new(41)] = 2;
        f.Props.Shelves.Add(new(41), Potion, Food); // the cottage's chair, a display here
        await f.CopyCottageWithYardApron(includeChair: true);
        f.FillSlopedGarden(50, 30, 50);
        var paste = await f.Run("paste", "site=yes", "site.support=perimeter", "site.drop=6", "site.material=2", "at=50,30,50");
        Assert.True(paste.Ok, paste.Text);
        var made = Assert.Single(f.Props.Live.Keys, k => k.Value != 41);
        Assert.Equal([Potion, Food], f.Props.Shelves.Holds(made));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_loose_item_turns_with_the_copy_and_only_what_undo_takes_comes_back(bool blocks)
    {
        var (f, props) = Setup();
        props.Live.Clear();
        if (!blocks) f.World.Cells.Clear();
        var original = await props.PutPickup(new(501, 3, 2, 1), new(.25, .25, .25), System.Numerics.Quaternion.Identity);
        await Copy(f);
        Assert.True((await f.Run("rotate", "90")).Ok);
        var paste = await f.Run("paste", "at=8,0,0");
        Assert.True(paste.Ok, paste.Text);
        var copy = Assert.Single(props.Live.Values, p => p.Entity != original);
        Assert.Equal(new LooseItem(501, 3, 2, 1), props.Pickup(copy.Entity));
        Assert.NotEqual(System.Numerics.Quaternion.Identity, copy.Rotation);
        Assert.True((await f.Run("undo")).Ok);
        Assert.Single(props.Pickups);
        Assert.True((await f.Run("redo")).Ok);
        var again = Assert.Single(props.Pickups.Keys, id => id != original);
        props.TakePickup(again);
        await f.Run("undo");
        await f.Run("redo");
        Assert.Equal(original, Assert.Single(props.Pickups.Keys));
    }

    [Theory]
    [InlineData("cut")]
    [InlineData("move")]
    public async Task A_loose_item_returns_on_undo(string operation)
    {
        var (f, props) = Setup();
        props.Live.Clear();
        var original = await props.PutPickup(new(501, 3), new(.25, .25, .25), System.Numerics.Quaternion.Identity);
        await f.Select(0, 0, 0, 1, 1, 1);
        var result = operation == "cut" ? await f.Run("cut") : await f.Run("move", "6", "east");
        Assert.True(result.Ok, result.Text);
        Assert.DoesNotContain(original, props.Pickups.Keys);
        Assert.Equal(operation == "cut" ? 0 : 1, props.Pickups.Count);
        Assert.True((await f.Run("undo")).Ok);
        Assert.Equal(new WorldPosition(.25, .25, .25), Assert.Single(props.Live.Values).Position);
    }

    [Fact]
    public async Task A_refused_transfer_returns_earlier_stacks_to_the_original()
    {
        var (f, props) = Setup();
        props.Shelves.Refused.Add(Food.Item);
        await f.Select(0, 0, 0, 1, 1, 1);
        Assert.False((await f.Run("move", "6", "east")).Ok);
        Assert.Equal([Potion, Food, Sword], props.Shelves.Holds(Coaster));
        Assert.Contains(Coaster, props.Live.Keys);
    }
}
