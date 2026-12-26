// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Grand Mother Silk: when she is challenged the cocoon bursts and the way out collapses.
/// </summary>
internal class SilkRoomSync : SharedRoomOpening {
    /// <summary>How far past the way out a player must be before it collapses for them.</summary>
    private const float GateDistance = 4f;

    /// <summary>The rumble before she rises ends with her at the latest after this time.</summary>
    private const float RumbleSeconds = 4f;

    /// <summary>A view of the intro ends at the latest after this time.</summary>
    private const float ViewSeconds = 16f;

    private const string Rumble = "Intro Shake";
    private const string Rise = "Silk Enter";

    private bool _gateClosed;
    private string? _sent;
    private float _rumbleSince = -1f;

    /// <summary>The camera zone of the intro that is on for this player, and since when.</summary>
    private Transform? _view;
    private float _viewSince;

    public SilkRoomSync(Func<bool> othersInScene, Action<string> send, Func<float> roundTripSeconds)
        : base(othersInScene, send, roundTripSeconds) {
    }

    public override string PulseType => "silkroom";
    protected override string Scene => "Cradle_03";
    protected override (string Path, string Fsm) RoomFsm => ("Boss Scene/Intro Sequence", "First Challenge");
    protected override string[] BeforeOpen { get; } = ["Init", "Idle", "Challenge Cam", "Wait For Beat End"];

    public override void Clear() {
        EndRumble();
        base.Clear();
        _gateClosed = false;
        _sent = null;
        _view = null;
    }

    /// <summary>The heart stops beating before the cocoon bursts.</summary>
    protected override string? Announce() => Room!.ActiveStateName == "Wait For Beat End" ? "beat" : null;

    protected override void OnAnnounced(string message) {
        View("CamLock IntroCocoon");
        var core = Part("silk_cocoon_core");
        if (core == null) return;

        foreach (var fsm in core.GetComponents<PlayMakerFSM>()) fsm.SendEvent("STOP");
    }

    protected override void Open(float seconds) {
        if (_view == null && seconds < ViewSeconds) View("CamLock IntroCocoon");
        var core = Part("silk_cocoon_core");
        if (core != null) {
            // Its FSM plays the heartbeat over and over
            foreach (var fsm in core.GetComponents<PlayMakerFSM>()) fsm.enabled = false;
            var animator = core.GetComponent<Animator>();
            if (animator != null) {
                // Long over: only how it looks afterwards
                if (seconds > 30f) animator.Play("Silk_Cocoon_Intro_Burst", 0, 1f);
                else animator.PlayInFixedTime("Silk_Cocoon_Intro_Burst", 0, seconds);
            }
        }

        // Nobody can challenge her a second time, which would take control for nothing
        var region = Room!.transform.Find("Challenge Region");
        if (region != null) {
            foreach (var fsm in region.GetComponents<PlayMakerFSM>()) fsm.SendEvent("EXIT");
            region.gameObject.SetActive(false);
        }

        var glows = Room.transform.Find("Challenge Glows");
        if (glows != null) glows.gameObject.SetActive(false);
    }

    /// <summary>The ground shakes before she rises, and when she does.</summary>
    protected override void OnPart(string part) {
        EndRumble();
        // Her fight switches this one off and its own on
        if (part == Rise) View("CamLock Intro");
        if (part == Rumble) _rumbleSince = Time.unscaledTime;
        Run<DoCameraShake>(part);
        Run<PlayAudioEvent>(part);
    }

    /// <summary>The camera shows the cocoon and then her, as for the player who challenged. Only inside the arena.</summary>
    private void View(string zone) {
        if (_view != null) _view.gameObject.SetActive(false);
        _view = null;
        if (!IsInside()) return;

        var open = Part("CamLock Open");
        if (open != null) open.gameObject.SetActive(false);
        _view = Part(zone);
        if (_view == null) return;

        _view.gameObject.SetActive(true);
        _viewSince = Time.unscaledTime;
        TestEventLog.Log("shared_room_view", ("scene", Scene), ("zone", zone));
    }

    private bool IsInside() {
        var gate = Part("Battle Gate");
        var hero = HeroController.instance;
        return gate != null && hero != null && gate.childCount > 0 &&
               hero.transform.position.x >= gate.GetChild(0).position.x + GateDistance;
    }

    private void EndRumble() {
        if (_rumbleSince < 0f) return;

        _rumbleSince = -1f;
        if (Room == null) return;

        var state = Room.FsmStates.FirstOrDefault(s => s.Name == Rumble);
        foreach (var shake in state?.Actions.OfType<DoCameraShake>() ?? []) shake.OnExit();
    }

    /// <summary>The way out collapses once this player is past it, so nobody is shut out or stands in it.</summary>
    protected override void Tick() {
        var active = Room!.ActiveStateName;
        if (active is Rumble or Rise && active != _sent) {
            _sent = active;
            SendPart(active);
        }

        if (_rumbleSince >= 0f && Time.unscaledTime - _rumbleSince > RumbleSeconds) EndRumble();

        if (_view != null) {
            var fighting = Part("CamLock Battle");
            if (fighting != null && fighting.gameObject.activeSelf || Time.unscaledTime - _viewSince > ViewSeconds) {
                _view.gameObject.SetActive(false);
                _view = null;
            }
        }

        if (!Opened || _gateClosed || !IsInside()) return;

        _gateClosed = true;
        Part("Battle Gate")!.gameObject.SetActive(true);
        var camera = Part("CamLock Open");
        if (camera != null) camera.gameObject.SetActive(false);
        TestEventLog.Log("shared_room_gate", ("scene", Scene));
    }
}
