using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Server;

namespace KilnShaper.Ops;

/// <summary>A move of containers with items in them. The items themselves change hands, which the game only does between two
/// containers that both stand, each on its floor or its table. So the move is two undo entries: first everything but the
/// <see cref="Holds">held</see> objects goes, the blocks and the new containers come, then, with the items across, the old
/// containers and the blocks under them go. The player's history shows one change, and undo and redo take both steps with
/// the items carried in between (<see cref="ReverseAsync"/>). Session only, as Kiln's history is. Tick thread.</summary>
internal sealed class FilledMove
{
    private static readonly ConditionalWeakTable<PlayerShaperState, List<FilledMove>> All = new();
    private readonly IPropWorld world;
    private readonly HashSet<EntityId> held;
    private readonly List<(PlacedProp From, EntityId To)> made = [];
    private readonly Dictionary<EntityId, PlacedProp> arrived = [];
    private (PlacedProp From, PlacedProp To)[] pairs = [];
    private long came, went; // the two undo entries
    private bool failed;

    /// <param name="filled">The containers with items.</param>
    /// <param name="moved">Everything the move takes.</param>
    /// <param name="attached">What each of them stands on: an object, none, or null when that isn't known.</param>
    public FilledMove(IPropWorld world, IEnumerable<EntityId> filled, IReadOnlyList<PlacedProp> moved, IReadOnlyDictionary<EntityId, EntityId?> attached)
    {
        this.world = world;
        held = [.. filled];
        var all = moved.Select(p => p.Entity).ToHashSet();
        foreach (var container in held.ToArray())
            for (var at = container; ; )
            {
                // Not known what it stands on: it may be any of them, so they all wait.
                if (!attached.TryGetValue(at, out var on) || on is null) { held = all; return; }
                if (!all.Contains(on.Value) || !held.Add(on.Value)) break;
                at = on.Value;
            }
    }

    /// <summary>Whether this object stays until the items are across: a full container, or what one stands on.</summary>
    public bool Holds(EntityId original) => held.Contains(original);

    /// <summary>The new places of the held objects, placed right after the blocks.</summary>
    public List<Func<BuildOptions, ObjectCall>> Coming { get; } = [];

    /// <summary>The held objects' removals, in order, and which share the tick of the one before.</summary>
    public List<Func<BuildOptions, ObjectCall>> Going { get; } = [];
    public List<bool> GoingWithPrevious { get; } = [];

    /// <summary><paramref name="copy"/> was placed for the held <paramref name="original"/>.</summary>
    public void Placed(PlacedProp original, EntityId copy) => made.Add((original, copy));

    /// <summary>Whether the new object of a held one still stands as it was placed.</summary>
    public bool Arrived(EntityId original) => arrived.TryGetValue(original, out var copy) && world.Get(copy.Entity) == copy;

    /// <summary>Writes the whole move, or puts everything back: a refusal, a cancel at any time, a container that finds no
    /// place to stand. <paramref name="edit"/> has the other objects and gets the result, as from <see cref="CellIo.WriteAsync"/>.</summary>
    /// <param name="old">The cells of the old place.</param>
    public async Task<JobOutcome> WriteAsync(OperationContext ctx, KernelPlan plan, string name, EditObjects edit, CellBox old, Action<CellIo.ChunkWrite>? onWritten)
    {
        using var losses = await ctx.OffTickTwice("shaper.move.losses", cancel => plan.TakeLosses(old, cancel));
        var settings = ctx.Services?.Settings;
        // Room for both entries, also with undo off: a move that stops goes back by them.
        if (settings is not null)
            ctx.World.ConfigureHistory(ctx.Edit.Owner, Math.Max(settings.HistoryEntries, 0) + Of(ctx.State).Count + 2, settings.HistoryCells);
        try { return await WriteAsync(ctx, plan, losses, name, edit, onWritten); }
        finally
        {
            Track(ctx);
            if (settings is { HistoryEntries: <= 0 }) ctx.World.ConfigureHistory(ctx.Edit.Owner, 0, settings.HistoryCells);
        }
    }

    private async Task<JobOutcome> WriteAsync(OperationContext ctx, KernelPlan plan, KernelPlan losses, string name, EditObjects edit, Action<CellIo.ChunkWrite>? onWritten)
    {
        failed = true; // until it is done
        var coming = new EditObjects(edit.Calls) { WithPrevious = edit.WithPrevious, After = Coming, PutBackOnCancel = true, AllOrNothing = true, HistoryHeld = true, MovedBy = edit.MovedBy };
        var first = await CellIo.WriteAsync(ctx, plan, name, coming, onWritten: onWritten);
        came = first.JournalId;
        edit.Done += coming.Done;
        if (!first.Succeeded)
        {
            (edit.Failure, edit.PutBack) = (coming.Failure, coming.PutBack);
            return first;
        }
        string? why = null;
        bool? across = false;
        foreach (var (from, to) in made)
            if (world.Get(to) is { } copy) arrived.Add(from.Entity, copy);
        pairs = [.. made.Where(m => arrived.ContainsKey(m.From.Entity)).Select(m => (m.From, arrived[m.From.Entity]))];
        if (pairs.Length == made.Count) across = await ContainerItems.CarryAsync(ctx, world, pairs, stoppable: true);
        if (across == true)
        {
            var going = new EditObjects(Going) { WithPrevious = GoingWithPrevious, After = edit.After, PutBackOnCancel = true, AllOrNothing = true, HistoryHeld = true, MovedBy = edit.MovedBy };
            JobOutcome second;
            try { second = await CellIo.WriteAsync(ctx, losses, name, going, onWritten: onWritten); }
            catch (Exception e) // before anything of it was written
            {
                ctx.Services?.Log($"Kiln Shaper: {name} from {ctx.Caller.Name} broke off before the old place was cleared ({e.Message}).");
                if (!ctx.Cancel.IsCancellationRequested) going.Failure = ShaperLocale.In(ctx.Language, "ops.cells.broke_off");
                going.PutBack = true;
                second = new(false, ctx.Cancel.IsCancellationRequested, true, 0, 0, going.Failure ?? "");
            }
            went = second.JournalId;
            edit.Done += going.Done;
            if (second.Succeeded)
            {
                failed = false;
                foreach (var (from, to) in pairs) world.Moved(from, to);
                bool undoable = !KernelOperation.UndoWorks(ctx) || ctx.World.History(ctx.State.HistoryOwner).Any(e => e.JournalId == came);
                return second with { CellsChanged = first.CellsChanged + second.CellsChanged, NotUndoable = !undoable };
            }
            why = going.Failure;
            across = null;
            if (going.PutBack)
            {
                Locate(ctx);
                if (await ContainerItems.CarryAsync(ctx, world, Back(), stoppable: false) == true) across = false;
            }
        }
        else if (!ctx.Cancel.IsCancellationRequested) why = OnOldPlace() ? ShaperLocale.In(ctx.Language, "ops.clipboard.move_too_near")
            : ShaperLocale.In(ctx.Language, "ops.clipboard.move_no_room");
        // Never under a container that holds the player's items: then both places stay.
        bool back = across == false && await PutBackAsync(ctx);
        if (across is null) why = ShaperLocale.In(ctx.Language, "ops.clipboard.move_stuck");
        (edit.Failure, edit.PutBack) = (why, back);
        return new(false, why is null, back, came, back ? 0 : first.CellsChanged, why ?? "");
    }

    private async Task<bool> PutBackAsync(OperationContext ctx)
    {
        if (came == 0) return true;
        try { return await ctx.World.UndoEntry(came) is { Complete: true }; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ctx.Services?.Log($"Kiln Shaper: a move that stopped couldn't be put back ({e.Message}).");
            return false;
        }
    }

    // A short move puts a new container over the old table, and the game may take that one for its table: it would go with it.
    private bool OnOldPlace()
    {
        var old = pairs.Select(p => p.From.Entity).ToHashSet();
        return pairs.Any(p => world.AttachedTo(p.To.Entity) is { } on && old.Contains(on));
    }

    private (PlacedProp, PlacedProp)[] Back() => [.. pairs.Select(p => (p.To, p.From))];

    // An undo or redo puts an object back under a new number: find it by its kind and place.
    private void Locate(OperationContext ctx)
    {
        var both = pairs.SelectMany(p => new[] { p.From, p.To }).ToArray();
        var standing = both.Where(p => world.Get(p.Entity) == p).Select(p => p.Entity).ToHashSet();
        if (standing.Count == both.Length) return;
        var at = ctx.World.CellOf(both[0].Position);
        var there = world.Query(ClipboardProps.Envelope(ctx, new(at.X, at.Y, at.Z, 1, 1, 1), both.Select(p => p.Position)))
            .Where(p => !standing.Contains(p.Entity)).GroupBy(p => (p.Template, p.Position)).ToDictionary(g => g.Key, g => new Queue<PlacedProp>(g));
        PlacedProp Now(PlacedProp p) => !standing.Contains(p.Entity) && there.TryGetValue((p.Template, p.Position), out var found) && found.TryDequeue(out var now) ? now : p;
        pairs = [.. pairs.Select(p => (Now(p.From), Now(p.To)))];
    }

    private static List<FilledMove> Of(PlayerShaperState state) => All.GetOrCreateValue(state);

    private void Track(OperationContext ctx)
    {
        Settle(ctx.State, ctx.World);
        if (came != 0) Of(ctx.State).Add(this);
    }

    /// <summary>Forgets the moves Kiln no longer has in its history.</summary>
    public static void Settle(PlayerShaperState state, IShaperWorld world)
    {
        if (!All.TryGetValue(state, out var moves) || moves.Count == 0) return;
        var ids = world.History(state.HistoryOwner).Concat(world.RedoHistory(state.HistoryOwner)).Select(e => e.JournalId).ToHashSet();
        moves.RemoveAll(m => !ids.Contains(m.came) && !ids.Contains(m.went));
    }

    /// <summary>A list of Kiln's as the player sees it: both entries of a move are one, and a move that was put back can't be
    /// redone (Kiln would do again what little of it was done).</summary>
    public static IReadOnlyList<HistoryEntry> Shown(PlayerShaperState state, IReadOnlyList<HistoryEntry> entries, bool redo)
    {
        if (!All.TryGetValue(state, out var moves) || moves.Count == 0 || entries.Count == 0) return entries;
        var shown = entries.ToDictionary(e => e.JournalId);
        foreach (var move in moves)
        {
            shown.TryGetValue(move.came, out var came);
            shown.TryGetValue(move.went, out var went);
            if (move.failed)
            {
                if (redo) { shown.Remove(move.came); shown.Remove(move.went); }
            }
            else if (came is not null && went is not null)
            {
                shown.Remove(move.came);
                shown[move.went] = went with { Cells = went.Cells + came.Cells };
            }
            // Its other half is older and fell out of the history first.
            else if (went is not null && !redo) shown.Remove(move.went);
        }
        return [.. entries.Where(e => shown.ContainsKey(e.JournalId)).Select(e => shown[e.JournalId])];
    }

    /// <summary>The move this entry belongs to, or null.</summary>
    public static FilledMove? Find(PlayerShaperState state, long journal) =>
        All.TryGetValue(state, out var moves) ? moves.Find(m => !m.failed && (m.came == journal || m.went == journal)) : null;

    /// <summary>For the guard: an undo or redo of this move takes its containers with whatever they hold now.</summary>
    public Func<PlacedProp, bool> Handles(bool redo) => pairs.Select(p => redo ? p.From : p.To).ToHashSet().Contains;

    /// <summary>Undoes or redoes the whole move. The items change hands between its two entries; when they can't, the first one
    /// is taken back, so nothing changed.</summary>
    /// <exception cref="TextArgumentException">The items can't change hands: the words say what to do.</exception>
    public async Task<HistoryStep?> ReverseAsync(OperationContext ctx, bool redo)
    {
        string owner = ctx.State.HistoryOwner;
        bool Next(long id) => (redo ? ctx.World.RedoHistory(owner) : ctx.World.History(owner)) is [var next, ..] && next.JournalId == id;
        Task<HistoryStep?> Step(bool again) => again ? ctx.World.Redo(owner) : ctx.World.Undo(owner);
        HistoryStep? first = null;
        if (Next(redo ? came : went))
        {
            // From now on the object that comes back gives the item, and no longer the one that still stands.
            foreach (var (from, to) in pairs) world.HandOver(redo ? from : to);
            if ((first = await Step(redo)) is null) return null;
        }
        var before = pairs;
        Locate(ctx);
        if (await ContainerItems.CarryAsync(ctx, world, redo ? pairs : Back(), stoppable: false) is not true and var across)
        {
            if (across is null) throw new TextArgumentException(TextRef.Of("ops.clipboard.move_stuck"));
            if (first is not null)
            {
                await Step(!redo);
                foreach (var (from, to) in pairs) world.Moved(redo ? to : from, redo ? from : to);
                Locate(ctx);
            }
            throw new TextArgumentException(redo ? TextRef.Of("ops.history_step.move_redo_no_room")
                : TextRef.Of("ops.history_step.move_undo_no_room"));
        }
        if (!redo) ContainerItems.Follow(ctx.State, before.Zip(pairs, (was, now) => (was.From, now.From)));
        var second = Next(redo ? went : came) ? await Step(redo) : null;
        Locate(ctx);
        if (first is null || second is null) return first ?? second;
        return second with
        {
            JournalId = went,
            CellsRestored = first.CellsRestored + second.CellsRestored,
            CellsKept = first.CellsKept + second.CellsKept,
            Complete = first.Complete && second.Complete,
            Reason = string.Join("; ", new[] { first.Reason, second.Reason }.Where(r => !string.IsNullOrWhiteSpace(r))),
        };
    }
}
