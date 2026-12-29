using System.Numerics;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Server;

namespace KilnShaper.Ops;

/// <summary>Only stable identities enter a file or the shared decode cache. Resolve them on the receiving server.</summary>
internal static class BlueprintItems
{
    private sealed class Catalogue
    {
        public readonly Dictionary<Guid, ItemInfo> ByGuid = [];
        public readonly Dictionary<uint, ItemInfo> ById = [];

        public Catalogue(IReadOnlyList<ItemInfo> types)
        {
            foreach (var item in types)
                if (item.Guid != Guid.Empty && item.Id.Value is not (0 or uint.MaxValue))
                {
                    ByGuid.TryAdd(item.Guid, item);
                    ById.TryAdd(item.Id.Value, item);
                }
        }
    }

    private static readonly ConditionalWeakTable<IReadOnlyList<ItemInfo>, Catalogue> tables = new();

    internal static ItemInfo? Info(IPropWorld world, uint id) =>
        tables.GetValue(world.ItemTypes, static items => new(items)).ById.GetValueOrDefault(id);

    // A saved copy can be saved again without first being pasted. Keep its original GUIDs in that case.
    public static async Task<(PropRecord[] Props, string Note)> Translate(OperationContext ctx, IPropWorld world,
        IReadOnlyList<PropRecord> props, bool saving = false)
    {
        if (props.Count == 0) return ([], "");
        if (!saving && !props.Any(p => p.OwnGuid != Guid.Empty || p.Pickup?.ItemGuid is { } id && id != Guid.Empty ||
            p.Contents is { Count: > 0 } held && held[0].ItemGuid != Guid.Empty))
            return (props as PropRecord[] ?? props.ToArray(), "");
        var pace = new CellIo.Pacer(ctx, int.MaxValue);
        var result = new List<PropRecord>(props.Count);
        long missed = 0;
        Catalogue? catalogue = null;
        Catalogue Types() => catalogue ??= tables.GetValue(world.ItemTypes, static items => new(items));
        bool Map(uint id, Guid guid, int count, out uint number, out Guid stable, Guid? places = null, StoredGear? gear = null, bool loose = false)
        {
            number = id;
            stable = guid;
            if (saving)
            {
                if (guid != Guid.Empty || id is 0 or uint.MaxValue) return true;
                if (Types().ById.TryGetValue(id, out var info)) { stable = info.Guid; return true; }
            }
            else
            {
                if (guid == Guid.Empty) return true;
                if (Types().ByGuid.TryGetValue(guid, out var info) && count <= Math.Max(1, info.MaxStack) &&
                    (loose || places.HasValue || info.IsGear == (gear is not null)) &&
                    (places is null || world.Places(info.Id.Value, places.Value)))
                {
                    number = info.Id.Value;
                    stable = Guid.Empty;
                    return true;
                }
            }
            missed += count;
            number = 0;
            stable = Guid.Empty;
            return false;
        }

        foreach (var p in props)
        {
            await pace.Step();
            if (p.Pickup is { } item)
            {
                if (Map(item.Item, item.ItemGuid, item.Count, out uint kind, out var stable, loose: true))
                    result.Add(p with { Pickup = item with { Item = kind, ItemGuid = stable } });
                continue;
            }
            Map(p.ItemId, p.OwnGuid, 1, out uint own, out var ownGuid, p.Template);
            List<StoredItem>? contents = null;
            if (p.Contents is { } held)
                foreach (var s in held)
                {
                    await pace.Step();
                    if (Map(s.Item, s.ItemGuid, s.Count, out uint kind, out var stable, gear: s.Gear))
                        (contents ??= []).Add(s with { Item = kind, ItemGuid = stable });
                }
            result.Add(p with { ItemId = own, OwnGuid = ownGuid, Contents = contents });
        }
        string note = missed == 0 ? "" : " " + (missed == 1 ? ShaperLocale.In(ctx.Language, "ops.contents.unknown_one", missed)
            : ShaperLocale.In(ctx.Language, "ops.contents.unknown_other", missed));
        return (result.ToArray(), note);
    }

    // The only records that can disappear during translation are loose items.
    public static CellClipboard Replace(CellClipboard clip, PropRecord[] translated)
    {
        int next = 0;
        return clip.MapProps(p => p.Pickup is not null && (next == translated.Length ||
            translated[next].Pickup is null || translated[next].Position != p.Position) ? null : translated[next++]);
    }

    // Little endian rows end at the end of the table. An owner of -1 carries a local transform instead of a prop index.
    // Slot -1 is the furniture's own item. No entity, instance reference or absolute coordinate belongs here.
    private const int MaxRows = 32768, MaxLoose = 4096, MaxAmount = 2_000_000;
    private static InvalidDataException Invalid() => new("Invalid Blueprint item data.");

    public static string? Write(PropRecord[] props)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        int index = 0, rows = 0, total = 0, loose = 0;
        void Row(int owner, int slot, Guid guid, int count, StoredGear? gear)
        {
            if (++rows > MaxRows || count is <= 0 or > ushort.MaxValue || (total += count) > MaxAmount ||
                slot is < -1 or > 4095 || guid == Guid.Empty || gear is { Level: < 0 or > 255 } or { Rarity: < -1 or > 4 } or { Unlocked: < 0 or > 5 })
                throw Invalid();
            w.Write(owner); w.Write((short)slot); w.Write(guid.ToByteArray()); w.Write((ushort)count);
            w.Write((byte)(gear is null ? 0 : gear.GemSlot ? 2 : 1));
            if (gear is null) return;
            w.Write((byte)gear.Level); w.Write((sbyte)gear.Rarity); w.Write((byte)gear.Unlocked);
        }
        foreach (var p in props)
        {
            if (p.Pickup is { } pickup)
            {
                if (++loose > MaxLoose) throw Invalid();
                // The game's byte: only gear has one of the rarities.
                Row(-1, 0, pickup.ItemGuid, pickup.Count, new(pickup.Level, pickup.Rarity is >= 0 and <= 4 ? pickup.Rarity : -1));
                w.Write(p.Position.X); w.Write(p.Position.Y); w.Write(p.Position.Z);
                w.Write(Math.IEEERemainder(p.Yaw, Math.Tau)); w.Write(Math.IEEERemainder(p.Pitch, Math.Tau)); w.Write(Math.IEEERemainder(p.Roll, Math.Tau));
                continue;
            }
            if (p.OwnGuid != Guid.Empty) Row(index, -1, p.OwnGuid, 1, null);
            if (p.Contents is { } held)
                foreach (var s in held) Row(index, s.Slot, s.ItemGuid, s.Count, s.Gear);
            index++;
        }
        return rows == 0 ? null : Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length);
    }

    public static PropRecord[] Read(string? text, PropRecord[] props, Vector3 size)
    {
        if (text is null) return props;
        if (text.Length is 0 or > ShaperMetadata.MaxItemChars) throw Invalid();
        using var stream = new MemoryStream(Convert.FromBase64String(text));
        using var r = new BinaryReader(stream);
        HashSet<(int, int)> seen = [];
        Dictionary<int, List<StoredItem>> slots = [];
        List<PropRecord> loose = [];
        int rows = 0, total = 0;
        while (stream.Position < stream.Length)
        {
            if (++rows > MaxRows || stream.Length - stream.Position < 25) throw Invalid();
            int owner = r.ReadInt32(), slot = r.ReadInt16();
            var guid = new Guid(r.ReadBytes(16));
            int count = r.ReadUInt16(), type = r.ReadByte();
            if (owner < -1 || owner >= props.Length || slot is < -1 or > 4095 || guid == Guid.Empty ||
                count == 0 || (total += count) > MaxAmount || type > 2) throw Invalid();
            StoredGear? gear = type == 0 ? null : new(r.ReadByte(), r.ReadSByte(), r.ReadByte(), type == 2);
            if (gear is { Rarity: < -1 or > 4 } or { Unlocked: > 5 }) throw Invalid();
            if (owner == -1)
            {
                if (loose.Count >= MaxLoose || slot != 0 || gear is not { Unlocked: 0, GemSlot: false }) throw Invalid();
                var pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                if (!(pos.X >= 0 && pos.X <= size.X && pos.Y >= 0 && pos.Y <= size.Y && pos.Z >= 0 && pos.Z <= size.Z)) throw Invalid();
                double Angle() => r.ReadDouble() is >= -Math.PI and <= Math.PI and var angle ? angle : throw Invalid();
                loose.Add(new(LooseObjects.Template, pos, Angle(), Angle(), Angle(), IsAsymmetric: true)
                    { Pickup = new LooseItem(0, count, gear.Level, gear.Rarity < 0 ? byte.MaxValue : gear.Rarity) { ItemGuid = guid } });
                continue;
            }
            if (!seen.Add((owner, slot)) || (slot == -1 || gear is not null) && count != 1) throw Invalid();
            if (slot == -1)
            {
                if (gear is not null) throw Invalid();
                props[owner] = props[owner] with { OwnGuid = guid };
                continue;
            }
            if (!slots.TryGetValue(owner, out var held)) slots[owner] = held = [];
            held.Add(new StoredItem(slot, 0, count, gear) { ItemGuid = guid });
        }
        if (rows == 0) throw Invalid();
        foreach (var (index, held) in slots) props[index] = props[index] with { Contents = held.ToArray() };
        return loose.Count == 0 ? props : [.. props, .. loose];
    }
}
