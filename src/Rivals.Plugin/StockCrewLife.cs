using System.Reflection;
using System.Reflection.Emit;
using ExitGames.Client.Photon;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed class StockCrewLife : IDisposable
{
    public const byte EventCode = 175;
    private static StockCrewLife? active;
    private readonly Harmony harmony = new(RivalsPlugin.Id + ".crew-life");
    private static readonly FieldInfo Singleton = Field<TruckHealer>("instance");
    private static readonly FieldInfo HealerState = Field<TruckHealer>("currentState");
    private static readonly FieldInfo AllHealingDone = Field<TruckHealer>("allHealingDone");
    private static readonly FieldInfo Completed = Field<RoundDirector>("allExtractionPointsCompleted");
    private static readonly FieldInfo InTruck = Field<RoomVolumeCheck>("inTruck");
    private static readonly FieldInfo FinalHeal = Field<PlayerAvatar>("finalHeal");
    private static readonly FieldInfo Health = Field<PlayerAvatar>("playerHealth");
    private static readonly FieldInfo Dead = Field<PlayerAvatar>("deadSet");
    private static readonly FieldInfo Disabled = Field<PlayerAvatar>("isDisabled");
    private static readonly FieldInfo HeadOwner = Field<PlayerDeathHead>("playerAvatar");
    private static readonly FieldInfo DeathHead = Field<PlayerAvatar>("playerDeathHead");
    private static readonly FieldInfo HeadInExtraction = Field<PlayerDeathHead>("inExtractionPoint");
    private static readonly FieldInfo HeadTriggered = Field<PlayerDeathHead>("triggered");
    private static readonly MethodInfo ReviveHead = Method<PlayerDeathHead>("Revive");
    private static readonly MethodInfo StateUpdate = Method<TruckHealer>("StateUpdate");
    private static readonly MethodInfo BeamEffect = Method<TruckHealer>("Heal");
    private static readonly MethodInfo Hurt = Method<PlayerHealth>("Hurt");
    private static readonly MethodInfo Heal = Method<PlayerHealth>("Heal");
    private static readonly MethodInfo EyeEffect = Method<PlayerHealth>("EyeMaterialOverride");
    private static readonly object HealedEye = Enum.ToObject(EyeEffect.GetParameters()[0].ParameterType, 2);
    private static readonly object Opening = Enum.Parse(HealerState.FieldType, "Opening");
    private static readonly object Open = Enum.Parse(HealerState.FieldType, "Open");
    private static readonly object Closing = Enum.Parse(HealerState.FieldType, "Closing");

    private Room room;
    private readonly PrivateRoom expected;
    private readonly Scene scene;
    private readonly StockCrewExtraction scoring;
    private readonly Func<Guid, bool> truckClosing;
    private readonly Action<Guid, int> crewRevived;
    private readonly Dictionary<PlayerAvatar, Guid> crews;
    private readonly Dictionary<Guid, int> revivalRevisions = new();
    private readonly Dictionary<Guid, Healer> healers = new();
    private readonly HashSet<(Guid TruckCrew, PlayerAvatar Target)> hostilePulses = new();
    private readonly HashSet<Guid> losses = new();
    private readonly TruckHealer original;
    private readonly HashSet<TruckHealer> rivalHealers = new();
    private DateTimeOffset nextCheck;
    private bool playing;

    private sealed class Healer(Guid crew, StockTruckSeal truck, TruckHealer native)
    {
        public Guid Crew { get; } = crew;
        public StockTruckSeal Truck { get; } = truck;
        public TruckHealer Native { get; } = native;
    }

    private StockCrewLife(PrivateRoom expected, Room room, StockCrewExtraction scoring, Func<Guid, bool> truckClosing,
        Dictionary<PlayerAvatar, Guid> crews, TruckHealer original, Action<Guid, int> crewRevived)
    {
        this.room = room;
        this.expected = expected;
        scene = SceneManager.GetActiveScene();
        this.scoring = scoring;
        this.truckClosing = truckClosing;
        this.crews = crews;
        this.original = original;
        this.crewRevived = crewRevived;
    }

    public static StockCrewLife? Bind(PrivateRoom expected, Room room, Guid primary, IReadOnlyDictionary<Guid, StockTruckSeal> trucks,
        IReadOnlyDictionary<Guid, PlayerAvatar> avatars, IReadOnlyDictionary<Guid, Guid> crews,
        StockCrewExtraction scoring, Func<Guid, bool> truckClosing, Action<Guid, int> crewRevived)
    {
        if (active is not null || trucks.Count is < 2 or > 3 || !trucks.TryGetValue(primary, out var source) ||
            NativeHealer() is not { } stock || stock.gameObject.scene != SceneManager.GetActiveScene() ||
            source.Screen?.transform.parent is not { } truckRoot || !stock.transform.IsChildOf(truckRoot))
            return null;

        var otherHealers = new List<Healer>();
        foreach (var (crew, truck) in trucks.Where(pair => pair.Key != primary))
        {
            var candidates = truck.InteriorCollider.transform.parent.GetComponentsInChildren<TruckHealer>(true);
            if (candidates.Length != 1 || candidates[0].enabled || otherHealers.Any(healer => healer.Native == candidates[0]))
                return null;
            otherHealers.Add(new Healer(crew, truck, candidates[0]));
        }
        var life = new StockCrewLife(expected, room, scoring, truckClosing,
            avatars.ToDictionary(pair => pair.Value, pair => crews[pair.Key]), stock, crewRevived);
        try
        {
            life.healers.Add(primary, new Healer(primary, source, stock));
            life.Install();
            active = life;
            foreach (var healer in otherHealers)
            {
                life.rivalHealers.Add(healer.Native);
                life.healers.Add(healer.Crew, healer);
                healer.Native.enabled = true;
            }
            return life;
        }
        catch
        {
            life.Dispose();
            throw;
        }
    }

    private void Install()
    {
        harmony.Patch(Method<TruckHealer>("Start"), transpiler: Patch(nameof(ProjectSingletonAssignment)));
        harmony.Patch(Method<TruckHealer>("StateClosed"), prefix: Patch(nameof(OpenForOwnQuota)));
        harmony.Patch(Method<TruckHealer>("StateOpen"), prefix: Patch(nameof(CloseAfterOwnHealing)));
        harmony.Patch(Method<PlayerAvatar>("FinalHealCheck"), prefix: Patch(nameof(KeepCrewHealing)));
        harmony.Patch(Method<PlayerAvatar>("FinalHealRPC"), prefix: Patch(nameof(KeepCrewHealing)));
        harmony.Patch(Method<PlayerAvatar>("Revive"), prefix: Patch(nameof(AllowRevival)));
        harmony.Patch(Method<PlayerAvatar>("ReviveRPC"), prefix: Patch(nameof(BeforeReviveRpc)), postfix: Patch(nameof(AfterReviveRpc)),
            transpiler: Patch(nameof(ProjectAvatarBeam)));
        harmony.Patch(Method<PlayerDeathHead>("Update"), transpiler: Patch(nameof(ProjectHeadRevival)));
        harmony.Patch(GameMethods.Resolve(ProbeTargets.Wipe), prefix: Patch(nameof(HoldSharedWipe)));
    }

    private bool InRoom => ReferenceEquals(PhotonNetwork.CurrentRoom, room) && !room.IsOpen && !room.IsVisible &&
        SceneManager.GetActiveScene() == scene;
    private static StockCrewLife? InScope => active is { InRoom: true } life ? life : null;

    public void Tick(DateTimeOffset now)
    {
        playing = true;
        if (!PhotonNetwork.IsMasterClient || now < nextCheck || InScope != this)
            return;
        nextCheck = now.AddMilliseconds(200);
        foreach (var avatar in crews.Keys)
        {
            if (Target(avatar) is not { } treatment || !avatar.TryGetComponent<PhotonView>(out var view) || view.ViewID <= 0)
                continue;
            var pulse = new CrewBeamPulse(expected.Encounter, expected.Id, treatment.Healer.Crew, view.ViewID, treatment.Effect);
            if (PhotonNetwork.RaiseEvent(EventCode, pulse.Encode(), new RaiseEventOptions { Receivers = ReceiverGroup.Others },
                new SendOptions { Reliability = true, Encrypt = true }))
                Apply(pulse);
        }
    }

    public void Receive(EventData message)
    {
        if (InRoom && message.Sender == room.MasterClientId && room.Players.TryGetValue(message.Sender, out var sender) &&
            !sender.IsInactive && !sender.IsLocal && message.CustomData is byte[] data && CrewBeamPulse.Decode(data, expected) is { } pulse)
            Apply(pulse);
    }

    public bool CanCloseTruck(Guid crew) => Members(crew).Where(Living).All(avatar => FinalHeal.GetValue(avatar) is true);

    public LifeState State(PlayerAvatar avatar) => Living(avatar) ? LifeState.Alive :
        Present(avatar) && Disabled.GetValue(avatar) is true && Dead.GetValue(avatar) is true ? LifeState.Dead : LifeState.Unknown;

    public bool Downed(Guid crew) => CrewRescue.FullyDowned(Members(crew).Select(State));

    public bool HasRescuer(Guid crew) => crews.Any(pair => pair.Value != crew && Living(pair.Key));

    public int RevivalRevision(Guid crew) => revivalRevisions.GetValueOrDefault(crew);
    internal void RebindRoom(Room rebound) => room = rebound;

    public void ConfirmLoss(Guid crew) => losses.Add(crew);

    public static void RescueHeads(Func<Vector3, bool> insideExtraction)
    {
        if (InScope is not { } life || !PhotonNetwork.IsMasterClient)
            return;
        foreach (var (avatar, crew) in life.crews)
        {
            if (life.losses.Contains(crew) || life.State(avatar) != LifeState.Dead ||
                DeathHead.GetValue(avatar) is not PlayerDeathHead head || !head ||
                !ReferenceEquals(HeadOwner.GetValue(head), avatar) || HeadTriggered.GetValue(head) is not true ||
                !insideExtraction(head.transform.position))
                continue;
            var wasInside = HeadInExtraction.GetValue(head);
            HeadInExtraction.SetValue(head, true);
            try { ReviveHead.Invoke(head, null); }
            finally
            {
                if (head)
                    HeadInExtraction.SetValue(head, wasInside);
            }
        }
    }

    public void Retire(Guid crew)
    {
        if (!healers.Remove(crew, out var healer))
            return;
        if (healer.Native)
            healer.Native.enabled = false;
    }

    private IEnumerable<PlayerAvatar> Members(Guid crew) => crews.Where(pair => pair.Value == crew).Select(pair => pair.Key);
    private static bool Present(PlayerAvatar avatar) => avatar && avatar.GetComponent<PhotonView>()?.Owner is { IsInactive: false };
    private static bool Living(PlayerAvatar avatar) => Present(avatar) && Dead.GetValue(avatar) is false && Disabled.GetValue(avatar) is false;

    private (Healer Healer, TruckBeamTarget Effect)? Target(PlayerAvatar avatar)
    {
        if (!playing || !crews.TryGetValue(avatar, out var crew) || !Living(avatar) ||
            !StockStowawayEvidence.TryBodyCenter(avatar, out var center))
            return null;
        foreach (var healer in healers.Values)
        {
            var used = healer.Crew == crew ? FinalHeal.GetValue(avatar) is true : hostilePulses.Contains((healer.Crew, avatar));
            var effect = CrewRescue.Beam(healer.Crew, crew, healer.Truck.Contains(center), true, IsOpen(healer), used);
            if (effect != TruckBeamTarget.None)
                return (healer, effect);
        }
        return null;
    }

    private bool IsOpen(Healer healer) => healer.Native && Equals(HealerState.GetValue(healer.Native), Open) &&
        !healer.Truck.AtClosedPose && !truckClosing(healer.Crew);

    private Healer? OwnHealer(PlayerAvatar avatar) =>
        avatar && crews.TryGetValue(avatar, out var crew) ? healers.GetValueOrDefault(crew) : null;

    private static bool KeepCrewHealing() => InScope is null;
    private static bool HoldSharedWipe(bool __0) => !__0 || InScope is null;
    private static bool AllowRevival(PlayerAvatar __instance) =>
        InScope is not { } life || !life.crews.TryGetValue(__instance, out var crew) || !life.losses.Contains(crew);

    private static bool BeforeReviveRpc(PlayerAvatar __instance, out bool __state)
    {
        __state = InScope is not null && Present(__instance) && !Living(__instance);
        return AllowRevival(__instance);
    }

    private static void AfterReviveRpc(PlayerAvatar __instance, bool __state)
    {
        if (!__state || InScope is not { } life || !life.crews.TryGetValue(__instance, out var crew) || !Living(__instance))
            return;
        var revision = life.RevivalRevision(crew) + 1;
        life.revivalRevisions[crew] = revision;
        life.crewRevived(crew, revision);
    }

    private void Apply(CrewBeamPulse pulse)
    {
        var view = PhotonView.Find(pulse.TargetView);
        if (!healers.TryGetValue(pulse.TruckCrew, out var healer) || !view ||
            !view.TryGetComponent<PlayerAvatar>(out var avatar) || !crews.TryGetValue(avatar, out var crew) ||
            !Living(avatar) || !PhotonTruckDeparture.AllowFinalHeal(avatar) ||
            (crew == healer.Crew) != (pulse.Effect == TruckBeamTarget.Friendly))
            return;
        if (pulse.Effect == TruckBeamTarget.Friendly)
        {
            if (FinalHeal.GetValue(avatar) is true)
                return;
            FinalHeal.SetValue(avatar, true);
        }
        else if (!hostilePulses.Add((healer.Crew, avatar)))
            return;
        BeamEffect.Invoke(healer.Native, [avatar]);
        if (view.IsMine && Health.GetValue(avatar) is PlayerHealth health && health)
        {
            var amount = CrewRescue.BeamAmount(SemiFunc.MoonLevel());
            if (pulse.Effect == TruckBeamTarget.Friendly)
            {
                EyeEffect.Invoke(health, [HealedEye, 2f, 1]);
                Heal.Invoke(health, [amount, true]);
            }
            else
                Hurt.Invoke(health, [amount, true, -1, true]);
        }
    }

    private static bool OpenForOwnQuota(TruckHealer __instance)
    {
        if (InScope is not { } life)
            return true;
        var healer = life.healers.Values.SingleOrDefault(entry => entry.Native == __instance);
        if (healer is not null && life.playing && !life.truckClosing(healer.Crew) && life.scoring.Ready(healer.Crew) &&
            AllHealingDone.GetValue(__instance) is false)
            StateUpdate.Invoke(__instance, [Opening]);
        return false;
    }

    private static bool CloseAfterOwnHealing(TruckHealer __instance)
    {
        if (InScope is not { } life)
            return true;
        var healer = life.healers.Values.SingleOrDefault(entry => entry.Native == __instance);
        var members = healer is null ? [] : life.Members(healer.Crew).Where(Living).ToArray();
        if (healer is not null && (life.truckClosing(healer.Crew) ||
            (members.Length > 0 && members.All(avatar => FinalHeal.GetValue(avatar) is true))))
        {
            AllHealingDone.SetValue(__instance, true);
            StateUpdate.Invoke(__instance, [Closing]);
        }
        return false;
    }

    private static TruckHealer? NativeHealer() => Singleton.GetValue(null) is TruckHealer healer && healer ? healer : null;
    private static TruckHealer? AvatarHealer(PlayerAvatar avatar) => InScope is { } life ? life.OwnHealer(avatar)?.Native : NativeHealer();
    private static TruckHealer? HeadHealer(PlayerDeathHead head) => HeadOwner.GetValue(head) is PlayerAvatar avatar ? AvatarHealer(avatar) : NativeHealer();

    private static bool HeadCanRevive(RoundDirector round, PlayerDeathHead head) => InScope is not { } life
        ? Completed.GetValue(round) is true
        : HeadOwner.GetValue(head) is PlayerAvatar avatar && life.OwnHealer(avatar) is { } healer && life.scoring.Ready(healer.Crew);

    private static bool HeadInsideOwnTruck(RoomVolumeCheck volume, PlayerDeathHead head) => InScope is not { } life
        ? InTruck.GetValue(volume) is true
        : HeadOwner.GetValue(head) is PlayerAvatar avatar && life.OwnHealer(avatar) is { } healer &&
            life.IsOpen(healer) && healer.Truck.Contains(head.transform.position);

    private static void AssignHealer(TruckHealer healer)
    {
        if (active?.rivalHealers.Contains(healer) != true)
            Singleton.SetValue(null, healer);
    }

    private static IEnumerable<CodeInstruction> ProjectSingletonAssignment(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToArray();
        var register = code.Single(instruction => instruction.opcode == OpCodes.Stsfld && Equals(instruction.operand, Singleton));
        register.opcode = OpCodes.Call;
        register.operand = Patch(nameof(AssignHealer)).method;
        return code;
    }

    private static IEnumerable<CodeInstruction> ProjectAvatarBeam(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Ldsfld && Equals(instruction.operand, Singleton))
            {
                instruction.opcode = OpCodes.Ldarg_0;
                instruction.operand = null;
                yield return instruction;
                yield return new CodeInstruction(OpCodes.Call, Patch(nameof(AvatarHealer)).method);
            }
            else
                yield return instruction;
        }
    }

    private static IEnumerable<CodeInstruction> ProjectHeadRevival(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToArray();
        var ready = code.Where(instruction => instruction.opcode == OpCodes.Ldfld && Equals(instruction.operand, Completed)).Last();
        var inside = code.Single(instruction => instruction.opcode == OpCodes.Ldfld && Equals(instruction.operand, InTruck));
        var healer = code.Single(instruction => instruction.opcode == OpCodes.Ldsfld && Equals(instruction.operand, Singleton));
        foreach (var instruction in code)
        {
            var replacement = instruction == ready ? nameof(HeadCanRevive) :
                instruction == inside ? nameof(HeadInsideOwnTruck) : instruction == healer ? nameof(HeadHealer) : null;
            if (replacement is null)
                yield return instruction;
            else
            {
                instruction.opcode = OpCodes.Ldarg_0;
                instruction.operand = null;
                yield return instruction;
                yield return new CodeInstruction(OpCodes.Call, Patch(replacement).method);
            }
        }
    }

    public void Dispose()
    {
        harmony.UnpatchSelf();
        if (ReferenceEquals(active, this))
            active = null;
        foreach (var healer in rivalHealers)
            if (healer)
                healer.enabled = false;
        if (original && Singleton.GetValue(null) is TruckHealer singleton && rivalHealers.Contains(singleton))
            Singleton.SetValue(null, original);
    }

    private static FieldInfo Field<T>(string name) => AccessTools.DeclaredField(typeof(T), name);
    private static MethodInfo Method<T>(string name) => AccessTools.DeclaredMethod(typeof(T), name);
    private static HarmonyMethod Patch(string name) => new(typeof(StockCrewLife), name);
}
