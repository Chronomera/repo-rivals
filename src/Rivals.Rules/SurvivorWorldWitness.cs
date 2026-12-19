namespace Rivals.Rules;

public readonly record struct WitnessPosition(float X, float Y, float Z)
{
    public bool Valid => TruckInterior.Finite(X) && TruckInterior.Finite(Y) && TruckInterior.Finite(Z);

    public bool MovedFrom(WitnessPosition prior, float minimum)
    {
        var x = X - prior.X;
        var y = Y - prior.Y;
        var z = Z - prior.Z;
        return Valid && prior.Valid && x * x + y * y + z * z >= minimum * minimum;
    }
}

public readonly record struct SurvivorWorldWitness(int Valuable, int Enemy, Guid Holder, float DamageValue,
    float OriginalValue, WitnessPosition CargoPosition, WitnessPosition EnemyPosition)
{
    public bool Valid => Valuable > 0 && Enemy > 0 && Valuable != Enemy && Holder != Guid.Empty &&
        TruckInterior.Finite(DamageValue) && TruckInterior.Finite(OriginalValue) &&
        DamageValue > 0 && OriginalValue > DamageValue && CargoPosition.Valid && EnemyPosition.Valid;

    public string? Digest(string layout)
    {
        if (!Valid || !new RunSaveStamp(layout, layout).Valid)
            return null;
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(layout);
        writer.Write(Valuable);
        writer.Write(Enemy);
        writer.Write(Holder.ToByteArray());
        writer.Write(DamageValue);
        writer.Write(OriginalValue);
        writer.Flush();
        bytes.Position = 0;
        return RunSaveStamp.Digest(bytes);
    }

    public bool ResumedFrom(SurvivorWorldWitness checkpoint, bool successorControlsBoth) => successorControlsBoth && Valid &&
        checkpoint.Valid && Valuable == checkpoint.Valuable && Enemy == checkpoint.Enemy && Holder == checkpoint.Holder &&
        DamageValue == checkpoint.DamageValue && OriginalValue == checkpoint.OriginalValue &&
        CargoPosition.MovedFrom(checkpoint.CargoPosition, 0.35f) && EnemyPosition.MovedFrom(checkpoint.EnemyPosition, 0.15f);
}
