// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Arena;
using SSMP.Game.Client.Hunt;
using SSMP.Game.Client.Spectate;
using SSMP.Game.World;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// Manhunt and boss rooms: every game says whether its player is inside a boss area; a hunter for whom the server has
/// shut the room is put back; hunters cannot hurt bosses; and a runner cannot be hurt for a moment after a win.
/// </summary>
internal partial class BossDeathManager {
    /// <summary>Seconds a hunter may stand in a shut room before being put back.</summary>
    private const float HuntWarnSeconds = 3f;

    /// <summary>Seconds a runner cannot be hurt after a win or out of a memory, and the most with reward scenes.</summary>
    private const float HuntSafeSeconds = 5f, HuntSafeMostSeconds = 60f;

    private Hook? _huntHitHook;
    private string _huntScene = "";
    private bool _huntInside;
    private float _huntSentAt;
    private float _huntWarnedAt;
    private bool _huntWasMemory;
    private float _huntSafeUntil, _huntSafeAtMost;

    /// <summary>The last place of a hunter that was in no shut area: in this room, and in any.</summary>
    private Vector3? _huntOutside;

    private (string Scene, Vector2 Position)? _huntFree;

    /// <summary>The last place where a hunter stood in this room while it was open to them.</summary>
    private (string Scene, Vector2 Position)? _huntHere;

    /// <summary>Seconds between looks at where the boss area is: rooms load their parts over a while.</summary>
    private const float HuntAreaSeconds = 1f, HuntUnknownSeconds = 5f;

    private (Rect Area, string Source)? _huntArea;
    private string? _huntAreaSaid;
    private float _huntAreaAt, _huntEnteredAt;

    private void RegisterHuntHooks() {
        try {
            _huntHitHook = new Hook(typeof(HealthManager).GetMethod(nameof(HealthManager.Hit)), OnHuntHit);
        } catch (Exception e) {
            Logger.Error($"Could not hook the hits of hunters:\n{e}");
        }
    }

    private void DeregisterHuntHooks() {
        _huntHitHook?.Dispose();
        _huntHitHook = null;
        _huntScene = "";
        _huntInside = false;
        _huntSafeUntil = 0f;
        _huntFree = _huntHere = null;
    }

    private static IHitResponder.HitResponse OnHuntHit(
        Func<HealthManager, HitInstance, IHitResponder.HitResponse> orig, HealthManager self, HitInstance hit
    ) {
        if (HuntFights.LocalIsHunter && GamePatcher.IsLocalHitSource(hit) && HuntFights.IsBoss(self.gameObject)) {
            return IHitResponder.Response.None;
        }

        return orig(self, hit);
    }

    private static bool IsBeatenRoom(HuntBossRooms.Room room) {
        var data = PlayerData.instance;
        var flag = room.Act3Flag != null && data?.GetBool("blackThreadWorld") == true ? room.Act3Flag : room.Flag;
        // Without a field for it, a room has a boss while one is to be seen
        return flag == null ? !HuntFights.AnyBossHere() : data?.GetBool(flag) == true;
    }

    /// <summary>Whether the room is shut for the own hunter.</summary>
    private bool IsHuntShut {
        get {
            var scene = SceneUtil.GetCurrentSceneName();
            return HuntLink.Current?.ArenaClosed(scene) == true &&
                   (HuntBossRooms.Find(scene) is not { } room || !IsBeatenRoom(room));
        }
    }

    private void UpdateHunt() {
        if (!HuntFights.InMatch || !_netClient.IsConnected) {
            _huntInside = false;
            _huntScene = "";
            return;
        }

        var hero = HeroController.SilentInstance;
        if (hero == null) return;

        var scene = SceneUtil.GetCurrentSceneName();
        var changed = scene != _huntScene;
        if (changed) {
            var memory = global::GameManager.instance != null && global::GameManager.instance.IsMemoryScene();
            // The server forgot this player when they left the room
            _huntInside = false;
            _huntScene = scene;
            _huntOutside = null;
            _huntArea = null;
            _huntAreaSaid = null;
            _huntAreaAt = 0f;
            _huntEnteredAt = Time.unscaledTime;
            _huntWarnedAt = 0f;
            _huntFree = _huntHere;
            if (_huntWasMemory && !memory) ProtectRunner("memory_left");
            _huntWasMemory = memory;
        }

        if (hero.controlReqlinquished && Time.time < _huntSafeUntil) {
            _huntSafeUntil = Mathf.Min(Time.time + HuntSafeSeconds, _huntSafeAtMost);
        }

        if (WorldSpectator.IsSpectating || SceneUtil.IsNonGameplayScene(scene)) {
            ReportInside(false);
            return;
        }

        if (!hero.cState.transitioning) LookForArea(scene);

        // Where the area cannot be told, a runner counts as there and a hunter as not: the room is shut for nobody
        var inside = IsInBossArea(hero, scene) ?? HuntFights.LocalIsRunner;
        ReportInside(inside && !hero.cState.dead);

        if (!HuntFights.LocalIsHunter) return;

        var shut = IsHuntShut;
        if (!shut || !inside) {
            _huntWarnedAt = 0f;
            NoteWayBack(hero, scene, shut);
            return;
        }

        if (hero.cState.dead || hero.cState.transitioning) return;

        if (_huntWarnedAt <= 0f) {
            _huntWarnedAt = Time.unscaledTime;
            var status = HuntLink.Current.Status;
            UiManager.InternalChatBox.AddMessage(
                status?.EarlyArenas.Contains(scene) == true ? Texts.Get("downed.no_runner_yet") :
                status?.FullArenas.Contains(scene) == true ? Texts.Get("downed.enough_hunters") :
                Texts.Get("downed.room_shut")
            );
        } else if (Time.unscaledTime - _huntWarnedAt >= HuntWarnSeconds) {
            _huntWarnedAt = 0f;
            PutBack(hero, scene);
        }
    }

    /// <summary>
    /// Keep where a hunter can be put back to: the last place where they stood outside of the area, which is on the
    /// side they come from, and the last in this room, for the next one.
    /// </summary>
    private void NoteWayBack(HeroController hero, string scene, bool shut) {
        if (!hero.cState.onGround || hero.cState.dead || hero.cState.transitioning) return;

        var at = hero.transform.position;
        if (!IsSafeStand(hero, at)) return;

        if (!shut) _huntHere = (scene, at);
        if (_huntArea is not { } found) return;

        var area = found.Area;
        // A step away from it, so that nobody lands on its edge
        area = Rect.MinMaxRect(area.xMin - 1f, area.yMin - 1f, area.xMax + 1f, area.yMax + 1f);
        if (!area.Contains((Vector2) at)) _huntOutside = at;
    }

    private void LookForArea(string scene) {
        if (Time.unscaledTime < _huntAreaAt) return;

        _huntAreaAt = Time.unscaledTime + HuntAreaSeconds;
        if (HuntBossRooms.Find(scene) is not { } room || IsBeatenRoom(room)) {
            _huntArea = null;
            return;
        }

        _huntArea = HuntArea.Find(room, _arenaSync.BattleAreas());
        var source = _huntArea?.Source ?? "unknown";
        if (source == _huntAreaSaid ||
            _huntArea == null && Time.unscaledTime - _huntEnteredAt < HuntUnknownSeconds) return;

        _huntAreaSaid = source;
        TestEventLog.Log("hunt_area", ("scene", scene), ("source", source));
        if (_huntArea != null) return;

        _netClient.UpdateManager.AddArenaData(new ArenaData {
            Kind = ArenaDataKind.HuntPresence, Scene = scene, Key = "", State = 2
        });
    }

    private void PutBack(HeroController hero, string scene) {
        string way;
        // Not one that the area has grown over since
        if (_huntOutside is { } at && _huntArea?.Area.Contains((Vector2) at) != true) {
            way = "outside_area";
            hero.transform.position = at;
            if (hero.GetComponent<Rigidbody2D>() is { } body) body.linearVelocity = Vector2.zero;
        } else if (_huntFree is { } free && free.Scene != scene &&
                   _teleportManager.TryLoadAt(free.Scene, free.Position)) {
            way = "last_room";
        } else {
            way = "bench";
            _returnToBench();
        }

        TestEventLog.Log("hunt_put_back", ("scene", scene), ("way", way));
    }

    /// <summary>
    /// Whether the hero is in the area of the room's boss, null where that cannot be told. A running arena counts
    /// first; without an entry in the table only a running fight does.
    /// </summary>
    private bool? IsInBossArea(HeroController hero, string scene) {
        if (HuntBossRooms.Find(scene) is not { } room || IsBeatenRoom(room)) {
            return _arenaSync.IsHeroInRunningArena && _teleportManager.IsInBossFight;
        }

        if (_arenaSync.IsHeroInRunningArena) return true;

        return _huntArea?.Area.Contains((Vector2) hero.transform.position);
    }

    private void ReportInside(bool inside) {
        // Said again every second while inside: the server drops what overtakes the room change
        if (inside == _huntInside && (!inside || Time.unscaledTime - _huntSentAt < 1f)) return;

        _huntInside = inside;
        _huntSentAt = Time.unscaledTime;
        _netClient.UpdateManager.AddArenaData(new ArenaData {
            Kind = ArenaDataKind.HuntPresence, Scene = _huntScene, Key = "", State = (byte) (inside ? 1 : 0)
        });
    }

    private void ProtectRunner(string why) {
        if (!HuntFights.LocalIsRunner) return;

        _huntSafeUntil = Time.time + HuntSafeSeconds;
        _huntSafeAtMost = Time.time + HuntSafeMostSeconds;
        TestEventLog.Log("hunt_protected", ("why", why), ("scene", SceneUtil.GetCurrentSceneName()));
    }

    /// <summary>Whether damage to the own hero is dropped now.</summary>
    private bool IsHuntSafe => HuntFights.LocalIsRunner && Time.time < _huntSafeUntil;
}
