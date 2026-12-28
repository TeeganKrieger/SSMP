// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// The duel with Pinstress is accepted by one player, and only their Pinstress hears that it ended: for the others she
/// stays asleep in the snow, so they get neither her talk nor her gift. Everyone who saw the duel end gets her as the
/// one who accepted has her. The gift is the reward of her quest, which each player ends by talking to her.
/// </summary>
internal class PinstressDuel {
    private const string Scene = "Peak_07";
    private const string Boss = "Pinstress Boss";
    private const string Npc = "NPC Control";
    private const string Quest = "Pinstress Battle";

    /// <summary>The state of her talk script right after the duel.</summary>
    private const string EndedState = "Set Battle Ended";

    /// <summary>States of her talk script in which nothing has told it that a duel is over.</summary>
    private static readonly string[] WaitingStates = [
        "Snow Sleep", "Set Snow Sleep", "Hit", "Battle Start", "Meet Ready", "Set Sitting", "Sitting Asleep",
        "Sitting Awake", "Back to Sleep"
    ];

    /// <summary>States of her talk script that show her lying or sitting: a child of the boss draws her.</summary>
    private static readonly string[] RestingStates = [
        "Set Snow Sleep", "Snow Sleep", "Hit", "Heavy Check", "Wake 1", "Slump Down", "Set Sitting", "Sitting Asleep",
        "Sitting Awake", "Sitting Awake 2", "Back to Sleep", "Wake To Idle", "Start Sit Awake", "Sing", "Sing End",
        "Startle"
    ];

    /// <summary>States of her talk script that the boss's own body is drawn in.</summary>
    private static readonly string[] StandingStates = [
        "Wake 2", "Wake 3", "Meet Ready", "Check Quest", "Battle Meet", "Remeet", "Offer", "Decline", "Accept"
    ];

    /// <summary>Seconds the boss has to be seen standing before her fall counts: a late copy arrives fallen.</summary>
    private const float SeenSeconds = 3f;

    /// <summary>Seconds after her fall until she is talkable (the host's own script goes first).</summary>
    private const float SettleSeconds = 8f;

    private readonly HashSet<PlayMakerFSM> _exempted = [];

    private int _room;
    private float _aliveSince;
    private float _endedAt;

    /// <summary>The save slot that saw a duel end, kept for coming back into the room.</summary>
    private int _foughtProfile = -1;

    /// <summary>Called when this player saw the duel end.</summary>
    public Action? Ended;

    public void Reset() {
        _room = 0;
        _foughtProfile = -1;
        _exempted.Clear();
    }

    /// <summary>Called a few times a second while the game is played.</summary>
    public void Update(PlayerData pd) {
        var scene = SceneManager.GetActiveScene();
        if (scene.name != Scene) {
            _room = 0;
            return;
        }

        if (Teleport.TeleportRecovery.IsTransitionState()) return;

        if (_room != scene.handle) {
            _room = scene.handle;
            _aliveSince = _endedAt = -1f;
            _exempted.Clear();
        }

        // Her body does not take the interaction of the other players away
        var npcs = new List<PlayMakerFSM>();
        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)) {
            if (fsm.FsmName != Npc || fsm.transform.parent == null ||
                !fsm.transform.parent.name.StartsWith(Boss, StringComparison.Ordinal)) continue;

            npcs.Add(fsm);
            if (_exempted.Add(fsm)) BossDeathTracker.AddExempt(fsm.transform);
            Draw(fsm);
        }

        var quest = QuestManager.GetQuest(Quest);
        if (quest == null || quest.IsCompleted) return;

        var now = Time.unscaledTime;
        WatchDuel(pd, now);
        if (_foughtProfile != pd.profileID || _endedAt >= 0f && now - _endedAt < SettleSeconds) return;

        foreach (var npc in npcs) {
            var state = npc.ActiveStateName;
            if (Array.IndexOf(WaitingStates, state) < 0) continue;

            npc.SetState(EndedState);
            TestEventLog.Log("pinstress_talk_opened", ("object", npc.transform.parent.name), ("from", state));
        }
    }

    /// <summary>
    /// Whether her body is drawn is the scene host's to send, but her talk script runs for each player and moves her
    /// with their own distance: where the two disagree she would be invisible, or there twice.
    /// </summary>
    private static void Draw(PlayMakerFSM npc) {
        var state = npc.ActiveStateName;
        var resting = Array.IndexOf(RestingStates, state) >= 0;
        var standing = Array.IndexOf(StandingStates, state) >= 0;

        // A hit that wakes her would push this player's copy of her body only: the scene host's has not moved, so
        // nothing puts it back, and her prompt is then out of reach of where the others see her
        if (npc.transform.parent.TryGetComponent<Recoil>(out var recoil)) recoil.enabled = !resting && !standing;

        var sitting = npc.transform.parent.Find("Sit Sprite");
        bool shown;
        if (resting) shown = false;
        else if (standing) shown = sitting == null || !sitting.gameObject.activeSelf;
        else return;

        if (npc.transform.parent.TryGetComponent<MeshRenderer>(out var renderer)) renderer.enabled = shown;
    }

    /// <summary>
    /// Where to wake up after losing to her in the room. Her own script sets it as the duel begins, which runs for the
    /// scene host only: another player would wake at their bench.
    /// </summary>
    /// <returns>Whether she is here to set it.</returns>
    public static bool SetNonLethalRespawn() {
        var gameManager = global::GameManager.instance;
        if (!gameManager) return false;

        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)) {
            if (fsm.FsmName != "Control" || !fsm.name.StartsWith(Boss, StringComparison.Ordinal)) continue;

            EntityInitializer.CheckPreProcessFsm(fsm);
            foreach (var action in fsm.FsmStates.SelectMany(s => s.Actions).OfType<SetDeathRespawnNonLethal>()) {
                gameManager.SetNonlethalDeathRespawn(
                    action.respawnMarkerName.Value, action.respawnType.Value, action.respawnFacingRight.Value
                );
                return true;
            }
        }

        return false;
    }

    /// <summary>Note that this player saw her stand and fall in this room.</summary>
    private void WatchDuel(PlayerData pd, float now) {
        if (_endedAt >= 0f) return;

        var alive = false;
        var fallen = false;
        foreach (var health in Object.FindObjectsByType<HealthManager>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            if (!health.name.StartsWith(Boss, StringComparison.Ordinal)) continue;

            if (health.isDead || health.hp <= 0) fallen = true;
            else if (health.gameObject.activeInHierarchy) alive = true;
        }

        if (fallen) {
            if (_aliveSince < 0f || now - _aliveSince < SeenSeconds) return;

            _endedAt = now;
            _foughtProfile = pd.profileID;
            TestEventLog.Log("pinstress_duel_ended");
            Ended?.Invoke();
        } else if (!alive) {
            _aliveSince = -1f;
        } else if (_aliveSince < 0f) {
            _aliveSince = now;
        }
    }
}
