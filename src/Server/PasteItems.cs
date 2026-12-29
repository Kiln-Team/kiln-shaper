using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Props;

namespace KilnShaper.Server;

/// <summary>One paste's stock check and payment. Blocks have first claim on shared stock, then furniture,
/// then what it holds. Only block costs use the build multiplier.</summary>
internal sealed class PasteItems : IAsyncDisposable
{
    private readonly OperationContext ctx;
    private readonly CellBox box;
    private readonly Dictionary<uint, long> unused = [];
    private readonly Dictionary<uint, List<(EntityId Owner, InventorySlot Slot)>> gear = [];
    private MaterialPayment? payment;
    private MaterialEvaluation stacks = MaterialEvaluation.FreeResult;
    private readonly List<PropRecord?> selected = [];
    public MaterialEvaluation Total { get; private set; }
    public long Omitted { get; private set; }
    public string Note => Omitted == 0 ? "" : " " + (Omitted == 1 ? ShaperLocale.In(ctx.Language, "ops.cost.omitted_one", Omitted)
        : ShaperLocale.In(ctx.Language, "ops.cost.omitted_other", Omitted));
    public PropRecord[] Placing => [.. selected.OfType<PropRecord>()];

    public CellClipboard Filter(CellClipboard source)
    {
        int next = 0;
        return source.MapProps(_ => selected[next++]);
    }

    private PasteItems(OperationContext ctx, CellBox box, MaterialEvaluation blocks) =>
        (this.ctx, this.box, Total) = (ctx, box, blocks);

    public static PropRecord Furniture(IPropWorld world, PropRecord p)
    {
        if (p.Pickup is not null) return p;
        uint id = p.ItemId is not (0 or uint.MaxValue) && world.Places(p.ItemId, p.Template)
            ? p.ItemId : world.Catalogue.ResolveObject(p.Template)?.ItemId ?? 0;
        return p with { ItemId = id };
    }

    /// <param name="blocks">What the blocks cost; their stock is checked here.</param>
    public static async Task<PasteItems> Plan(OperationContext ctx, IPropWorld world, IReadOnlyList<PropRecord> props,
        MaterialEvaluation blocks, CellBox box, bool allowOmissions = true)
    {
        var bill = new PasteItems(ctx, box, blocks);
        var bank = ctx.Services!.Materials;
        var all = blocks.Requirements.ToDictionary(r => r.Item.Value);
        var pace = new CellIo.Pacer(ctx, int.MaxValue);
        bool omit = allowOmissions && ClipboardArgs.Bool(ctx.Args, "leaveout", false);
        var gearNeeds = new Dictionary<uint, int>();
        void Add(uint id, int count, string? label = null)
        {
            if (id is 0 or uint.MaxValue) return;
            if (all.TryGetValue(id, out var r)) all[id] = r with { Required = checked(r.Required + count) };
            else
            {
                var item = BlueprintItems.Info(world, id);
                all[id] = new(0, new(id), item?.DisplayName ?? item?.Name ?? label ?? id.ToString("x8"), count);
            }
        }
        foreach (var record in props)
        {
            await pace.Step();
            var p = Furniture(world, record);
            bill.selected.Add(p);
            if (p.Pickup is { } loose) Add(loose.Item, loose.Count);
            else Add(p.ItemId, 1, world.Catalogue.ResolveObject(p.Template)?.DisplayName);
            if (p.Contents is not { } contents) continue;
            foreach (var s in contents)
            {
                await pace.Step();
                Add(s.Item, s.Count);
                if (s.Gear is not null) gearNeeds[s.Item] = checked(gearNeeds.GetValueOrDefault(s.Item) + s.Count);
            }
        }
        if (all.Count == 0 || blocks.Error is not null) return bill;
        if (!bank.Available)
        {
            bill.Total = new(false, false, [], [], Error: ShaperLocale.In(ctx.Language, "errors.materials.unavailable"));
            return bill;
        }
        // ItemCosts only takes stacks. A piece of equipment is moved intact with both slots checked.
        if (gearNeeds.Count > 0)
            foreach (var source in bank.GearSources(ctx.Caller.Player, box, ctx.Grant.Admin))
            {
                uint id = source.Slot.Item.Value;
                if (!gearNeeds.ContainsKey(id)) continue;
                if (!bill.gear.TryGetValue(id, out var pieces)) bill.gear[id] = pieces = [];
                pieces.Add(source);
            }
        var stackNeeds = all.Values.Select(r => r with { Required = r.Required - gearNeeds.GetValueOrDefault(r.Item.Value) })
            .Where(r => r.Required > 0).ToArray();
        var stock = bank.CheckStock(ctx.Caller.Player, box, ctx.Grant.Admin, stackNeeds);
        var missing = stock.Missing.ToList();
        var gearStock = new Dictionary<uint, int>();
        foreach (var (id, required) in gearNeeds)
        {
            int count = gearStock[id] = bill.gear.GetValueOrDefault(id)?.Count ?? 0;
            if (count < required) missing.Add(new(0, new(id), all[id].Name, required, count));
        }
        var free = stock.Missing.ToDictionary(m => m.Item.Value, m => m.Available);
        bool enoughBlocks = blocks.Requirements.All(r => free.GetValueOrDefault(r.Item.Value, r.Required) >= r.Required);
        if (!enoughBlocks || !omit && missing.Count > 0 || !stock.Ok && stock.Missing.Count == 0)
        {
            bill.Total = new(false, false, [.. all.Values], missing);
            return bill;
        }
        var have = stackNeeds.ToDictionary(r => r.Item.Value, r => r.Required);
        foreach (var m in stock.Missing) have[m.Item.Value] = m.Available;
        foreach (var r in blocks.Requirements) have[r.Item.Value] -= r.Required;
        var used = new Dictionary<uint, long>();
        int Reserve(uint id, int count)
        {
            int n = (int)Math.Min(count, Math.Max(0, have.GetValueOrDefault(id)));
            have[id] = have.GetValueOrDefault(id) - n;
            if (n > 0) used[id] = used.GetValueOrDefault(id) + n;
            bill.Omitted += count - n;
            return n;
        }
        for (int i = 0; i < props.Count; i++)
        {
            var p = bill.selected[i]!;
            if (p.Pickup is not null || p.ItemId is 0 or uint.MaxValue || Reserve(p.ItemId, 1) > 0) continue;
            bill.selected[i] = null;
            bill.Omitted += p.Contents?.Sum(s => (long)s.Count) ?? 0;
        }
        for (int i = 0; i < props.Count; i++)
        {
            if (bill.selected[i] is not { } p) continue;
            if (p.Pickup is { } loose)
            {
                int count = Reserve(loose.Item, loose.Count);
                bill.selected[i] = count == 0 ? null : p with { Pickup = loose with { Count = count } };
            }
            else if (p.Contents is { } contents)
            {
                List<StoredItem> held = [];
                foreach (var s in contents)
                {
                    if (s.Gear is not null)
                    {
                        if (gearStock[s.Item] > 0)
                        {
                            gearStock[s.Item]--;
                            held.Add(s);
                            used[s.Item] = used.GetValueOrDefault(s.Item) + 1;
                        }
                        else bill.Omitted++;
                        continue;
                    }
                    int count = Reserve(s.Item, s.Count);
                    if (count > 0) held.Add(s with { Count = count });
                }
                bill.selected[i] = p with { Contents = held };
            }
        }
        var combined = blocks.Requirements.ToDictionary(r => r.Item.Value);
        foreach (var (id, count) in used)
        {
            combined[id] = all[id] with { Required = checked(count + (combined.GetValueOrDefault(id)?.Required ?? 0)) };
            long moved = (bill.gear.GetValueOrDefault(id)?.Count ?? 0) - gearStock.GetValueOrDefault(id);
            if (count > moved) bill.unused[id] = count - moved;
        }
        bill.Total = new(combined.Count == 0, true, [.. combined.Values], []);
        if (bill.unused.Count > 0)
            bill.stacks = new(false, true, [.. bill.unused.Select(x => all[x.Key] with { Required = x.Value })], []);
        return bill;
    }

    public async Task<OperationOutcome?> ChargeAsync()
    {
        var (paid, refusal) = await MaterialCostGate.PayAsync(ctx, Total.Ok ? stacks : Total, box);
        payment = paid;
        return refusal;
    }

    public void Spent(uint item, int count = 1)
    {
        if (unused.TryGetValue(item, out long left)) unused[item] = left - count;
    }

    public void RolledBack()
    {
        if (payment is not null)
            foreach (var r in payment.Requirements) unused[r.Item.Value] = r.Required;
    }

    /// <summary>Moves the player's own piece into the copy: the one most like the copied one, so nobody loses their best sword to a
    /// wall. One that can't go (it changed hands, or lies on the action bar) leaves it to the next.</summary>
    public async Task<bool> MoveGear(EntityId entity, StoredItem item)
    {
        var bank = ctx.Services!.Materials;
        int level = item.Gear is { } like ? like.Level + like.Unlocked : 0, rarity = item.Gear?.Rarity ?? -1;
        while (gear.TryGetValue(item.Item, out var pieces) && pieces.Count > 0)
        {
            var source = pieces.MinBy(p => (Math.Abs(p.Slot.Level - level), Math.Abs((p.Slot.Rarity is { } r ? (int)r : -1) - rarity), p.Slot.Level));
            pieces.Remove(source);
            try { if (await bank.MoveGearAsync(source.Owner, source.Slot, entity, item.Slot)) return true; }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException) { return false; }
        }
        return false;
    }

    public async Task<string> Settle()
    {
        if (payment is not { Paid: true } paid) return "";
        payment = null;
        return MaterialCostGate.RefundNote(ctx, await paid.RefundExcessAsync(unused.Where(x => x.Value > 0).ToDictionary()));
    }

    public async ValueTask DisposeAsync() => await Settle();
}
