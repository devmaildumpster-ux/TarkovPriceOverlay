namespace TarkovOverlay.Maps.Compass;

/// <summary>
/// Decides from passive Windows cursor state whether the mouse is locked for first-person mouselook.
/// Tarkov hides the hardware cursor in inventory and menus too (it draws its own cursor), so a hidden cursor
/// alone is not enough: the cursor must also be clipped to a tiny box or pinned at the center of the game window.
/// </summary>
public sealed class CursorLockGate
{
    public const int CenterTolerancePx = 24;
    public const int ReopenTolerancePx = 8;
    public const int MovementTolerancePx = 2;
    public const int PinnedClipPx = 4;
    public const long ReopenCooldownMs = 250;

    private bool _hasPrevious;
    private int _prevX, _prevY;
    private int _anchorX, _anchorY;
    private long? _lastUnlockedAt;

    /// <summary>True when the last sample indicated first-person mouselook.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>Forget all samples (tracking started or stopped).</summary>
    public void Reset()
    {
        _hasPrevious = false;
        _prevX = _prevY = _anchorX = _anchorY = 0;
        _lastUnlockedAt = null;
        IsOpen = false;
    }

    /// <summary>Close the gate and start the cooldown (for example after leaving the game window).</summary>
    public void MarkUnlocked(long nowMs)
    {
        _lastUnlockedAt = nowMs;
        _hasPrevious = false;
        IsOpen = false;
    }

    public bool Update(bool cursorShowing, int cursorX, int cursorY,
        bool hasClipRect, int clipW, int clipH,
        bool hasWindowRect, int winLeft, int winTop, int winRight, int winBottom,
        long nowMs)
    {
        bool hadPrevious = _hasPrevious;
        long dx = (long)cursorX - _prevX, dy = (long)cursorY - _prevY;
        _hasPrevious = true;
        _prevX = cursorX;
        _prevY = cursorY;
        bool moved = hadPrevious && (Math.Abs(dx) > MovementTolerancePx || Math.Abs(dy) > MovementTolerancePx);

        if (cursorShowing) return Unlock(nowMs);

        if (hasClipRect && clipW <= PinnedClipPx && clipH <= PinnedClipPx)
        {
            _lastUnlockedAt = null;
            _anchorX = cursorX;
            _anchorY = cursorY;
            IsOpen = true;
            return true;
        }

        if (!hasWindowRect || winRight <= winLeft || winBottom <= winTop) return Unlock(nowMs);

        long cx = winLeft + ((long)winRight - winLeft) / 2;
        long cy = winTop + ((long)winBottom - winTop) / 2;
        long ox = Math.Abs(cursorX - cx), oy = Math.Abs(cursorY - cy);
        bool outside = ox > CenterTolerancePx || oy > CenterTolerancePx;
        bool atCenter = ox <= MovementTolerancePx && oy <= MovementTolerancePx;
        bool tight = ox <= ReopenTolerancePx && oy <= ReopenTolerancePx;

        if (outside) return Unlock(nowMs);

        if (IsOpen)
        {
            // Compare with the anchor as well, so many 1 px inventory steps cannot drift away unnoticed.
            bool drifted = Math.Abs((long)cursorX - _anchorX) > MovementTolerancePx ||
                           Math.Abs((long)cursorY - _anchorY) > MovementTolerancePx;
            if ((moved || drifted) && !atCenter) return Unlock(nowMs);
            if (atCenter)
            {
                _anchorX = (int)cx;
                _anchorY = (int)cy;
            }
            return true;
        }

        if (_lastUnlockedAt is not long unlockedAt)
        {
            // First sample after a reset.
            _anchorX = cursorX;
            _anchorY = cursorY;
            IsOpen = true;
            return true;
        }

        // Moving around near the center is still inventory use. Landing exactly on the center may be the game
        // recentering the cursor, so it does not restart the cooldown, but it must be followed by a stationary sample.
        if (moved && !atCenter) return Unlock(nowMs);

        if (nowMs - unlockedAt < ReopenCooldownMs) return false;
        if (!tight || !hadPrevious || moved) return false;

        _lastUnlockedAt = null;
        _anchorX = cursorX;
        _anchorY = cursorY;
        IsOpen = true;
        return true;
    }

    private bool Unlock(long nowMs)
    {
        _lastUnlockedAt = nowMs;
        IsOpen = false;
        return false;
    }
}
