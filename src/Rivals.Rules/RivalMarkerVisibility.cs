namespace Rivals.Rules;

public static class RivalMarkerVisibility
{
    public const float MaximumDistance = 13f;
    public const float TruckDoorOffset = 3.5f;
    public const float LabelStart = 5f;
    public const float FullLabelDistance = 3.2f;
    private const float FullMarkerDistance = 11f;

    public static (float Dot, float Label) At(float distance, bool clearView)
    {
        if (!clearView || !TruckInterior.Finite(distance) || distance < 0 || distance >= MaximumDistance)
            return default;
        var visible = Math.Min(1f, (MaximumDistance - distance) / (MaximumDistance - FullMarkerDistance));
        var proximity = Math.Min(1f, Math.Max(0f, (LabelStart - distance) / (LabelStart - FullLabelDistance)));
        var label = proximity * proximity * (3f - 2f * proximity);
        return (visible * (1f - label), visible * label);
    }
}
