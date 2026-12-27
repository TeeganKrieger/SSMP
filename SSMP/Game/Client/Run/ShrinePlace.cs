// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The mark of a copy that is drawn binding at a crest shrine, for as long as it is fed each frame. Its player's own
/// hero is hidden meanwhile and stands where she inspected the body; the copy must be seen all the same
/// (<see cref="Entity.HeroHiddenSync"/>), and on the body, where the shrine of this game has its stand-in. Who has that
/// crest already has the shrine switched off; its place in the scene holds all the same.
/// </summary>
internal class ShrinePlace : MonoBehaviour {
    private const float HungrySeconds = 0.1f;

    /// <summary>The leap starts this far above the stab, as the shrine reckons it.</summary>
    private const float LeapHeight = 2.25f;

    private static Transform? _standIn;
    private static int _lookedIn;

    private Vector3 _home, _at;
    private bool _hasPlace;
    private float _fed;

    public static void Hold(GameObject who, bool leaping) {
        if (!who.TryGetComponent<ShrinePlace>(out var place)) {
            place = who.AddComponent<ShrinePlace>();
            place._home = who.transform.localPosition;
        }

        var standIn = StandIn();
        place._hasPlace = standIn != null;
        if (standIn != null) {
            place._at = new Vector3(
                standIn.position.x, standIn.position.y + (leaping ? LeapHeight : 0f), who.transform.position.z
            );
        }

        place._fed = Time.time;
    }

    /// <summary>Looked for once in a room, switched off or not.</summary>
    private static Transform? StandIn() {
        var scene = SceneManager.GetActiveScene().handle;
        if (scene == _lookedIn) return _standIn;

        _lookedIn = scene;
        _standIn = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                         .FirstOrDefault(f => f.name == "Crest Get Shrine" && f.FsmName == "Control")
                         ?.transform.Find("Crest Get Hornet");
        return _standIn;
    }

    private void LateUpdate() {
        if (Time.time - _fed > HungrySeconds) {
            Destroy(this);
            return;
        }

        if (_hasPlace) transform.position = _at;
    }

    private void OnDestroy() => transform.localPosition = _home;
}
