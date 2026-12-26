// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Game.Client.Save;

/// <summary>
/// The Bell Beast has one place for everybody (<c>FastTravelNPCLocation</c>), set by whoever calls or rides it. The
/// station of a room reads it once, as the room loads, and the one the player rides to only plays her arrival if the
/// place is still that station. So a place from another player waits while the own player is on a ride.
/// </summary>
internal sealed class BeastPlace {
    public const string Field = "FastTravelNPCLocation";

    private byte[]? _waiting;

    /// <summary>Whether a value of another player has to wait; it is kept until the ride is over.</summary>
    /// <param name="riding">Whether the own player is on a ride.</param>
    /// <param name="value">The encoded value.</param>
    public bool Park(bool riding, byte[] value) {
        // The newest one counts, also if it needs no waiting
        _waiting = riding ? value : null;
        return riding;
    }

    /// <summary>The own player moved the beast: what waited is older.</summary>
    public void OwnSent() => _waiting = null;

    /// <summary>The value that waited, once the ride is over, else null.</summary>
    public byte[]? Take(bool riding) {
        if (riding) return null;

        var value = _waiting;
        _waiting = null;
        return value;
    }
}
