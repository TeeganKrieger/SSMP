// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Game.Client;

/// <summary>
/// Notices a player whom hits keep reaching without costing health for longer than the game's own moments of safety
/// last. Says so once per such spell.
/// </summary>
internal sealed class IgnoredHits {
    /// <summary>Longer than the invulnerability after a hit, a dash through an enemy or a parry.</summary>
    private const float Seconds = 5f;

    /// <summary>After this long without a hit a new spell begins.</summary>
    private const float Gap = 10f;

    private float _first = -1f;
    private float _last;
    private bool _said;

    public int Count { get; private set; }

    /// <summary>A hit reached the player. True if the spell of ignored hits is to be said now.</summary>
    public bool Note(float now, bool lostHealth) {
        if (lostHealth) {
            _first = -1f;
            return false;
        }

        if (_first < 0f || now - _last > Gap) {
            _first = now;
            _said = false;
            Count = 0;
        }

        _last = now;
        Count++;
        if (_said || Count < 3 || now - _first < Seconds) return false;

        _said = true;
        return true;
    }
}
