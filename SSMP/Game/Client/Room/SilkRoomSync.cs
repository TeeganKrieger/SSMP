using System;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The room of Grand Mother Silk changes when a player challenges her: the cocoon bursts and the way out collapses. The
/// room FSM that does so also takes the hero and the camera, so everybody else gets only the part about the room. Who
/// has the room open says so again and again, for players who enter later.
/// </summary>
internal class SilkRoomSync {
    private const string Scene = "Cradle_03";
    private const string Burst = "Silk_Cocoon_Intro_Burst";
    private const string PulseType = "silkroom";

    private const float Interval = 0.2f;
    private const float RepeatSeconds = 4f;

    /// <summary>How far past the way out a player must be before it collapses for them.</summary>
    private const float GateDistance = 4f;

    /// <summary>The states of the room FSM in and after which the cocoon is open.</summary>
    private static readonly string[] BeforeOpen = ["", "Init", "Idle", "Challenge Cam", "Wait For Beat End"];

    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    private PlayMakerFSM? _room;
    private bool _opened;
    private bool _gateClosed;
    private bool _told;
    private float _nextTick;
    private float _nextSend;

    public SilkRoomSync(Func<bool> othersInScene, Action<string> send) {
        _othersInScene = othersInScene;
        _send = send;
    }

    public void Clear() {
        _room = null;
        _opened = false;
        _gateClosed = false;
        _told = false;
        _nextSend = 0f;
    }

    public void Update() {
        if (Time.unscaledTime < _nextTick) return;

        _nextTick = Time.unscaledTime + Interval;
        if (SceneUtil.GetCurrentSceneName() != Scene || !Find()) return;

        CloseGate();

        var own = !BeforeOpen.Contains(_room!.ActiveStateName);
        if (!own && !_opened || !_othersInScene() || Time.unscaledTime < _nextSend) return;

        _nextSend = Time.unscaledTime + RepeatSeconds;
        _send($"{PulseType}|{(own && !_told ? "burst" : "open")}");
        _told = true;
    }

    /// <summary>"silkroom|burst" in the moment it happens, "silkroom|open" from then on.</summary>
    public void OnPulse(string[] parts) {
        if (parts.Length < 2 || _opened || SceneUtil.GetCurrentSceneName() != Scene || !Find() ||
            _room!.ActiveStateName != "Idle") return;

        try {
            Open(parts[1] == "burst");
        } catch (Exception e) {
            Logger.Warn($"Could not open the room of Silk: {e.Message}");
        }
    }

    private bool Find() {
        if (_room != null) return true;

        var sequence = GameObject.Find("Boss Scene/Intro Sequence");
        _room = sequence == null
            ? null
            : sequence.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "First Challenge");
        return _room != null;
    }

    private Transform? Part(string name) => _room!.transform.parent.Find(name);

    private void Open(bool animate) {
        _opened = true;

        var core = Part("silk_cocoon_core");
        if (core != null) {
            // Its FSM plays the heartbeat over and over
            foreach (var fsm in core.GetComponents<PlayMakerFSM>()) fsm.enabled = false;
            var animator = core.GetComponent<Animator>();
            if (animator != null) animator.Play(Burst, 0, animate ? 0f : 1f);
        }

        // Nobody can challenge her a second time, which would take control for nothing
        var region = _room!.transform.Find("Challenge Region");
        if (region != null) {
            foreach (var fsm in region.GetComponents<PlayMakerFSM>()) fsm.SendEvent("EXIT");
            region.gameObject.SetActive(false);
        }

        var glows = _room.transform.Find("Challenge Glows");
        if (glows != null) glows.gameObject.SetActive(false);

        TestEventLog.Log("silk_room_opened", ("scene", Scene), ("animated", animate));
    }

    /// <summary>The way out collapses once this player is past it, so nobody is shut out or stands in it.</summary>
    private void CloseGate() {
        if (!_opened || _gateClosed) return;

        var gate = Part("Battle Gate");
        var hero = HeroController.instance;
        if (gate == null || hero == null || gate.childCount == 0 ||
            hero.transform.position.x < gate.GetChild(0).position.x + GateDistance) return;

        _gateClosed = true;
        gate.gameObject.SetActive(true);
        var camera = Part("CamLock Open");
        if (camera != null) camera.gameObject.SetActive(false);
        TestEventLog.Log("silk_room_gate", ("scene", Scene));
    }
}
