// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Disgraced Chef Lugoli: a hit on the hanging gong starts the fight, and the gong's room FSM does everything for the
/// room of who hit it (the gong is pulled up, the helpers stop their work, the gate falls). Everybody else runs the
/// same FSM from the hit on, whoever hit it; their start of the battle is one more request for the running one. The
/// gate has no FSM and listens to an event of the gong alone, so it is closed here once the player is inside.
/// </summary>
internal class KitchenGongSync : SharedRoomOpening {
    /// <summary>Whether doors of a battle may close on the local player, or null once the battle is over.</summary>
    public delegate bool? DoorTest(BattleScene scene, IReadOnlyList<Rect> doors, out bool lockedOut);

    private const string Waiting = "Wait For Hit";
    private const string Struck = "Hit Wait";
    private const string Fighting = "Start Battle";

    /// <summary>The event with which the gate falls, sent in <see cref="Struck"/>.</summary>
    private const string DoorEvent = "BATTLE LOCK";

    /// <summary>After this time the gong of who hit it is gone.</summary>
    private const float StrikeSeconds = 3.2f;

    /// <summary>How far past the gate, on the side of the gong, a player must be before it falls.</summary>
    private const float DoorDistance = 1.5f;

    /// <summary>The gate falls for this player once they are inside.</summary>
    private bool _doorWaits;

    public KitchenGongSync(Func<bool> othersInScene, Action<string> send, Func<float> roundTripSeconds)
        : base(othersInScene, send, roundTripSeconds) {
    }

    public DoorTest? MayClose;

    public override string PulseType => "gong";
    protected override string Scene => "Dust_Chef";
    protected override (string Path, string Fsm) RoomFsm => ("Battle Parent/Kitchen Pipe Gong", "Gong Hit Reaction");
    protected override string[] BeforeOpen => ["", "Init", Waiting, "Hero Inside?", "Battle Complete"];
    protected override bool IsUntouched => Room!.ActiveStateName == Waiting;

    public override void Clear() {
        base.Clear();
        _doorWaits = false;
    }

    protected override void Open(float seconds) {
        _doorWaits = true;

        if (seconds < StrikeSeconds) {
            // Not the gate with it: this player may still be outside
            var doorActions = Room!.FsmStates.First(s => s.Name == Struck).Actions.OfType<SendEventToRegister>()
                                   .Where(a => a.Enabled && a.eventName.Value == DoorEvent).ToArray();
            foreach (var action in doorActions) action.Enabled = false;
            Room.SetState(Struck);
            foreach (var action in doorActions) action.Enabled = true;
        } else {
            // Long over: without the sound, the roar and the gong's way up
            var gong = Room!.FsmVariables.FindFsmGameObject("Gong Parent")?.Value;
            if (gong != null) gong.SetActive(false);
            Room.SetState(Fighting);
        }

        Tick();
    }

    /// <summary>
    /// The area that a gate fills once it is closed. What blocks the way is switched off while the gate is open (so it
    /// has no bounds yet) and stands beside the gate's own position.
    /// </summary>
    private static Rect GetDoorArea(Gate gate) {
        var position = gate.transform.position;
        var min = new Vector2(position.x - 0.5f, position.y - 3f);
        var max = new Vector2(position.x + 0.5f, position.y + 3f);

        foreach (var box in gate.GetComponentsInChildren<BoxCollider2D>(true)) {
            if (box.isTrigger) continue;

            foreach (var corner in new[] { new Vector2(-0.5f, -0.5f), new Vector2(-0.5f, 0.5f), new Vector2(0.5f, -0.5f), new Vector2(0.5f, 0.5f) }) {
                Vector2 point = box.transform.TransformPoint(box.offset + Vector2.Scale(box.size, corner));
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
        }

        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    protected override void Tick() {
        if (!_doorWaits || MayClose == null) return;

        var battle = Room!.FsmVariables.FindFsmGameObject("Battle Scene")?.Value;
        var scene = battle == null ? null : battle.GetComponent<BattleScene>();
        if (scene == null || scene.gates == null) return;

        var gates = scene.gates.GetComponentsInChildren<Gate>(true);
        var doors = gates.Select(GetDoorArea).ToArray();
        var may = MayClose(scene, doors, out var lockedOut);
        if (may == null) {
            _doorWaits = false;
            return;
        }

        var hero = HeroController.SilentInstance;
        if (may == false || hero == null) return;

        // The area of the battle reaches past the gate. Who may not join is shut out instead
        var inside = Room.transform.position.x;
        bool OnTheWay(Gate gate) =>
            (hero.transform.position.x - gate.transform.position.x) *
            System.Math.Sign(inside - gate.transform.position.x) < DoorDistance;

        if (!lockedOut && gates.Any(OnTheWay)) return;

        _doorWaits = false;
        EventRegister.SendEvent(DoorEvent);
        TestEventLog.Log("shared_room_door", ("scene", Scene), ("x", System.Math.Round(hero.transform.position.x, 2)));
    }
}
