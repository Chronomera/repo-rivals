using System.Collections;
using System.Reflection;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed class StockCrewEntrances : IDisposable
{
    private static readonly FieldInfo LevelParent = HarmonyLib.AccessTools.DeclaredField(typeof(LevelGenerator), "LevelParent");
    private static readonly ProbeTarget CancelGeneration = new("LevelGenerator", "GenerateCancel", "truck_site_generation_cancel");

    private readonly PrivateRoom expected;
    private readonly Room room;
    private readonly Guid local;
    private readonly Guid master;
    private readonly Guid primaryCrew;
    private readonly IReadOnlyDictionary<Guid, Player> actors;
    private readonly IReadOnlyDictionary<Guid, Guid> crews;
    private readonly Guid[] rivalCrews;
    private readonly CrewEntranceQuorum quorum;
    private readonly Func<PrivateControlPacket, bool> send;
    private readonly Action<string> fail;
    private readonly Dictionary<Guid, PrivateControlPacket> pendingReady = new();
    private readonly Dictionary<Guid, SpawnPose> spawns = new();
    private PrivateControlPacket? pendingRelease;
    private Dictionary<Guid, StockCrewTruckGeometry>? rivalTrucks;
    private readonly List<RivalOwnershipMarker> rivalTruckMarkers = new();
    private DateTimeOffset? layoutDeadline;
    private string? failure;
    private string? digest;
    private bool readySent;

    private readonly struct SpawnPose(Vector3 position, Quaternion rotation)
    {
        public Vector3 Position { get; } = position;
        public Quaternion Rotation { get; } = rotation;
    }

    public StockCrewEntrances(PrivateRoom expected, Room room, Guid local, IReadOnlyDictionary<Guid, Player> actors,
        IReadOnlyDictionary<Guid, Guid> crews, Func<PrivateControlPacket, bool> send, Action<string> fail)
    {
        this.expected = expected;
        this.room = room;
        this.local = local;
        this.actors = actors;
        this.crews = crews;
        this.send = send;
        this.fail = fail;
        master = actors.Single(pair => pair.Value.ActorNumber == room.MasterClientId).Key;
        primaryCrew = crews[master];
        rivalCrews = crews.Values.Where(crew => crew != primaryCrew).Distinct().OrderBy(crew => crew).ToArray();
        if (rivalCrews.Length is < 1 or > 2 || !crews.Keys.ToHashSet().SetEquals(actors.Keys))
            throw new InvalidOperationException("The stock entrance fixture needs two or three verified crews.");
        Bays = new StockTruckBays(rivalCrews.Length);
        quorum = new CrewEntranceQuorum(actors.Keys, master);
    }

    public IReadOnlyDictionary<Guid, StockTruckSeal>? RivalTrucks => quorum.Released && failure is null
        ? rivalTrucks?.ToDictionary(pair => pair.Key, pair => pair.Value.Seal) : null;
    public Guid PrimaryCrew => primaryCrew;
    public bool OwnsPrimaryTruck => crews[local] == primaryCrew;
    public string? LayoutDigest => quorum.Released && failure is null ? digest : null;
    public bool SpawnedAtCrewEntrances { get; private set; }
    internal StockTruckBays Bays { get; }

    private bool BoundRoom => PhotonNetwork.CurrentRoom == room && !room.IsOpen && !PhotonNetwork.AutomaticallySyncScene &&
        room.MasterClientId == actors[master].ActorNumber && room.Players.Count == actors.Count && actors.Values.All(player =>
            room.Players.TryGetValue(player.ActorNumber, out var current) && ReferenceEquals(current, player) && !player.IsInactive);

    public IEnumerator AfterStockBlocks(LevelGenerator generator, IEnumerator stock)
    {
        try
        {
            while (stock.MoveNext())
                yield return stock.Current;
        }
        finally
        {
            (stock as IDisposable)?.Dispose();
        }
        if (local != master)
            yield break;
        if (Bays.Failure is not null || Bays.Starts.Count != Bays.Count)
            Stop("stock_crew_opening_room_unavailable");
        else
        {
            Physics.SyncTransforms();
            foreach (var start in Bays.Starts)
                if (StockCrewTruckGeometry.ConnectionIssue(generator.gameObject.scene, start) is { } issue)
                    Stop($"crew_opening_seam_unverified ({issue})");
        }

        layoutDeadline = DateTimeOffset.UtcNow.AddSeconds(18);
        while (BoundRoom && !quorum.Released && failure is null && DateTimeOffset.UtcNow < layoutDeadline.Value)
            yield return null;

        if (!quorum.Released || failure is not null || !BoundRoom)
        {
            Stop(failure ?? "crew_entrance_readiness_timeout");
            GameMethods.Resolve(CancelGeneration).Invoke(generator, null);
        }
    }

    public void Receive(Guid sender, PrivateControlPacket packet)
    {
        if (!BoundRoom || quorum.Released || failure is not null || packet.Room != expected.Id || packet.Encounter != expected.Encounter ||
            packet.Action != expected.Id || !actors.ContainsKey(sender))
            return;
        if (packet.Kind == PrivateControlKind.TruckSiteOffered)
        {
            quorum.Propose(sender, packet.TruckSite);
            if (sender == master)
                layoutDeadline ??= DateTimeOffset.UtcNow.AddSeconds(18);
        }
        else if (packet.Kind == PrivateControlKind.TruckSiteReady)
        {
            if (pendingReady.TryGetValue(sender, out var prior) && prior != packet)
                Stop("crew_entrance_receipt_conflict");
            else
                pendingReady[sender] = packet;
        }
        else if (packet.Kind == PrivateControlKind.TruckSiteReleased && sender == master)
        {
            if (pendingRelease is { } prior && prior != packet)
                Stop("crew_entrance_release_conflict");
            else
                pendingRelease = packet;
        }
        if (digest is not null)
            ReconcileReceipts();
    }

    public void Tick(LevelGenerator generator, DateTimeOffset now)
    {
        if (layoutDeadline is null || quorum.Released || failure is not null)
            return;
        if (!BoundRoom || quorum.Conflict || now >= layoutDeadline.Value)
        {
            Stop("crew_entrance_verification_failed");
            return;
        }
        if (StockCrewTruckGeometry.FindSource(generator.gameObject.scene) is not { } source)
            return;
        if (rivalTrucks is null)
            Physics.SyncTransforms();

        if (local == master && quorum.Site is null)
        {
            var opening = ReservedOpening(generator.gameObject.scene, Bays.Starts.OrderBy(start => start.x).First());
            if (!opening || !opening.Point.TryGetComponent<PhotonView>(out var anchor) || !anchor.IsRoomView ||
                StockCrewTruckGeometry.Bind(opening) is not { } truck)
                return;
            var offered = new CrewEntranceSite(anchor.ViewID, 1, Mathf.RoundToInt(truck.Portal.y * 1000));
            if (send(Message(PrivateControlKind.TruckSiteOffered, offered)))
                quorum.Propose(master, offered);
        }

        if (quorum.Site is not { } site)
            return;
        if (rivalTrucks is null)
        {
            if (ReadRivalTrucks(generator.gameObject.scene, site) is not { } trucks)
                return;
            rivalTrucks = trucks;
            if (!AssignSpawns(source.Screen))
            {
                Stop("truck_site_geometry_or_spawn_refused");
                return;
            }
            foreach (var (crew, truck) in trucks)
                if (crew != crews[local])
                    rivalTruckMarkers.Add(truck.MarkAsRival());
            if (!OwnsPrimaryTruck)
                rivalTruckMarkers.Add(RivalOwnershipMarker.ForTruck(source.Screen.transform.parent, source.Portal, source.Facing));
            digest = SiteDigest(site);
        }
        if (!readySent && send(Message(PrivateControlKind.TruckSiteReady, site, digest!)))
        {
            readySent = quorum.Observe(local, site, digest!);
        }
        ReconcileReceipts();
        if (local == master && quorum.CanRelease && send(Message(PrivateControlKind.TruckSiteReleased, site, digest!)))
            quorum.Release(master, site, digest!);
    }

    private Dictionary<Guid, StockCrewTruckGeometry>? ReadRivalTrucks(Scene scene, CrewEntranceSite site)
    {
        var openings = UnityEngine.Object.FindObjectsByType<StockRivalStartRoom>(FindObjectsSortMode.None)
            .Where(opening => opening.gameObject.scene == scene && StockTruckBays.IsRivalStart(opening.transform.position))
            .OrderBy(opening => opening.transform.position.x).ToArray();
        if (site.InteriorSide != 1 || openings.Length != rivalCrews.Length ||
            openings.Select(opening => opening.transform.position.x).Distinct().Count() != openings.Length)
            return null;
        var trucks = new Dictionary<Guid, StockCrewTruckGeometry>();
        for (var i = 0; i < openings.Length; i++)
        {
            var opening = openings[i];
            if (!opening.Point.TryGetComponent<PhotonView>(out var anchor) || !anchor.IsRoomView ||
                anchor.ViewID <= 0 || PhotonView.Find(anchor.ViewID) != anchor ||
                StockCrewTruckGeometry.Bind(opening) is not { } truck ||
                StockCrewTruckGeometry.ConnectionIssue(scene, opening.transform.position) is not null ||
                (i == 0 && (anchor.ViewID != site.AnchorView || Mathf.Abs(truck.Portal.y - site.FloorMillimetres / 1000f) > 0.02f)))
                return null;
            trucks.Add(rivalCrews[i], truck);
        }
        return trucks;
    }

    private void ReconcileReceipts()
    {
        foreach (var (member, receipt) in pendingReady)
            quorum.Observe(member, receipt.TruckSite, receipt.Digest);
        if (pendingRelease is { } release)
            quorum.Release(master, release.TruckSite, release.Digest);
    }

    public bool CanSpawn(LevelGenerator generator)
    {
        if (!BoundRoom || rivalTrucks is null || !quorum.Released || failure is not null ||
            StockCrewTruckGeometry.FindSource(generator.gameObject.scene) is not { } source ||
            rivalTrucks.Values.Any(truck => !StockCrewTruckGeometry.HasConnectedPath(source.Portal, source.Facing, truck)) ||
            !GameDirector.instance || !SpawnRosterMatches())
        {
            Stop("crew_entrance_navigation_or_roster_refused");
            GameMethods.Resolve(CancelGeneration).Invoke(generator, null);
            return false;
        }
        return true;
    }

    private bool SpawnRosterMatches()
    {
        var owners = GameDirector.instance.PlayerList.Select(avatar => avatar.GetComponent<PhotonView>()?.Owner).ToArray();
        return owners.Length == actors.Count && owners.ToHashSet().SetEquals(actors.Values) &&
            GameDirector.instance.PlayerList.All(avatar => TryPose(avatar, out _, out _));
    }

    public bool TryPose(PlayerAvatar avatar, out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = default;
        if (!avatar || !avatar.TryGetComponent<PhotonView>(out var avatarView) || avatarView.Owner is not { } owner)
            return false;
        var member = actors.SingleOrDefault(pair => ReferenceEquals(pair.Value, owner)).Key;
        if (!spawns.TryGetValue(member, out var pose))
            return false;
        position = pose.Position;
        rotation = pose.Rotation;
        return true;
    }

    public void FinishSpawn() => SpawnedAtCrewEntrances = quorum.Released && failure is null;
    public void RefuseSpawn() => Stop("crew_spawn_identity_changed");

    private bool AssignSpawns(TruckScreenText source)
    {
        if (rivalTrucks is null || StockTruckSeal.ReadStockParts(source) is not { } stock)
            return false;
        var positions = new Dictionary<Guid, IReadOnlyList<SpawnPose>>
        {
            [primaryCrew] = ReadSpawns(source.transform.parent, stock.Volume)
        };
        foreach (var (crew, truck) in rivalTrucks)
            positions.Add(crew, ReadSpawns(truck.Seal.Screen!.transform.parent, truck.Seal.InteriorCollider));
        if (CrewSpawnAssignments.Bind(crews, positions) is not { } assigned)
            return false;
        var occupied = assigned.Values.Select(pose => pose.Position).ToArray();
        for (var i = 0; i < occupied.Length; i++)
            for (var j = i + 1; j < occupied.Length; j++)
                if ((occupied[i] - occupied[j]).sqrMagnitude < 0.64f * 0.64f)
                    return false;
        foreach (var pair in assigned)
            spawns.Add(pair.Key, pair.Value);
        return true;
    }

    private static SpawnPose[] ReadSpawns(Transform root, BoxCollider interior) =>
        root.GetComponentsInChildren<SpawnPoint>(false).Where(marker => !marker.debug)
            .Select(marker => marker.transform).OrderBy(marker => root.InverseTransformPoint(marker.position).x)
            .ThenBy(marker => root.InverseTransformPoint(marker.position).z)
            .ThenBy(marker => root.InverseTransformPoint(marker.position).y)
            .Select(marker => new SpawnPose(marker.position, marker.rotation))
            .Where(pose => HasSpawnClearance(pose, interior)).ToArray();

    private static bool HasSpawnClearance(SpawnPose pose, BoxCollider volume)
    {
        const int layers = Physics.DefaultRaycastLayers & ~(1 << StockCrewTruckGeometry.NavMeshProxyLayer);
        var foot = pose.Position;
        var centre = volume.transform.InverseTransformPoint(foot + Vector3.up * 0.85f);
        var inside = new Bounds(volume.center, volume.size);
        return inside.Contains(centre) &&
            Physics.Raycast(foot + Vector3.up * 0.25f, Vector3.down, out var hit, 0.95f, layers, QueryTriggerInteraction.Ignore) &&
            hit.normal.y >= 0.94f && !hit.collider.attachedRigidbody &&
            !Physics.CheckCapsule(foot + Vector3.up * 0.39f, foot + Vector3.up * 1.48f, 0.31f, layers, QueryTriggerInteraction.Ignore);
    }

    internal static StockRivalStartRoom? ReservedOpening(Scene scene, Vector3 position)
    {
        var matches = UnityEngine.Object.FindObjectsByType<StockRivalStartRoom>(FindObjectsSortMode.None).Where(room =>
            room.gameObject.scene == scene && StockTruckBays.SameLocation(room.transform.position, position)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal static Transform? GeneratedLevelRoot(LevelGenerator generator) =>
        LevelParent.GetValue(generator) is GameObject parent && parent ? parent.transform : null;

    internal static string? PlaceSyntheticTrucks(LevelGenerator generator, StockTruckBays bays,
        List<StockCrewTruckGeometry> placed)
    {
        if (bays.Starts.Count != bays.Count)
            return "The stock opening rooms were not reserved before map generation.";
        var refused = new List<string>();
        Physics.SyncTransforms();
        foreach (var start in bays.Starts)
        {
            var opening = ReservedOpening(generator.gameObject.scene, start);
            var issue = StockCrewTruckGeometry.ConnectionIssue(generator.gameObject.scene, start);
            if (issue is null && opening && StockCrewTruckGeometry.Bind(opening) is { } truck)
            {
                placed.Add(truck);
            }
            else
            {
                CloseSyntheticRoute(generator, opening, start);
                refused.Add($"Stock opening at x={start.x:F1} closed because {issue ?? "its truck or extractor could not bind"}.");
            }
        }
        return bays.Failure ?? (refused.Count == 0 ? null : string.Join(" ", refused));
    }

    internal static void CloseSyntheticRoute(LevelGenerator generator, StockRivalStartRoom? opening, Vector3 start)
    {
        if (opening)
            opening.HideRejectedOpening();
        if (GeneratedLevelRoot(generator) is not { } parent)
            return;
        var width = StockTruckBays.CellWidth;
        // Close both ends of the first tile. Either side could remain an open
        // doorway even when the other module failed to place or attach.
        foreach (var boundary in new[] { start, start + Vector3.forward * width })
        {
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "Rivals closed unverified passage";
            wall.transform.SetParent(parent, worldPositionStays: false);
            wall.transform.SetPositionAndRotation(boundary + Vector3.up * 1.65f, Quaternion.identity);
            wall.transform.localScale = new Vector3(width, 4.5f, 0.35f);
            var renderer = wall.GetComponent<MeshRenderer>();
            var surface = new MaterialPropertyBlock();
            var color = new Color(0.32f, 0.16f, 0.08f);
            surface.SetColor("_BaseColor", color);
            surface.SetColor("_Color", color);
            renderer.SetPropertyBlock(surface);
        }
        Physics.SyncTransforms();
    }

    private string SiteDigest(CrewEntranceSite site)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(site.AnchorView);
        writer.Write(site.InteriorSide);
        writer.Write(site.FloorMillimetres);
        writer.Write(primaryCrew.ToByteArray());
        foreach (var (member, pose) in spawns.OrderBy(entry => entry.Key))
        {
            writer.Write(member.ToByteArray());
            writer.Write(crews[member].ToByteArray());
            writer.Write(Mathf.RoundToInt(pose.Position.x * 100));
            writer.Write(Mathf.RoundToInt(pose.Position.y * 100));
            writer.Write(Mathf.RoundToInt(pose.Position.z * 100));
            writer.Write(Mathf.RoundToInt(pose.Rotation.eulerAngles.y));
        }
        writer.Flush();
        bytes.Position = 0;
        return RunSaveStamp.Digest(bytes);
    }

    private PrivateControlPacket Message(PrivateControlKind kind, CrewEntranceSite site, string value = "") =>
        new(kind, expected.Encounter, expected.Id, expected.Id, Digest: value, TruckSite: site);

    private void Stop(string reason)
    {
        if (failure is not null)
            return;
        failure = reason;
        fail(reason);
    }

    public void Dispose()
    {
        foreach (var marker in rivalTruckMarkers)
            if (marker)
                UnityEngine.Object.Destroy(marker.gameObject);
    }
}
