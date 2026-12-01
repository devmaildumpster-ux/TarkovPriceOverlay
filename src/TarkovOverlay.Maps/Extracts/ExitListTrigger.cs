namespace TarkovOverlay.Maps.Extracts;

/// <summary>
/// 1.4.1: decides when a double-tap of O should start (or re-run) an exit-list read.
/// A single O in Tarkov only shows the raid timer; the extract list appears on a double-tap.
/// Pure timing logic so it can be unit-tested without Win32.
/// </summary>
public sealed class ExitListTrigger
{
    public static readonly TimeSpan DoubleTapWindow = TimeSpan.FromMilliseconds(500);

    public enum Action { None, Started, Retrigger }

    private DateTimeOffset? _firstTap;
    private bool _wasDown;

    /// <summary>
    /// <paramref name="down"/> is the current high bit (0x8000). <paramref name="latched"/> is the
    /// "pressed since last query" bit (0x0001), so a tap that started and ended between polls is not missed.
    /// </summary>
    public Action Observe(DateTimeOffset now, bool down, bool latched, bool busy)
    {
        // Rising edge, or a complete press that happened entirely between polls (latched, now up).
        bool pressed = (down && !_wasDown) || (latched && !down);
        _wasDown = down;

        if (_firstTap is { } armed && now - armed > DoubleTapWindow)
            _firstTap = null;

        if (!pressed) return Action.None;

        if (_firstTap is { } first && now - first <= DoubleTapWindow)
        {
            _firstTap = null;
            return busy ? Action.Retrigger : Action.Started;
        }

        _firstTap = now;
        return Action.None;
    }

    public void Reset()
    {
        _firstTap = null;
        _wasDown = false;
    }
}
