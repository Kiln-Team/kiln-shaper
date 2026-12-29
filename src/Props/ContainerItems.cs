using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>A live slot, including the identity of gear. Never written to a Blueprint.</summary>
public sealed record StoredSlot(int Slot, uint Item, int Count, uint ItemEntity = 0, int Level = 0, int Rarity = -1)
{
    public ItemInstanceRef Instance { get; init; }
    public ulong MoveMark { get; init; }
}

/// <summary>Copies of stacks are made after placement. A move transfers the original items instead.</summary>
internal static class ContainerItems
{
    private const int MaxWaitTicks = 90;

    private sealed record Filled(PlacedProp Prop, HashSet<StoredSlot> Put);
    private sealed record Entry(IPropWorld World, string Owner, List<Filled> Containers)
    {
        public bool Emptied { get; set; }
    }

    // Journal ids belong to one server session. Drop snapshots when their entries fall out of history.
    private static readonly ConditionalWeakTable<PlayerShaperState, Dictionary<long, Entry>> Pasted = new();

    public static uint OwnItem(uint item) => item == 0 ? uint.MaxValue : item;

    public static async Task<int> ReadAsync(OperationContext ctx, IPropWorld world, IReadOnlyList<PlacedProp> originals,
        PropRecord[] records, IReadOnlyList<int> filled)
    {
        if (filled.Count == 0) return 0;
        var pace = new CellIo.Pacer(ctx, CellIo.ObjectsPerTick(ctx));
        int unread = 0;
        foreach (int i in filled)
        {
            await pace.Step();
            var source = originals[i];
            if (world.Get(source.Entity) != source || world.Contents(source.Entity) is not { } items) unread++;
            else if (items.Count > 0) records[i] = records[i] with { Contents = items };
        }
        return unread;
    }

    public static string Unread(string? language, int count) => count == 0 ? "" : " " + (count == 1
        ? ShaperLocale.In(language, "ops.contents.unread_one", count) : ShaperLocale.In(language, "ops.contents.unread_other", count));

    public static string Missed(string? language, long missed) => missed == 0 ? "" : " " + (missed == 1
        ? ShaperLocale.In(language, "ops.contents.missed_one", missed) : ShaperLocale.In(language, "ops.contents.missed_other", missed));

    /// <summary>Only the slots the game confirms belong to this paste. A canceled paste fills no further slots.</summary>
    public static async Task<string> FillAsync(OperationContext ctx, IPropWorld world,
        IReadOnlyList<(EntityId Entity, IReadOnlyList<StoredItem> Contents)> placed, long journal, PasteItems? purchase = null)
    {
        if (placed.Count == 0 || purchase is null && MaterialCostGate.IsActive(ctx)) return "";
        var pace = new CellIo.Pacer(ctx, CellIo.ObjectsPerTick(ctx), throwOnCancel: false);
        Entry? entry = null;
        if (purchase is null && journal != 0)
        {
            var entries = Pasted.GetOrCreateValue(ctx.State);
            string owner = ctx.State.HistoryOwner;
            var kept = ctx.World.History(owner).Select(e => e.JournalId).ToHashSet();
            foreach (var old in entries.Where(p => p.Value.Owner == owner && !kept.Contains(p.Key)).ToArray()) entries.Remove(old.Key);
            entries[journal] = entry = new(world, owner, []);
        }
        long missed = 0;
        int waited = 0;
        bool gear = false;
        foreach (var (entity, items) in placed)
        {
            await pace.Step();
            if (world.Get(entity) is not { } prop) { missed += items.Sum(s => (long)s.Count); continue; }
            while (!ctx.Cancel.IsCancellationRequested && waited < MaxWaitTicks && world.Slots(entity) is null)
            {
                await pace.NextTick();
                waited++;
            }
            HashSet<StoredSlot> put = [];
            foreach (var item in items)
            {
                await pace.Step();
                if (purchase is not null && item.Gear is not null)
                {
                    if (ctx.Cancel.IsCancellationRequested || world.Get(entity) != prop || !await purchase.MoveGear(entity, item)) missed += item.Count;
                    continue;
                }
                if (ctx.Cancel.IsCancellationRequested || world.Get(entity) != prop || await world.PutItem(entity, item) is not { } slot)
                {
                    missed += item.Count;
                    continue;
                }
                purchase?.Spent(item.Item, slot.Count);
                missed += item.Count - slot.Count;
                // Gear fields can still be settling in the give tick. Follow only the instance we just made.
                if (item.Gear is not null && slot.ItemEntity != 0)
                {
                    await pace.NextTick();
                    if (world.Slots(entity)?.FirstOrDefault(s => s.Slot == slot.Slot) is { } settled &&
                        settled.Item == slot.Item && settled.ItemEntity == slot.ItemEntity && settled.Count == slot.Count &&
                        (slot.Instance.IsNone || slot.Instance == settled.Instance)) slot = settled;
                }
                put.Add(slot);
                gear |= item.Gear is not null;
            }
            if (put.Count > 0) entry?.Containers.Add(new(prop, put));
        }
        string said = Missed(ctx.Language, missed);
        if (gear) said += " " + (world.GearUpgradesAvailable ? ShaperLocale.In(ctx.Language, "ops.contents.gear")
            : ShaperLocale.In(ctx.Language, "ops.contents.gear_bare"));
        return said;
    }

    /// <summary>Move the actual stacks before the original goes. Its journal then holds an empty container.
    /// Roll back checked transfers in reverse order on failure. Kiln protects either object while it holds items.</summary>
    public static async Task<bool> CarryAsync(OperationContext ctx, IPropWorld world, PlacedProp source, PlacedProp destination,
        IReadOnlyList<StoredSlot> slots, BuildOptions options)
    {
        var pace = new CellIo.Pacer(ctx, CellIo.ObjectsPerTick(ctx), throwOnCancel: false);
        int moved = 0;
        bool removed = false;
        try
        {
            for (int i = 0; i < MaxWaitTicks && !ctx.Cancel.IsCancellationRequested && world.Slots(destination.Entity) is null; i++)
                await pace.NextTick();
            foreach (var slot in slots)
            {
                await pace.Step();
                if (ctx.Cancel.IsCancellationRequested || world.Get(source.Entity) != source || world.Get(destination.Entity) != destination ||
                    !await world.Transfer(source.Entity, destination.Entity, slot)) return false;
                moved++;
            }
            if (ctx.Cancel.IsCancellationRequested || world.Get(source.Entity) != source || world.Get(destination.Entity) != destination ||
                world.IdentityState(source.Entity) != PropIdentityState.None ||
                world.TryRemove(source.Entity, options, keepFilled: true) != PropRemoval.Removed) return false;
            removed = true;
            world.Moved(source, destination);
            return true;
        }
        finally
        {
            if (!removed)
                while (moved > 0 && world.Get(source.Entity) == source && world.Get(destination.Entity) == destination)
                {
                    var original = slots[--moved];
                    // Moving gear changes its move mark. Re-read that same instance for the reverse transfer.
                    var current = world.Slots(destination.Entity)?.FirstOrDefault(s => s.Slot == original.Slot);
                    if (current is not null && current == (original with { MoveMark = current.MoveMark }))
                        _ = await world.Transfer(destination.Entity, source.Entity, current);
                }
        }
    }

    // Let the ordinary guard see other full containers. TakeBackAsync checks our slots again just before each take.
    public static Func<PlacedProp, bool>? ForUndo(OperationContext ctx, long journal)
    {
        if (!Pasted.TryGetValue(ctx.State, out var entries) ||
            !entries.TryGetValue(journal, out var entry) || entry.Owner != ctx.State.HistoryOwner) return null;
        var placed = entry.Containers.ToDictionary(c => c.Prop.Entity);
        return p => placed.TryGetValue(p.Entity, out var container) && p == container.Prop &&
            entry.World.Slots(p.Entity) is { } slots && slots.All(container.Put.Contains);
    }

    /// <summary>Only take back untouched stacks. Kiln leaves a changed container in place and says why.</summary>
    public static async Task TakeBackAsync(OperationContext ctx, long journal)
    {
        if (!Pasted.TryGetValue(ctx.State, out var entries) || !entries.TryGetValue(journal, out var entry)) return;
        var world = entry.World;
        var pace = new CellIo.Pacer(ctx, CellIo.ObjectsPerTick(ctx), throwOnCancel: false);
        foreach (var filled in entry.Containers)
        {
            await pace.Step();
            var id = filled.Prop.Entity;
            if (world.Get(id) != filled.Prop || world.Slots(id) is not { } holds || holds.Any(s => !filled.Put.Contains(s))) continue;
            bool all = true;
            foreach (var slot in holds)
            {
                await pace.Step();
                if (!await world.TakeStored(id, slot, check: true)) { all = false; break; }
            }
            if (!all) continue;
            foreach (var slot in holds)
            {
                await pace.Step();
                if (world.Get(id) != filled.Prop || !await world.TakeStored(id, slot, check: false)) break;
                entry.Emptied = true;
            }
        }
        // A redo may reuse an entity number. Nothing in that new inventory is ours.
        entry.Containers.Clear();
    }

    public static bool CameBackEmpty(PlayerShaperState state, long journal) =>
        Pasted.TryGetValue(state, out var entries) && entries.TryGetValue(journal, out var entry) && entry.Emptied;
}
