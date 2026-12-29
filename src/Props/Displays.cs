using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>One filled slot of a display as it is now: what an undo compares with what a paste put in.</summary>
public sealed record DisplaySlot(int Slot, uint Item, int Count, uint ItemEntity = 0, int Level = 0, int Rarity = -1);

/// <summary>The server setting <c>copyDisplayedItems</c>: a copy brings along what coasters, plates, weapon stands and other
/// displays show. The items stay in the server's memory: on the copy's records (<see cref="PropRecord.Shown"/>), and here for
/// what a paste put in, so that its undo takes them away again with the display. Tick thread only.</summary>
internal static class Displays
{
    /// <summary>What makes an object a display, whatever its name: the game's item collection. Chests, stations and other
    /// containers don't have it.</summary>
    public const string Component = "DynamicItemCollectionComponent";

    /// <summary>How long a paste waits for the game to set up the new displays' inventories.</summary>
    private const int MaxWaitTicks = 90;

    /// <summary>Whether copies bring the items and pastes put them in: the server said so, and building costs nothing
    /// (with requireMaterials nothing may come free).</summary>
    public static bool On(OperationContext ctx) => ctx.Services?.Settings is { CopyDisplayedItems: true, RequireMaterials: false };

    /// <summary>One new display, and what a paste or repeat put into it.</summary>
    private sealed record Filled(EntityId Entity, Guid Template, WorldPosition Position, DisplaySlot[] Put);

    /// <summary>The displays one history entry's paste filled, those still to be taken back.</summary>
    private sealed record Entry(IPropWorld World, List<Filled> Displays)
    {
        public bool Emptied { get; set; }
    }

    // By server, then by history entry (Kiln numbers them all in one row). Gone with the server, as the history is.
    private static readonly ConditionalWeakTable<ShaperServices, Dictionary<long, Entry>> Pasted = new();

    /// <summary>Gives each display's record what the display shows, a few objects a tick. <paramref name="records"/> are those
    /// of <paramref name="originals"/>, in order. Returns how many displays couldn't be read.</summary>
    public static async Task<int> ReadAsync(OperationContext ctx, IPropWorld world, IReadOnlyList<PlacedProp> originals, PropRecord[] records)
    {
        var pace = new CellIo.Pacer(ctx, 4 * CellIo.ObjectsPerTick(ctx));
        int unread = 0;
        for (int i = 0; i < records.Length; i++)
        {
            await pace.Step();
            var entity = originals[i].Entity;
            if (!world.IsDisplay(entity)) continue;
            if (world.Shown(entity) is not { } shown) unread++;
            else if (shown.Count > 0) records[i] = records[i] with { Shown = shown };
        }
        return unread;
    }

    /// <summary>The sentence for displays that couldn't be read (empty for none).</summary>
    public static string Unread(string? language, int displays) => displays == 0 ? "" : " " + (displays == 1
        ? ShaperLocale.In(language, "ops.displays.unread_one", displays) : ShaperLocale.In(language, "ops.displays.unread_other", displays));

    /// <summary>Puts their items into the new displays of one paste or repeat (<paramref name="placed"/>: each new object that
    /// has items to show), and remembers what went in for the undo of <paramref name="journal"/>. Returns what to tell the
    /// player (empty, or starting with a space). A cancel stops it; what isn't in by then counts as not put in.</summary>
    public static async Task<string> FillAsync(OperationContext ctx, IPropWorld world, IReadOnlyList<(EntityId Entity, IReadOnlyList<ShownItem> Shown)> placed, long journal)
    {
        var there = placed.Where(p => world.Get(p.Entity) is not null).ToArray();
        if (there.Length == 0) return "";
        if (!On(ctx)) return " " + ShaperLocale.In(ctx.Language, "ops.displays.left_empty");
        var pace = new CellIo.Pacer(ctx, CellIo.ObjectsPerTick(ctx), throwOnCancel: false);
        var entry = ctx.Services is { } services && journal != 0 ? new Entry(world, []) : null;
        if (entry is not null) Pasted.GetOrCreateValue(ctx.Services!)[journal] = entry;
        int missed = 0, waited = 0;
        bool gear = false;
        foreach (var (entity, shown) in there)
        {
            // The game sets an inventory up a moment after the object is placed.
            while (world.Slots(entity) is null && waited < MaxWaitTicks && !ctx.Cancel.IsCancellationRequested) { await pace.NextTick(); waited++; }
            var put = new List<DisplaySlot>(shown.Count);
            foreach (var item in shown)
            {
                await pace.Step();
                if (ctx.Cancel.IsCancellationRequested || await world.Show(entity, item) is not { } slot) { missed += item.Count; continue; }
                put.Add(slot);
                gear |= item.Gear is not null;
            }
            if (entry is not null && put.Count > 0 && world.Get(entity) is { } display) entry.Displays.Add(new(entity, display.Template, display.Position, [.. put]));
        }
        string said = missed == 0 ? "" : " " + (missed == 1 ? ShaperLocale.In(ctx.Language, "ops.displays.missed_one", missed)
            : ShaperLocale.In(ctx.Language, "ops.displays.missed_other", missed));
        if (gear) said += " " + (world.GearUpgradesAvailable ? ShaperLocale.In(ctx.Language, "ops.displays.gear")
            : ShaperLocale.In(ctx.Language, "ops.displays.gear_bare"));
        return said;
    }

    /// <summary>Right before the undo of <paramref name="journal"/>: takes back out of its displays what its paste put in, so
    /// that Kiln takes them away with it. A display that holds anything else than that is left as it is, and Kiln keeps it
    /// with what it holds.</summary>
    public static async Task TakeBackAsync(OperationContext ctx, long journal)
    {
        if (ctx.Services is not { } services || !Pasted.TryGetValue(services, out var entries) || !entries.TryGetValue(journal, out var entry)) return;
        var world = entry.World;
        var pace = new CellIo.Pacer(ctx, CellIo.ObjectsPerTick(ctx), throwOnCancel: false);
        foreach (var filled in entry.Displays.ToArray())
        {
            await pace.Step();
            if (world.Get(filled.Entity) is not { } now || now.Template != filled.Template || now.Position != filled.Position) continue;
            if (world.Slots(filled.Entity) is not { } holds || holds.Any(s => !filled.Put.Contains(s))) continue;
            bool all = true;
            foreach (var slot in holds) all = all && await world.TakeShown(filled.Entity, slot, check: true);
            foreach (var slot in holds) all = all && await world.TakeShown(filled.Entity, slot, check: false);
            if (!all) continue;
            // Never looked at again: what a redo places may get the same number, and what is in that one is not ours.
            entry.Displays.Remove(filled);
            entry.Emptied = true;
        }
    }

    /// <summary>Whether an undo of <paramref name="journal"/> emptied displays: a redo brings those back with nothing in
    /// them, so that no item is ever made a second time.</summary>
    public static bool CameBackEmpty(ShaperServices? services, long journal) =>
        services is not null && Pasted.TryGetValue(services, out var entries) && entries.TryGetValue(journal, out var entry) && entry.Emptied;
}
