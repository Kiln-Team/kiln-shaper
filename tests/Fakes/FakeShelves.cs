using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Props;

namespace KilnShaper.Tests.Fakes;

/// <summary>The displays of a fake world: what each holds, and what a new one of a display's kind takes.</summary>
internal sealed class FakeShelves
{
    /// <summary>The kinds a new object of which is an empty display.</summary>
    public HashSet<Guid> Kinds { get; } = [];
    private readonly Dictionary<EntityId, SortedDictionary<int, (ShownItem Item, uint Entity)>> displays = [];
    public HashSet<EntityId> Unreadable { get; } = [];
    /// <summary>Items the world won't put anywhere.</summary>
    public HashSet<uint> Refused { get; } = [];
    /// <summary>Slots whose gear someone set a gem into.</summary>
    public HashSet<(EntityId, int)> Gemmed { get; } = [];
    /// <summary>How often anything was asked about a display or its items.</summary>
    public int Asks { get; private set; }
    public bool Upgrades { get; set; } = true;
    private uint nextEntity = 9000;

    public void Add(EntityId display, params ShownItem[] holds)
    {
        var slots = displays[display] = [];
        foreach (var item in holds) slots[item.Slot] = (item, item.Gear is null ? 0 : ++nextEntity);
    }

    public void Placed(EntityId entity, Guid template)
    {
        if (Kinds.Contains(template)) displays[entity] = [];
    }

    /// <summary>A player takes a slot's item and may put another one there.</summary>
    public void Swap(EntityId display, int slot, ShownItem? put)
    {
        displays[display].Remove(slot);
        if (put is not null) displays[display][slot] = (put, put.Gear is null ? 0 : ++nextEntity);
    }

    public ShownItem[] Holds(EntityId display) => [.. displays[display].Values.Select(v => v.Item)];
    public bool IsDisplay(EntityId entity) { Asks++; return displays.ContainsKey(entity); }
    public IReadOnlyList<ShownItem>? Shown(EntityId entity) { Asks++; return Unreadable.Contains(entity) || !displays.ContainsKey(entity) ? null : Holds(entity); }
    public IReadOnlyList<DisplaySlot>? Slots(EntityId entity)
    {
        Asks++;
        return Unreadable.Contains(entity) || !displays.TryGetValue(entity, out var slots) ? null
            : [.. slots.Values.Select(v => new DisplaySlot(v.Item.Slot, v.Item.Item, v.Item.Count, v.Entity, v.Item.Gear?.Level ?? 0, v.Item.Gear?.Rarity ?? -1))];
    }
    public Task<DisplaySlot?> Show(EntityId entity, ShownItem item)
    {
        if (Refused.Contains(item.Item) || !displays.TryGetValue(entity, out var slots) || slots.ContainsKey(item.Slot))
            return Task.FromResult<DisplaySlot?>(null);
        slots[item.Slot] = (item, item.Gear is null ? 0 : ++nextEntity);
        return Task.FromResult(Slots(entity)!.FirstOrDefault(s => s.Slot == item.Slot));
    }
    public Task<bool> TakeShown(EntityId entity, DisplaySlot expected, bool check)
    {
        bool can = Slots(entity)?.Contains(expected) == true && !Gemmed.Contains((entity, expected.Slot));
        if (can && !check) displays[entity].Remove(expected.Slot);
        return Task.FromResult(can);
    }
}
