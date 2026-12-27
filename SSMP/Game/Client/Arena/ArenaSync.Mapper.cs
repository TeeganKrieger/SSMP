// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// After the gauntlet of Hunter's March Shakra stays in that room and sells maps. Only the fighting Shakra of the scene
/// host sends her there, and what says that she was met is the save of each player, so every other player did not see
/// her there and found her gone later. The defeat of the gauntlet is shared: who has it, has her there.
/// </summary>
internal partial class ArenaSync {
    private const string MapperRoom = "Ant_04_mid";

    /// <summary>Her other seat in Hunter's March, which is hers until she was met after the gauntlet.</summary>
    private const string MapperOtherRoom = "Ant_20";
    private const string MapperBattle = "Black Thread States Thread Only Variant/Normal World/Battle Scene";

    /// <summary>Time for her last move of the fight, after which the game itself shows her to the scene host.</summary>
    private const float MapperArrivesSeconds = 6f;

    /// <summary>Where the game puts her above the floor.</summary>
    private const float MapperHeight = 2.7f;

    /// <summary>Her seat in the gauntlet's room, as the game puts her there for the scene host.</summary>
    private static readonly Vector2 MapperSeat = new(193.5f, 13.6f);

    private float _mapperDue;
    private float _mapperStraysSince;
    private float _mapperNextLook;

    /// <summary>As one of her rooms loads: the game goes by whether this player has met her after the gauntlet.</summary>
    private static void KeepMapper(string scene) {
        var data = PlayerData.instance;
        if (scene is not (MapperRoom or MapperOtherRoom) || data == null || !data.GetBool("ant04_battleCompleted") ||
            data.GetBool("mapperMetInAnt04")) {
            return;
        }

        data.SetBool("mapperMetInAnt04", true);
        data.SetBool("SeenMapperHuntersNest", true);
        TestEventLog.Log("arena_mapper_kept", ("scene", scene), ("how", "on_load"));
    }

    /// <summary>The gauntlet ended while this player was here: she comes to them as she does to the scene host.</summary>
    private void TickMapper() {
        if (Time.unscaledTime < _mapperNextLook) return;

        _mapperNextLook = Time.unscaledTime + 1f;
        var data = PlayerData.instance;
        if (CurrentScene != MapperRoom || data == null || !data.GetBool("ant04_battleCompleted")) {
            _mapperDue = 0f;
            return;
        }

        var npc = GameObject.Find(MapperBattle + "/Mapper NPC");
        var placement = npc == null ? null : npc.LocateMyFSM("Placement Control");
        if (npc != null && placement != null) SettleMapper(npc, placement);

        if (placement == null || placement.ActiveStateName != "Waiting") {
            _mapperDue = 0f;
            return;
        }

        if (_mapperDue <= 0f) {
            _mapperDue = Time.unscaledTime + MapperArrivesSeconds;
        }

        if (Time.unscaledTime < _mapperDue) return;

        // While waiting she is held high above the room
        var position = npc!.transform.position;
        var floor = Physics2D.Raycast(
            new Vector2(position.x, 17f), Vector2.down, 12f, LayerMask.GetMask("Terrain")
        );
        position.y = floor.collider != null ? floor.point.y + MapperHeight : 13.6f;
        placement.SendEvent("SHOP NPC START");
        npc.transform.position = position;
        TestEventLog.Log(
            "arena_mapper_kept", ("scene", CurrentScene), ("how", "arrived"),
            ("x", System.Math.Round(position.x, 1)), ("y", System.Math.Round(position.y, 1))
        );
    }

    /// <summary>
    /// She has arrived but is not at rest in her seat. A player who is not the scene host can keep her at what is left
    /// of the enemies, which never die for her, so she teleports about the room, or she never comes down from where
    /// she waits above it.
    /// </summary>
    private void SettleMapper(GameObject npc, PlayMakerFSM placement) {
        var attack = npc.LocateMyFSM("Attack Enemies");
        var fights = attack != null && attack.enabled && attack.ActiveStateName != "Idle";
        if (placement.ActiveStateName != "Activate Rest After Delay" ||
            !fights && Vector2.Distance(npc.transform.position, MapperSeat) < 1f) {
            _mapperStraysSince = 0f;
            return;
        }

        if (_mapperStraysSince <= 0f) _mapperStraysSince = Time.unscaledTime;
        if (Time.unscaledTime - _mapperStraysSince < MapperArrivesSeconds) return;

        _mapperStraysSince = 0f;
        if (attack != null) {
            // Her own way back to rest: she can be spoken to again
            if (fights) attack.SetState("Reset");
            attack.Fsm.RestartOnEnable = false;
            attack.enabled = false;
        }

        if (npc.GetComponent<Rigidbody2D>() is { } body) body.linearVelocity = Vector2.zero;
        if (npc.GetComponent<MeshRenderer>() is { } renderer) renderer.enabled = true;
        npc.transform.position = new Vector3(MapperSeat.x, MapperSeat.y, npc.transform.position.z);
        TestEventLog.Log("arena_mapper_kept", ("scene", CurrentScene), ("how", "settled"), ("fought", fights));
    }
}
