using System.Globalization;
using System.Reflection;
using ExitGames.Client.Photon;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed class StockCrewLoadouts(PrivateRoom expected, Guid local, IReadOnlyDictionary<Guid, Guid> crews,
    IReadOnlyDictionary<Guid, Guid> owners, SavedGear[]? originalGear, IReadOnlyDictionary<Guid, string> nativeMembers,
    MemberHealth initialHealth)
{
    public const byte EventCode = 174;
    private static readonly FieldInfo SteamId = Field<PlayerAvatar>("steamID");
    private static readonly FieldInfo AvatarHealth = Field<PlayerAvatar>("playerHealth");
    private static readonly FieldInfo CurrentHealth = Field<PlayerHealth>("health");
    private static readonly FieldInfo MaxHealth = Field<PlayerHealth>("maxHealth");
    private static readonly FieldInfo HealthReady = Field<PlayerHealth>("healthSet");
    private static readonly FieldInfo Dead = Field<PlayerAvatar>("deadSet");
    private static readonly FieldInfo Instance = Field<ItemAttributes>("instanceName");
    private static readonly FieldInfo BatteryLife = Field<ItemBattery>("batteryLife");
    private static readonly FieldInfo Equipped = Field<ItemEquippable>("isEquipped");
    private static readonly FieldInfo Equipping = Field<ItemEquippable>("isEquipping");
    private static readonly FieldInfo Unequipping = Field<ItemEquippable>("isUnequipping");
    private static readonly FieldInfo ForcedDrop = Field<ItemEquippable>("isForceUnequipping");
    private static readonly FieldInfo EquippedView = Field<ItemEquippable>("ownerPlayerId");
    private static readonly FieldInfo SlotIndex = Field<ItemEquippable>("inventorySpotIndex");
    private static readonly FieldInfo Grabbers = Field<PhysGrabObject>("playerGrabbing");
    private static readonly FieldInfo GrabberAvatar = Field<PhysGrabber>("playerAvatar");
    private static readonly FieldInfo Catalogue = Field<StatsManager>("itemDictionary");
    private static readonly FieldInfo TakenNames = Field<StatsManager>("takenItemNames");
    private static readonly MethodInfo Drop = AccessTools.DeclaredMethod(typeof(ItemEquippable), "ForceUnequip");
    private static readonly MethodInfo Release = AccessTools.DeclaredMethod(typeof(PhysGrabber), "ReleaseObject");
    private static readonly MethodInfo Destroy = AccessTools.DeclaredMethod(typeof(PhysGrabObject), "DestroyPhysGrabObject");
    private static readonly MethodInfo EmptyBox = AccessTools.DeclaredMethod(typeof(ItemValuableBox), "TriggerExtracting");
    private static readonly FieldInfo ActiveAbsorptions = Field<ItemValuableBox>("activeAbsorptions");

    private readonly Dictionary<Guid, IReadOnlyList<SavedGear>> manifests = new();
    private readonly Dictionary<string, BoundGear> items = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> retired = new();
    private readonly Dictionary<Guid, CrewLoadoutPacket> outcomes = new();
    private readonly HashSet<Guid> accepted = new();
    private readonly HashSet<Guid> sentChanges = new();
    private readonly HashSet<Guid> sentDigests = new();
    private readonly HashSet<BoundGear> emptying = new();
    private IReadOnlyDictionary<Guid, PlayerAvatar>? avatars;
    private IReadOnlyDictionary<Guid, StockTruckSeal>? trucks;
    private Room? room;
    internal void RebindRoom(Room rebound) => room = rebound;
    private Scene scene;
    private bool installed;

    public IReadOnlyDictionary<Guid, string> NativeMembers => nativeMembers;
    public string? LayoutDigest { get; private set; }

    private sealed class BoundGear(string name, Guid crew, SavedGear gear, int type)
    {
        public string Name { get; } = name;
        public int Type { get; } = type;
        public GearCustody Custody { get; } = new(crew, gear);
        public ItemAttributes? Attributes { get; set; }
        public PhysGrabObject? Physical { get; set; }
        public int ViewId { get; set; }
        public Guid Pocket { get; set; }
        public int Slot { get; set; } = -1;
    }

    public static bool ReadOrigin(IReadOnlyDictionary<Guid, Player> actors, Guid local,
        out Dictionary<Guid, string> identities, out MemberHealth health)
    {
        identities = new Dictionary<Guid, string>();
        health = default;
        if (!GameDirector.instance)
            return false;
        foreach (var (member, actor) in actors)
        {
            var matches = GameDirector.instance.PlayerList.Where(avatar => avatar &&
                avatar.GetComponent<PhotonView>()?.Owner?.ActorNumber == actor.ActorNumber).ToArray();
            if (matches.Length != 1 || SteamId.GetValue(matches[0]) is not string key || string.IsNullOrWhiteSpace(key) ||
                identities.ContainsValue(key))
                return false;
            identities.Add(member, key);
            if (member == local)
                health = ReadHealth(member, matches[0]);
        }
        return health.Valid;
    }

    public void Receive(Guid sender, Guid master, CrewLoadoutPacket packet)
    {
        if (packet.Manifest is { } gear)
        {
            if (!installed && owners.TryGetValue(packet.Crew, out var owner) && sender == owner)
                manifests.TryAdd(packet.Crew, gear);
        }
        else if (sender == master && avatars is not null && owners.ContainsKey(packet.Crew) &&
            !retired.Contains(packet.Crew) && outcomes.Count < owners.Count &&
            (packet.Crew == crews[local] ? packet.Changes is { } changes && MatchesRoster(changes) : packet.Changes is null))
        {
            outcomes.TryAdd(packet.Attempt, packet);
        }
    }

    public bool Prepare(Room closedRoom, Guid master)
    {
        if (installed)
            return ReferenceEquals(closedRoom, room);
        if (owners[crews[local]] == local && !manifests.ContainsKey(crews[local]))
        {
            if (originalGear is null)
                return false;
            var packet = new CrewLoadoutPacket(expected, crews[local], originalGear);
            if (!Send(packet))
                return false;
            Receive(local, master, packet);
        }
        if (manifests.Count != owners.Count || NativeOriginSaves.LiveDictionaries() is not { } stats ||
            Catalogue.GetValue(StatsManager.instance) is not Dictionary<string, Item> catalogue ||
            TakenNames.GetValue(StatsManager.instance) is not List<string> takenNames)
            return false;

        var types = catalogue.Keys.Select((asset, index) => (asset, index)).ToDictionary(row => row.asset, row => row.index, StringComparer.Ordinal);
        var all = manifests.OrderBy(pair => pair.Key).SelectMany(pair => pair.Value.Select(gear => (Crew: pair.Key, Gear: gear))).ToArray();
        if (all.Any(row => !types.ContainsKey(row.Gear.Asset)))
            return false;

        var equipment = stats[NativeLoadoutDictionaries.Items];
        var batteries = stats[NativeLoadoutDictionaries.Batteries];
        var purchases = stats[NativeLoadoutDictionaries.Purchased];
        equipment.Clear();
        batteries.Clear();
        purchases.Clear();
        takenNames.Clear();
        for (var slot = 0; slot < 3; slot++)
            stats[NativeLoadoutDictionaries.InventorySlot(slot)].Clear();
        for (var i = 0; i < all.Length; i++)
        {
            var (crew, native) = all[i];
            var temporary = string.Concat(native.Asset, "/", (i + 1).ToString(CultureInfo.InvariantCulture));
            var item = new BoundGear(temporary, crew, native, types[native.Asset]);
            items.Add(temporary, item);
            equipment.Add(temporary, item.Type);
            if (native.Charge >= 0)
                batteries.Add(temporary, native.Charge);
            purchases[native.Asset] = purchases.GetValueOrDefault(native.Asset) + 1;
        }
        stats[NativeLoadoutDictionaries.Health][nativeMembers[local]] = initialHealth.Health;
        installed = true;
        room = closedRoom;
        scene = SceneManager.GetActiveScene();
        return true;
    }

    public bool Bind(Guid primary, IReadOnlyDictionary<Guid, PlayerAvatar> players, IReadOnlyDictionary<Guid, StockTruckSeal> seals)
    {
        if (!InRoom)
            return false;
        if (LayoutDigest is not null)
            return true;
        var found = UnityEngine.Object.FindObjectsByType<ItemAttributes>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Where(item => item.gameObject.scene == scene && Instance.GetValue(item) is string name && items.ContainsKey(name))
            .GroupBy(item => (string)Instance.GetValue(item)).ToDictionary(group => group.Key, group => group.ToArray());
        if (found.Count != items.Count || found.Values.Any(group => group.Length != 1))
            return false;
        foreach (var item in items.Values)
        {
            var attributes = found[item.Name][0];
            if (!attributes.TryGetComponent<PhotonView>(out var view) || !view.IsRoomView || view.ViewID <= 0 ||
                !ReferenceEquals(PhotonView.Find(view.ViewID), view) || !attributes.TryGetComponent<PhysGrabObject>(out var physical))
                return false;
            item.Attributes = attributes;
            item.Physical = physical;
            item.ViewId = view.ViewID;
        }
        var awaitingPlacement = false;
        foreach (var group in items.Values.Where(item => item.Custody.Crew != primary).GroupBy(item => item.Custody.Crew))
        {
            var truck = seals[group.Key];
            var index = 0;
            foreach (var item in group)
            {
                var physical = item.Physical!;
                if (!truck.Contains(physical.transform.position))
                {
                    awaitingPlacement = true;
                    if (PhotonNetwork.IsMasterClient)
                        truck.TryRelocateCargo(physical, index);
                }
                index++;
            }
        }
        if (awaitingPlacement)
            return false;

        avatars = players;
        trucks = seals;
        BindCartControls(players);
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        foreach (var item in items.Values)
        {
            writer.Write(item.Custody.Crew.ToByteArray());
            writer.Write(item.Custody.Original.Key);
            writer.Write(item.Custody.Original.Charge);
            writer.Write(item.ViewId);
        }
        writer.Flush();
        bytes.Position = 0;
        LayoutDigest = RunSaveStamp.Digest(bytes);
        return true;
    }

    private void BindCartControls(IReadOnlyDictionary<Guid, PlayerAvatar> players)
    {
        foreach (var group in items.Values.GroupBy(item => item.Custody.Crew))
        {
            var crew = players.Where(pair => crews[pair.Key] == group.Key).Select(pair => pair.Value).ToHashSet();
            foreach (var item in group)
                if (item.Attributes!.TryGetComponent<PhysGrabCart>(out var cart))
                    CrewCartControl.Bind(cart, crew, group.Key != crews[local], () => InRoom);
        }
    }

    public void Observe()
    {
        if (!InRoom || avatars is null)
            return;
        foreach (var item in items.Values.Where(item => !retired.Contains(item.Custody.Crew)))
        {
            if (!item.Physical || !item.Attributes)
            {
                if (item.ViewId > 0 && !PhotonView.Find(item.ViewId))
                    item.Custody.Destroy();
                continue;
            }
            var holders = Holders(item);
            var holder = holders.Select(member => crews[member]).Distinct().ToArray();
            var charge = item.Attributes!.TryGetComponent<ItemBattery>(out var battery) && BatteryLife.GetValue(battery) is float value &&
                !float.IsNaN(value) ? Mathf.FloorToInt(Mathf.Clamp(value, 0, 100)) : -1;
            if (holder.Length <= 1)
                item.Custody.Observe(holder.FirstOrDefault(), charge);
        }
    }

    public CrewLoadoutPacket? Settle(Departure departure, Guid crew, Guid master)
    {
        if (!InRoom || avatars is null || !crews.TryGetValue(master, out _) ||
            departure.Key.Encounter != expected.Encounter || retired.Contains(crew))
            return null;
        var members = departure.TravelRoster.ToArray();
        if (members.Any(member => !avatars.ContainsKey(member) || crews[member] != crew))
            return null;
        if (!outcomes.TryGetValue(departure.Key.Attempt, out var report))
        {
            if (master != local)
                return null;
            var health = members.Select(member => ReadHealth(member, avatars[member])).ToArray();
            var gear = items.Values.Where(item => item.Custody.Crew == crew).ToArray();
            if (gear.Any(item => Transitioning(item)))
                return null;
            var changes = new CrewLoadoutChanges(crew, health, gear.Select(item =>
                item.Pocket != Guid.Empty && crews[item.Pocket] == crew
                    ? item.Custody.Result(item.Pocket, item.Slot) : item.Custody.Result()));
            if (!changes.Valid)
                return null;
            report = new CrewLoadoutPacket(expected, departure.Key.Attempt, departure.Epoch, changes);
            outcomes.Add(departure.Key.Attempt, report);
        }
        if (report.Epoch != departure.Epoch || report.Crew != crew)
            return null;
        if (master == local && !PublishSettlement(report, members))
            return null;
        if (crews[local] != crew)
            return report;
        if (report.Changes is not { } settled || !members.SequenceEqual(settled.Health.Select(entry => entry.Member)) ||
            !MatchesRoster(settled))
            return null;
        if (!accepted.Contains(report.Attempt))
        {
            if (settled.Health.Any(entry => ReadHealth(entry.Member, avatars[entry.Member]) != entry) ||
                settled.Gear.Any(result => result.Lost && items.Values.Single(item => item.Custody.Crew == crew &&
                    item.Custody.Original.Key == result.Key).Physical))
                return null;
            accepted.Add(report.Attempt);
        }
        return report;
    }

    private bool PublishSettlement(CrewLoadoutPacket report, Guid[] members)
    {
        if (report.Changes is null || PhotonNetwork.LocalPlayer is not { } sender)
            return false;
        var departing = members.Select(member => avatars![member].GetComponent<PhotonView>()?.Owner?.ActorNumber ?? 0).ToHashSet();
        if (departing.Contains(0) || departing.Count != members.Length ||
            departing.Any(actor => !room!.Players.TryGetValue(actor, out var player) || player.IsInactive))
            return false;
        if (!sentChanges.Contains(report.Attempt))
        {
            if (!Send(report, departing.Where(actor => actor != sender.ActorNumber).ToArray()))
                return false;
            sentChanges.Add(report.Attempt);
        }
        if (!sentDigests.Contains(report.Attempt))
        {
            var seal = new CrewLoadoutPacket(expected, report.Attempt, report.Epoch, report.Crew, report.Digest);
            var staying = room!.Players.Values.Where(player => !player.IsInactive && !player.IsLocal && !departing.Contains(player.ActorNumber));
            if (!Send(seal, staying.Select(player => player.ActorNumber).ToArray()))
                return false;
            sentDigests.Add(report.Attempt);
        }
        return true;
    }

    public bool SeparateGear(Guid crew, Guid attempt)
    {
        if (!InRoom || !PhotonNetwork.IsMasterClient || avatars is null || trucks is null || !outcomes.TryGetValue(attempt, out var report) ||
            report.Crew != crew || !trucks.TryGetValue(crew, out var departing))
            return false;
        if (retired.Contains(crew) || retired.Count + 1 == owners.Count)
            return true;

        var complete = true;
        var dockSlot = 0;
        foreach (var item in items.Values)
        {
            if (!item.Physical || !item.Attributes)
                continue;

            var physical = item.Physical!;
            var holders = Holders(item);
            var inside = departing.Contains(physical.transform.position);
            var heldBySurvivor = holders.Any(holder => crews[holder] != crew);
            var action = DepartureGear.Resolve(item.Custody.Crew == crew, inside,
                holders.Any(holder => crews[holder] == crew), heldBySurvivor);
            if (heldBySurvivor)
                emptying.Remove(item);
            if (action == DepartureGearAction.Keep && !emptying.Contains(item))
                continue;

            complete = false;
            if (Transitioning(item))
                continue;

            if (action == DepartureGearAction.Take || emptying.Contains(item))
            {
                if (physical.TryGetComponent<ItemValuableBox>(out var box) &&
                    (box.CurrentValue > 0 || box.ExtractionValue > 0 || ActiveAbsorptions.GetValue(box) is System.Collections.IList { Count: > 0 }))
                {
                    if (holders.Length > 0)
                    {
                        if (ReleaseToWorld(item, departing, inside, dockSlot++))
                            emptying.Add(item);
                    }
                    else if (inside)
                    {
                        if (departing.TryRelocateToDock(physical, dockSlot++))
                            emptying.Add(item);
                    }
                    else if (!inside && box.CurrentValue > 0 && box.ExtractionValue == 0 &&
                        ActiveAbsorptions.GetValue(box) is System.Collections.IList { Count: 0 })
                        EmptyBox.Invoke(box, null);
                }
                else
                    Destroy.Invoke(physical, null);
                continue;
            }

            if (holders.Length > 0)
                ReleaseToWorld(item, departing, inside, dockSlot++);
            else if (inside)
                departing.TryRelocateToDock(physical, dockSlot++);
        }
        return complete;
    }

    public bool ConfirmSeparation(CrewSettlement settlement)
    {
        if (!InRoom || !outcomes.TryGetValue(settlement.Attempt, out var report) || report.Crew != settlement.Crew ||
            report.Epoch != settlement.Epoch || report.Digest != settlement.LoadoutDigest)
            return false;
        retired.Add(settlement.Crew);
        return true;
    }

    public void RetireCrew(Guid crew) => retired.Add(crew);

    private bool ReleaseToWorld(BoundGear item, StockTruckSeal departing, bool inside, int dockSlot)
    {
        if (item.Pocket != Guid.Empty && item.Attributes!.TryGetComponent<ItemEquippable>(out var equipped))
        {
            var carrier = avatars![item.Pocket];
            var view = carrier.GetComponent<PhotonView>();
            var position = carrier.transform.position;
            if (!view || (inside && !departing.TryDock(dockSlot, out position)))
                return false;
            Drop.Invoke(equipped, [position + Vector3.up * 0.5f, view.ViewID]);
            return true;
        }
        if (Grabbers.GetValue(item.Physical!) is not List<PhysGrabber> { Count: > 0 } grabbers)
            return false;
        foreach (var grabber in grabbers.Where(grabber => grabber).ToArray())
            Release.Invoke(grabber, [item.ViewId, 0.5f]);
        return true;
    }

    private bool MatchesRoster(CrewLoadoutChanges changes) =>
        changes.Health.Select(entry => entry.Member).ToHashSet().SetEquals(crews.Where(pair => pair.Value == changes.Crew).Select(pair => pair.Key)) &&
        changes.Gear.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal)
            .SetEquals(items.Values.Where(item => item.Custody.Crew == changes.Crew).Select(item => item.Custody.Original.Key));

    private Guid[] Holders(BoundGear item)
    {
        item.Pocket = Guid.Empty;
        item.Slot = -1;
        if (item.Attributes!.TryGetComponent<ItemEquippable>(out var equipped) && Equipped.GetValue(equipped) is true &&
            EquippedView.GetValue(equipped) is int view && SlotIndex.GetValue(equipped) is int slot && slot is >= 0 and <= 2)
        {
            item.Pocket = avatars!.FirstOrDefault(pair => pair.Value && pair.Value.GetComponent<PhotonView>()?.ViewID == view).Key;
            if (item.Pocket != Guid.Empty)
            {
                item.Slot = slot;
                return [item.Pocket];
            }
        }
        return Grabbers.GetValue(item.Physical!) is List<PhysGrabber> grabbers
            ? avatars!.Where(pair => pair.Value && grabbers.Any(grabber => grabber && ReferenceEquals(GrabberAvatar.GetValue(grabber), pair.Value)))
                .Select(pair => pair.Key).ToArray()
            : [];
    }

    private static bool Transitioning(BoundGear item) =>
        item.Attributes && item.Attributes!.TryGetComponent<ItemEquippable>(out var equipped) &&
        (Equipping.GetValue(equipped) is true || Unequipping.GetValue(equipped) is true || ForcedDrop.GetValue(equipped) is true);

    private bool InRoom => installed && ReferenceEquals(PhotonNetwork.CurrentRoom, room) && room is { IsOpen: false, IsVisible: false } &&
        scene == SceneManager.GetActiveScene();

    private static bool Send(CrewLoadoutPacket packet, int[]? actors = null) =>
        actors is { Length: 0 } || (packet.Encode() is { Length: > 0 } bytes &&
            PhotonNetwork.RaiseEvent(EventCode, bytes,
                new RaiseEventOptions { Receivers = ReceiverGroup.Others, TargetActors = actors, CachingOption = EventCaching.DoNotCache },
                new SendOptions { Reliability = true, Encrypt = true }));

    private static MemberHealth ReadHealth(Guid member, PlayerAvatar avatar) =>
        avatar && AvatarHealth.GetValue(avatar) is PlayerHealth health && health && HealthReady.GetValue(health) is true &&
        MaxHealth.GetValue(health) is int maximum && CurrentHealth.GetValue(health) is int hp
            ? new MemberHealth(member, Dead.GetValue(avatar) is true ? 0 : hp, maximum) : default;

    private static FieldInfo Field<T>(string name) => AccessTools.DeclaredField(typeof(T), name);
}
