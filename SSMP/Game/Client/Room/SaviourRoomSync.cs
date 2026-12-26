// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Game.Client.BossDeath;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The Summoned Saviour tells the room above it that the battle has started, and the room FSM of the player who had
/// the talk holds them until it hears that. Only the scene host's boss says so, so everybody else is told. The room of
/// a player who had no talk goes past it: the talk would hold them for a start that has long been.
/// </summary>
internal class SaviourRoomSync {
    private const string Scene = "Bone_Steel_Servant";
    private const string PulseType = "saviour";
    private const string WaitingState = "Summon Burst";
    private const string StartEvent = "BATTLE START";

    private const float Interval = 0.2f;
    private const float RepeatSeconds = 4f;

    /// <summary>The states of the boss before the battle.</summary>
    private static readonly string[] BeforeBattle = ["", "Init", "Dormant", "Wake", "Roar"];

    private readonly Func<bool> _isSceneHost;
    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    private PlayMakerFSM? _room;
    private PlayMakerFSM? _boss;
    private bool _started;
    private float _nextTick;
    private float _nextSend;

    public SaviourRoomSync(Func<bool> isSceneHost, Func<bool> othersInScene, Action<string> send) {
        _isSceneHost = isSceneHost;
        _othersInScene = othersInScene;
        _send = send;
    }

    public void Clear() {
        _room = null;
        _boss = null;
        _started = false;
        _nextSend = 0f;
    }

    public void Update() {
        if (Time.unscaledTime < _nextTick) return;

        _nextTick = Time.unscaledTime + Interval;
        if (SceneUtil.GetCurrentSceneName() != Scene || !_isSceneHost() || !Find()) return;

        // Also once the boss is dead: somebody may have been in the talk all the time
        if (_boss != null && _boss.isActiveAndEnabled) _started = !BeforeBattle.Contains(_boss.ActiveStateName);
        if (!_started) return;

        PassTalk();
        if (!_othersInScene() || Time.unscaledTime < _nextSend) return;

        _nextSend = Time.unscaledTime + RepeatSeconds;
        _send(PulseType);
    }

    /// <summary>The scene host's boss fights.</summary>
    public void OnPulse() {
        if (SceneUtil.GetCurrentSceneName() != Scene || _isSceneHost() || !Find()) return;

        PassTalk();
    }

    private bool Find() {
        if (_room != null && (_boss != null || _started)) return true;

        var scene = GameObject.Find("Steel Servant Scene");
        if (scene == null) return false;

        _room = scene.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control");
        var boss = scene.transform.Find("Battle Scene/Wave 1/Abyss Mass");
        _boss = boss == null ? null : boss.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control");
        return _room != null;
    }

    /// <summary>In the middle of the talk nothing happens: it ends in the waiting state, and this comes again.</summary>
    private void PassTalk() {
        var from = _room!.ActiveStateName;
        if (from != "Idle" && from != WaitingState) return;

        try {
            // Shows the room as it is after the summoning
            if (from == "Idle") _room.SetState(WaitingState);
            _room.SendEvent(StartEvent);
            // The boss is past its roar, with which the game gives control back
            if (from == WaitingState && HeroController.instance is { controlReqlinquished: true }) {
                IntroTalkSync.Release();
            }
        } catch (Exception e) {
            Logger.Warn($"Could not start the battle in the room of the Summoned Saviour: {e.Message}");
        }

        TestEventLog.Log("saviour_room_started", ("scene", Scene), ("from", from), ("state", _room.ActiveStateName));
    }
}
