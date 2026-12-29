using Kiln;
using KilnShaper.Server;

namespace KilnShaper.Tests.Fakes;

/// <summary>Opt-in cell history for the recording world: first-before/final-after per transaction, compare on reversal.</summary>
public sealed class FakeCellHistory(FakeWorld world)
{
    private sealed record Entry(long Id, string Owner, string Label, Dictionary<CellPos, (Voxel Before, Voxel After)> Cells,
        Dictionary<CellPos, (double Before, double After)> Water, List<PlacedProp> Placed, List<PlacedProp> Removed);
    /// <summary>Opt-in: the objects are journaled too, and undone and redone as Kiln does it: after the cells, a placed one that holds
    /// items stays, a removed one comes back under a new number.</summary>
    internal PropsBackendFake? Props { get; set; }
    private readonly Dictionary<EntityId, EntityId> aliases = [];
    public Dictionary<CellPos, double> Water { get; } = [];
    private readonly Dictionary<BuildOptions, Entry> open = [];
    private readonly List<Entry> undo = [], redo = [];
    private long nextId;

    public Func<long> Begin(BuildOptions options, EditSettings settings)
    {
        var entry = new Entry(++nextId, settings.Owner, settings.Label, [], [], [], []);
        open.Add(options, entry);
        return () =>
        {
            foreach (var alias in open.Where(p => ReferenceEquals(p.Value, entry)).Select(p => p.Key).ToArray()) open.Remove(alias);
            if (!entry.Cells.Values.Any(c => c.Before != c.After) && !entry.Water.Values.Any(c => c.Before != c.After) &&
                entry.Placed.Count + entry.Removed.Count == 0) return 0;
            redo.RemoveAll(e => e.Owner == entry.Owner);
            // As Kiln: the entry has its id even when no steps are kept and it goes at once.
            undo.Add(entry);
            Trim(entry.Owner);
            return entry.Id;
        };
    }

    private readonly Dictionary<string, (int Entries, long Cells)> depths = [];

    public void Configure(string owner, int entries, long cells)
    {
        depths[owner] = (entries, cells);
        Trim(owner);
    }

    // As Kiln: the oldest go first, and the newest never goes for its size.
    private void Trim(string owner)
    {
        if (!depths.TryGetValue(owner, out var depth)) return;
        while (undo.Count(e => e.Owner == owner) is var n && (n > depth.Entries || n > 1 && undo.Where(e => e.Owner == owner).Sum(e => (long)e.Cells.Count) > depth.Cells))
            undo.Remove(undo.First(e => e.Owner == owner));
        if (depth.Entries == 0) redo.RemoveAll(e => e.Owner == owner);
    }

    public void Alias(BuildOptions group, BuildOptions call)
    {
        if (open.TryGetValue(group, out var entry)) open[call] = entry;
    }

    public void Write(BuildOptions options, CellPos p, Voxel before, Voxel after)
    {
        if (!open.TryGetValue(options, out var entry)) return;
        entry.Cells[p] = (entry.Cells.TryGetValue(p, out var old) ? old.Before : before, after);
    }

    internal void Placed(BuildOptions options, PlacedProp prop)
    {
        if (Props is not null && open.TryGetValue(options, out var entry)) entry.Placed.Add(prop);
    }

    internal void Removed(BuildOptions options, PlacedProp prop)
    {
        if (Props is null || !open.TryGetValue(options, out var entry)) return;
        if (!entry.Placed.Remove(prop)) entry.Removed.Add(prop);
    }

    public void Pour(BuildOptions options, CellPos p, double amount)
    {
        if (!open.TryGetValue(options, out var entry)) throw new InvalidOperationException("The water must join an open terrain entry.");
        double before = Water.GetValueOrDefault(p), after = before + amount;
        Water[p] = after;
        entry.Water[p] = (entry.Water.TryGetValue(p, out var old) ? old.Before : before, after);
    }

    public IReadOnlyList<HistoryEntry> History(string owner, bool forward = false) =>
        (forward ? redo : undo).Where(e => e.Owner == owner).Reverse()
            .Select(e => new HistoryEntry(e.Id, e.Label, e.Cells.Count, DateTimeOffset.UnixEpoch) { Objects = e.Placed.Count + e.Removed.Count }).ToArray();

    public HistoryStep? Reverse(string owner, bool forward = false, long journalId = 0)
    {
        var from = forward ? redo : undo;
        var to = forward ? undo : redo;
        var entry = from.LastOrDefault(e => journalId != 0 ? e.Id == journalId : e.Owner == owner);
        if (entry is null) return null;
        from.Remove(entry);
        var inverse = new Dictionary<CellPos, (Voxel Before, Voxel After)>();
        long restored = 0, kept = 0;
        foreach (var (p, (before, after)) in entry.Cells)
        {
            if (before == after) continue;
            var now = world.Cells.GetValueOrDefault(p);
            if (now == after)
            {
                world.Cells[p] = before;
                inverse.Add(p, (after, before));
                restored++;
            }
            else if (now != before) kept++;
        }
        var waterInverse = new Dictionary<CellPos, (double Before, double After)>();
        double waterRestored = 0;
        foreach (var (p, (before, after)) in entry.Water)
        {
            if (Water.GetValueOrDefault(p) != after) continue;
            Water[p] = before;
            waterRestored += Math.Abs(after - before);
            waterInverse[p] = (after, before);
        }
        List<PlacedProp> back = [], gone = [];
        string why = "";
        foreach (var placed in entry.Placed)
        {
            var id = placed.Entity;
            while (Props!.Get(id) is null && aliases.TryGetValue(id, out var renewed)) id = renewed;
            if (Props.Get(id) is not { } now) continue;
            if (now != placed with { Entity = id }) why = "a placed prop changed since and was left alone";
            else if (Props.ItemsInside(id) is not 0) why = "Chest holds items (1 slot)";
            else if (Props.Live.Remove(id)) gone.Add(now);
        }
        foreach (var removed in entry.Removed)
        {
            var id = Props!.PutBack(removed);
            aliases[removed.Entity] = id;
            back.Add(Props.Live[id]);
        }
        if (inverse.Count > 0 || waterInverse.Count > 0 || back.Count + gone.Count > 0)
            to.Add(entry with { Cells = inverse, Water = waterInverse, Placed = back, Removed = gone });
        return new HistoryStep(entry.Id, entry.Label, restored, kept, kept == 0 && why.Length == 0, why) { WaterRestored = waterRestored };
    }

    public void Forget(string owner)
    {
        undo.RemoveAll(e => e.Owner == owner);
        redo.RemoveAll(e => e.Owner == owner);
    }
}
