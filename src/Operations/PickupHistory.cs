using System.Numerics;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Server;

namespace KilnShaper.Operations;

/// <summary>Kiln journals props, but cannot put a pickup's component back. Keep the inverse with the same
/// journal id. A change consisting solely of pickups gets its own entry in the player's Shaper history.</summary>
internal sealed class PickupHistory
{
    internal sealed record Place(WorldPosition At, Quaternion Turn);
    internal sealed record Change(LooseItem Item, PlacedProp? Remove, Place? Put);
    private sealed record Entry(HistoryEntry Info, IPropWorld World, List<Change> Changes, bool Standalone, bool Redo);
    private static readonly ConditionalWeakTable<PlayerShaperState, PickupHistory> histories = new();
    private readonly Dictionary<long, Entry> entries = [];
    private static long next = long.MaxValue;

    public static IReadOnlyList<HistoryEntry> List(PlayerShaperState state, IShaperWorld world, bool redo)
    {
        var list = FilledMove.Shown(state, redo ? world.RedoHistory(state.HistoryOwner) : world.History(state.HistoryOwner), redo);
        if (!histories.TryGetValue(state, out var history)) return list;
        var extra = history.entries.Values.Where(e => e.Standalone && e.Redo == redo).Select(e => e.Info);
        var both = list.Concat(extra);
        return (redo ? both.OrderBy(e => e.At) : both.OrderByDescending(e => e.At)).ToArray();
    }

    public static void Settle(PlayerShaperState state, IShaperWorld world, bool newEdit)
    {
        if (!histories.TryGetValue(state, out var history)) return;
        var ids = world.History(state.HistoryOwner).Concat(world.RedoHistory(state.HistoryOwner)).Select(e => e.JournalId).ToHashSet();
        foreach (var (id, entry) in history.entries.ToArray())
            if (entry.Standalone ? newEdit && entry.Redo : !ids.Contains(id)) history.entries.Remove(id);
    }

    public static long Record(OperationContext ctx, IPropWorld world, long journal, List<Change> inverse)
    {
        if (inverse.Count == 0 || !KernelOperation.UndoWorks(ctx)) return journal;
        var history = histories.GetOrCreateValue(ctx.State);
        Settle(ctx.State, ctx.World, true);
        bool alone = journal == 0;
        if (alone) journal = Interlocked.Decrement(ref next);
        history.entries[journal] = new(new(journal, ctx.Edit.Label ?? ctx.Request.Op, 0, DateTimeOffset.UtcNow) { Objects = inverse.Count },
            world, inverse, alone, false);
        int depth = Math.Max(1, ctx.Services?.Settings.HistoryEntries ?? 64);
        while (history.entries.Count > depth) history.entries.Remove(history.entries.First().Key);
        return journal;
    }

    public static async Task<HistoryStep?> Reverse(OperationContext ctx, HistoryEntry info, bool redo)
    {
        Entry? entry = null;
        if (histories.TryGetValue(ctx.State, out var history)) history.entries.TryGetValue(info.JournalId, out entry);
        var step = entry is { Standalone: true } ? new HistoryStep(info.JournalId, info.Label, 0, 0, true, "")
            : FilledMove.Find(ctx.State, info.JournalId) is { } move ? await move.ReverseAsync(ctx, redo)
            : redo ? await ctx.World.Redo(ctx.State.HistoryOwner) : await ctx.World.Undo(ctx.State.HistoryOwner);
        if (entry is null || step is null || step.JournalId != info.JournalId || entry.Redo != redo) return step;
        var inverse = (await ApplyAsync(ctx, entry.World, entry.Changes, stoppable: false)).ConvertAll(c => c.Back);
        if (inverse.Count == 0) history!.entries.Remove(info.JournalId);
        else history!.entries[info.JournalId] = entry with { Redo = !redo, Changes = inverse };
        return inverse.Count == entry.Changes.Count ? step : step with { Complete = false };
    }

    /// <summary>Makes the changes, many a tick: those that could be made, each with its inverse.</summary>
    /// <param name="stoppable">Whether a cancel stops it.</param>
    public static async Task<List<(Change Change, Change Back)>> ApplyAsync(OperationContext ctx, IPropWorld world, IReadOnlyList<Change> changes, bool stoppable)
    {
        var pace = new CellIo.Pacer(ctx, CellIo.ObjectsPerTick(ctx), throwOnCancel: false);
        List<Task<Change?>> started = [];
        foreach (var change in changes)
        {
            await pace.Step();
            if (stoppable && ctx.Cancel.IsCancellationRequested) break;
            started.Add(Apply(world, change));
        }
        List<(Change, Change)> done = [];
        for (int i = 0; i < started.Count; i++)
            if (await started[i] is { } back) done.Add((changes[i], back));
        return done;
    }

    // Only an item still lying where this edit put it can go into the inverse.
    private static async Task<Change?> Apply(IPropWorld world, Change change)
    {
        Place? back = null;
        if (change.Remove is { } old)
        {
            if (world.Get(old.Entity) != old || world.Pickup(old.Entity) != change.Item || !world.TakePickup(old.Entity)) return null;
            back = new(old.Position, old.Rotation);
        }
        PlacedProp? placed = null;
        if (change.Put is { } to)
        {
            var entity = await world.PutPickup(change.Item, to.At, to.Turn);
            if (entity.IsNone)
            {
                if (back is not null) _ = await world.PutPickup(change.Item, back.At, back.Turn);
                return null;
            }
            placed = world.Get(entity);
        }
        return new(change.Item, placed, back);
    }
}
