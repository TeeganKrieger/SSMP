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
        _huntFree = null;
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
        return data != null && data.GetBool(
            room.Act3Flag != null && data.GetBool("blackThreadWorld") ? room.Act3Flag : room.Flag
        );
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
            _huntWarnedAt = 0f;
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

        var inside = IsInBossArea(hero, scene);
        ReportInside(inside && !hero.cState.dead);

        if (!HuntFights.LocalIsHunter) return;

        var shut = IsHuntShut;
        if (!shut || !inside) {
            _huntWarnedAt = 0f;
            if (hero.cState.onGround && !hero.cState.dead && !hero.cState.transitioning) {
                _huntOutside = hero.transform.position;
                if (!shut) _huntFree = (scene, hero.transform.position);
            }

            return;
        }

        if (hero.cState.dead || hero.cState.transitioning) return;

        if (_huntWarnedAt <= 0f) {
            _huntWarnedAt = Time.unscaledTime;
            UiManager.InternalChatBox.AddMessage("This boss room is shut for you now");
        } else if (Time.unscaledTime - _huntWarnedAt >= HuntWarnSeconds) {
            _huntWarnedAt = 0f;
            PutBack(hero, scene);
        }
    }

    private void PutBack(HeroController hero, string scene) {
        string way;
        if (_huntOutside is { } at) {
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
    /// The area of the room's boss: the running arena's, else the one of the table, else the whole room. Without an
    /// entry only a running fight counts.
    /// </summary>
    private bool IsInBossArea(HeroController hero, string scene) {
        if (HuntBossRooms.Find(scene) is not { } room || IsBeatenRoom(room)) {
            return _arenaSync.IsHeroInRunningArena && _teleportManager.IsInBossFight;
        }

        if (_arenaSync.IsHeroInRunningArena) return true;
        if (room.Area is not { } area) return true;

        var at = hero.transform.position;
        return at.x >= area[0] && at.x <= area[2] && at.y >= area[1] && at.y <= area[3];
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
