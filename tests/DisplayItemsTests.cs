using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Schematics;
using KilnShaper.Share;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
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
            ItemTypes = new uint[] { 200, 201, 500, 501, 502 }.Select(i => new ItemInfo(new(i), $"Item{i}", $"Item{i}",
                i == 502 ? 1 : 100, default, default, i == 502, 0, 100, 0, 0, new Guid((int)i, 0, 0, new byte[8]))).ToArray(),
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
    public async Task A_blueprint_keeps_the_items_and_resolves_them_on_the_receiving_server()
    {
        var (f, props) = Setup();
        props.Live[Coaster] = props.Live[Coaster] with { ItemId = 200 };
        await props.PutPickup(new(500, 3, 2, 1), new(.4, .25, .4), System.Numerics.Quaternion.Identity);
        await Copy(f);
        var saved = await f.Run("schem", "save", "shelf", "clipboard=yes");
        Assert.True(saved.Ok, saved.Text);
        var loaded = await f.Run("schem", "load", "shelf");
        Assert.True(loaded.Ok, loaded.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "shelf", out var bytes));
        using var stream = new MemoryStream(bytes);
        var header = SchematicHeaders.Read(stream);
        Assert.True(string.IsNullOrEmpty(header.Author));
        Assert.True(string.IsNullOrEmpty(header.Shaper?.Author));
        stream.Position = 0;
        Assert.Equal(0u, Assert.Single(Schematic.Read(stream).Props).ItemId);
        var shared = ShareExports.FilterSchematic(bytes, false, true);
        Assert.True(f.Services.Schematics.Accept(ClipboardFixture.Player, "again", shared));
        var records = Clip(f).Props.ToArray();
        Assert.All(records, p => Assert.Equal(0ul, p.SourceId));
        Assert.Equal(3, Assert.Single(records, p => p.Contents != null).Contents!.Count);
        props.ItemTypes = props.ItemTypes.Select(t => t.Id.Value == 500 ? t with { Id = new(999) } : t).ToArray();
        var paste = await f.Run("paste", "at=8,0,0");
        Assert.True(paste.Ok, paste.Text);
        var made = Assert.Single(props.Live.Values, p => p.Template == CoasterId && p.Entity != Coaster);
        Assert.Equal(200u, made.ItemId);
        Assert.Equal([Potion with { Item = 999 }, Food, Sword], props.Shelves.Holds(made.Entity));
        Assert.Contains(new LooseItem(999, 3, 2, 1), props.Pickups.Values);
        props.ItemTypes = props.ItemTypes.Where(t => t.Id.Value != 999).ToArray();
        var again = await f.Run("schem", "paste", "again", "at=16,0,0");
        Assert.True(again.Ok, again.Text);
        Assert.Contains("Left out 4 items this server doesn't know.", again.Text);
        Assert.Equal(2, props.Pickups.Count);
    }

    [Theory]
    [InlineData(0, 1)] // invalid owner
    [InlineData(5, 16)] // slot out of range
    [InlineData(22, 0)] // empty stack
    [InlineData(24, 3)] // unknown kind
    [InlineData(-1, 0)] // duplicate slot
    [InlineData(-2, 0)] // truncated row
    public void Blueprint_rejects_invalid_slots_and_counts(int offset, byte value)
    {
        PropRecord[] rows = [new(CoasterId, default) { Contents = [Potion with { ItemGuid = CoasterId }] }];
        var bytes = Convert.FromBase64String(BlueprintItems.Write(rows)!);
        if (offset == -1) bytes = [.. bytes, .. bytes];
        else if (offset == -2) bytes = bytes[..^1];
        else bytes[offset] = value;
        Assert.Throws<InvalidDataException>(() => BlueprintItems.Read(Convert.ToBase64String(bytes), rows, System.Numerics.Vector3.One));
    }

    [Fact]
    public void Blueprint_rejects_impossible_pickups_and_large_totals()
    {
        var row = new PropRecord(LooseObjects.Template, new(1, 0, 0))
            { Pickup = new LooseItem(500, 65535) { ItemGuid = CoasterId } };
        var bytes = Convert.FromBase64String(BlueprintItems.Write([row])!);
        string many = Convert.ToBase64String(Enumerable.Repeat(bytes, 31).SelectMany(x => x).ToArray());
        Assert.Throws<InvalidDataException>(() => BlueprintItems.Read(many, [], System.Numerics.Vector3.One));
        foreach (int at in new[] { 26, 28, 40 })
        {
            var damaged = bytes.ToArray();
            Array.Fill(damaged, at == 26 ? (byte)5 : (byte)255, at, at == 26 ? 1 : 8);
            Assert.Throws<InvalidDataException>(() => BlueprintItems.Read(Convert.ToBase64String(damaged), [], System.Numerics.Vector3.One));
        }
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
    public async Task Undo_of_furniture_alone_leaves_a_display_that_holds_something_else(string change)
    {
        var (f, props) = Setup();
        f.World.Cells.Clear();
        f.World.CellHistory!.Props = props;
        props.Journal = f.World.CellHistory;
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
        var undo = await f.Run("undo");
        Assert.True(undo.Ok, undo.Text);
        Assert.Contains("Containers with items in them, or whose items changed since, were left in place.", undo.Text);
        Assert.Contains(made, props.Live.Keys);
        Assert.Equal(before, props.Shelves.Holds(made)); // nothing of it goes: not the player's item, and not the others
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("an item")]
    [InlineData("a gem")]
    public async Task Undo_of_blocks_and_a_changed_chest_changes_nothing_and_says_which_chest(string changed)
    {
        var (f, props) = Setup();
        await Copy(f);
        Assert.True((await f.Run("paste", "at=8,0,0")).Ok);
        var id = Assert.Single(Placed(props));
        var made = props.Live[id];
        f.Guard.Protected.Add((new(8, 0, 0, 2, 2, 2), new(id, "Coaster", made.Position) { Prop = made, HoldsItems = true }));
        if (changed == "an item") props.Shelves.Swap(id, 0, new(0, 777, 1));
        else if (changed == "a gem") props.Shelves.Gemmed.Add((id, Sword.Slot));
        var preview = await f.RunFlags("undo", RequestFlags.Preview);
        var undo = await f.Run("undo");
        Assert.Equal(changed == "nothing", undo.Ok);
        Assert.Equal(changed == "nothing", preview.Ok);
        Assert.Equal(changed == "nothing" ? 0 : 3, props.Shelves.Holds(id).Length);
        Assert.Equal(changed != "nothing", f.World.Cells.GetValueOrDefault(new(8, 0, 0)) == Voxel.Of(5));
        if (!undo.Ok) Assert.StartsWith($"The items in {props.NameOf(made)} (about 4 m east) were changed since. Empty it, then undo again.", undo.Text);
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

    private static SurvivalMaterialCostsTests.FakeMaterialBank Paying(ClipboardFixture f, int copies = 1)
    {
        var bank = new SurvivalMaterialCostsTests.FakeMaterialBank();
        bank.ItemMap[5] = (new(1005), "Stone");
        bank.Backpack[new(1005)] = 20;
        bank.Backpack[new(200)] = copies;
        bank.MagicChests[new(500)] = copies;
        bank.MagicChests[new(501)] = 5 * copies;
        f.Services.Materials = bank;
        f.Settings.RequireMaterials = true;
        return bank;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Paid_gear_uses_the_owners_piece_or_stays_with_them(bool accepted)
    {
        var (f, props) = Setup(Sword);
        var bank = Paying(f);
        await Copy(f);
        var missing = await f.Run("paste", "at=8,0,0");
        Assert.False(missing.Ok);
        Assert.Contains("Item502", missing.Text);
        Assert.Empty(bank.Deductions);
        var mine = Sword with { Gear = new StoredGear(12, 1) };
        bank.Gear.Add((new(67), new InventorySlot(new SlotId(1), new(502), 1, new(1000), 12, ItemRarity.Uncommon,
            InventoryCategory.Generic, 0, true, false, false, 0)));
        bank.ReceiveGear = (entity, slot) =>
        {
            Assert.Equal(Sword.Slot, slot);
            if (accepted) props.Shelves.Swap(entity, slot, mine);
            return accepted;
        };
        var result = await f.Run("paste", "at=8,0,0");
        Assert.True(result.Ok, result.Text);
        Assert.Equal(accepted ? 0 : 1, bank.Gear.Count);
        var held = props.Shelves.Holds(Assert.Single(Placed(props)));
        if (accepted) Assert.Equal(mine, Assert.Single(held));
        else Assert.Empty(held);
    }

    [Fact]
    public async Task Paid_gear_is_the_piece_most_like_the_copied_one_and_never_a_worn_one()
    {
        var (f, props) = Setup(Sword); // level 28 with 2 upgrades, epic
        var bank = Paying(f);
        InventorySlot Piece(uint slot, int level, ItemRarity rarity) => new(new SlotId(slot), new(502), 1, new(1000 + slot), level, rarity,
            InventoryCategory.Generic, 0, true, false, false, 0);
        var (best, like, worse) = (Piece(1, 45, ItemRarity.Legendary), Piece(2, 30, ItemRarity.Epic), Piece(3, 30, ItemRarity.Common));
        foreach (var piece in new[] { best, worse, like }) bank.Gear.Add((new(67), piece));
        bank.ReceiveGear = (_, _) => true;
        await Copy(f);
        Assert.True((await f.Run("paste", "at=8,0,0")).Ok);
        Assert.Equal([best, worse], bank.Gear.Select(g => g.Slot));
        // One that can't go leaves it to the next.
        int asked = 0;
        bank.ReceiveGear = (_, _) => ++asked == 2;
        bank.Backpack[new(200)] = 1;
        var paste = await f.Run("paste", "at=16,0,0");
        Assert.True(paste.Ok, paste.Text);
        Assert.DoesNotContain("couldn't be placed", paste.Text);
        Assert.Equal([worse], bank.Gear.Select(g => g.Slot));
    }

    [Fact]
    public async Task A_survival_preview_reads_the_players_items_once()
    {
        var (f, _) = Setup(Potion, Food);
        var bank = Paying(f);
        await Copy(f);
        int before = bank.StockChecks;
        Assert.True((await f.RunFlags("paste", RequestFlags.Preview, "at=8,0,0")).Ok);
        Assert.Equal(1, bank.StockChecks - before);
    }

    [Fact]
    public async Task Paid_items_wait_until_the_new_chest_found_its_place_and_stay_when_it_finds_none()
    {
        var (f, props) = Setup(Potion, Food);
        var bank = Paying(f);
        await Copy(f);
        props.Changing = () => props.Falls = true;
        var paste = await f.Run("paste", "at=8,0,0");
        Assert.Contains("6 items couldn't be placed.", paste.Text);
        Assert.Empty(Placed(props));
        Assert.Equal(1, bank.MagicChests[new(500)]);
        Assert.Equal(5, bank.MagicChests[new(501)]);
    }

    [Fact]
    public async Task Canceling_a_repeat_keeps_only_the_furniture_that_stands_charged()
    {
        var (f, props) = Setup(Potion, Food);
        var bank = Paying(f, 3);
        f.World.Cells.Clear();
        await f.Select(0, 0, 0, 1, 1, 1);
        props.Changing = () => f.Pipe.StateOf(ClipboardFixture.Player).Job?.Cancel.Cancel();
        await f.Run("stack", "3", "east");
        Assert.Single(Placed(props));
        Assert.Equal(2, bank.Backpack[new(200)]);
        Assert.Equal(3, bank.MagicChests[new(500)]);
        Assert.Equal(15, bank.MagicChests[new(501)]);
    }

    [Fact]
    public async Task Competing_pastes_cannot_spend_the_same_stock_twice()
    {
        var (first, one) = Setup(Potion);
        var (second, two) = Setup(Potion);
        var bank = Paying(first);
        second.Settings.RequireMaterials = true;
        second.Services.Materials = bank;
        await Copy(first);
        await Copy(second);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bank.BeforeCharge = () => { started.SetResult(); return proceed.Task; };
        var waiting = first.Run("paste", "at=8,0,0");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var done = await second.Run("paste", "at=16,0,0");
            Assert.True(done.Ok, done.Text);
        }
        finally { proceed.SetResult(); }
        Assert.False((await waiting).Ok);
        Assert.Empty(Placed(one));
        Assert.Single(Placed(two));
        Assert.Equal(0, bank.Backpack[new(200)]);
        Assert.Equal(0, bank.MagicChests[new(500)]);
        Assert.Equal(19, bank.Backpack[new(1005)]);
    }

    [Fact]
    public async Task No_second_charge_for_objects_already_standing()
    {
        var (f, props) = Setup(Potion);
        var bank = Paying(f);
        await Copy(f);
        Assert.True((await f.Run("paste", "at=8,0,0")).Ok);
        var charged = bank.Deductions.Count;
        var again = await f.Run("paste", "at=8,0,0");
        Assert.True(again.Ok, again.Text);
        Assert.Equal(charged, bank.Deductions.Count);
        Assert.Single(Placed(props));
    }

    [Fact]
    public async Task Failure_after_the_first_deduction_restores_the_bag_without_placing_anything()
    {
        var (f, props) = Setup(Potion);
        var bank = Paying(f);
        bank.FailOnTakeNumber = 2;
        await Copy(f);
        Assert.False((await f.Run("paste", "at=8,0,0")).Ok);
        Assert.Empty(Placed(props));
        Assert.Equal(1, bank.Backpack[new(200)]);
        Assert.Single(bank.Refunds);
        Assert.Equal(20, bank.Backpack[new(1005)]);
    }

    [Fact]
    public async Task Survival_previews_all_costs_and_only_scales_blocks()
    {
        var (f, props) = Setup(Potion, Food);
        var bank = Paying(f);
        bank.Multipliers[ClipboardFixture.Player.Value] = 3;
        await Copy(f);
        var preview = await f.RunFlags("paste", RequestFlags.Preview, "at=8,0,0");
        Assert.True(preview.Ok, preview.Text);
        foreach (string name in new[] { "Stone", "Item200", "Item500", "Item501" }) Assert.Contains(name, preview.Text);
        Assert.Empty(bank.Deductions);
        var paste = await f.Run("paste", "at=8,0,0");
        Assert.True(paste.Ok, paste.Text);
        var made = Assert.Single(Placed(props));
        Assert.Equal(200u, props.Live[made].ItemId);
        Assert.Equal([Potion, Food], props.Shelves.Holds(made));
        Assert.Equal(17, bank.Backpack[new(1005)]);
        Assert.Equal(0, bank.Backpack[new(200)]);
        Assert.All(bank.MagicChests.Values, v => Assert.Equal(0, v));
        Assert.False((await f.Run("undo")).Ok);
        var next = await f.Run("paste", "at=16,0,0");
        Assert.False(next.Ok);
        Assert.Contains("Item200", next.Text);
        Assert.Single(Placed(props));
        Assert.Equal(17, bank.Backpack[new(1005)]);
    }

    [Fact]
    public async Task Survival_skips_missing_furniture_with_its_contents_and_part_of_a_loose_stack()
    {
        var (f, props) = Setup(Potion, Food);
        var bank = Paying(f, 0);
        bank.Backpack[new(500)] = 2;
        await props.PutPickup(new(500, 5), new(.4, .25, .4), System.Numerics.Quaternion.Identity);
        await Copy(f);
        var result = await f.Run("paste", "at=8,0,0", "leaveout=yes");
        Assert.True(result.Ok, result.Text);
        Assert.Contains("Left out 10 items you don't have.", result.Text);
        Assert.Equal(0, bank.Backpack[new(500)]);
        Assert.Contains(new LooseItem(500, 2), props.Pickups.Values);
        Assert.Single(props.Live.Values, p => p.Template == CoasterId);
    }

    [Fact]
    public async Task Survival_reserves_blocks_first_and_never_leaves_them_out()
    {
        var (f, props) = Setup(Food);
        var bank = Paying(f, 2);
        bank.ItemMap[5] = (new(501), "Stone");
        bank.MagicChests[new(501)] = 3;
        await Copy(f);
        var paste = await f.Run("paste", "at=8,0,0", "leaveout=yes");
        Assert.True(paste.Ok, paste.Text);
        Assert.Equal([Food with { Count = 2 }], props.Shelves.Holds(Assert.Single(Placed(props))));
        Assert.Equal(0, bank.MagicChests[new(501)]);
        var shortfall = await f.Run("paste", "at=16,0,0", "leaveout=yes");
        Assert.False(shortfall.Ok);
        Assert.Equal(1, bank.Backpack[new(200)]);
        Assert.Single(Placed(props));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Refused_furniture_or_contents_are_returned_once(bool refusePlace)
    {
        var (f, props) = Setup(Potion, Food);
        f.World.Cells.Clear();
        var bank = Paying(f);
        props.RefusePlace = refusePlace;
        props.Shelves.Refused.Add(501);
        await Copy(f);
        var result = await f.Run("paste", "at=8,0,0");
        Assert.Equal(!refusePlace, result.Ok);
        Assert.Equal(refusePlace ? 1 : 0, bank.Backpack[new(200)]);
        Assert.Equal(refusePlace ? 1 : 0, bank.MagicChests[new(500)]);
        Assert.Equal(5, bank.MagicChests[new(501)]);
        Assert.Equal(refusePlace ? 7 : 5, bank.Refunds.Sum(x => x.Count));
    }

    [Theory]
    [InlineData("stack")]
    [InlineData("move")]
    public async Task Repeat_pays_each_time_and_move_takes_its_own_items(string action)
    {
        var (f, props) = Setup(Potion, Food);
        f.World.Cells.Clear();
        var bank = Paying(f, 2);
        await f.Select(0, 0, 0, 1, 1, 1);
        var done = await f.Run(action, "2", "east");
        Assert.True(done.Ok, done.Text);
        Assert.Equal(action == "move" ? 0 : 14, bank.Deductions.Sum(x => x.Count));
        Assert.All(Placed(props), id => Assert.Equal([Potion, Food], props.Shelves.Holds(id)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Creative_and_exempt_admins_keep_the_original_without_an_item(bool admin)
    {
        var (f, props) = Setup(Potion);
        var bank = Paying(f, 0);
        f.Settings.AdminsBuildFree = admin;
        bank.Multipliers[ClipboardFixture.Player.Value] = admin ? 1 : 0;
        await Copy(f);
        var paste = await f.Run("paste", "at=8,0,0");
        Assert.True(paste.Ok, paste.Text);
        Assert.Empty(bank.Deductions);
        Assert.Equal(uint.MaxValue, props.Placements.Single().Item);
        Assert.Equal([Potion], props.Shelves.Holds(Assert.Single(Placed(props))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Fitted_survival_charges_only_what_it_includes(bool chair)
    {
        var bank = new SurvivalMaterialCostsTests.FakeMaterialBank();
        bank.ItemMap[143] = (new(1005), "Wood");
        bank.ItemMap[2] = (new(1006), "Stone");
        bank.Backpack[new(1005)] = bank.Backpack[new(1006)] = 500;
        bank.Backpack[new(101)] = chair ? 1 : 0;
        bank.MagicChests[new(501)] = 3;
        var f = new SitePlacementTests.SiteFixture(bank);
        f.Settings.RequireMaterials = true;
        f.Props.Shelves.Kinds.Add(SitePropsBackendFake.ChairGuid);
        f.Props.ItemCounts[new(41)] = 1;
        f.Props.Shelves.Add(new(41), Food);
        await f.CopyCottageWithYardApron(includeChair: true);
        f.FillSlopedGarden(50, 30, 50);
        var paste = await f.Run("paste", "site=yes", "site.support=perimeter", "site.drop=6", "site.material=2", "at=50,30,50", "leaveout=yes");
        Assert.True(paste.Ok, paste.Text);
        Assert.Equal(0, bank.Backpack[new(101)]);
        Assert.Equal(chair ? 0 : 3, bank.MagicChests[new(501)]);
        if (chair)
        {
            var made = Assert.Single(f.Props.Live.Keys, k => k.Value != 41);
            Assert.Equal(101u, f.Props.Live[made].ItemId);
            Assert.Equal([Food with { Count = 3 }], f.Props.Shelves.Holds(made));
        }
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

    [Fact]
    public async Task Many_items_go_into_many_chests_and_out_again_in_a_few_steps()
    {
        var (f, props) = Setup([.. Enumerable.Range(0, 24).Select(i => new StoredItem(i, 500, i + 1))]);
        using var tick = new TickThread();
        int answers = 0, waiting = 0, most = 0;
        props.ItemTurn = async () =>
        {
            most = Math.Max(most, ++waiting);
            answers++;
            await Task.Delay(1, TestContext.Current.CancellationToken);
            waiting--;
        };
        await f.Select(0, 0, 0, 1, 1, 1);
        var repeat = await tick.Run(() => f.Run("stack", "8", "east"));
        Assert.True(repeat.Ok, repeat.Text);
        Assert.All(Placed(props), id => Assert.Equal(24, props.Shelves.Count(id)));
        Assert.Equal(8 * 24, answers);
        Assert.InRange(most, 24, int.MaxValue);
        most = 0;
        Assert.True((await tick.Run(() => f.Run("undo"))).Ok);
        Assert.All(Placed(props), id => Assert.Equal(0, props.Shelves.Count(id)));
        Assert.InRange(most, 24, int.MaxValue);
    }

    [Fact]
    public async Task A_loose_item_without_a_rarity_can_be_saved()
    {
        var (f, props) = Setup();
        await props.PutPickup(new(500, 3, 0, 255), new(.4, .25, .4), System.Numerics.Quaternion.Identity);
        await Copy(f);
        var saved = await f.Run("schem", "save", "dropped", "clipboard=yes");
        Assert.True(saved.Ok, saved.Text);
        Assert.True((await f.Run("schem", "paste", "dropped", "at=8,0,0")).Ok);
        Assert.Equal(2, props.Pickups.Values.Count(p => p == new LooseItem(500, 3, 0, 255)));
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

    // A chest with items on a coaster on a floor of blocks, moved six cells to the east, with a history that has the objects too.
    internal static (ClipboardFixture F, PropsBackendFake Props) House()
    {
        var (f, props) = Setup(Potion);
        f.World.CellHistory!.Props = props;
        props.Journal = f.World.CellHistory;
        props.Shelves.Kinds.Add(ChestId);
        props.Live[Coaster] = props.Live[Coaster] with { Position = new(.25, .5, .25) };
        props.Live[Chest] = PropsFixture.Chair(Chest, new(.25, .75, .25)) with { Template = ChestId, TemplateName = "Prop_Storage_Chest" };
        props.Shelves.Add(Chest, Food, Potion with { Slot = 13 });
        props.ItemsIn[Chest] = 2;
        props.Attached[Chest] = Coaster;
        // As the game: what stands on nothing goes, with what is in it.
        props.Transferring = (from, to) => Assert.All(new[] { from, to }, id =>
            Assert.False(f.World.Cells.GetValueOrDefault(f.World.CellOf(props.Live[id].Position) with { Y = 0 }).IsAir));
        return (f, props);
    }

    private static async Task<OperationOutcome> MoveHouse(ClipboardFixture f)
    {
        await f.Select(0, 0, 0, 1, 2, 1);
        return await f.Run("move", "6", "east");
    }

    private static void Stands(ClipboardFixture f, PropsBackendFake props, int x)
    {
        Assert.Equal([new CellPos(x, 0, 0)], f.World.Cells.Where(c => !c.Value.IsAir).Select(c => c.Key));
        Assert.Equal(2, props.Live.Count);
        Assert.All(props.Live.Values, p => Assert.Equal(x, f.World.CellOf(p.Position).X));
        Assert.Equal([Potion], props.Shelves.Holds(props.Live.Values.Single(p => p.Template == CoasterId).Entity));
        Assert.Equal([Food, Potion with { Slot = 13 }], props.Shelves.Holds(props.Live.Values.Single(p => p.Template == ChestId).Entity));
    }

    [Fact]
    public async Task A_moved_full_chest_goes_back_with_one_undo_and_forth_with_one_redo()
    {
        var (f, props) = House();
        var move = await MoveHouse(f);
        Assert.True(move.Ok, move.Text);
        Stands(f, props, 6);
        for (int round = 0; round < 2; round++)
        {
            Assert.Single(PickupHistory.List(f.Pipe.StateOf(ClipboardFixture.Player), f.World, false));
            var undo = await f.Run("undo");
            Assert.True(undo.Ok, undo.Text);
            Assert.DoesNotContain("container", undo.Text);
            Stands(f, props, 0);
            var redo = await f.Run("redo");
            Assert.True(redo.Ok, redo.Text);
            Stands(f, props, 6);
        }
        Assert.Equal([Chest, Coaster], props.Moves.Select(m => m.Before.Entity).OrderByDescending(e => e.Value)); // each piece keeps its own item
    }

    [Fact]
    public async Task A_short_move_that_would_leave_a_full_chest_on_the_old_table_says_how_to_go_on()
    {
        var (f, props) = House();
        // The old table still reaches under the new place, and the game takes it for what the new chest stands on.
        for (uint id = 1; id < 2000; id++) if (id != Coaster.Value) props.Attached[new(id)] = Coaster;
        await f.Select(0, 0, 0, 1, 2, 1);
        var move = await f.Run("move", "1", "east");
        Assert.False(move.Ok);
        Assert.Contains("Move everything farther first and then back, or empty the container. Everything", move.Text);
        Stands(f, props, 0);
        Assert.False((await f.Run("undo")).Ok);
    }

    [Fact]
    public async Task What_a_player_put_into_a_moved_chest_goes_back_with_it()
    {
        var (f, props) = House();
        Assert.True((await MoveHouse(f)).Ok);
        var chest = props.Live.Values.Single(p => p.Template == ChestId).Entity;
        props.Shelves.Swap(chest, 7, Food with { Slot = 7 });
        props.ItemsIn[chest] = 3;
        var undo = await f.Run("undo");
        Assert.True(undo.Ok, undo.Text);
        Assert.Contains(Food with { Slot = 7 }, props.Shelves.Holds(props.Live.Values.Single(p => p.Template == ChestId).Entity));
    }

    [Theory]
    [InlineData("cancel while the items go")]
    [InlineData("a new container falls")]
    [InlineData("an item is refused")]
    [InlineData("the old chest stays")]
    public async Task A_move_that_stops_leaves_everything_as_it_was(string why)
    {
        var (f, props) = House();
        var stands = props.Transferring!;
        int turns = 0;
        switch (why)
        {
            case "cancel while the items go":
                props.Transferring = (from, to) => { stands(from, to); if (++turns == 1) f.Pipe.StateOf(ClipboardFixture.Player).Job?.Cancel.Cancel(); };
                break;
            case "a new container falls":
                props.Changing = () => { if (props.Placements.Count == 1) props.Live.Remove(props.Live.Keys.MaxBy(k => k.Value)); };
                break;
            case "an item is refused": props.Shelves.Refused.Add(Food.Item); break;
            default: props.RefuseRemove.Add(Chest); break;
        }
        var move = await MoveHouse(f);
        Assert.False(move.Ok);
        Stands(f, props, 0);
        Assert.Empty(PickupHistory.List(f.Pipe.StateOf(ClipboardFixture.Player), f.World, false));
        Assert.Empty(PickupHistory.List(f.Pipe.StateOf(ClipboardFixture.Player), f.World, true));
    }

    [Fact]
    public async Task An_undo_whose_items_find_no_room_changes_nothing_and_says_what_to_do()
    {
        var (f, props) = House();
        Assert.True((await MoveHouse(f)).Ok);
        props.Shelves.Refused.Add(Food.Item);
        var undo = await f.Run("undo");
        Assert.False(undo.Ok);
        Assert.Contains("Empty the container, then undo again.", undo.Text);
        Stands(f, props, 6);
        props.Shelves.Refused.Clear();
        Assert.True((await f.Run("undo")).Ok);
        Stands(f, props, 0);
    }

    [Fact]
    public async Task A_paste_that_was_moved_can_still_be_undone_whole()
    {
        var (f, props) = House();
        await f.Select(0, 0, 0, 1, 2, 1);
        Assert.True((await f.Run("copy")).Ok);
        Assert.True((await f.Run("paste", "at=20,0,0")).Ok);
        await f.Select(20, 0, 0, 21, 2, 1);
        var move = await f.Run("move", "6", "east");
        Assert.True(move.Ok, move.Text);
        Assert.True((await f.Run("undo")).Ok);
        var undo = await f.Run("undo");
        Assert.True(undo.Ok, undo.Text);
        Stands(f, props, 0);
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
