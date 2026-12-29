using System.Buffers.Binary;
using System.Numerics;
using Kiln;
using KilnShaper.Core.Clipboard;

namespace KilnShaper.Props;

/// <summary>A nearby pickup, before its item is read.</summary>
public readonly record struct LooseObject(Guid Template, WorldPosition At, EntityId Entity = default)
{
    public static implicit operator LooseObject((Guid Template, WorldPosition At) p) => new(p.Template, p.At);
}

/// <summary>Only the game's generic pickup, never the spawner which produced it.</summary>
[ServerOnly]
internal static class LooseObjects
{
    internal static readonly Guid Template = new("c15a5c9d-4956-49ff-9d72-9f522229cf1c");
    private const string Component = "DynamicRuntimePickupItem";

    // Older SDKs describe PickupItem, which has a different layout. Use the running game's named fields.
    private sealed record Layout(int Size, int Item, int Count, int Level, int Rarity);
    private static Layout? layout;
    private static Layout? Fields()
    {
        if (layout is not null) return layout;
        if (GameTypes.Find("keen::ecs::" + Component) is not { Size: > 0 and <= 128 } type ||
            type.Field("data") is not { } data) return null;
        int At(string name, int size) => data.Type.Field(name) is { } f && f.Type.Size == size &&
            f.Offset >= 0 && data.Offset >= 0 && f.Offset + data.Offset <= type.Size - size ? f.Offset + data.Offset : -1;
        int item = At("itemId", 4), count = At("pickupAmount", 2), level = At("level", 1), rarity = At("rarity", 1);
        return item < 0 || count < 0 || level < 0 || rarity < 0 ? null : layout = new(type.Size, item, count, level, rarity);
    }

    internal static LooseItem? Read(EntityId id)
    {
        if (!World.Available || Fields() is not { } f || World.ReadBytes(id, Component) is not { } b || b.Length != f.Size) return null;
        uint item = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(f.Item));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(f.Count));
        return item is 0 or uint.MaxValue || count == 0 ? null : new(item, count, b[f.Level], b[f.Rarity]);
    }

    internal static async Task<EntityId> SpawnAt(LooseItem item, WorldPosition at, Quaternion turn)
    {
        if (!Spawn.Available || !Spawn.SupportsComponents || Fields() is not { } f || !Kiln.Items.Available ||
            Kiln.Items.Get(new ItemId(item.Item)) is null) return EntityId.None;
        var b = new byte[f.Size];
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(f.Item), item.Item);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(f.Count), checked((ushort)item.Count));
        b[f.Level] = checked((byte)item.Level);
        b[f.Rarity] = checked((byte)item.Rarity);
        static long Fixed(double metres) => checked((long)Math.Round(metres * 4294967296.0));
        if (GameTypes.Find("keen::ecs::CurrentTransform") is not { Size: > 0 and <= 256 } type ||
            type.Field("transform") is not { } pose || pose.Type.Field("position") is not { Type.Size: 24 } position ||
            pose.Type.Field("orientation") is not { Type.Size: 16 } orientation || pose.Type.Field("scale") is not { Type.Size: 12 } scale)
            return EntityId.None;
        var transform = new byte[type.Size];
        var xyz = new[] { at.X, at.Y, at.Z };
        var xyzw = new[] { turn.X, turn.Y, turn.Z, turn.W };
        for (int i = 0; i < 3; i++)
        {
            BinaryPrimitives.WriteInt64LittleEndian(transform.AsSpan(pose.Offset + position.Offset + 8 * i), Fixed(xyz[i]));
            BinaryPrimitives.WriteSingleLittleEndian(transform.AsSpan(pose.Offset + scale.Offset + 4 * i), 1);
        }
        for (int i = 0; i < 4; i++)
            BinaryPrimitives.WriteSingleLittleEndian(transform.AsSpan(pose.Offset + orientation.Offset + 4 * i), xyzw[i]);
        try
        {
            return await Spawn.Entity(Template, at, 0, new SpawnOptions
            {
                Flags = SpawnFlags.NoTrack,
                Components = [SpawnComponent.Of(Component, b), SpawnComponent.Of("CurrentTransform", transform)],
            });
        }
        catch (Exception e) when (e is SpawnException or ArgumentException or InvalidOperationException or NotSupportedException) { return EntityId.None; }
    }
}
