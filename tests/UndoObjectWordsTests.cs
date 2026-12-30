using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.WaterOps;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>An undo that leaves a placed object says so: the reasons are Kiln.Build's own (Journal.cs, JournalStates.cs,
/// JournalItems.cs and PropRemoval.cs of 0.2.0-dev.33.24).</summary>
public class UndoObjectWordsTests
{
    private const string Unreadable = "what Small Chest holds could not be read (its inventory is not set up yet; try again on a later tick), " +
        "so it was left where it is (BuildOptions.KeepFilledContainers)";

    public static TheoryData<string, string> Reasons => new()
    {
        { "a placed prop changed since and was left alone", "Some placed objects changed since, so they were left in place." },
        { "a placed prop that undo or redo put back could not be checked and was left alone", "Some placed objects couldn't be checked, so they were left in place." },
        { "a placed prop could not be removed", "Some placed objects couldn't be removed." },
        { "a removed prop could not be put back", "Some removed objects couldn't be put back." },
        { "a removed prop (Oak Chair) was put back at its template's own scale: no scale", "Some objects came back at their normal size." },
        { "a container's items changed since and it was left alone", "Containers with items in them, or whose items changed since, were left in place." },
        { "Small Chest holds items (3 slots), so it was left where it is (BuildOptions.KeepFilledContainers)", "Containers with items in them, or whose items changed since, were left in place." },
        { "a container whose items could not be checked was left alone", "Some containers couldn't be checked for items, so they were left in place." },
        { "a removed prop's identity exists again and was left alone", "Some removed objects couldn't be put back." },
        { "3 x Wood Log could not be put back into Small Chest (no room)", "Some items in containers didn't come back, or came back changed." },
        { "Small Chest came back, but its items, if it held any, are not back: they could not be read when it was removed (no inventory)", "Some items in containers didn't come back, or came back changed." },
        { "the items of Small Chest could not be put back (Timeout)", "Some items in containers didn't come back, or came back changed." },
        { "the items of a container put back could not all be given back (canceled)", "Some items in containers didn't come back, or came back changed." },
        { "the items of a container put back were not all given back in time", "Some items in containers didn't come back, or came back changed." },
        { "the inventory of Small Chest was not ready in time, so its items were not put back", "Some items in containers didn't come back, or came back changed." },
        { "Iron Sword was put back into Small Chest at its level and rarity only: this server cannot make its upgrades, dye, wear and gem slot again", "Some items in containers didn't come back, or came back changed." },
        { "Iron Sword was put back into Small Chest without its maximum durability (120; now 100)", "Some items in containers didn't come back, or came back changed." },
        { "the water in Waterskin could not be put back (no item entity)", "Some items in containers didn't come back, or came back changed." },
        { Unreadable, "Some containers couldn't be checked for items, so they were left in place." },
    };

    [Theory, MemberData(nameof(Reasons))]
    public async Task Undo_says_which_objects_it_left(string reason, string sentence)
    {
        Assert.Equal("Undid Paste: 40 cells back as they were. " + sentence, await Undo(reason, 0));
    }

    [Theory, MemberData(nameof(Reasons))]
    public void A_paste_with_water_says_the_same(string reason, string sentence)
    {
        Assert.Equal("Some water had flowed or drained away since, or could not be restored. " + sentence,
            WaterWords.Sentence("some water had flowed or drained away since, or could not be restored; " + reason));
    }

    [Theory, MemberData(nameof(Reasons))]
    public void Korean_players_get_their_own_words(string reason, string sentence)
    {
        string first = reason.Split("; ")[0];
        Assert.Equal(sentence, UndoObjectWords.SentenceIn(ShaperLocale.English, first));
        string? korean = UndoObjectWords.SentenceIn("ko", first);
        Assert.NotNull(korean);
        Assert.Contains(korean, c => c is >= '\uAC00' and <= '\uD7A3');
    }

    [Fact]
    public async Task Cells_and_objects_left_are_both_said_once()
    {
        Assert.Equal("Undid Paste: 40 cells back as they were. 2 cells were left alone because someone changed them since. " +
            "Some placed objects changed since, so they were left in place. Some placed objects couldn't be removed.",
            await Undo("2 cells changed since and were left alone; a placed prop changed since and was left alone; a placed prop could not be removed", 2));
    }

    [Theory]
    [InlineData("")] // Kiln.Build's Journal.cs: a block whose cells could not be written back has no reason
    [InlineData("a reason Shaper does not know")]
    public async Task An_undo_that_left_something_never_looks_whole(string reason)
    {
        Assert.Equal("Undid Paste: 40 cells back as they were. Part of it couldn't be undone.", await Undo(reason, 0));
        Assert.Equal("Undid Paste: 40 cells back as they were. 2 cells were left alone because someone changed them since.", await Undo(reason, 2));
        Assert.Equal("Undid Paste: 40 cells back as they were.", await Undo("", 0, complete: true));
    }

    [Fact]
    public void Other_reasons_stay_unsaid()
    {
        Assert.Null(UndoObjectWords.SentenceIn(null, "2 cells changed since and were left alone"));
        Assert.Null(UndoObjectWords.SentenceIn(null, "a loot chest is gone, so its policy was not put back"));
        Assert.False(UndoObjectWords.IsRest("the actor may not edit that base"));
        Assert.Null(UndoObjectWords.SentenceIn(null, "some water had flowed or drained away since, or could not be restored"));
    }

    [Fact]
    public async Task Undo_and_redo_write_one_summary_line_to_the_log()
    {
        var logs = new List<string>();
        var world = new FakeWorld
        {
            NextUndo = new HistoryStep(9, "Paste", 40, 2, false, "2 cells changed since and were left alone"),
        };
        world.HistoryList.Clear();
        world.HistoryList.Add(new(9, "Paste", 40, DateTimeOffset.UnixEpoch));
        world.RedoList.Add(new(9, "Paste", 40, DateTimeOffset.UnixEpoch));
        var perms = new FakePermissions();
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry, log: logs.Add);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        var root = new EntityId(5);
        perms.Grant(root, ShaperNodes.Admin);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());

        Assert.True((await pipe.Submit(new ShaperCaller(root, "builder"), new ShaperRequest(1, "undo", null, new ShaperArgs(), RequestFlags.Preview, 1))).Ok);
        Assert.Empty(logs); // a preview logs nothing

        Assert.True((await pipe.Submit(new ShaperCaller(root, "builder"), new ShaperRequest(2, "undo", null, new ShaperArgs(), RequestFlags.None, 1))).Ok);
        world.NextUndo = new HistoryStep(9, "Paste", 40, 0, true, "");
        Assert.True((await pipe.Submit(new ShaperCaller(root, "builder"), new ShaperRequest(3, "redo", null, new ShaperArgs(), RequestFlags.None, 1))).Ok);
        Assert.Equal(2, logs.Count);
        Assert.Contains("undo from builder (Paste #9): 40 cells back, 2 left, incomplete (2 cells changed since and were left alone).", logs[0]);
        Assert.Contains("redo from builder (Paste #9): 40 cells back, 0 left.", logs[1]);

        world.NextUndo = new HistoryStep(9, "Paste", 0, 0, false, "some water had flowed or drained away since, or could not be restored") { WaterRestored = 20.4, WaterMissing = 3.5 };
        Assert.True((await pipe.Submit(new ShaperCaller(root, "builder"), new ShaperRequest(4, "undo", null, new ShaperArgs().Set("count", 2), RequestFlags.None, 1))).Ok);
        Assert.Contains("(Paste #9): 0 cells back, 0 left, about 20 cells of water back, 4 missing, incomplete, stopped at 1/2 (some water", logs[2]);
    }

    private static async Task<string> Undo(string reason, long kept, bool complete = false)
    {
        var world = new FakeWorld { NextUndo = new HistoryStep(9, "Paste", 40, kept, complete, reason) };
        world.HistoryList.Clear();
        world.HistoryList.Add(new(9, "Paste", 40, DateTimeOffset.UnixEpoch));
        var perms = new FakePermissions();
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        var root = new EntityId(5);
        perms.Grant(root, ShaperNodes.Admin);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        var answer = await pipe.Submit(new ShaperCaller(root, "root"), new ShaperRequest(1, "undo", null, new ShaperArgs(), RequestFlags.None, 1));
        return answer.Text;
    }
}
