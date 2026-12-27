// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Linq;
using SSMP.Game.Client.Spectate;
using SSMP.Game.Client.Teleport;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.BossDeath;

/// <summary>Waking where the body lay, for who was revived by their cocoon being brought to it.</summary>
internal partial class BossDeathManager {
    /// <summary>Time for the room's ground to be there after it was loaded.</summary>
    private const float RoomSettleSeconds = 0.3f;

    private const float WhiteOutSeconds = 0.8f;

    /// <summary>Nothing hurts who is rising at their body, and for a moment after.</summary>
    private float _unhurtUntil;

    /// <summary>
    /// Under a black or white screen: change to the room of the body if need be, lie where it lay and get up slowly.
    /// <paramref name="lies"/> is called once she lies there. If it was never called, the room or a place in it could not
    /// be had; the screen is still covered then.
    /// </summary>
    /// <param name="scene">The room of the body.</param>
    /// <param name="body">Where the body lies, zero if only the room is known.</param>
    /// <param name="reload">The room has to be loaded even if it is the right one (it was only watched).</param>
    /// <param name="veil">The color that covers the screen, black or white.</param>
    /// <param name="showFrom">The screen is not cleared before this unscaled time.</param>
    /// <param name="seconds">The longest wait for the room.</param>
    /// <param name="goOn">Whether this waking is still wanted.</param>
    /// <param name="lies">She lies there.</param>
    internal IEnumerator WakeAtBody(
        string scene, Vector2 body, bool reload, Color veil, float showFrom, float seconds, Func<bool> goOn, Action lies
    ) {
        var hero = HeroController.SilentInstance;
        var gameManager = global::GameManager.instance;
        var pd = PlayerData.instance;
        if (hero == null || RespawnHelper.IsMemoryPlace(scene) ||
            RespawnHelper.IsMemoryPlace(SceneUtil.GetCurrentSceneName())) yield break;

        var until = Time.unscaledTime + seconds;
        // Somebody who sits at a bench gets off it only by the room being loaded again
        if (reload || pd.atBench || SceneUtil.GetCurrentSceneName() != scene) {
            pd.atBench = false;
            Stand(hero);
            while (!_teleportManager.TryLoadDark(scene, body)) {
                if (!goOn() || Time.unscaledTime >= until) yield break;

                yield return null;
            }

            while (_teleportManager.IsTeleporting || gameManager.IsInSceneTransition) yield return null;
            Watching.Fade(veil, 0f);
            // Out of the white there is no time to lose
            yield return new WaitForSecondsRealtime(veil == Color.black ? RoomSettleSeconds : RoomSettleSeconds / 3f);
        }

        hero = HeroController.SilentInstance;
        if (!goOn() || hero == null || SceneUtil.GetCurrentSceneName() != scene) {
            if (hero != null && !hero.cState.dead) HandBack(hero);
            yield break;
        }

        // Left off by watching
        hero.tilemapTestActive = true;
        if (BodySpot(hero, body) is not var (at, way)) yield break;

        Lie(hero);
        _dropping = false;
        hero.transform.position = at;
        hero.GetComponent<HeroAnimationController>().PlayClipForced("Prostrate");
        hero.SetHazardRespawn(RespawnAt(at, "body_wake"), hero.cState.facingRight);
        // Up again as far as the game goes: what is left is only the lying to be seen
        Stand(hero);
        var animation = hero.GetComponent<HeroAnimationController>();
        var rising = Mathf.Max(0f, animation.GetClipDuration(RiseClip));
        _unhurtUntil = Time.time + CameraSeconds + rising + ProtectedSeconds;
        TestEventLog.Log(
            "body_wake", ("scene", scene), ("way", way), ("x", System.Math.Round(at.x, 1)),
            ("y", System.Math.Round(at.y, 1))
        );
        lies();

        var camera = gameManager.cameraCtrl;
        camera.StopFreeze(true);
        if (camera.CurrentLockArea != null) camera.SetMode(CameraController.CameraMode.LOCKED);
        yield return PlaceCamera(camera);
        while (Time.unscaledTime < showFrom) yield return null;
        if (hero == null) yield break;

        // Again: the wait may have been long
        _unhurtUntil = Time.time + rising + ProtectedSeconds;
        StartRise(hero);
        Watching.Fade(
            new Color(veil.r, veil.g, veil.b, 0f), veil == Color.black ? rising * 0.5f : WhiteOutSeconds
        );
        yield return new WaitForSeconds(rising);
        if (hero != null && !hero.cState.dead) HandBack(hero);
    }

    private static void HandBack(HeroController hero) {
        hero.AffectedByGravity(true);
        hero.StartAnimationControl();
        hero.RegainControl();
        hero.AcceptInput();
    }

    /// <summary>
    /// Where to lie: where the body lay, else safe ground close to it, else at a way into the room. Null if there is
    /// none of these.
    /// </summary>
    private static (Vector3 At, string Way)? BodySpot(HeroController hero, Vector2 body) {
        var z = hero.transform.position.z;
        if (body != Vector2.zero) {
            var at = new Vector3(body.x, body.y, z);
            if (IsSafeStand(hero, at)) return (at, "body");
            if (StandNear(hero, at) is var (near, _)) return (near, "near");
        }

        foreach (var entrance in TransitionPoint.TransitionPoints.Where(p => p != null && p.respawnMarker != null)) {
            var marker = entrance.respawnMarker.transform.position;
            if (SafeStandBelow(hero, new Vector3(marker.x, marker.y + 1f, z), 20f) is { } spot) return (spot, "marker");
        }

        return null;
    }

    /// <summary>Safe ground on which the hero can stand below a point, else close beside it with nothing between.</summary>
    private static (Vector3 At, string Way)? StandNear(HeroController hero, Vector3 at) {
        if (SafeStandBelow(hero, at + Vector3.up * 0.2f, 60f) is { } below && InRoom(below)) return (below, "below");

        for (var step = 1; step <= 8; step++) {
            foreach (var side in new[] { -1f, 1f }) {
                if (Helper.IsRayHittingNoTriggers(at, new Vector2(side, 0f), step, TerrainMask, out _)) continue;

                var beside = at + new Vector3(side * step, 0.5f, 0f);
                if (SafeStandBelow(hero, beside, 20f) is { } near && InRoom(near)) return (near, "near");
            }
        }

        return null;
    }
}
