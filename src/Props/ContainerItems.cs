using System.Diagnostics;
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
    // The game looks for what a new object stands on every 16th tick, for one second.
    private const int SettlesInMs = 1600;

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
        var started = Stopwatch.StartNew();
        List<Filled> containers = [];
        // Each takes the game a step or two: many at once, or a house full of chests takes minutes.
        List<Task<int>> puts = [];
        long wanted = 0, got = 0;
        bool gear = false;
        foreach (var (entity, items) in placed)
        {
            wanted += items.Sum(s => (long)s.Count);
            await pace.Step();
            if (world.Get(entity) is not { } prop) continue;
            // The game takes away what finds nothing to stand on, with what is in it. What was paid for waits for that.
            await ReadyAsync(ctx, world, pace, entity, started, settled: purchase is not null);
            var filled = new Filled(prop, []);
            containers.Add(filled);
            foreach (var item in items)
            {
                await pace.Step();
                if (ctx.Cancel.IsCancellationRequested || world.Get(entity) != prop) break;
                puts.Add(Put(filled, item));
            }
        }
        foreach (var put in puts) got += await put;
        if (gear)
        {
            // Gear fields can still be settling in the give tick. Follow only the instances we just made.
            await pace.NextTick();
            foreach (var filled in containers)
            {
                if (filled.Put.All(s => s.ItemEntity == 0) || world.Slots(filled.Prop.Entity) is not { } now) continue;
                foreach (var slot in filled.Put.Where(s => s.ItemEntity != 0).ToArray())
                    if (now.FirstOrDefault(s => s.Slot == slot.Slot && s.Item == slot.Item && s.ItemEntity == slot.ItemEntity && s.Count == slot.Count &&
                            (slot.Instance.IsNone || slot.Instance == s.Instance)) is { } settled && filled.Put.Remove(slot)) filled.Put.Add(Plain(settled));
            }
        }
        if (purchase is null && journal != 0) Remember(ctx, new(world, ctx.State.HistoryOwner, [.. containers.Where(c => c.Put.Count > 0)]), journal);
        string said = Missed(ctx.Language, wanted - got);
        if (gear) said += " " + (world.GearUpgradesAvailable ? ShaperLocale.In(ctx.Language, "ops.contents.gear")
            : ShaperLocale.In(ctx.Language, "ops.contents.gear_bare"));
        return said;

        async Task<int> Put(Filled filled, StoredItem item)
        {
            if (purchase is not null && item.Gear is not null) return await purchase.MoveGear(filled.Prop.Entity, item) ? item.Count : 0;
            if (await world.PutItem(filled.Prop.Entity, item) is not { } slot) return 0;
            purchase?.Spent(item.Item, slot.Count);
            filled.Put.Add(Plain(slot));
            gear |= item.Gear is not null;
            return slot.Count;
        }
    }

    // A piece of gear that a move carried, or that was taken out and put back, is still the same one.
    private static StoredSlot Plain(StoredSlot slot) => slot with { MoveMark = 0 };

    private static void Remember(OperationContext ctx, Entry entry, long journal)
    {
        var entries = Pasted.GetOrCreateValue(ctx.State);
        var kept = ctx.World.History(entry.Owner).Select(e => e.JournalId).ToHashSet();
        foreach (var old in entries.Where(p => p.Value.Owner == entry.Owner && !kept.Contains(p.Key)).ToArray()) entries.Remove(old.Key);
        entries[journal] = entry;
    }

    // Until the game has set a new object's inventory up and, with settled, found what the object stands on. In the air inside a
    // base it never finds anything.
    private static async Task ReadyAsync(OperationContext ctx, IPropWorld world, CellIo.Pacer pace, EntityId entity, Stopwatch started, bool settled, bool holds = true)
    {
        while (!ctx.Cancel.IsCancellationRequested && started.ElapsedMilliseconds < SettlesInMs && world.Get(entity) is not null &&
               (holds && world.Slots(entity) is null || settled && world.Settling(entity))) await pace.NextTick();
    }

    /// <summary>Hands every stack in each first object over to the second one, into the same slot. All of them or none: what
    /// went goes back when one can't, or when the second object would stand on one of the first ones, which are about to go. Null:
    /// some couldn't go back, so both hold items now.</summary>
    /// <param name="stoppable">Whether a cancel stops it.</param>
    public static async Task<bool?> CarryAsync(OperationContext ctx, IPropWorld world, IReadOnlyList<(PlacedProp From, PlacedProp To)> pairs, bool stoppable)
    {
        var pace = new CellIo.Pacer(ctx, int.MaxValue, throwOnCancel: false);
        var started = Stopwatch.StartNew();
        var leaving = pairs.Select(p => p.From.Entity).ToHashSet();
        List<(PlacedProp From, PlacedProp To, StoredSlot Slot)> going = [];
        bool Stop() => stoppable && ctx.Cancel.IsCancellationRequested;
        foreach (var (from, to) in pairs)
        {
            await pace.Step();
            bool empty = world.ItemsInside(from.Entity) is 0;
            await ReadyAsync(ctx, world, pace, to.Entity, started, settled: true, holds: !empty);
            if (Stop() || world.AttachedTo(to.Entity) is { } on && leaving.Contains(on)) return false;
            if (empty) continue;
            if (world.Get(from.Entity) != from || world.Get(to.Entity) != to || world.Slots(from.Entity) is not { } slots) return false;
            foreach (var slot in slots) going.Add((from, to, slot));
        }
        var went = await Transfer(going, Stop);
        if (went.Count == going.Count) return true;
        List<(PlacedProp, PlacedProp, StoredSlot)> returning = [];
        foreach (var group in went.GroupBy(m => m.To.Entity))
        {
            var now = world.Slots(group.Key);
            foreach (var (from, to, slot) in group)
                if (now?.FirstOrDefault(s => s.Slot == slot.Slot && Plain(s) == Plain(slot)) is { } same) returning.Add((to, from, same));
        }
        return returning.Count == went.Count && (await Transfer(returning, static () => false)).Count == went.Count ? false : null;

        async Task<List<(PlacedProp From, PlacedProp To, StoredSlot Slot)>> Transfer(List<(PlacedProp From, PlacedProp To, StoredSlot Slot)> moves, Func<bool> stop)
        {
            var pace = new CellIo.Pacer(ctx, CellIo.ObjectsPerTick(ctx), throwOnCancel: false);
            List<Task<bool>> tasks = [];
            foreach (var (from, to, slot) in moves)
            {
                await pace.Step();
                if (stop()) break;
                tasks.Add(world.Transfer(from.Entity, to.Entity, slot));
            }
            List<(PlacedProp, PlacedProp, StoredSlot)> done = [];
            for (int i = 0; i < tasks.Count; i++)
                if (await tasks[i]) done.Add(moves[i]);
            return done;
        }
    }

    /// <summary>An undo put these objects back under new numbers: what a paste put into them is still that paste's.</summary>
    public static void Follow(PlayerShaperState state, IEnumerable<(PlacedProp Was, PlacedProp Now)> renewed)
    {
        if (!Pasted.TryGetValue(state, out var entries) || entries.Count == 0) return;
        var now = renewed.Where(r => r.Was != r.Now).ToDictionary(r => r.Was.Entity);
        foreach (var entry in entries.Values)
            for (int i = 0; i < entry.Containers.Count; i++)
                if (now.TryGetValue(entry.Containers[i].Prop.Entity, out var r) && r.Was == entry.Containers[i].Prop)
                    entry.Containers[i] = entry.Containers[i] with { Prop = r.Now };
    }

    /// <summary>The first of that paste's containers whose items an undo can't take back (somebody put others in, or a gem), and that
    /// would lose its floor with the rest. Null: none, the undo may take the paste away.</summary>
    /// <param name="blocks">The paste wrote blocks too.</param>
    public static async Task<GuardedObject?> ChangedAsync(OperationContext ctx, long journal, bool blocks, CellIo.Pacer pace)
    {
        if (Of(ctx, journal) is not { } entry) return null;
        PlacedProp? changed = null;
        List<(PlacedProp Prop, Task<bool> Can)> gear = [];
        foreach (var filled in entry.Containers)
        {
            await pace.Step();
            var (world, id) = (entry.World, filled.Prop.Entity);
            if (world.Get(id) != filled.Prop || !blocks && world.AttachedTo(id) is { IsNone: true }) continue;
            if (world.Slots(id) is not { } holds || holds.Any(s => !filled.Put.Contains(Plain(s)))) changed ??= filled.Prop;
            else foreach (var slot in holds.Where(s => s.ItemEntity != 0)) gear.Add((filled.Prop, world.TakeStored(id, slot, check: true)));
        }
        foreach (var (prop, can) in gear)
            if (!await can) changed ??= prop;
        return changed is null ? null : new(changed.Entity, entry.World.NameOf(changed), changed.Position);
    }

    /// <summary>For the guard, once <see cref="ChangedAsync"/> found nothing: that paste's own containers.</summary>
    public static Func<PlacedProp, bool>? ForUndo(OperationContext ctx, long journal) =>
        Of(ctx, journal) is { } entry ? entry.Containers.Select(c => c.Prop).ToHashSet().Contains : null;

    private static Entry? Of(OperationContext ctx, long journal) =>
        Pasted.TryGetValue(ctx.State, out var entries) && entries.TryGetValue(journal, out var entry) && entry.Owner == ctx.State.HistoryOwner ? entry : null;

    /// <summary>Only take back untouched stacks. Kiln leaves a changed container in place and says why.</summary>
    public static async Task TakeBackAsync(OperationContext ctx, long journal)
    {
        if (Of(ctx, journal) is not { } entry) return;
        var world = entry.World;
        var pace = new CellIo.Pacer(ctx, CellIo.ObjectsPerTick(ctx), throwOnCancel: false);
        List<(PlacedProp Prop, StoredSlot Slot, Task<bool> Can)> checks = [];
        foreach (var filled in entry.Containers)
        {
            await pace.Step();
            var id = filled.Prop.Entity;
            if (world.Get(id) != filled.Prop || world.Slots(id) is not { } holds || holds.Any(s => !filled.Put.Contains(Plain(s)))) continue;
            foreach (var slot in holds)
            {
                await pace.Step();
                checks.Add((filled.Prop, slot, world.TakeStored(id, slot, check: true)));
            }
        }
        // All of a container or nothing of it.
        HashSet<EntityId> stay = [];
        foreach (var (prop, _, can) in checks)
            if (!await can) stay.Add(prop.Entity);
        List<Task<bool>> takes = [];
        foreach (var (prop, slot, _) in checks)
        {
            if (stay.Contains(prop.Entity)) continue;
            await pace.Step();
            if (world.Get(prop.Entity) == prop) takes.Add(world.TakeStored(prop.Entity, slot, check: false));
        }
        foreach (var take in takes) entry.Emptied |= await take;
        // A redo may reuse an entity number. Nothing in that new inventory is ours.
        entry.Containers.Clear();
    }

    public static bool CameBackEmpty(PlayerShaperState state, long journal) =>
        Pasted.TryGetValue(state, out var entries) && entries.TryGetValue(journal, out var entry) && entry.Emptied;
}
