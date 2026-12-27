// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Game.Client.Run;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The binding of a body at a crest shrine, shown to the others in the room. The shrine hides the hero and plays with a
/// stand-in of its own, which only the player who binds has. The others draw that player as they draw somebody who binds
/// a fallen player (<see cref="BindLook"/>): a picture with its sounds, so that their own shrine stays untouched.
/// </summary>
internal class CrestShrineShow {
    private const string ShrineObject = "Crest Get Shrine";

    private PlayMakerFSM? _shrine;
    private float _lookAt;
    private string _state = "";
    private int _binds;
    private float _sayAgain;

    public void Clear() {
        _shrine = null;
        _lookAt = 0f;
        _state = "";
        _binds = 0;
    }

    /// <summary>Once a frame.</summary>
    /// <param name="send">Tells the others the phase and how many binds there were.</param>
    public void Update(System.Action<BindPhase, int> send) {
        // By name, once a second: cheap, and the shrine may be switched on after the room has loaded
        if (_shrine == null && Time.unscaledTime >= _lookAt) {
            _lookAt = Time.unscaledTime + 1f;
            var found = GameObject.Find(ShrineObject);
            if (found != null) {
                _shrine = found.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control");
            }
        }

        if (_shrine == null) return;

        if (_shrine.ActiveStateName == _state) {
            // Waiting for a press: said again for who comes in meanwhile. A repeated hang has no new sound
            if (_state is "Can Bind" or "Rebind Ready" && Time.unscaledTime >= _sayAgain) {
                _sayAgain = Time.unscaledTime + 2f;
                send(BindPhase.Hang, _binds);
            }

            return;
        }

        _state = _shrine.ActiveStateName;
        BindPhase? phase = _state switch {
            "Jump Up" => BindPhase.Jump,
            "Stab Down" => BindPhase.Stab,
            "Stab Land" or "Rebind Ready" => BindPhase.Hang,
            "Bind" => BindPhase.Bind,
            "Bind Burst" or "Final Bind Burst" => BindPhase.Burst,
            _ => null
        };
        if (phase is not { } shown) return;

        if (shown == BindPhase.Jump) _binds = 0;
        if (shown == BindPhase.Bind) _binds++;
        send(shown, _binds);
        TestEventLog.Log(
            "crest_shrine_show_sent", ("state", _state), ("phase", shown.ToString()), ("binds", _binds)
        );
    }
}
