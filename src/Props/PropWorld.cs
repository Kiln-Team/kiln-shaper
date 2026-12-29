using System.Numerics;
using Kiln;
using KilnShaper.Core.Clipboard;

namespace KilnShaper.Props;

/// <summary>Known state that is tied to one entity identity, not the template/transform in PlacedProp.</summary>
[Flags]
public enum PropIdentityState { None = 0, LootChest = 1, AltarClass = 2, NetworkHold = 4 }

/// <summary>What a removal did (<see cref="IPropWorld.TryRemove"/>).</summary>
public enum PropRemoval
{
    /// <summary>The object is gone.</summary>
    Removed,
    /// <summary>The world wouldn't remove it (gone already, a zone, a handler): the edit's usual failure.</summary>
    Failed,
    /// <summary>Kiln kept it because it holds items (Kiln 32.18 <c>PropRemoveRefusal.HoldsItems</c>).</summary>
    HoldsItems,
    /// <summary>Kiln kept it because what it holds couldn't be read (Kiln 32.18 <c>PropRemoveRefusal.ItemsUnreadable</c>).</summary>
    ItemsUnreadable,
}

/// <summary>Prop-only extension seam to M1's world, whose transaction options are passed to every write.</summary>
public interface IPropWorld
{
    PropCatalogue Catalogue { get; }
    IReadOnlyList<ItemInfo> ItemTypes => [];
    bool Places(uint item, Guid template) => Catalogue.ResolveObject(template)?.ItemId == item;
    PlacedProp? Get(EntityId entity);
    IReadOnlyList<PlacedProp> Query(CellBox box);
    /// <summary>Known bounds reaching this box, for copy hints only. A missing extent never changes what an edit selects.</summary>
    IReadOnlyList<Kiln.PropGeometry> Overlaps(WorldPosition min, WorldPosition max) => [];
    PropActionResult MayChange(EntityId player, WorldPosition position, bool removal);
    bool LootChestsAvailable => true;
    bool NetworkHoldsAvailable => true;
    /// <summary>The game build can place a prop at a size (Kiln's <c>build.prop_scale</c>, Kiln 32.17).</summary>
    bool ScaleAvailable => false;
    PropIdentityState IdentityState(EntityId entity);
    /// <summary>The kinds and places of the loose items in this box, those that <see cref="Query"/> never has among them: the potions and
    /// food the game lays out in its houses by chance, and what players dropped.</summary>
    IReadOnlyList<LooseObject> LooseItems(CellBox box) => [];
    LooseItem? Pickup(EntityId entity) => null;
    Task<EntityId> PutPickup(LooseItem item, WorldPosition at, Quaternion turn) => Task.FromResult(EntityId.None);
    bool TakePickup(EntityId entity) => false;
    /// <summary>The object is part of the game's world as it was made, by the number the game keeps for such a one. Nothing placed later
    /// has it, not even what an undo puts back.</summary>
    bool IsWorldsOwn(EntityId entity) => false;
    /// <param name="scale">The prop's absolute uniform size; null: the template's own (as every placement before 32.17).</param>
    EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null);
    /// <summary>Mark a newly placed world loot chest as having already rolled. A backend without this support
    /// must refuse the copy while the server forbids fresh loot.</summary>
    Task<bool> SuppressRandomLoot(EntityId entity) => Task.FromResult(false);
    bool Remove(EntityId entity, BuildOptions options);
    /// <summary>s8-1218: removes the object as <see cref="Remove"/> does and says why not. With <paramref name="keepFilled"/>
    /// (the player didn't say <c>confirm</c>), Kiln 32.18 keeps an object that holds items, or whose items can't be read
    /// (<c>BuildOptions.KeepFilledContainers</c>, <c>Build.TryRemoveProp</c>): it checks right before the game removes it, so
    /// nothing can fill it in between. Only this call gets the switch, never the edit's transaction: an object the same edit
    /// just placed has no inventory set up yet, so Kiln would keep it too. Without Kiln 32.18 it removes as before (Shaper's own
    /// check a moment earlier is the guard).</summary>
    PropRemoval TryRemove(EntityId entity, BuildOptions options, bool keepFilled) =>
        Remove(entity, options) ? PropRemoval.Removed : PropRemoval.Failed;
    /// <summary>How many slots of the object's inventory hold an item: 0 when it has no inventory or an empty one, null
    /// when that can't be read. Removing an object takes what is in it too; Kiln 32.18's undo brings the items back.</summary>
    int? ItemsInside(EntityId entity) => null;

    /// <summary>What a container's slots show, as it can be put into another one; null when that can't be read.</summary>
    IReadOnlyList<Core.Clipboard.StoredItem>? Contents(EntityId entity) => null;

    /// <summary>A container's filled slots as they are now; null when that can't be read (not set up yet, or gone).</summary>
    IReadOnlyList<StoredSlot>? Slots(EntityId entity) => null;

    /// <summary>Puts <paramref name="item"/> into its slot of a container, which must be empty. What the slot then holds, or
    /// null when it couldn't be put in.</summary>
    Task<StoredSlot?> PutItem(EntityId entity, Core.Clipboard.StoredItem item) => Task.FromResult<StoredSlot?>(null);

    /// <summary>Takes a container's slot out, only while it holds exactly <paramref name="expected"/> and no gem someone set
    /// into it. With <paramref name="check"/> nothing is taken: the answer says whether it could be.</summary>
    Task<bool> TakeStored(EntityId entity, StoredSlot expected, bool check) => Task.FromResult(false);

    /// <summary>Transfers an entire stack, checking both slots in the same inventory transaction.</summary>
    Task<bool> Transfer(EntityId from, EntityId to, StoredSlot slot) => Task.FromResult(false);
    /// <summary>Records a placement made by the site planner, outside Place.</summary>
    void SitePlaced(EntityId entity) { }

    /// <summary>Gear put into a container keeps its upgrades and gem slot (this build of the game can make it so).</summary>
    bool GearUpgradesAvailable => false;

    /// <summary>The object this one is attached to (a candle: its table), None when it stands on blocks or the ground, null
    /// when that can't be read or the game is still <see cref="Settling"/> it. The game destroys it soon after that object is gone
    /// (<see cref="Operations.RemovalOrder"/>).</summary>
    EntityId? AttachedTo(EntityId entity) => null;

    /// <summary>The game still looks for what the object is attached to: it was placed a moment ago, or there is nothing.</summary>
    bool Settling(EntityId entity) => false;

    /// <summary>SEC-4: the edit removed <paramref name="before"/> and <paramref name="copy"/> stands for it now, so an undo that
    /// can't take the copy away again must not bring the original's item back.</summary>
    void Moved(PlacedProp before, PlacedProp copy) { }

    /// <summary>An undo or redo is about to bring back the object this one stands for (<see cref="Moved"/>), while this one still
    /// stands: that one gives the item from then on.</summary>
    void HandOver(PlacedProp prop) { }

    /// <summary>A world loot chest whose loot the game hasn't rolled yet: nobody opened it.</summary>
    bool LootWaiting(PlacedProp prop) => false;

    /// <summary>prop-hands: Kiln can move an object in place, keeping its entity (its items, chest settings and holds),
    /// journaled in the edit's transaction: the planned <c>Build.SetPropTransform</c>. No Kiln has it yet (it was dropped
    /// from 32.17: the game makes a static object's collision once), so this stays false until one does.</summary>
    bool MoveInPlaceAvailable => false;

    /// <summary>prop-hands: moves the object in place (see <see cref="MoveInPlaceAvailable"/>) at its own size
    /// (<paramref name="scale"/>: null keeps it). The answer says why not in plain words.</summary>
    PropActionResult MoveInPlace(EntityId entity, WorldPosition position, Quaternion rotation, float? scale, BuildOptions options) =>
        PropActionResult.Refused(Core.Texts.TextRef.Of("props.refusals.no_move_in_place"));

    /// <summary>What the crosshair meets of objects of this kind; null when it has nothing solid, or that isn't known.</summary>
    PropBody? BodyOf(Guid template) => null;

    /// <summary>prop-hands: what players call the object (Kiln's never-empty <see cref="PlacedProp.DisplayName"/>).</summary>
    string NameOf(PlacedProp prop) => prop.DisplayName;
}

/// <summary>KILN-5: the plain Kiln calls behind <see cref="KilnPropWorld"/>, one call each and no decisions, so the decisions
/// there (what is refused, which flags a write gets, what a refusal means) run in tests.</summary>
internal interface IPropKiln
{
    bool BuildAvailable { get; }
    PlacedProp? Prop(EntityId entity);
    IReadOnlyList<PlacedProp> Props(CellBox box);
    IReadOnlyList<PlacedProp> Props(WorldPosition min, WorldPosition max);
    /// <summary>Kiln knows how big objects look (never on a dedicated server).</summary>
    bool FindsModels { get; }
    /// <summary>The objects that can be seen in a box.</summary>
    IReadOnlyList<Kiln.PropGeometry> Overlapping(WorldPosition min, WorldPosition max);
    /// <summary>Kiln knows the objects' bodies.</summary>
    bool FindsBodies { get; }
    /// <summary>The objects whose body meets a box: reads every loaded object's shapes (see <see cref="RememberedBodies"/>).</summary>
    PropOverlap Bodies(WorldPosition min, WorldPosition max);
    bool ScaleAvailable { get; }
    EntityId Place(Guid template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options);
    PropRemoveRefusal Remove(EntityId entity, BuildOptions options);
    bool ItemsAvailable { get; }
    InventoryContents? Contents(EntityId entity);
    /// <summary>One piece of gear's own values, or null when they can't be read.</summary>
    GearState? GearOf(InventorySlot slot) => null;
    bool GearOptionsAvailable => false;
    Task<ItemsResult> Give(EntityId entity, ItemId item, int count, Gear? gear, SlotId slot) => throw new KilnUnavailableException("kiln.items", "No items here.");
    Task<ItemsResult> Take(EntityId entity, InventorySlot slot, bool check) => throw new KilnUnavailableException("kiln.items", "No items here.");
    /// <summary>What the game has attached the object to; None: to no object, or it never attaches.</summary>
    EntityId AttachedTo(EntityId entity);
    /// <summary>The game attaches such an object and hasn't yet: <see cref="AttachedTo"/> says nothing then.</summary>
    bool Settling(EntityId entity);
    bool LootChestsAvailable { get; }
    bool HasLootPolicy(EntityId entity);
    bool HasAltarClass(EntityId entity);
    bool IsWorldsOwn(EntityId entity) => false;
    IReadOnlyList<LooseObject> LooseItems(CellBox box) => [];
    bool HoldsAvailable { get; }
    bool IsHeld(EntityId entity);
    bool GameplayAvailable { get; }
    /// <summary>The zone that stops <paramref name="player"/> from this at a point, or null.</summary>
    ProtectionZone? Denied(EntityId player, WorldPosition position, GameplayActions actions);
    /// <summary>The zone that keeps a new object away from there, also one just beside the point where Kiln counts it, or null.</summary>
    ProtectionZone? PlacingDenied(EntityId player, WorldPosition position) => Denied(player, position, GameplayActions.Build);
    bool RollsLoot(EntityId entity);
    bool TemplatesAvailable { get; }
    IReadOnlyList<TemplateInfo> Templates { get; }
    /// <summary>What Kiln tells of the templates mods define: whether each got into the game.</summary>
    IReadOnlyList<GameDataDefinition> Definitions => [];
    /// <summary>The game's data can be read.</summary>
    bool DataReady { get; }
    /// <summary>A template's <c>ColliderResourceComponent</c> in the game's data; throws when it has none. Costs no look at the
    /// objects in the world.</summary>
    System.Text.Json.Nodes.JsonNode? Shapes(Guid template);
    /// <summary>The same list as long as the game's items stay the same (Kiln makes a new one when a mod or a data pack
    /// changes them).</summary>
    IReadOnlyList<ItemInfo> Items { get; }
    Guid? TemplateOf(uint item);
}

/// <summary>The running server's. <see cref="KilnPropWorld"/> asks for what a call needs (RequiresCapability) before each one.</summary>
[ServerOnly]
internal sealed class PropKiln : IPropKiln
{
    public static PropKiln Instance { get; } = new();
    public bool BuildAvailable => Build.Available;
    [RequiresCapability("kiln.build")]
    public PlacedProp? Prop(EntityId entity) => Build.Prop(entity);
    [RequiresCapability("kiln.build")]
    public IReadOnlyList<PlacedProp> Props(CellBox box) => Build.Props(box, PropFilter.All);
    [RequiresCapability("kiln.build")]
    public IReadOnlyList<PlacedProp> Props(WorldPosition min, WorldPosition max) => Build.Props(min, max, PropFilter.All);
    public bool FindsModels => Capabilities.Is("build.props_overlap");
    [RequiresCapability("kiln.build")]
    public IReadOnlyList<Kiln.PropGeometry> Overlapping(WorldPosition min, WorldPosition max) =>
        Build.PropsOverlapping(min, max, PropExtent.Model, PropFilter.All).Matches;
    public bool FindsBodies => Capabilities.Is("build.props_overlap_collider");
    [RequiresCapability("kiln.build")]
    public PropOverlap Bodies(WorldPosition min, WorldPosition max) => Build.PropsOverlapping(min, max, PropExtent.Collider, PropFilter.All);
    public bool ScaleAvailable => Build.PropScaleAvailable;
    [RequiresCapability("kiln.build")]
    public EntityId Place(Guid template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options) =>
        Build.PlaceProp(template, position, rotation, usedItem, options);
    [RequiresCapability("kiln.build")]
    public PropRemoveRefusal Remove(EntityId entity, BuildOptions options) => Build.TryRemoveProp(entity, options).Refusal;
    public bool ItemsAvailable => Kiln.Items.Available;
    [RequiresCapability("kiln.items")]
    public InventoryContents? Contents(EntityId entity) => Kiln.Items.Read(entity);
    public GearState? GearOf(InventorySlot slot) => Kiln.Items.GearReadAvailable && !slot.Ref.IsNone ? Kiln.Items.GearOf(slot.Ref) : null;
    public bool GearOptionsAvailable => Kiln.Items.GearOptionsAvailable;
    [RequiresCapability("kiln.items")]
    public Task<ItemsResult> Give(EntityId entity, ItemId item, int count, Gear? gear, SlotId slot) =>
        Kiln.Items.Give(entity, item, count, gear, GiveOptions.AllOrNothing | GiveOptions.NoMerge, slot);
    // The checked take leaves a piece of gear that someone set a gem into since.
    [RequiresCapability("kiln.items")]
    public Task<ItemsResult> Take(EntityId entity, InventorySlot slot, bool check) => Kiln.Items.TakeChecked(entity, slot, check);
    private const string Attachment = "keen::ecs::DynamicAttachToSurface";
    public EntityId AttachedTo(EntityId entity) =>
        Reflected.Component(entity, Attachment) is { } held ? new(Id(held["attachmentContainerId"])) : EntityId.None;
    // To Kiln an entity id is a struct of its own, not a number that Get<uint> could give.
    private static uint Id(object? field) => field is ReflectedValue { Bytes: { Length: >= 4 } bytes } ? BitConverter.ToUInt32(bytes) : Convert.ToUInt32(field);
    // AttachToSurfaceState, an enum (a number to Kiln): 0 Uninitialized, 1 Detached, 2 Attached.
    public bool Settling(EntityId entity) => Reflected.Component(entity, Attachment) is { } held && held.Get<int>("state") != 2;
    public bool LootChestsAvailable => LootChests.Available;
    [RequiresCapability("world.loot_chests")]
    public bool HasLootPolicy(EntityId entity) => LootChests.Get(entity) is not null;
    public bool HasAltarClass(EntityId entity) => AltarClasses.Available && AltarClasses.Get(entity) is not null;
    public bool IsWorldsOwn(EntityId entity)
    {
        if (!World.Available) return true; // can't be told: then it stays
        return World.TryRead<uint>(entity, "StoredSceneId", out var scene) && scene != 0;
    }
    // The component of a loose item, by the name it has had since December 2026 and the one before.
    private static readonly string[] Loose = ["DynamicRuntimePickupItem", "PickupItem"];
    public IReadOnlyList<LooseObject> LooseItems(CellBox box)
    {
        if (!World.Available || !Spawn.Available || !Build.Available) return [];
        var found = new List<LooseObject>();
        foreach (var e in Loose.SelectMany(World.Find).Distinct())
            if (World.TryGetPosition(e, out var at) && box.Contains(Build.CellOf(at)) && Spawn.Inspect(e)?.Template is { } template)
                found.Add(new(template, at, e));
        return found;
    }
    public bool HoldsAvailable => NetEntityHolds.Available;
    [RequiresCapability("net.entity_hold")]
    public bool IsHeld(EntityId entity) => NetEntityHolds.IsHeld(entity);
    public bool GameplayAvailable => Gameplay.Available;
    [RequiresCapability("kiln.gameplay")]
    public ProtectionZone? Denied(EntityId player, WorldPosition position, GameplayActions actions) =>
        Server.KilnGuardSource.DeniedAt(player, position, actions);
    public ProtectionZone? PlacingDenied(EntityId player, WorldPosition position) =>
        Server.KilnGuardSource.PlacingDenied(player, position, Server.KilnGuardSource.Touch);
    public bool RollsLoot(EntityId entity) => World.Available && World.Has(entity, "RandomLoot") && World.Has(entity, "RandomLootContainer");
    public bool TemplatesAvailable => Spawn.Available;
    public IReadOnlyList<TemplateInfo> Templates => Spawn.Templates;
    public IReadOnlyList<GameDataDefinition> Definitions => Content.GameDataDefinitions();
    public bool DataReady => Content.GameDataAvailable && Content.Ready;
    [RequiresCapability("kiln.gamedata")]
    public System.Text.Json.Nodes.JsonNode? Shapes(Guid template) => Content.Templates.Get(template)?.GetJson("ColliderResourceComponent");
    public IReadOnlyList<ItemInfo> Items => Kiln.Items.Available ? Kiln.Items.All : [];
    public Guid? TemplateOf(uint item) => Build.TemplateOf(item);
}

/// <summary>PERF-15: a value made from the game's items and templates, kept until the items change (the game's lists are
/// large, and Kiln hands out the same item list until a mod or a data pack changes it).</summary>
internal sealed class ContentCache<T> where T : class
{
    private IReadOnlyList<ItemInfo>? madeFrom;
    private string[] settings = [];
    private T? value;

    /// <param name="setting">Names from the server's settings that go into the value.</param>
    /// <param name="whole">Whether the value was made from everything the game has: one made while the game was still
    /// loading its objects isn't kept.</param>
    public T Get(IReadOnlyList<ItemInfo> items, IReadOnlyList<string> setting, Func<T> make, Func<T, bool>? whole = null)
    {
        if (value is { } kept && ReferenceEquals(madeFrom, items) && settings.AsSpan().SequenceEqual(setting.ToArray())) return kept;
        var made = make();
        if (whole?.Invoke(made) == false) return made;
        value = made;
        madeFrom = items;
        settings = setting.ToArray();
        return made;
    }

    /// <summary>The server stops: the next one in this process may have other content.</summary>
    public void Reset() => (value, madeFrom) = (null, null);
}

[ServerOnly]
internal sealed partial class KilnPropWorld(Func<IReadOnlyList<string>> exclusions, IPropKiln? kiln = null, PropHistory? history = null,
    Action<string>? log = null) : IPropWorld
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Server.ShaperServices, KilnPropWorld> shared = new();

    /// <summary>PERF-15: one prop world, and so one list of the game's objects, for every operation of a server.</summary>
    public static KilnPropWorld For(Server.ShaperServices services) =>
        shared.GetValue(services, static s => new KilnPropWorld(() => s.Settings.UnsafeProps, log: s.Log));

    private readonly IPropKiln kiln = kiln ?? PropKiln.Instance;
    public IReadOnlyList<ItemInfo> ItemTypes => kiln.Items;
    public bool Places(uint item, Guid template) => kiln.TemplateOf(item) == template;
    private readonly PropHistory history = history ?? PropHistory.Shared;
    private readonly ContentCache<PropCatalogue> catalogue = new();
    private readonly RememberedBodies bodies = Remembering(kiln ?? PropKiln.Instance);

    private static RememberedBodies Remembering(IPropKiln kiln) => new(kiln.Bodies, kiln.Props, kiln.Prop, () => Environment.TickCount64);

    // The server's exclusions are read live by the catalogue itself, so a changed setting needs no new one.
    public PropCatalogue Catalogue
    {
        get
        {
            if (!kiln.TemplatesAvailable || !kiln.BuildAvailable) throw new KilnUnavailableException("kiln.build", "Props aren't ready yet.");
            var items = kiln.Items;
            return catalogue.Get(items, [], () => Make(items), whole: _ => loaded);
        }
    }

    private bool loaded;
    private int made; // how often the list was made, or begun

    /// <summary>Makes the list of the game's objects before anybody needs it: that takes about a quarter of a second, in one tick.
    /// Costs nothing while the list is there and the items are the same.</summary>
    /// <returns>Whether it took that time now. A list made before the game has loaded its objects isn't kept.</returns>
    internal bool Prepare()
    {
        int before = made;
        try
        {
            if (!kiln.TemplatesAvailable || !kiln.BuildAvailable || kiln.Items.Count == 0) return false;
            var list = Catalogue;
            _ = list.Categories;
            _ = list.ResolveObject(Guid.Empty); // sorts them by id
        }
        catch (Exception e) when (e is not OutOfMemoryException) { /* whoever needs it is told */ }
        return made != before;
    }

    /// <summary>The server stops: the next one makes its own list of objects.</summary>
    internal void Reset()
    {
        catalogue.Reset();
        bodies.Reset();
        shapes.Clear();
        attachmentTold = piecesTold = false;
    }

    private PropCatalogue Make(IReadOnlyList<ItemInfo> items)
    {
        made++;
        var templates = WithPieces(kiln.Templates);
        if (templates.Count == 0) throw new InvalidOperationException("Props are still loading. Try again shortly.");
        loaded = templates.Any(t => t.LoadedByGame);
        var icons = new Dictionary<Guid, uint>();
        foreach (var item in items)
            if (kiln.TemplateOf(item.Id.Value) is { } guid) icons.TryAdd(guid, item.Id.Value);
        var source = PropCatalogue.FromTemplates(templates, () => [], FamilyOf);
        var areaTemplates = PropCatalogue.AreaTemplatesOf(templates, new HashSet<Guid>(icons.Keys), FamilyOf)
            .Select(t => t with { ItemId = icons.GetValueOrDefault(t.Id) }).ToArray();
        return new PropCatalogue(source.Search().Select(t => t with { ItemId = icons.GetValueOrDefault(t.Id) }), exclusions)
        {
            AreaTemplates = areaTemplates,
            LivingTemplates = source.LivingTemplates,
        };
    }

    private bool piecesTold;

    // With Shaper's own invisible walls and floors, which Kiln's list may not name yet. A size that didn't get into the game would be
    // refused when it is placed, so it isn't offered: that is logged, once per server start.
    private IReadOnlyList<TemplateInfo> WithPieces(IReadOnlyList<TemplateInfo> templates)
    {
        if (!InvisiblePieces.Defined) return templates;
        IReadOnlyDictionary<Guid, string> refused = new Dictionary<Guid, string>();
        try { refused = InvisiblePieces.Refused(kiln.Definitions); }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or System.Text.Json.JsonException) { /* not told: every size Kiln took */ }
        if (refused.Count > 0 && !piecesTold)
        {
            piecesTold = true;
            log?.Invoke(InvisiblePieces.Missing(refused.Count, refused.First().Value));
        }
        return InvisiblePieces.With(templates, [.. refused.Keys]);
    }

    // s8-1218: the game's family of a template (Kiln 32.18 TemplateInfo.Family; "" when unknown).
    private static string FamilyOf(TemplateInfo t) => t.Family ?? "";
    public PlacedProp? Get(EntityId entity) => kiln.BuildAvailable ? kiln.Prop(entity) : null;
    public IReadOnlyList<PlacedProp> Query(CellBox box) => kiln.BuildAvailable ? kiln.Props(box) : [];
    public IReadOnlyList<Kiln.PropGeometry> Overlaps(WorldPosition min, WorldPosition max)
    {
        if (!kiln.BuildAvailable) return [];
        try { return kiln.FindsModels ? kiln.Overlapping(min, max) : BodiesIn(min, max).Matches; }
        catch (Exception e) when (e is KilnUnavailableException or BuildException)
        {
            // A world transition can take away this optional warning after the capability check.
            return [];
        }
    }
    public EntityId? AttachedTo(EntityId entity) => Settling(entity) ? null : Attachment<EntityId?>(() => kiln.AttachedTo(entity), null);
    public bool Settling(EntityId entity) => Attachment(() => kiln.Settling(entity), false);

    private bool attachmentTold;

    // Another game build can have another component, or none. An edit works without it, but it can lose objects then: that is
    // logged, once per server start.
    private T Attachment<T>(Func<T> read, T unknown)
    {
        try { return read(); }
        catch (KilnUnavailableException) { return unknown; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or InvalidCastException or FormatException or OverflowException)
        {
            if (!attachmentTold) log?.Invoke($"Kiln Shaper can't read what objects are attached to ({e.Message}). When many are removed at once outside a base, the game can take some away that Undo doesn't bring back.");
            attachmentTold = true;
            return unknown;
        }
    }
    public int? ItemsInside(EntityId entity)
    {
        if (!kiln.ItemsAvailable) return null;
        try
        {
            // An inventory the game hasn't set up yet (a chest that just loaded) reads as empty but may hold items: that is
            // "can't check", as Kiln's own check at the removal says too.
            return kiln.Contents(entity) is { } inside ? inside.Initialized ? inside.UsedSlots : null : 0;
        }
        catch (KilnUnavailableException) { return null; }
    }
    public bool GearUpgradesAvailable => kiln.ItemsAvailable && kiln.GearOptionsAvailable;
    // Null until the game has set the inventory up. A slot's place is its place in this list, the same for every object of a kind.
    private InventoryContents? Inventory(EntityId entity)
    {
        if (!kiln.ItemsAvailable) return null;
        try { return kiln.Contents(entity) is { Initialized: true } inside ? inside : null; }
        catch (KilnUnavailableException) { return null; }
    }
    public IReadOnlyList<Core.Clipboard.StoredItem>? Contents(EntityId entity) => Inventory(entity) is not { } inside ? null :
        [.. inside.Slots.Select((s, at) => (Slot: s, At: at)).Where(x => !x.Slot.IsEmpty)
            .Select(x => new Core.Clipboard.StoredItem(x.At, x.Slot.Item.Value, x.Slot.Count, x.Slot.IsGear ? GearOf(x.Slot) : null))];
    // The level it was made at and its upgrades apart, as Kiln makes an item: together they are the original's level.
    private Core.Clipboard.StoredGear GearOf(InventorySlot slot)
    {
        GearState? gear = null;
        try { gear = kiln.GearOf(slot); }
        catch (Exception e) when (e is KilnUnavailableException or ArgumentException or InvalidOperationException) { }
        return gear is { } g ? new(g.BaseLevel, (int)g.Rarity, g.Unlocked, g.HasSocket)
            : new(slot.Level, slot.Rarity is { } rarity ? (int)rarity : -1);
    }
    private static StoredSlot Slot(InventorySlot s, int at) => new(at, s.Item.Value, s.Count, s.ItemEntity.Value, s.Level, s.Rarity is { } rarity ? (int)rarity : -1) { Instance = s.Ref, MoveMark = s.MoveMark };
    public IReadOnlyList<StoredSlot>? Slots(EntityId entity) => Inventory(entity) is not { } inside ? null :
        [.. inside.Slots.Select((s, at) => (Slot: s, At: at)).Where(x => !x.Slot.IsEmpty).Select(x => Slot(x.Slot, x.At))];
    public async Task<StoredSlot?> PutItem(EntityId entity, Core.Clipboard.StoredItem item)
    {
        if (Inventory(entity) is not { } inside || (uint)item.Slot >= inside.Slots.Count || !inside.Slots[item.Slot].IsEmpty) return null;
        Gear? gear = null;
        if (item.Gear is { } own)
        {
            ItemRarity? rarity = own.Rarity < 0 ? null : (ItemRarity)own.Rarity;
            gear = kiln.GearOptionsAvailable ? new Gear(own.Level, rarity) { Unlocked = own.Unlocked, GemSlot = own.GemSlot } : new Gear(own.Level + own.Unlocked, rarity);
        }
        try
        {
            var gave = await kiln.Give(entity, new ItemId(item.Item), item.Count, gear, inside.Slots[item.Slot].Slot);
            if (!gave.Succeeded || gave.Done <= 0) return null;
            // A successful give counts even if the slot has changed before readback. Never claim a replacement.
            var made = gave.Changes.FirstOrDefault(c => c.Slot == inside.Slots[item.Slot].Slot);
            StoredSlot? now = null;
            try { now = Slots(entity)?.FirstOrDefault(s => s.Slot == item.Slot && s.Item == item.Item && s.Count == gave.Done); }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException) { }
            if (now is not null && (item.Gear is null || now.ItemEntity == made.ItemEntity.Value &&
                (made.Ref.IsNone || made.Ref == now.Instance))) return now;
            return new StoredSlot(item.Slot, item.Item, gave.Done, made.ItemEntity.Value, Level: -1) { Instance = made.Ref };
        }
        catch (Exception e) when (e is KilnUnavailableException or ArgumentException or InvalidOperationException) { return null; }
    }
    public async Task<bool> TakeStored(EntityId entity, StoredSlot expected, bool check)
    {
        if (Inventory(entity) is not { } inside || (uint)expected.Slot >= inside.Slots.Count) return false;
        var now = inside.Slots[expected.Slot];
        if (now.IsEmpty || Slot(now, expected.Slot) != expected) return false;
        try { return (await kiln.Take(entity, now, check)).Status == ItemsStatus.Done; }
        catch (Exception e) when (e is KilnUnavailableException or ArgumentException or InvalidOperationException) { return false; }
    }
    public async Task<bool> Transfer(EntityId from, EntityId to, StoredSlot slot)
    {
        if (!Kiln.Items.CheckedMovesAvailable || Inventory(from) is not { } source || Inventory(to) is not { } target ||
            (uint)slot.Slot >= source.Slots.Count || slot.Slot >= target.Slots.Count) return false;
        var before = source.Slots[slot.Slot];
        var after = target.Slots[slot.Slot];
        if (!after.IsEmpty || Slot(before, slot.Slot) != slot) return false;
        try { return (await Kiln.Items.MoveChecked(from, before, to, before.Count, after)).Status == ItemsStatus.Done; }
        catch (Exception e) when (e is KilnUnavailableException or ArgumentException or InvalidOperationException) { return false; }
    }
    public void SitePlaced(EntityId entity) => history.Placed(entity, Get(entity), new BuildOptions { Journal = true });
    public bool LootChestsAvailable => kiln.LootChestsAvailable;
    public bool NetworkHoldsAvailable => kiln.HoldsAvailable;
    // prop-hands: MoveInPlaceAvailable/MoveInPlace keep their "not yet" defaults. When a Kiln ships Build.SetPropTransform
    // and Shaper builds against it, they call it here (with ObjectOptions, like Place and Remove).
    public string NameOf(PlacedProp prop)
    {
        try { return prop.DisplayName; }
        catch (KilnUnavailableException) { return Catalogue.ResolveObject(prop.Template)?.DisplayName ?? prop.TemplateName; }
    }

    // By kind, read when it is first asked for: a server has thousands of kinds, a base a few hundred.
    private readonly Dictionary<Guid, PropBody?> shapes = [];

    public PropBody? BodyOf(Guid template)
    {
        // Shaper's own pieces by their size: the game data of a copy may still show the box it was copied from.
        if (InvisiblePieces.Find(template) is { } piece) return InvisiblePieces.Body(piece);
        if (shapes.TryGetValue(template, out var known) || !kiln.DataReady) return known;
        try { known = PropBody.Read(kiln.Shapes(template)); }
        catch (KilnUnavailableException) { return null; }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or NotSupportedException or ArgumentException or FormatException or System.Text.Json.JsonException) { /* no body */ }
        return shapes[template] = known;
    }
    public bool ScaleAvailable => kiln.ScaleAvailable;
    public PropIdentityState IdentityState(EntityId entity)
    {
        var state = PropIdentityState.None;
        if (kiln.LootChestsAvailable && kiln.HasLootPolicy(entity)) state |= PropIdentityState.LootChest;
        if (kiln.HasAltarClass(entity)) state |= PropIdentityState.AltarClass;
        if (kiln.HoldsAvailable && kiln.IsHeld(entity)) state |= PropIdentityState.NetworkHold;
        return state;
    }
    public bool IsWorldsOwn(EntityId entity) => kiln.IsWorldsOwn(entity);
    public IReadOnlyList<LooseObject> LooseItems(CellBox box)
    {
        try { return kiln.LooseItems(box); }
        // Only a sentence of the answer hangs on it: a game build Kiln can't search doesn't stop the copy.
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException) { return []; }
    }
    public LooseItem? Pickup(EntityId entity) => LooseObjects.Read(entity);
    public Task<EntityId> PutPickup(LooseItem item, WorldPosition at, Quaternion turn) => LooseObjects.SpawnAt(item, at, turn);
    public bool TakePickup(EntityId entity) => Spawn.Available && Capabilities.Is("spawn.destroy") && Spawn.Destroy(entity);
    public PropActionResult MayChange(EntityId player, WorldPosition position, bool removal)
    {
        if (!kiln.GameplayAvailable) return PropActionResult.Refused(Core.Texts.TextRef.Of("props.refusals.protection_unavailable"));
        var zone = removal ? kiln.Denied(player, position, GameplayActions.Build | GameplayActions.Break) : kiln.PlacingDenied(player, position);
        return zone is null ? PropActionResult.Done()
            : PropActionResult.Refused(string.IsNullOrWhiteSpace(zone.Name) ? Core.Texts.TextRef.Of("props.refusals.area_protected")
                : Core.Texts.TextRef.Of("props.refusals.zone_protected", zone.Name));
    }
    public EntityId Place(PropTemplate template, WorldPosition position, Quaternion rotation, uint usedItem, BuildOptions options, float? scale = null)
    {
        if (!kiln.BuildAvailable || !ZonesAllow(options, position, false)) return EntityId.None;
        var placed = kiln.Place(template.Id, position, rotation, usedItem, ObjectOptions(options, scale));
        if (!placed.IsNone && options.Journal)
        {
            bool followed = usedItem is not (0 or uint.MaxValue) || PastedChestLoot.Applies(template.Name, false);
            history.Placed(placed, followed ? kiln.Prop(placed) : null, options);
        }
        return placed;
    }
    public Task<bool> SuppressRandomLoot(EntityId entity) => PastedChestLoot.Suppress(entity);
    public bool LootWaiting(PlacedProp prop) =>
        PastedChestLoot.Applies(prop.TemplateName, false) && kiln.RollsLoot(prop.Entity) && !history.Rolled(prop);
    public void Moved(PlacedProp before, PlacedProp copy) => history.Moved(before, copy);
    public void HandOver(PlacedProp prop) => history.HandOver(prop);
    public bool Remove(EntityId entity, BuildOptions options) => TryRemove(entity, options, keepFilled: false) == PropRemoval.Removed;
    public PropRemoval TryRemove(EntityId entity, BuildOptions options, bool keepFilled)
    {
        if (!kiln.BuildAvailable || kiln.Prop(entity) is not { } prop || !ZonesAllow(options, prop.Position, true)) return PropRemoval.Failed;
        bool rolled = options.Journal && history.Rolled(prop);
        var did = kiln.Remove(entity, ObjectOptions(options, keepFilled: keepFilled)) switch
        {
            PropRemoveRefusal.None => PropRemoval.Removed,
            PropRemoveRefusal.HoldsItems => PropRemoval.HoldsItems,
            PropRemoveRefusal.ItemsUnreadable => PropRemoval.ItemsUnreadable,
            _ => PropRemoval.Failed,
        };
        if (did == PropRemoval.Removed && options.Journal) history.Removed(prop, rolled, options);
        return did;
    }
    // Objects go by the same switch as cells (KilnBuildWorld.Flags): zones count, except for an admin who includes protected
    // objects. With Kiln.Gameplay off the switch is off too; the tools have refused everyone else by then (MayChange).
    private bool ZonesAllow(BuildOptions options, WorldPosition position, bool removal) =>
        !options.Flags.HasFlag(BuildFlags.RespectZones) || MayChange(options.Actor, position, removal).Ok;
    // keepFilled (s8-1218, Kiln 32.18's KeepFilledContainers) is for TryRemove only.
    private static BuildOptions ObjectOptions(BuildOptions options, float? scale = null, bool keepFilled = false) => new()
    {
        Actor = options.Actor, Flags = options.Flags, Journal = options.Journal,
        LoadTimeout = options.LoadTimeout, Label = options.Label, Transaction = options.Transaction,
        Scale = scale, KeepFilledContainers = keepFilled,
    };
}
