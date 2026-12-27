// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The bodies of the dead in this room: one for every cocoon whose character lies here, also while it is carried, and
/// until the revived player is there again.
/// </summary>
internal partial class RunManager {
    /// <summary>
    /// The longest a body stays for a connected player who is alive again but not yet seen: until the white of who
    /// bound it begins to fade.
    /// </summary>
    private const float ArriveSeconds = BindShow.WhiteAfterSendSeconds + BindShow.WhiteSeconds;

    /// <summary>How high a cocoon hangs over the body under it, and the least under a low ceiling.</summary>
    private const float HangHigh = 1.8f, HangLow = 0.7f;

    private readonly Dictionary<string, BodyVisual> _bodies = new();

    /// <summary>Bodies whose cocoon is gone and whose player lives again, and until when they wait.</summary>
    private readonly Dictionary<string, float> _arriving = new();

    /// <summary>How long a bound body is seen at least, while the light goes into it.</summary>
    private const float BoundSeconds = 3.2f;

    /// <summary>Who carried the cocoon of each body that lies here.</summary>
    private readonly Dictionary<string, ushort?> _boundBy = new();

    private void UpdateBodies(RunStatus status, string scene) {
        var wanted = new HashSet<string>();
        foreach (var cocoon in status.Cocoons) {
            if (cocoon.BodyScene != scene || Forming(cocoon.Character)) continue;

            wanted.Add(cocoon.Character);
            _arriving.Remove(cocoon.Character);
            _boundBy[cocoon.Character] = cocoon.Carrier;
            var spot = new Vector2(cocoon.BodyX, cocoon.BodyY);
            if (_bodies.TryGetValue(cocoon.Character, out var body) && body != null && !body.Dissolving) {
                // A hunter gets no word of whose it is
                if (!status.Onlooking) body.SetName(NameOf(cocoon.Character, cocoon.Name));
                // Not under the names of who binds it
                body.ShowName(!status.Onlooking &&
                    (_bindShow is not { Running: true } show || show.Character != cocoon.Character),
                    !BindLight.Near(body.Spot));
                if (Vector2.Distance(body.Spot, spot) < 0.1f) continue;

                Object.Destroy(body.gameObject);
            }

            var label = status.Onlooking ? "" : NameOf(cocoon.Character, cocoon.Name);
            if (BodyVisual.Create(label, CrestOf(cocoon.Character), spot) is not { } made) continue;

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

            var character = status.Characters.FirstOrDefault(c => c.Id == id);
            var revived = character is { Life: LifeState.Alive };
            if (revived) {
                body.ShowName(false, false);
                var online = character!.Player != null;
                if (!_arriving.TryGetValue(id, out var until)) {
                    _arriving[id] = until = Time.unscaledTime + (online ? ArriveSeconds : BoundSeconds);
                    // Nobody will rise here: the light of the cocoon leaves who carried it and goes into the body
                    if (!online && !status.Onlooking && _boundBy.TryGetValue(id, out var carrier) && carrier is { } from &&
                        CarrierTransform(from) is { } at) {
                        Take.Show(null, at.position, null, body.transform, true);
                    }
                }

                // The real one takes its place as soon as they lie there
                var there = online && (character.Wake == null || CarrierTransform(character.Player!.Value) != null);
                if (!there && Time.unscaledTime < until) continue;

                if (online) Object.Destroy(body.gameObject);
                else body.Dissolve(false);
            } else {
                body.Dissolve(false);
            }

            _arriving.Remove(id);
            _bodies.Remove(id);
            TestEventLog.Log("body_gone", ("character", id), ("revived", revived));
        }
    }

    /// <summary>The name over somebody who is connected, else that of the character.</summary>
    private string NameOf(string character, string characterName) {
        var player = Seen?.Characters.FirstOrDefault(c => c.Id == character)?.Player;
        if (player is not { } id) return characterName;

        if (id == OwnPlayer) return OwnName() is { Length: > 0 } own ? own : characterName;

        return _playerData.TryGetValue(id, out var data) ? data.Username : characterName;
    }

    /// <summary>The name of the own player, as the others see it.</summary>
    public Func<string> OwnName = () => "";

    private string CrestOf(string character) {
        var player = Seen?.Characters.FirstOrDefault(c => c.Id == character)?.Player;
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
