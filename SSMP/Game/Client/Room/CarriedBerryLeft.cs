// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// A Mossberry for who has not had it yet, when its carrier is not there. The game keeps the carrier away from who has
/// the berry, and the enemies of a room are the scene host's: with a host who has it, or after a kill from before this
/// player came in, the others would find nothing. The carrier's own pickup is then put where the carrier is. Its flag is
/// each player's own, so each gets it once.
/// </summary>
internal class CarriedBerryLeft {
    private const string FlagEnd = "AspidBerryCollected";
    private const string PickupName = "Mossberry Pickup";

    private static readonly HashSet<string> Rooms = ["Bonetown", "Bone_01b", "Bone_05b", "Bonegrave"];

    private float _nextCheck;
    private int _missed;
    private bool _done;

    public void Clear() {
        // The enemies of the scene host take a moment to arrive
        _nextCheck = Time.unscaledTime + 3f;
        _missed = 0;
        _done = false;
    }

    /// <summary>Once a frame.</summary>
    public void Update() {
        if (_done || Time.unscaledTime < _nextCheck) return;

        _nextCheck = Time.unscaledTime + 1f;
        if (!Rooms.Contains(SceneManager.GetActiveScene().name) || PlayerData.instance == null) {
            _done = true;
            return;
        }

        var carriers = Object.FindObjectsByType<DeactivateIfPlayerdataTrue>(
                                  FindObjectsInactive.Include, FindObjectsSortMode.None
                              )
                             .Where(c => c.boolName.EndsWith(FlagEnd) && !PlayerData.instance.GetBool(c.boolName))
                             // Not the variant of a part of the room that is switched off
                             .Where(c => c.transform.parent == null || c.transform.parent.gameObject.activeInHierarchy)
                             .ToList();
        if (carriers.Count == 0 || carriers.Any(IsThere) || Object
                .FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None).Any(f => f.name == PickupName)) {
            _missed = 0;
            return;
        }

        // Twice in a row: not in the moment between a kill and its drop
        if (++_missed < 2) return;

        _done = true;
        // The room's own object has its pickup untouched, the scene host's copy of it knows where it was last
        var pickup = carriers.OrderBy(c => c.name.EndsWith("(Clone)"))
                             .Select(c => c.transform.Find(PickupName))
                             .FirstOrDefault(child => child != null);
        if (pickup == null) return;

        var last = carriers.OrderByDescending(c => c.name.EndsWith("(Clone)")).First().transform.position;
        pickup.SetParent(null, true);
        pickup.position = new Vector3(last.x, last.y, pickup.position.z);
        if (pickup.TryGetComponent<Rigidbody2D>(out var body)) body.bodyType = RigidbodyType2D.Dynamic;
        pickup.gameObject.SetActive(true);
        TestEventLog.Log("carried_berry_left", ("x", last.x), ("y", last.y));
    }

    private static bool IsThere(DeactivateIfPlayerdataTrue carrier) =>
        carrier.gameObject.activeInHierarchy &&
        !(carrier.TryGetComponent<HealthManager>(out var health) && health.isDead);
}
