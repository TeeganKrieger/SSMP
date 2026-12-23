using System;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The room script of a fight that runs in every game on its own (The Unravelled). Only the one of the scene host is
/// right: another player's lags, or starts from the beginning for a late one. The scene host says where its script is,
/// and a new scene host takes its own forward to there.
/// </summary>
internal class BossScriptSync {
    public const string PulseType = "script";

    private const string Scene = "Ward_02";
    private const string ObjectName = "Boss Scene";
    private const string Fsm = "Control";

    private const string Headpiece = "Conductor Headpiece";
    private const string WonBool = "wardBossDefeated";

    /// <summary>The phases that move the headpiece away, and the first one in which it is gone.</summary>
    private const int FirstHeadpieceMover = 1;
    private const int HeadpieceGone = 3;

    /// <summary>The phases of the script in their order, with the states of each.</summary>
    private static readonly string[][] Phases = [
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
    ];

    /// <summary>
    /// States that gave an order on entry and wait for what comes of it. A player who was not the scene host gave it to
    /// nobody, so a new scene host enters them again. The enemy ignores it if it is past that already.
    /// </summary>
    private static readonly string[] Waiting = [
        "First Slasher", "Boss Phase 1", "Boss Phase 2", "Boss Phase 3"
    ];

    private readonly Func<bool?> _isSceneHost;
    private readonly Action<string> _send;

    private PlayMakerFSM? _script;
    private string? _hostState;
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
        _wasOther = false;
        _nextSearch = 0f;
        _husks.Clear();
    }

    /// <summary>Where the script of the scene host is.</summary>
    public void OnMessage(string[] parts) {
        if (parts.Length > 1 && _isSceneHost() != true) _hostState = parts[1];
    }

    public void Update() {
        if (Time.unscaledTime < _nextCheck) return;

        _nextCheck = Time.unscaledTime + 0.25f;
        if (SceneUtil.GetCurrentSceneName() != Scene || _isSceneHost() is not { } host) return;

        _husks.Update(host);

        if (_script == null) {
            // The boss scene may load later, or not at all
            if (Time.unscaledTime < _nextSearch) return;

            _nextSearch = Time.unscaledTime + 1f;
            _script = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                            .FirstOrDefault(f => f.FsmName == Fsm && f.name == ObjectName && f.transform.parent == null);
            if (_script == null) return;
        }

        if (!host) {
            HideHeadpiece(_script);
            _wasOther = true;
            return;
        }

        if (!_script.isActiveAndEnabled) return;

        if (_wasOther) {
            _wasOther = false;
            TakeOver(_script);
        }

        HideHeadpiece(_script);

        if (Time.unscaledTime < _nextSend) return;

        _nextSend = Time.unscaledTime + 1f;
        if (PhaseOf(_script.ActiveStateName) >= 0) _send(PulseType + "|" + _script.ActiveStateName);
    }

    /// <summary>
    /// The headpiece is pulled out of the room by two states of the script. A player whose script did not run them (late,
    /// back in the room after the win, or taken forward) would see it float there. Only this object is switched off:
    /// taking the script there would skip those states as well and give its orders again.
    /// </summary>
    private void HideHeadpiece(PlayMakerFSM script) {
        var own = PhaseOf(script.ActiveStateName);
        // The own script is about to pull it away itself
        if (own >= FirstHeadpieceMover && own < HeadpieceGone) return;

        var theirs = _hostState == null ? -1 : PhaseOf(_hostState);
        if (own < HeadpieceGone && theirs < HeadpieceGone && !PlayerData.instance.GetBool(WonBool)) return;

        var headpiece = script.transform.Find(Headpiece);
        if (headpiece == null || !headpiece.gameObject.activeSelf) return;

        headpiece.gameObject.SetActive(false);
        TestEventLog.Log(
            "boss_headpiece_hidden", ("scene", Scene), ("own", script.ActiveStateName), ("host", _hostState)
        );
    }

    private void TakeOver(PlayMakerFSM script) {
        var own = script.ActiveStateName;
        var theirs = _hostState;
        _hostState = null;

        var target = own;
        if (theirs != null && PhaseOf(theirs) > PhaseOf(own)) {
            // What counts goes on in the loop that leads to it
            target = theirs switch {
                "Remaining Count" => "P2",
                "Remaining Count 2" => "Slammer Battle",
                "Remaining Count 3" => "Enemy Phase",
                "Remaining Count 4" => "Enemy Phase 2",
                _ => theirs
            };
        } else if (!Waiting.Contains(own)) {
            return;
        }

        TestEventLog.Log("boss_script_resumed", ("scene", Scene), ("own", own), ("host", theirs), ("to", target));
        script.SetState(target);
    }

    private static int PhaseOf(string state) => Array.FindIndex(Phases, phase => phase.Contains(state));
}
