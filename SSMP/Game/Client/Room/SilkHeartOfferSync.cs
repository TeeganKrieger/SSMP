// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The Silk Heart in the room of its boss. It is switched on by the room FSM at the end of the fight, which only gets
/// there for the scene host where it waits for the boss (Unravelled, Lace): the others never saw their heart. The scene
/// host says that its heart is there, and everybody else switches on their own: as with Bell Beast, each player takes
/// it for themselves, with their own memory. A heart too many is left out by <see cref="Reward.SilkHearts"/>.
/// </summary>
internal class SilkHeartOfferSync {
    public const string PulseType = "silkheart";

    private const string MemoryVariable = "Memory Scene";
    private const string MemoryPrefix = "Memory_Silk_Heart_";

    /// <summary>The rooms of the three heart bosses.</summary>
    private static readonly HashSet<string> Rooms = ["Bone_05", "Song_Tower_01", "Ward_02"];

    /// <summary>States of the heart in which this player has taken it.</summary>
    private static readonly HashSet<string> TakenStates = [
        "Take Control", "Hero Face R", "Hero Face L", "Shatter", "Suck", "Wipe", "Memory?", "Fade Audio Down",
        "Memory Scene", "Set Data", "Drop To Place", "Fade Return", "Up Pause", "Continued", "Collected"
    ];

    private readonly EntityManager _entityManager;
    private readonly Action<string> _send;

    /// <summary>
    /// Rooms whose heart this player took. Kept over room loads: the memory comes back to the room, where the heart
    /// must not be switched on in the middle of the way back.
    /// </summary>
    private readonly HashSet<string> _taken = [];

    private PlayMakerFSM? _heart;
    private bool _offered;
    private bool _said;
    private float _shownSince;
    private float _nextCheck;
    private float _nextSend;

    public SilkHeartOfferSync(EntityManager entityManager, Action<string> send) {
        _entityManager = entityManager;
        _send = send;
    }

    public void Clear() {
        _heart = null;
        _offered = false;
        _said = false;
        _shownSince = 0f;
    }

    public void Forget() {
        _taken.Clear();
        Clear();
    }

    /// <summary>The scene host's heart is there.</summary>
    public void OnMessage() => _offered = true;

    public void Update() {
        if (Time.unscaledTime < _nextCheck) return;

        _nextCheck = Time.unscaledTime + 0.5f;
        var scene = SceneUtil.GetCurrentSceneName();
        if (!Rooms.Contains(scene)) return;

        if (_heart == null) _heart = FindHeart();
        if (_heart == null) return;

        var shown = _heart.gameObject.activeInHierarchy;
        if (shown && TakenStates.Contains(_heart.ActiveStateName) && _taken.Add(scene)) {
            TestEventLog.Log("silk_heart_taken", ("scene", scene));
        }

        if (!shown) {
            _shownSince = 0f;
        } else if (_shownSince <= 0f) {
            _shownSince = Time.unscaledTime;
        }

        // Not at once: while the room loads the heart is on until the room switches it off
        if (_entityManager.IsSceneHost && shown && Time.unscaledTime - _shownSince >= 1f) {
            if (Time.unscaledTime < _nextSend) return;

            _nextSend = Time.unscaledTime + 2f;
            _send(PulseType);
            if (!_said) TestEventLog.Log("silk_heart_offered", ("scene", scene));
            _said = true;
            return;
        }

        var hero = HeroController.SilentInstance;
        if (!_offered || shown || _taken.Contains(scene) || hero == null || !hero.acceptingInput ||
            hero.controlReqlinquished) return;

        _offered = false;
        _heart.gameObject.SetActive(true);
        TestEventLog.Log(
            "silk_heart_shown", ("scene", scene), ("object", _heart.gameObject.name),
            ("active", _heart.gameObject.activeInHierarchy)
        );
    }

    /// <summary>Whether a heart lies in this room that this player's game shows and they have not taken.</summary>
    public static bool Waits() {
        if (!Rooms.Contains(SceneUtil.GetCurrentSceneName())) return false;

        var heart = FindHeart();
        return heart != null && heart.gameObject.activeInHierarchy && !TakenStates.Contains(heart.ActiveStateName);
    }

    private static PlayMakerFSM? FindHeart() {
        // It lies in the room's additive boss scene ("Bone_05_boss"), not in the room itself
        var scene = SceneManager.GetActiveScene().name;
        return Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .FirstOrDefault(
                fsm => fsm.gameObject.scene.name?.StartsWith(scene, StringComparison.Ordinal) == true &&
                       fsm.FsmVariables.StringVariables.Any(
                           v => v.Name == MemoryVariable &&
                                v.Value?.StartsWith(MemoryPrefix, StringComparison.Ordinal) == true
                       ) &&
                       fsm.FsmStates.Any(s => s.Name == "Take Control")
            );
    }
}
