using System;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Grand Mother Silk: when she is challenged the cocoon bursts and the way out collapses.
/// </summary>
internal class SilkRoomSync : SharedRoomOpening {
    /// <summary>How far past the way out a player must be before it collapses for them.</summary>
    private const float GateDistance = 4f;

    private bool _gateClosed;

    public SilkRoomSync(Func<bool> othersInScene, Action<string> send) : base(othersInScene, send) {
    }

    public override string PulseType => "silkroom";
    protected override string Scene => "Cradle_03";
    protected override (string Path, string Fsm) RoomFsm => ("Boss Scene/Intro Sequence", "First Challenge");
    protected override string[] BeforeOpen { get; } = ["Init", "Idle", "Challenge Cam", "Wait For Beat End"];

    public override void Clear() {
        base.Clear();
        _gateClosed = false;
    }

    protected override void Open(bool animate) {
        var core = Part("silk_cocoon_core");
        if (core != null) {
            // Its FSM plays the heartbeat over and over
            foreach (var fsm in core.GetComponents<PlayMakerFSM>()) fsm.enabled = false;
            var animator = core.GetComponent<Animator>();
            if (animator != null) animator.Play("Silk_Cocoon_Intro_Burst", 0, animate ? 0f : 1f);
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

    /// <summary>The way out collapses once this player is past it, so nobody is shut out or stands in it.</summary>
    protected override void Tick() {
        if (!Opened || _gateClosed) return;

        var gate = Part("Battle Gate");
        var hero = HeroController.instance;
        if (gate == null || hero == null || gate.childCount == 0 ||
            hero.transform.position.x < gate.GetChild(0).position.x + GateDistance) return;

        _gateClosed = true;
        gate.gameObject.SetActive(true);
        var camera = Part("CamLock Open");
        if (camera != null) camera.gameObject.SetActive(false);
        TestEventLog.Log("shared_room_gate", ("scene", Scene));
    }
}
