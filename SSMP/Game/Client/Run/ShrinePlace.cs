// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The player of a copy that binds at a crest shrine stands where they inspected the body, while the shrine plays its
/// stand-in on the body, at a place that is fixed in the scene. The copy is drawn there, from this game's own shrine,
/// for as long as it is fed each frame.
/// </summary>
internal class ShrinePlace : MonoBehaviour {
    private const float HungrySeconds = 0.1f;

    private Vector3 _home, _at;
    private float _fed;

    /// <summary>Hold the copy on the body; nothing happens in a room without the shrine.</summary>
    public static void Hold(GameObject who, bool leaping) {
        var shrine = GameObject.Find("Crest Get Shrine");
        if (shrine == null) return;

        var standIn = shrine.transform.Find("Crest Get Hornet");
        var height = shrine.GetComponents<PlayMakerFSM>()
                           .FirstOrDefault(f => f.FsmName == "Control")
                           ?.FsmVariables.FindFsmFloat(leaping ? "Stab Antic Y" : "Stab Y");
        if (standIn == null || height == null || height.Value == 0f) return;

        if (!who.TryGetComponent<ShrinePlace>(out var place)) {
            place = who.AddComponent<ShrinePlace>();
            place._home = who.transform.localPosition;
        }

        place._at = new Vector3(standIn.position.x, height.Value, who.transform.position.z);
        place._fed = Time.time;
    }

    private void LateUpdate() {
        if (Time.time - _fed > HungrySeconds) {
            Destroy(this);
            return;
        }

        transform.position = _at;
    }

    private void OnDestroy() => transform.localPosition = _home;
}
