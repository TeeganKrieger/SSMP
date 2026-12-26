// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The room script of a fight that runs in every game on its own and drives the boss (The Unravelled, the Conchflies).
/// Only the one of the scene host is right: another player's lags, starts from the beginning for a late one, or never
/// started because that player did not walk in. The scene host says where its script is, and a new scene host takes its
/// own forward to there.
/// </summary>
internal class BossScriptSync {
    public const string PulseType = "script";

    private const string ObjectName = "Boss Scene";
    private const string Fsm = "Control";

    private const string Headpiece = "Conductor Headpiece";
    private const string WonBool = "wardBossDefeated";

    /// <summary>The phases that move the headpiece away, and the first one in which it is gone.</summary>
    private const int FirstHeadpieceMover = 1;
    private const int HeadpieceGone = 3;

    /// <summary>A second FSM of the same object that gives the orders of the fight once something starts it.</summary>
    /// <param name="Name">The FSM.</param>
    /// <param name="Idle">The state before the start.</param>
    /// <param name="Ended">The state after the end.</param>
    /// <param name="Resume">Where a new scene host takes it: a state that waits for the bodies to be ready.</param>
    private record Orders(string Name, string Idle, string Ended, string Resume);

    /// <param name="Scene">The room.</param>
    /// <param name="Marker">A state that tells this script from others of the same name.</param>
    /// <param name="Phases">The phases of the script in their order, with the states of each.</param>
    /// <param name="Targets">Where a new scene host goes for a state of the old one, itself if not listed.</param>
    /// <param name="Waiting">
    /// States that gave an order on entry and wait for what comes of it. A player who was not the scene host gave it to
    /// nobody, so a new scene host enters them again. The enemy ignores it if it is past that already.
    /// </param>
    /// <param name="Orders">The FSM that orders the attacks, or null.</param>
    /// <param name="Locks">A child that the skipped states would have switched on, or null.</param>
    private record Script(
        string Scene, string Marker, string[][] Phases, Dictionary<string, string> Targets, string[] Waiting,
        Orders? Orders, string? Locks
    );

    private static readonly Script Unravelled = new(
        "Ward_02", "First Slasher",
        [
            ["First Slasher", "Arena Start", "Shuffle R", "Boss Title", "Encountered Pause", "Encountered Start"],
            ["P2 Setup", "P2 Pause", "P2 Start", "P2", "Remaining Count"],
            ["P3 Pause", "P3 Shake", "Headpiece Antic", "Headpiece Pause", "Headpiece Suck"],
            ["Boss Phase 1"],
            ["Slammer Battle", "Twin Slammers", "Remaining Count 2"],
            ["Spear Suck Pause", "P3 Shake 2", "Suck Spears", "Pos Suck Spears Pause"],
            ["Boss Phase 2"],
            ["Auto Spear Pause", "Slammer, Slasher", "Enemy Phase", "Remaining Count 3"],
            ["Add Slammer", "Enemy Phase 2", "Remaining Count 4", "Enemy Phase End Pause"],
            ["Boss Phase 3"],
            ["Death Steam", "Death Explode"],
            ["Silk Heart", "Battle End", "Open Gate"]
        ],
        // What counts goes on in the loop that leads to it
        new Dictionary<string, string> {
            ["Remaining Count"] = "P2",
            ["Remaining Count 2"] = "Slammer Battle",
            ["Remaining Count 3"] = "Enemy Phase",
            ["Remaining Count 4"] = "Enemy Phase 2"
        },
        ["First Slasher", "Boss Phase 1", "Boss Phase 2", "Boss Phase 3"],
        null, null
    );

    /// <summary>The pair of Great Conchflies and the single Raging Conchfly, which share the script of Coral_11.</summary>
    private static readonly Script Conchflies = new(
        "Coral_11", "Kill Final Driller",
        [
            ["Ready", "Restart Ready", "Solo Ready"],
            ["Arena Start", "Start Pause", "Start Pause S", "Waiting For Pos", "Solo Fight L", "Solo Fight R"],
            ["Battle Start", "Battle Start S"],
            ["Kill Final Driller", "Send Mourn Driller"],
            ["End Pause", "Battle End", "Battle End S"]
        ],
        new Dictionary<string, string> {
            // The doors and the pause again: the fight had not started
            ["Start Pause"] = "Arena Start",
            ["Start Pause S"] = "Arena Start",
            // Its entry is the death of the other driller, which has happened
            ["Kill Final Driller"] = "Send Mourn Driller"
        },
        ["Battle Start"],
        new Orders("Boss AI", "Dormant", "Stop", "Wait For Ready"),
        "CamLocks"
    );

    /// <summary>The intro of Phantom's room, which only 'Start Battle' leaves towards the end of the fight.</summary>
    private static readonly string[] PhantomIntro =
        ["Enter", "Organ Hit", "Organ Note", "BG Fog", "FG Antic", "FG Column"];

    /// <summary>
    /// Phantom: only 'Start Battle' takes BATTLE END and opens the gates. The own script of another player lags, or
    /// stands in 'Organ Hit' for good when the scene host's switching off of the organ player reached it first.
    /// </summary>
    private static readonly Script Phantom = new(
        "Organ_01", "Organ Note",
        [PhantomIntro, ["Start Battle"], ["End", "Defeated"]],
        PhantomIntro.ToDictionary(state => state, _ => "Start Battle"),
        PhantomIntro, null, null
    );

    private static readonly Script[] Scripts = [Unravelled, Conchflies, Phantom];

    private readonly Func<bool?> _isSceneHost;
    private readonly Action<string> _send;

    private PlayMakerFSM? _script;
    private string? _hostState;
    private string? _hostOrders;
    private bool _wasOther;
    private float _nextCheck;
    private float _nextSend;
    private float _nextSearch;
    private readonly HuskWatch _husks = new();

    public BossScriptSync(Func<bool?> isSceneHost, Action<string> send) {
        _isSceneHost = isSceneHost;
        _send = send;
    }

    public void Clear() {
        _script = null;
        _hostState = null;
        _hostOrders = null;
        _wasOther = false;
        _nextSearch = 0f;
        _husks.Clear();
    }

    /// <summary>Where the script of the scene host is.</summary>
    public void OnMessage(string[] parts) {
        if (parts.Length <= 1 || _isSceneHost() == true) return;

        _hostState = parts[1];
        _hostOrders = parts.Length > 2 ? parts[2] : null;
    }

    public void Update() {
        if (Time.unscaledTime < _nextCheck) return;

        _nextCheck = Time.unscaledTime + 0.25f;
        var scene = SceneUtil.GetCurrentSceneName();
        var script = Array.Find(Scripts, s => s.Scene == scene);
        if (script == null || _isSceneHost() is not { } host) return;

        if (script == Unravelled) _husks.Update(host);

        // A room can hold the script more than once (another state of the world), only one of which runs
        if (_script == null || !_script.isActiveAndEnabled) {
            // The boss scene may load later, or not at all
            if (Time.unscaledTime < _nextSearch) return;

            _nextSearch = Time.unscaledTime + 1f;
            _script = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                            .Where(f => f.FsmName == Fsm && f.name == ObjectName &&
                                        f.FsmStates.Any(s => s.Name == script.Marker))
                            .OrderByDescending(f => f.isActiveAndEnabled)
                            .FirstOrDefault();
            if (_script == null) return;
        }

        if (!host) {
            if (script == Unravelled) HideHeadpiece(_script);
            _wasOther = true;
            return;
        }

        if (!_script.isActiveAndEnabled) return;

        if (_wasOther) {
            _wasOther = false;
            TakeOver(script, _script);
        }

        if (script == Unravelled) HideHeadpiece(_script);

        if (Time.unscaledTime < _nextSend) return;

        _nextSend = Time.unscaledTime + 1f;
        if (PhaseOf(script, _script.ActiveStateName) < 0) return;

        var orders = FindOrders(script, _script);
        _send(PulseType + "|" + _script.ActiveStateName + (orders == null ? "" : "|" + orders.ActiveStateName));
    }

    /// <summary>
    /// The headpiece is pulled out of the room by two states of the script. A player whose script did not run them (late,
    /// back in the room after the win, or taken forward) would see it float there. Only this object is switched off:
    /// taking the script there would skip those states as well and give its orders again.
    /// </summary>
    private void HideHeadpiece(PlayMakerFSM script) {
        var own = PhaseOf(Unravelled, script.ActiveStateName);
        // The own script is about to pull it away itself
        if (own >= FirstHeadpieceMover && own < HeadpieceGone) return;

        var theirs = _hostState == null ? -1 : PhaseOf(Unravelled, _hostState);
        if (own < HeadpieceGone && theirs < HeadpieceGone && !PlayerData.instance.GetBool(WonBool)) return;

        var headpiece = script.transform.Find(Headpiece);
        if (headpiece == null || !headpiece.gameObject.activeSelf) return;

        headpiece.gameObject.SetActive(false);
        TestEventLog.Log(
            "boss_headpiece_hidden", ("scene", Unravelled.Scene), ("own", script.ActiveStateName), ("host", _hostState)
        );
    }

    private void TakeOver(Script script, PlayMakerFSM fsm) {
        var own = fsm.ActiveStateName;
        var theirs = _hostState;
        var theirOrders = _hostOrders;
        _hostState = null;
        _hostOrders = null;

        var target = own;
        if (theirs != null && PhaseOf(script, theirs) > PhaseOf(script, own)) {
            target = script.Targets.GetValueOrDefault(theirs, theirs);
        } else {
            target = script.Waiting.Contains(own) ? script.Targets.GetValueOrDefault(own, own) : null;
        }

        if (target != null) {
            TestEventLog.Log(
                "boss_script_resumed", ("scene", script.Scene), ("own", own), ("host", theirs), ("to", target)
            );
            // Arena Start switches it on itself
            if (script.Locks != null && PhaseOf(script, target) > 1) {
                var locks = fsm.transform.Find(script.Locks);
                if (locks != null) locks.gameObject.SetActive(true);
            }

            SetStateWithoutTitle(fsm, target);
        }

        // Its start was an order to the other player's copy of it: without it nothing tells the enemy to attack
        var orders = FindOrders(script, fsm);
        if (orders == null || script.Orders is not { } spec || orders.ActiveStateName != spec.Idle ||
            theirOrders == null || theirOrders == spec.Idle || theirOrders == spec.Ended) return;

        TestEventLog.Log(
            "boss_script_resumed",
            ("scene", script.Scene), ("own", orders.ActiveStateName), ("host", theirOrders), ("to", spec.Resume)
        );
        orders.SetState(spec.Resume);
    }

    /// <summary>The players have had the title of the fight: it must not come up again in the middle of it.</summary>
    private static void SetStateWithoutTitle(PlayMakerFSM fsm, string state) {
        var titles = fsm.GetStateOrNull(state)?.Actions
            .Where(a => a.Enabled && a.GetType().Name == "DisplayBossTitle").ToArray() ?? [];
        foreach (var title in titles) title.Enabled = false;

        try {
            fsm.SetState(state);
        } finally {
            foreach (var title in titles) title.Enabled = true;
        }
    }

    private static PlayMakerFSM? FindOrders(Script script, PlayMakerFSM fsm) => script.Orders is not { } orders
        ? null
        : fsm.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == orders.Name);

    private static int PhaseOf(Script script, string state) =>
        Array.FindIndex(script.Phases, phase => phase.Contains(state));
}
