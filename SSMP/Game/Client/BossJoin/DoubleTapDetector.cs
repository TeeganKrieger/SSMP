// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Game.Client.BossJoin;

/// <summary>
/// Tells a double tap of a button from playing with it: two presses shortly after each other, the first one short and
/// started while the hero was controllable. The second press may find the hero busy, the first tap starts the
/// instrument.
/// </summary>
internal class DoubleTapDetector {
    /// <summary>Longest time from the first press to the second.</summary>
    private const float WindowSeconds = 0.35f;

    /// <summary>Longest first press that is still a tap.</summary>
    private const float TapSeconds = 0.25f;

    private float _firstPress = -1f;
    private bool _held;

    public void Reset() {
        _firstPress = -1f;
        _held = false;
    }

    /// <summary>
    /// Call every frame.
    /// </summary>
    /// <param name="pressed">The button went down in this frame.</param>
    /// <param name="down">The button is down.</param>
    /// <param name="wasControllable">The hero was controllable in the frame before (the press itself may end it).
    /// </param>
    /// <param name="now">The time in seconds.</param>
    /// <returns>Whether this press completes a double tap.</returns>
    public bool Update(bool pressed, bool down, bool wasControllable, float now) {
        if (_held) {
            if (now - _firstPress > TapSeconds && down) {
                // Held: the player plays
                _firstPress = -1f;
                _held = false;
            } else if (!down) {
                _held = false;
            }
        }

        if (!pressed) return false;

        if (_firstPress >= 0f && now - _firstPress <= WindowSeconds) {
            Reset();
            return true;
        }

        _firstPress = wasControllable ? now : -1f;
        _held = wasControllable;
        return false;
    }
}
