// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Hunt;
using SSMP.Game.World;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// What a hunter of a match sees of the runners' run: the cocoons, bodies and carriers in their room, or in the room
/// they watch. They only look: no map, no news, no prompts and nothing to hit.
/// </summary>
internal partial class RunManager {
    private RunStatus? _sights;

    private bool Looking => _sights != null && _loaded && !Active && HuntLink.Current.IsHunter &&
                            HuntLink.Current.Status?.Phase is HuntPhase.Running or HuntPhase.Paused &&
                            global::GameManager.SilentInstance != null;

    /// <summary>The state whose cocoons and bodies are shown here.</summary>
    private RunStatus? Seen => Active ? _status : Looking ? _sights : null;

    private void OnSights(RunStatus sights) {
        if (_sights != null && sights.Number < _sights.Number) return;

        var before = _sights;
        _sights = sights;
        TestEventLog.Log(
            "run_sights", ("scene", sights.Scene),
            ("cocoons", sights.Cocoons.Select(c => $"{c.Character}:{c.Scene}:{c.BodyScene}:{c.Carrier}").ToList())
        );
        // One that comes up in the room she is in comes from a death that is still to be seen
        if (before?.Scene != sights.Scene) return;

        var until = Time.unscaledTime + BossDeathManager.DeathSeconds();
        foreach (var cocoon in sights.Cocoons) {
            if (before.Cocoons.All(c => c.Character != cocoon.Character)) _forming[cocoon.Character] = until;
        }
    }
}
