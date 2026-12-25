namespace BAP.Core.Services;

/// <summary>
/// The app-wide "Stop everything" latch. While closed, no hub accepts a command that
/// would move something. Only an explicit <see cref="Open"/> lets trains move again.
/// </summary>
public sealed class MotionGate
{
    private volatile bool _isClosed;

    public bool IsClosed => _isClosed;

    public void Close() => _isClosed = true;

    public void Open() => _isClosed = false;
}
