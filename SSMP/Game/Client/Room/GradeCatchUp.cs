// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Reflection;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// A room's colour and light can depend on how close the hero is to a grade marker. The game writes a new mix to the
/// screen while the hero walks through the ring around the marker. A player who is set down past that ring (joining a
/// fight, being teleported) gets the new number but not the picture, and keeps the light of where they came from.
/// </summary>
internal class GradeCatchUp {
    private static readonly FieldInfo? Shown =
        typeof(SceneColorManager).GetField("lastFactor", BindingFlags.Instance | BindingFlags.NonPublic);

    public void Update() {
        var cameras = GameCameras.SilentInstance;
        var colours = cameras == null ? null : cameras.sceneColorManager;
        // While a marker is active the game writes the mix every frame by itself
        if (colours == null || colours.MarkerActive || Shown?.GetValue(colours) is not float shown ||
            Mathf.Abs(colours.Factor - shown) <= Mathf.Epsilon) {
            return;
        }

        colours.UpdateScript();

        // Without its curves component it writes nothing, and this would be said every frame
        if (Shown.GetValue(colours) is float now && Mathf.Abs(colours.Factor - now) <= Mathf.Epsilon) {
            TestEventLog.Log(
                "grade_factor_applied",
                ("scene", SceneUtil.GetCurrentSceneName()), ("from", shown), ("to", now)
            );
        }
    }
}
