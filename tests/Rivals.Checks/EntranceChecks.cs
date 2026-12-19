using Mono.Cecil;
using Mono.Cecil.Cil;
using Rivals.Rules;

internal static class EntranceChecks
{
    public static void WalkableSeam()
    {
        Check(CrewTruckLayout.HasContinuousFloor([0f, 0f, 0.08f, 0.08f]) &&
            CrewTruckLayout.HasContinuousFloor([-0.15f, 0f, 0.15f, 0.3f]),
            "A supported doorway or shallow ramp must pass the floor check.");
        Check(!CrewTruckLayout.HasContinuousFloor([0f, float.NaN, 0f, 0f]) &&
            !CrewTruckLayout.HasContinuousFloor([0f, 0f, -0.6f, 0f]) &&
            !CrewTruckLayout.HasContinuousFloor([0f]) &&
            !CrewTruckLayout.HasContinuousFloor([float.PositiveInfinity, 0f]),
            "A void, unsupported threshold, or drop between colliders must refuse the doorway.");
    }

    public static void MarkerDistance()
    {
        Check(RivalMarkerVisibility.At(20f, clearView: true) == (0f, 0f) &&
            RivalMarkerVisibility.At(RivalMarkerVisibility.MaximumDistance, clearView: true) == (0f, 0f) &&
            RivalMarkerVisibility.At(float.NaN, clearView: true) == (0f, 0f),
            "Markers must be hidden outside their finite range.");
        Check(RivalMarkerVisibility.At(9f, clearView: true) == (1f, 0f) &&
            RivalMarkerVisibility.At(RivalMarkerVisibility.LabelStart, clearView: true) == (1f, 0f),
            "The middle visibility band must show the dot alone.");
        var expanding = RivalMarkerVisibility.At(4.1f, clearView: true);
        Check(expanding.Dot > 0f && expanding.Label > 0f &&
            RivalMarkerVisibility.At(RivalMarkerVisibility.FullLabelDistance, clearView: true) == (0f, 1f),
            "The dot must transition into the full label up close.");
        Check(new[] { 2f, 4.1f, 9f }.All(distance => RivalMarkerVisibility.At(distance, clearView: false) == (0f, 0f)),
            "A blocked sightline must hide the marker in every distance band.");
        var beforeDoor = RivalMarkerVisibility.TruckDoorOffset + RivalMarkerVisibility.FullLabelDistance;
        Check(beforeDoor > 6f, "A truck marker must be readable from the approach before reaching the doorway.");
    }

    public static void MarkerFacing(string plugin)
    {
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        MethodDefinition Method(string type, string method) => mod.MainModule.GetType("Rivals.Plugin." + type)
            .Methods.Single(value => value.Name == method);
        static bool Uses(Instruction instruction, string name) => instruction.Operand is MemberReference member && member.Name == name;

        var bind = Method("StockCrewExtraction", "AddRivalMarker").Body.Instructions;
        Check(bind.Any(instruction => Uses(instruction, "Button")) && bind.Any(instruction => Uses(instruction, "ProjectOnPlane")) &&
            bind.Any(instruction => Uses(instruction, "ForExtractor")), "A rival pad must supply its native button-side approach.");

        var factory = Method("RivalOwnershipMarker", "ForExtractor").Body.Instructions;
        var addWarning = factory.Single(instruction => Uses(instruction, "AddWarning"));
        Check(addWarning.Previous.Previous.OpCode == OpCodes.Ldarg_2 &&
            Method("RivalOwnershipMarker", "AddWarning").Body.Instructions.Any(instruction => Uses(instruction, "LookRotation")),
            "The placed banner must face along the approach supplied by the room, including on rotated pads.");

        var update = Method("RivalOwnershipMarker", "LateUpdate").Body.Instructions;
        var cameraRotation = update.Single(instruction => Uses(instruction, "get_rotation"));
        Check(Uses(cameraRotation.Next, "SetPositionAndRotation") && Uses(cameraRotation.Previous.Previous.Previous.Previous, "dot") &&
            update.Count(instruction => Uses(instruction, "SetPositionAndRotation")) == 1 &&
            !update.Any(instruction => Uses(instruction, "set_rotation") || Uses(instruction, "set_localRotation")),
            "The dot may face the camera. The close banner must keep its placed rotation even when using the fallback anchor.");
    }

    public static void SeparatePlacement()
    {
        foreach (var width in Enumerable.Range(CrewTruckLayout.MinimumGridWidth, 60))
        {
            var centre = width / 2;
            var solo = CrewTruckLayout.BayColumns(width, 1);
            var pair = CrewTruckLayout.BayColumns(width, 2);
            Check(solo.SequenceEqual([centre - CrewTruckLayout.BayOffset]) &&
                pair.SequenceEqual([centre - CrewTruckLayout.BayOffset, centre + CrewTruckLayout.BayOffset]) &&
                pair.All(column => column > 0 && column < width - 1) && !pair.Contains(centre),
                "Reserved truck bays must be distinct and separated from the stock truck and grid edges.");
        }

        var crewA = Guid.NewGuid();
        var crewB = Guid.NewGuid();
        var a = Guid.NewGuid();
        var a2 = Guid.NewGuid();
        var b = Guid.NewGuid();
        var b2 = Guid.NewGuid();
        var roster = new Dictionary<Guid, Guid> { [b2] = crewB, [a] = crewA, [a2] = crewA, [b] = crewB };
        var docks = new Dictionary<Guid, IReadOnlyList<int>> { [crewA] = [1, 2], [crewB] = [3, 4] };
        var spawns = CrewSpawnAssignments.Bind(roster, docks);
        Check(spawns is not null && new[] { spawns[a], spawns[a2] }.ToHashSet().SetEquals([1, 2]) &&
            new[] { spawns[b], spawns[b2] }.ToHashSet().SetEquals([3, 4]), "One crew could spawn in the other truck.");
        var reordered = CrewSpawnAssignments.Bind(roster.Reverse().ToDictionary(pair => pair.Key, pair => pair.Value), docks);
        Check(reordered is not null && spawns!.All(pair => reordered[pair.Key] == pair.Value), "Spawn slots depended on membership order.");
        docks[crewB] = [3];
        Check(CrewSpawnAssignments.Bind(roster, docks) is null, "Missing places moved a player to the other truck.");
        docks[crewB] = [2, 3];
        Check(CrewSpawnAssignments.Bind(roster, docks) is null, "Two avatars shared a spawn across trucks.");
    }

    public static void ReadinessAndPackets()
    {
        var host = Guid.NewGuid();
        var remote = Guid.NewGuid();
        var extra = Guid.NewGuid();
        var site = new CrewEntranceSite(900, 1, -420);
        var digest = new string('E', 64);
        var quorum = new CrewEntranceQuorum([host, remote, extra], host);
        Check(!quorum.Propose(remote, site) && quorum.Propose(host, site) && quorum.Propose(host, site),
            "Entrance placement accepted a peer proposal or rejected a replay.");
        Check(!quorum.Observe(Guid.NewGuid(), site, digest) && !quorum.Observe(remote, site with { InteriorSide = -1 }, digest) &&
            quorum.Observe(remote, site, digest) && quorum.Observe(host, site, digest) &&
            !quorum.Release(host, site, digest) && quorum.Observe(extra, site, digest) && quorum.CanRelease,
            "A foreign or missing geometry receipt released the layout.");
        Check(!quorum.Release(remote, site, digest) && quorum.Release(host, site, digest) &&
            !quorum.Release(host, site, digest) && quorum.Released, "The entrance release was unauthenticated or repeated.");

        var conflict = new CrewEntranceQuorum([host, remote], host);
        Check(conflict.Propose(host, site) && conflict.Observe(host, site, digest) &&
            !conflict.Observe(remote, site, new string('D', 64)) && conflict.Conflict &&
            !conflict.Release(host, site, digest), "Different physical layouts permitted the start.");

        var encounter = Guid.NewGuid();
        var room = Guid.NewGuid();
        foreach (var kind in new[] { PrivateControlKind.TruckSiteOffered, PrivateControlKind.TruckSiteReady, PrivateControlKind.TruckSiteReleased })
        {
            var message = new PrivateControlPacket(kind, encounter, room, room,
                Digest: kind == PrivateControlKind.TruckSiteOffered ? "" : digest, TruckSite: site);
            var wire = message.Encode();
            Check(PrivateControlPacket.Decode(wire) == message, "Placement packet did not preserve the socket or negative floor elevation.");
            foreach (var length in Enumerable.Range(0, wire.Length))
                Check(PrivateControlPacket.Decode(wire[..length]) is null, "Truncated placement packet passed validation.");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
