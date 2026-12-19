namespace Rivals.Rules;

public enum RivalsTestMode { Off, Solo, Live }

public sealed class TestModeSelection(bool debugMenuEnabled)
{
    public bool DebugMenuEnabled { get; } = debugMenuEnabled;
    public RivalsTestMode Current { get; private set; } = RivalsTestMode.Off;
    public RivalsTestMode? Pending { get; private set; }

    public RivalsTestMode StartupMode(bool preferSolo, bool preferLive)
    {
        if (DebugMenuEnabled && preferSolo)
            return RivalsTestMode.Solo;
        return preferLive || !DebugMenuEnabled ? RivalsTestMode.Live : RivalsTestMode.Off;
    }

    public bool Allows(RivalsTestMode mode) => mode != RivalsTestMode.Solo || DebugMenuEnabled;

    public bool Request(RivalsTestMode mode, bool pairing)
    {
        if (!Allows(mode))
            return false;
        if (mode == Current)
        {
            Pending = null;
            return true;
        }
        if (pairing)
            return false;
        Pending = mode;
        return true;
    }

    public RivalsTestMode? Ready(bool staging, bool pairing) => staging && !pairing ? Pending : null;

    public void Applied(RivalsTestMode mode)
    {
        if (!Allows(mode))
            throw new InvalidOperationException("The solo debug mode is disabled.");
        Current = mode;
        Pending = null;
    }
}
