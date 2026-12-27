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

    private float _mapperDue;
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
}
