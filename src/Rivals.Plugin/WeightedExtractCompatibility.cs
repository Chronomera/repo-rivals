namespace Rivals.Plugin;

// Optional public boundary. Weighted Extract has no build dependency on Rivals.
public static class WeightedExtractCompatibility
{
    public static bool InSharedMission() => StockMissionBootstrap.InSharedGeneration;
    public static bool IsAuthority() => StockExtractionHooks.BonusLiftAuthority?.IsBonusAuthority == true;
    public static bool CanStartLift() => StockExtractionHooks.BonusLiftAuthority?.IsBonusLiftReady == true;
    public static bool CargoClaimed(int view) => StockExtractionHooks.BonusLiftAuthority?.IsCargoClaimed(view) == true;
    public static int ActivatingActor(PhysGrabObject cargo) => StockExtractionHooks.BonusLiftAuthority?.ActivatingActor(cargo) ?? 0;
    public static int CrewSide(int actor) => StockExtractionHooks.BonusLiftAuthority?.BonusCrewSide(actor) ?? 0;
    public static bool Reserve(int actor, int[] views, int[] dollars) =>
        StockExtractionHooks.BonusLiftAuthority?.ReserveBonusLift(actor, views, dollars) == true;
    public static bool Complete() => StockExtractionHooks.BonusLiftAuthority?.CompleteBonusLift() == true;
    public static int[] TramCrewActors() => StockExtractionHooks.BonusLiftAuthority?.TramCrewActors() ?? Array.Empty<int>();
    public static bool ReserveTram(int actor, int[] views, int[] dollars) =>
        StockExtractionHooks.BonusLiftAuthority?.ReserveTram(actor, views, dollars) == true;
    public static bool CompleteTram(int actor) => StockExtractionHooks.BonusLiftAuthority?.CompleteTram(actor) == true;
    public static int GetSettlementProtocol() => StockCrewExtraction.BonusSettlementProtocol;
    public static int NextShipmentSequence() => StockExtractionHooks.BonusLiftAuthority?.NextBonusShipmentSequence ?? 0;
    public static bool CanStartShipment(int actor, int sequence) =>
        StockExtractionHooks.BonusLiftAuthority?.CanStartShipment(actor, sequence) == true;
    public static bool ReserveShipment(int actor, int sequence, int[] views, int[] rawDollars, int payoutBasisPoints) =>
        StockExtractionHooks.BonusLiftAuthority?.ReserveShipment(actor, sequence, views, rawDollars, payoutBasisPoints) == true;
    public static bool CompleteShipment(int sequence) =>
        StockExtractionHooks.BonusLiftAuthority?.CompleteShipment(sequence) == true;
    public static bool ReserveTramScaled(int actor, int[] views, int[] rawDollars, int payoutBasisPoints) =>
        StockExtractionHooks.BonusLiftAuthority?.ReserveTramScaled(actor, views, rawDollars, payoutBasisPoints) == true;
}
