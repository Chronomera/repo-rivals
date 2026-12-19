using System.Reflection;
using System.Security.Cryptography;
using HarmonyLib;
using Photon.Pun;
using Rivals.Rules;
using UnityEngine;

namespace Rivals.Plugin;

internal sealed class StockStowawayEvidence
{
    private delegate bool ReadCapsule(RoomVolumeCheck check, out Vector3 a, out Vector3 b, out float radius);
    private static readonly ReadCapsule Capsule = (ReadCapsule)GameMethods.Resolve(ProbeTargets.StockCapsule).CreateDelegate(typeof(ReadCapsule));
    private static readonly FieldInfo Volume = Field<PlayerAvatar>("RoomVolumeCheck");
    private static readonly FieldInfo VolumePlayer = Field<RoomVolumeCheck>("player");
    private static readonly FieldInfo Dead = Field<PlayerAvatar>("deadSet");
    private static readonly FieldInfo Disabled = Field<PlayerAvatar>("isDisabled");
    private static readonly FieldInfo DeathTimer = Field<PlayerAvatar>("deadTimer");
    private static readonly FieldInfo Health = Field<PlayerAvatar>("playerHealth");
    private static readonly FieldInfo Head = Field<PlayerAvatar>("playerDeathHead");
    private static readonly FieldInfo HeadPlayer = Field<PlayerDeathHead>("playerAvatar");
    private static readonly FieldInfo HeadTriggered = Field<PlayerDeathHead>("triggered");
    private static readonly FieldInfo HeadTimer = Field<PlayerDeathHead>("triggeredTimer");
    private static readonly FieldInfo HeadGrab = Field<PlayerDeathHead>("physGrabObject");
    private static readonly FieldInfo Grabber = Field<PlayerAvatar>("physGrabber");
    private static readonly FieldInfo Held = Field<PhysGrabber>("grabbedPhysGrabObject");
    private static readonly FieldInfo Grabbers = Field<PhysGrabObject>("playerGrabbing");
    private static readonly FieldInfo GrabDisableTimer = Field<PhysGrabObject>("grabDisableTimer");
    private static readonly FieldInfo IsPlayerBody = Field<PhysGrabObject>("isPlayer");
    private static readonly FieldInfo ItemOwner = Field<ItemEquippable>("ownerPlayerId");
    private static readonly FieldInfo Equipped = Field<ItemEquippable>("isEquipped");
    private static readonly FieldInfo Equipping = Field<ItemEquippable>("isEquipping");
    private static readonly FieldInfo Unequipping = Field<ItemEquippable>("isUnequipping");
    private static readonly FieldInfo ForceUnequipping = Field<ItemEquippable>("isForceUnequipping");
    private static readonly FieldInfo ItemGrab = Field<ItemEquippable>("physGrabObject");
    private static readonly FieldInfo InventoryAvatar = Field<Inventory>("playerAvatar");
    private static readonly FieldInfo IsLocal = Field<PlayerAvatar>("isLocal");
    private static readonly FieldInfo IsTumbling = Field<PlayerAvatar>("isTumbling");
    private static readonly FieldInfo Tumble = Field<PlayerAvatar>("tumble");
    private static readonly FieldInfo TumbleColliders = Field<PlayerTumble>("colliders");
    private static readonly FieldInfo AvatarCollision = Field<PlayerAvatar>("playerAvatarCollision");
    private static readonly FieldInfo RemoteCollider = Field<PlayerAvatarCollision>("Collider");
    private static readonly FieldInfo LocalCollider = Field<PlayerController>("col");
    private static readonly MethodInfo DeathEntry = GameMethods.Resolve(ProbeTargets.StockDeathEntry);

    private readonly StockTruckSeal seal;
    private readonly Guid encounter;
    private readonly Dictionary<Guid, NativeLife> lives;
    private readonly Dictionary<Life, HeldObjects> tracked = new();
    private readonly HashSet<Life> dispatched = new();
    private readonly HashSet<Life> expedited = new();

    public StockStowawayEvidence(StockTruckSeal seal, Guid encounter, IReadOnlyDictionary<Guid, PlayerAvatar> avatars)
    {
        this.seal = seal;
        this.encounter = encounter;
        lives = avatars.ToDictionary(pair => pair.Key, pair => new NativeLife(pair.Value));
        foreach (var life in lives.Values.Where(life => IsDead(life.Avatar) && Disabled.GetValue(life.Avatar) is true))
            life.Finished = life.Revision;
    }

    public Body[]? Bodies()
    {
        var result = new List<Body>(lives.Count);
        foreach (var (member, life) in lives)
        {
            if (!ValidAvatar(life.Avatar))
                return null;
            if (IsDead(life.Avatar))
            {
                result.Add(new Body(new Life(member, life.Revision), LifeState.Dead, 0, 0, 0));
                continue;
            }

            if (!TryBodyCenter(life.Avatar, out var point))
                return null;
            var position = seal.InTruck(point);
            result.Add(new Body(new Life(member, life.Revision), LifeState.Alive, position.x, position.y, position.z));
        }
        return result.ToArray();
    }

    public bool LocalEntryBlocked(Guid local) => lives.TryGetValue(local, out var life) && ValidAvatar(life.Avatar) &&
        TryLocalOwner(life.Avatar) && (IsDead(life.Avatar) || seal.BlocksLayer(BodyCollider(life.Avatar)));

    public StowawayObjects? Capture(Life life)
    {
        if (!Resolve(life, out var native) || !Snapshot(native, includeLocalInventory: false, out var head, out var drops))
            return null;
        var snapshot = new StowawayObjects(life, View(native.Avatar), View(head), drops.Keys);
        if (!snapshot.Valid)
            return null;
        tracked[life] = new HeldObjects(native.Avatar, head, drops);
        return snapshot;
    }

    public bool VerifyOwnerInventory(StowawayObjects expected)
    {
        if (!Resolve(expected.Life, out var native) || !TryLocalOwner(native.Avatar) || View(native.Avatar) != expected.Avatar ||
            !Snapshot(native, includeLocalInventory: true, out var head, out var drops) ||
            View(head) != expected.Head || !expected.Drops.ToHashSet().SetEquals(drops.Keys))
            return false;

        tracked[expected.Life] = new HeldObjects(native.Avatar, head, drops);
        return true;
    }

    public bool DispatchOwnerDeath(StowawayObjects expected)
    {
        if (!Resolve(expected.Life, out var life) || !TryLocalOwner(life.Avatar) || View(life.Avatar) != expected.Avatar ||
            !tracked.ContainsKey(expected.Life) || (!IsDead(life.Avatar) && !VerifyOwnerInventory(expected)) || !dispatched.Add(expected.Life))
            return false;

        expedited.Add(expected.Life);
        if (!IsDead(life.Avatar))
            DeathEntry.Invoke(life.Avatar, [-1]); // Native victim-owner death and replication path.
        return true;
    }

    public void DeathStarted(PlayerAvatar avatar)
    {
        if (FindLife(avatar) is { } life && expedited.Contains(life) && IsDead(avatar) && Disabled.GetValue(avatar) is false)
            DeathTimer.SetValue(avatar, 0f);
    }

    public Guid? CapturedMember(PlayerAvatar avatar) => FindLife(avatar) is { } life && tracked.ContainsKey(life) ? life.Member : null;
    public bool DuplicateCapturedDeath(PlayerAvatar avatar) => CapturedMember(avatar) is not null && IsDead(avatar);

    public bool DeathFinished(PlayerAvatar avatar)
    {
        if (FindLife(avatar) is not { } life || Disabled.GetValue(avatar) is not true || Dead.GetValue(avatar) is not true ||
            lives[life.Member].Finished == life.Revision)
            return false;
        lives[life.Member].Finished = life.Revision;
        return dispatched.Contains(life);
    }

    public void Revived(PlayerAvatar avatar)
    {
        if (FindLife(avatar) is { } life && lives[life.Member].Finished == life.Revision && !IsDead(avatar) && avatar.gameObject.activeSelf)
            lives[life.Member].Revision++;
    }

    public bool BlockDamageOrBeam(PlayerAvatar avatar) => FindLife(avatar) is not null &&
        TryBodyCenter(avatar, out var point) && seal.Contains(point);

    public bool BlockDamageOrBeam(PlayerHealth health) => lives.Values.Any(life =>
        ReferenceEquals(Health.GetValue(life.Avatar), health) && BlockDamageOrBeam(life.Avatar));

    public bool BlockRevive(PlayerAvatar avatar, bool keepCustody) => FindLife(avatar) is { } life && tracked.ContainsKey(life) &&
        (keepCustody || Head.GetValue(avatar) is not PlayerDeathHead head || !head || seal.Contains(head.transform.position));

    public bool BlockRevive(PlayerDeathHead head, bool keepCustody) =>
        HeadPlayer.GetValue(head) is PlayerAvatar avatar && BlockRevive(avatar, keepCustody);

    public bool TrackFromLatch(StowawayObjects expected)
    {
        if (tracked.TryGetValue(expected.Life, out var prior))
            return View(prior.Avatar) == expected.Avatar && View(prior.Head) == expected.Head &&
                expected.Drops.ToHashSet().SetEquals(prior.Drops.Keys);
        if (!Resolve(expected.Life, out var life) || View(life.Avatar) != expected.Avatar ||
            Head.GetValue(life.Avatar) is not PlayerDeathHead head || View(head) != expected.Head ||
            !ReferenceEquals(HeadPlayer.GetValue(head), life.Avatar))
            return false;

        var drops = new Dictionary<int, PhysGrabObject>();
        foreach (var id in expected.Drops)
        {
            var view = PhotonView.Find(id);
            if (!view || !view.TryGetComponent<PhysGrabObject>(out var item) || item.gameObject.scene != seal.Door.gameObject.scene ||
                IsPlayerBody.GetValue(item) is true)
                return false;
            drops.Add(id, item);
        }
        tracked.Add(expected.Life, new HeldObjects(life.Avatar, head, drops));
        expedited.Add(expected.Life);
        return true;
    }

    public StowawayObservation? Observe(StowawayObjects expected, bool relocate)
    {
        if (!tracked.TryGetValue(expected.Life, out var objects) || !Resolve(expected.Life, out var native) ||
            native.Finished != expected.Life.Revision || !ReferenceEquals(native.Avatar, objects.Avatar) ||
            Disabled.GetValue(native.Avatar) is not true || Dead.GetValue(native.Avatar) is not true || native.Avatar.gameObject.activeSelf ||
            !ReferenceEquals(Head.GetValue(native.Avatar), objects.Head) || !objects.Head || View(objects.Head) != expected.Head ||
            HeadTriggered.GetValue(objects.Head) is not true || HeadTimer.GetValue(objects.Head) is not float timer || timer > 0 ||
            HeadGrab.GetValue(objects.Head) is not PhysGrabObject head || !head)
            return null;

        var headRecovered = Accessible(objects, expected.Head, head, relocate, 0);
        var confirmed = new List<int>();
        foreach (var (id, cargo) in objects.Drops)
        {
            if (!cargo || View(cargo) != id || !cargo.gameObject.activeInHierarchy ||
                (cargo.TryGetComponent<ItemEquippable>(out var equipped) && (ForceUnequipping.GetValue(equipped) is true ||
                    Unequipping.GetValue(equipped) is true || (ItemOwner.GetValue(equipped) is int owner &&
                    owner == expected.Avatar && (Equipped.GetValue(equipped) is true || Equipping.GetValue(equipped) is true)))) ||
                (Grabbers.GetValue(cargo) is List<PhysGrabber> grabbing && Grabber.GetValue(native.Avatar) is PhysGrabber victim && grabbing.Contains(victim)))
                continue;
            if (Accessible(objects, id, cargo, relocate, confirmed.Count + 1))
                confirmed.Add(id);
        }
        return new StowawayObservation(expected.Life, expected.Avatar, true, expected.Head, headRecovered, confirmed);
    }

    public Guid HeadIdentity(StowawayObjects expected)
    {
        using var sha = SHA256.Create();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(encounter.ToByteArray());
        writer.Write(expected.Life.Member.ToByteArray());
        writer.Write(expected.Life.Revision);
        writer.Write(expected.Head);
        writer.Flush();
        return new Guid(sha.ComputeHash(stream.ToArray()).Take(16).ToArray());
    }

    private bool Accessible(HeldObjects victim, int id, PhysGrabObject item, bool relocate, int slot)
    {
        if (GrabDisableTimer.GetValue(item) is not float timer || timer > 0f)
            return false;
        if (seal.Accessible(item))
            return true;
        if (relocate && !victim.Relocated.Contains(id) &&
            Grabbers.GetValue(item) is List<PhysGrabber> current && current.Count == 0 &&
            seal.TryRelocateToDock(item, slot))
            victim.Relocated.Add(id);
        return false;
    }

    private static bool Snapshot(NativeLife native, bool includeLocalInventory, out PlayerDeathHead head, out Dictionary<int, PhysGrabObject> drops)
    {
        head = (Head.GetValue(native.Avatar) as PlayerDeathHead)!;
        drops = new Dictionary<int, PhysGrabObject>();
        var output = drops;
        var avatarView = View(native.Avatar);
        if (avatarView <= 0 || !head || !ReferenceEquals(HeadPlayer.GetValue(head), native.Avatar) || View(head) <= 0 ||
            Grabber.GetValue(native.Avatar) is not PhysGrabber grabber || !grabber)
            return false;

        var scene = native.Avatar.gameObject.scene;
        foreach (var item in UnityEngine.Object.FindObjectsByType<ItemEquippable>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (item.gameObject.scene != scene || ItemOwner.GetValue(item) is not int owner || owner != avatarView)
                continue;
            if (Equipping.GetValue(item) is true || Unequipping.GetValue(item) is true || ForceUnequipping.GetValue(item) is true)
                return false;
            if (Equipped.GetValue(item) is true && (ItemGrab.GetValue(item) is not PhysGrabObject cargo || !Add(cargo)))
                return false;
        }

        foreach (var obj in UnityEngine.Object.FindObjectsByType<PhysGrabObject>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (obj.gameObject.scene == scene && Grabbers.GetValue(obj) is List<PhysGrabber> grabbing && grabbing.Contains(grabber) && !Add(obj))
                return false;

        if (includeLocalInventory)
        {
            var inventory = Inventory.instance;
            if (!inventory || !ReferenceEquals(InventoryAvatar.GetValue(inventory), native.Avatar))
                return false;
            foreach (var slot in inventory.GetAllSpots())
                if (slot && slot.IsOccupied() && (slot.CurrentItem is not { } item || !item ||
                    ItemGrab.GetValue(item) is not PhysGrabObject cargo || !Add(cargo)))
                    return false;
            if (Held.GetValue(grabber) is PhysGrabObject held && held && !Add(held))
                return false;
        }

        return true;

        bool Add(PhysGrabObject obj)
        {
            if (IsPlayerBody.GetValue(obj) is true)
                return true;
            var id = View(obj);
            if (id <= 0 || obj.gameObject.scene != scene)
                return false;
            if (output.TryGetValue(id, out var previous))
                return ReferenceEquals(previous, obj);
            output.Add(id, obj);
            return true;
        }
    }

    private static Collider? BodyCollider(PlayerAvatar avatar)
    {
        if (IsTumbling.GetValue(avatar) is true && Tumble.GetValue(avatar) is PlayerTumble tumble &&
            TumbleColliders.GetValue(tumble) is Collider[] colliders)
            return colliders.FirstOrDefault(collider => collider is CapsuleCollider);
        if (IsLocal.GetValue(avatar) is true && PlayerController.instance)
            return LocalCollider.GetValue(PlayerController.instance) as CapsuleCollider;
        return AvatarCollision.GetValue(avatar) is PlayerAvatarCollision collision ? RemoteCollider.GetValue(collision) as CapsuleCollider : null;
    }

    internal static bool TryBodyCenter(PlayerAvatar avatar, out Vector3 point)
    {
        point = default;
        if (Volume.GetValue(avatar) is not RoomVolumeCheck volume || !volume ||
            !ReferenceEquals(VolumePlayer.GetValue(volume), avatar) || !Capsule(volume, out var a, out var b, out var radius) || radius <= 0)
            return false;
        point = (a + b) * 0.5f;
        return true;
    }

    private bool Resolve(Life life, out NativeLife native)
    {
        return lives.TryGetValue(life.Member, out native!) && native.Revision == life.Revision && ValidAvatar(native.Avatar);
    }

    private Life? FindLife(PlayerAvatar avatar)
    {
        foreach (var (member, life) in lives)
            if (ReferenceEquals(avatar, life.Avatar))
                return new Life(member, life.Revision);
        return null;
    }

    private bool ValidAvatar(PlayerAvatar avatar) => avatar && avatar.gameObject.scene == seal.Door.gameObject.scene &&
        avatar.TryGetComponent<PhotonView>(out var view) && view.ViewID > 0 &&
        ReferenceEquals(PhotonView.Find(view.ViewID), view) && view.Owner is { IsInactive: false };
    private static bool TryLocalOwner(PlayerAvatar avatar) => IsLocal.GetValue(avatar) is true &&
        avatar.TryGetComponent<PhotonView>(out var view) && view.IsMine && view.Owner?.IsLocal == true;
    private static bool IsDead(PlayerAvatar avatar) => Dead.GetValue(avatar) is true || Disabled.GetValue(avatar) is true;
    private static int View(Component? component) => component && component!.TryGetComponent<PhotonView>(out var view) &&
        view.ViewID > 0 && ReferenceEquals(PhotonView.Find(view.ViewID), view) ? view.ViewID : 0;
    private static FieldInfo Field<T>(string name) => AccessTools.DeclaredField(typeof(T), name) ?? throw new MissingFieldException(typeof(T).Name, name);

    private sealed class NativeLife(PlayerAvatar avatar)
    {
        public PlayerAvatar Avatar { get; } = avatar;
        public int Revision { get; set; } = 1;
        public int Finished { get; set; } = -1;
    }

    private sealed class HeldObjects(PlayerAvatar avatar, PlayerDeathHead head, Dictionary<int, PhysGrabObject> drops)
    {
        public PlayerAvatar Avatar { get; } = avatar;
        public PlayerDeathHead Head { get; } = head;
        public Dictionary<int, PhysGrabObject> Drops { get; } = drops;
        public HashSet<int> Relocated { get; } = new();
    }
}
