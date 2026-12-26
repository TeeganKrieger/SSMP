// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The bodies of the dead in this room: one for every cocoon whose character lies here, also while it is carried, and
/// until the revived player is there again.
/// </summary>
internal partial class RunManager {
    /// <summary>The longest a body waits for its revived player to appear.</summary>
    private const float ArriveSeconds = 10f;

    /// <summary>How high a cocoon hangs over the body under it, and the least under a low ceiling.</summary>
    private const float HangHigh = 1.8f, HangLow = 0.7f;

    private readonly Dictionary<string, BodyVisual> _bodies = new();

    /// <summary>Bodies whose cocoon is gone and whose player lives again, and until when they wait.</summary>
    private readonly Dictionary<string, float> _arriving = new();

    /// <summary>How long a bound body is seen at least, while the light goes into it.</summary>
    private const float BoundSeconds = 3.2f;

    /// <summary>Who carried the cocoon of each body that lies here.</summary>
    private readonly Dictionary<string, ushort?> _boundBy = new();

    private void UpdateBodies(string scene) {
        var wanted = new HashSet<string>();
        foreach (var cocoon in _status!.Cocoons) {
            if (cocoon.BodyScene != scene || Forming(cocoon.Character)) continue;

            wanted.Add(cocoon.Character);
            _arriving.Remove(cocoon.Character);
            _boundBy[cocoon.Character] = cocoon.Carrier;
            var spot = new Vector2(cocoon.BodyX, cocoon.BodyY);
            if (_bodies.TryGetValue(cocoon.Character, out var body) && body != null && !body.Dissolving) {
                if (Vector2.Distance(body.Spot, spot) < 0.1f) continue;

                Object.Destroy(body.gameObject);
            }

            if (BodyVisual.Create(cocoon.Name, CrestOf(cocoon.Character), spot) is not { } made) continue;

            _bodies[cocoon.Character] = made;
            TestEventLog.Log(
                "body_shown", ("character", cocoon.Character), ("scene", scene), ("x", spot.x), ("y", spot.y)
            );
        }

        foreach (var id in _bodies.Keys.Where(id => !wanted.Contains(id)).ToList()) {
            var body = _bodies[id];
            if (body == null || body.Dissolving) {
                _bodies.Remove(id);
                continue;
            }

            var character = _status.Characters.FirstOrDefault(c => c.Id == id);
            var revived = character is { Life: LifeState.Alive };
            if (revived) {
                if (!_arriving.TryGetValue(id, out var until)) {
                    _arriving[id] = until = Time.unscaledTime + ArriveSeconds;
                    // The light of the cocoon leaves who carried it and goes into the body
                    if (_boundBy.TryGetValue(id, out var carrier) && carrier is { } from &&
                        CarrierTransform(from) is { } at) {
                        Take.Show(null, at.position, null, body.transform, true);
                    }
                }

                // Until they are there to be seen
                var seen = character!.Player is not { } player ||
                           character.Wake == null && CarrierTransform(player) != null;
                if (Time.unscaledTime < until && (Time.unscaledTime < until - ArriveSeconds + BoundSeconds || !seen)) {
                    continue;
                }
            }

            body.Dissolve(false);
            _arriving.Remove(id);
            _bodies.Remove(id);
            TestEventLog.Log("body_gone", ("character", id), ("revived", revived));
        }
    }

    private string CrestOf(string character) {
        var player = _status?.Characters.FirstOrDefault(c => c.Id == character)?.Player;
        return player is { } id && _playerData.TryGetValue(id, out var data) ? data.CrestType.ToString() : "";
    }

    private void ClearBodies() {
        foreach (var body in _bodies.Values) {
            if (body != null) Object.Destroy(body.gameObject);
        }

        _bodies.Clear();
        _arriving.Clear();
        _boundBy.Clear();
    }

    /// <summary>
    /// Where a cocoon at this place is seen: raised over a body that lies under it, so far that its lower end is above
    /// her, less under a low ceiling.
    /// </summary>
    private static Vector2 Hung(Vector2 cocoon, Vector2 body) {
        if (Mathf.Abs(cocoon.x - body.x) > 1.5f || Mathf.Abs(cocoon.y - body.y) > 1.5f) return cocoon;

        var high = Helper.IsRayHittingNoTriggers(cocoon, Vector2.up, HangHigh + 1.3f, 1 << 8, out var hit)
            ? Mathf.Clamp(hit.distance - 1.3f, HangLow, HangHigh)
            : HangHigh;
        return cocoon + Vector2.up * high;
    }
}
