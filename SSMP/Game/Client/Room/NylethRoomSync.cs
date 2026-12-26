// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Teleport;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Nyleth: the floor of the room she sleeps in gives way once a player has walked up to her and turns away, and only
/// that player's game breaks it. Whoever stands on the same floor gets their own intro from their own room FSM, so they
/// fall into the arena as well. Whoever is elsewhere is left alone and gets the join offer; their room is changed once
/// they are in the arena.
/// </summary>
internal class NylethRoomSync : SharedRoomOpening {
    /// <summary>How far below the hero the floor that gives way is looked for.</summary>
    private const float FloorDepth = 12f;

    /// <summary>How far above and below a hero in the arena the floor and the arena ground are looked for.</summary>
    private const float ArenaReach = 40f;

    private const float HeroHalfWidth = 0.3f;

    private static readonly string[] Untouched = [
        "Unencountered", "Enter 1", "Enter 2", "Sing", "Sing End", "Sing End Pause", "Taunt Pause"
    ];

    private static readonly string[] Ground = ["Terrain Phase 1", "Terrain Phase 2", "Respawn Plat"];

    private readonly EntityManager _entityManager;

    public NylethRoomSync(
        EntityManager entityManager, Func<bool> othersInScene, Action<string> send, Func<float> roundTripSeconds
    ) : base(othersInScene, send, roundTripSeconds) {
        _entityManager = entityManager;
    }

    public override string PulseType => "nylethroom";
    protected override string Scene => "Shellwood_11b_Memory";
    protected override (string Path, string Fsm) RoomFsm => ("Boss Scene", "Control");

    // Not from 'Final Break' and 'Defeated State': a won fight is no room to fall into
    protected override string[] BeforeOpen { get; } = [
        "Pause", "Init", .. Untouched, "Final Break", "Defeated State"
    ];

    protected override bool IsUntouched => Untouched.Contains(Room!.ActiveStateName);

    /// <summary>Who is where is looked at on every tick, also long after the message.</summary>
    protected override void Open(float seconds) {
    }

    protected override void Tick() {
        if (!Opened || !IsUntouched || IsBossDead() || BossDeathManager.IsHolding ||
            !ClientTeleportManager.CanTeleportNow(out _, true)) return;

        var hero = HeroController.SilentInstance;
        var floor = Variable("Terrain Intro");
        if (hero == null || floor == null || !floor.activeInHierarchy) return;

        var position = (Vector2) hero.transform.position;
        var state = Room!.ActiveStateName;
        if (IsOn(floor.transform, position, Vector2.down, FloorDepth)) {
            // The FSM's own way: 'Enter 1' notes the meeting and goes on to 'Enter 2', the next tick screams
            Room.SetState(state == "Unencountered" ? "Enter 1" : "Scream");
            if (state != "Unencountered") {
                TestEventLog.Log("nyleth_room_dropped", ("from", state), ("heroX", System.Math.Round(position.x, 1)));
            }

            return;
        }

        // Below the floor, in the arena: came in through the join offer
        if (!IsOn(floor.transform, position, Vector2.up, ArenaReach) || !Ground.Any(
                name => Variable(name) is { } ground && IsOn(ground.transform, position, Vector2.down, ArenaReach)
            )) return;

        // As the FSM leaves the room, without what it does to the hero
        foreach (var name in new[] { "Terrain Intro", "CamLock Intro", "Enter Range", "Exit Range" }) Switch(name, false);
        Switch("Intro Flower Queen Legs", false);
        Switch("CamLock P1", true);
        Switch("Battle Roof", true);
        Room.SetState("Boss Down");
        TestEventLog.Log("nyleth_room_opened_below", ("from", state), ("heroX", System.Math.Round(position.x, 1)));
    }

    /// <summary>An object the room FSM found for itself.</summary>
    private GameObject? Variable(string name) => Room!.FsmVariables.FindFsmGameObject(name)?.Value;

    private void Switch(string name, bool active) {
        var found = Variable(name);
        if (found != null) found.SetActive(active);
    }

    /// <summary>Whether a solid part of the given object lies that way from the hero.</summary>
    private static bool IsOn(Transform part, Vector2 position, Vector2 direction, float distance) {
        for (var offset = -HeroHalfWidth; offset <= HeroHalfWidth; offset += HeroHalfWidth) {
            var hits = Physics2D.RaycastAll(position + new Vector2(offset, 0f), direction, distance);
            foreach (var hit in hits) {
                if (!hit.collider.isTrigger && hit.transform.IsChildOf(part)) return true;
            }
        }

        return false;
    }

    private bool IsBossDead() {
        if (PlayerData.instance == null || PlayerData.instance.defeatedFlowerQueen) return true;

        foreach (var entity in _entityManager.ActiveEntities) {
            if (entity.Type != EntityType.Nyleth) continue;

            var boss = _entityManager.IsSceneHost ? entity.Object.Host : entity.Object.Client;
            var health = boss != null ? boss.GetComponent<HealthManager>() : null;
            if (health != null && (health.isDead || health.hp <= 0)) return true;
        }

        return false;
    }
}
