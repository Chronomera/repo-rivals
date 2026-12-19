using System.Diagnostics;

namespace Rivals.Rules;

// The record accepts game counters and symbolic enum/boolean values only. All labels are code-owned.
public sealed class Trace : IDisposable
{
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly TextWriter output;
    private readonly int limit;
    private int sequence;

    public Trace(TextWriter output, int limit)
    {
        this.output = output ?? throw new ArgumentNullException(nameof(output));
        this.limit = limit >= 2 ? limit : throw new ArgumentOutOfRangeException(nameof(limit));
    }

    public bool HasSpace => sequence < limit;

    public void Write(string eventName, string phase, string role, int frame, int room, int scene,
        int objectId, int view, int players, int masterActor, params (string Key, int Value)[] counters)
    {
        if (!HasSpace)
            return;

        sequence++;
        var capped = sequence == limit;
        // Numeric diagnostics never read lobby names, paths, Steam identifiers or argument strings.
        var fields = counters.Select(counter => FormattableString.Invariant($",\"{counter.Key}\":{counter.Value}"));
        output.WriteLine(FormattableString.Invariant(
            $"{{\"seq\":{sequence},\"us\":{clock.ElapsedTicks * (1_000_000d / Stopwatch.Frequency):0},\"frame\":{frame},\"event\":\"{(capped ? "trace_limit" : eventName)}\",\"phase\":\"{phase}\",\"role\":\"{role}\",\"room\":{room},\"scene\":{scene},\"crew\":null,\"encounter\":null,\"epoch\":null,\"object\":{objectId},\"view\":{view},\"players\":{players},\"masterActor\":{masterActor}{(capped ? "" : string.Concat(fields))}}}"));
    }

    public void Flush() => output.Flush();

    public void Dispose() => output.Dispose();
}
