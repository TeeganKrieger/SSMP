// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Linq;
using SSMP.Animation;
using SSMP.Hooks;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using AnimationClip = SSMP.Animation.AnimationClip;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// What the own screen shows of going down and getting up: the slow fall with a shaking camera, and short fades to
/// black around the change to watching and back. Nothing that counts waits for any of it, and the black is taken away
/// on every way out.
/// </summary>
internal partial class BossDeathManager {
    private const float FadeSeconds = 0.3f;

    /// <summary>Seconds that the lying hero is seen before the screen goes dark.</summary>
    private const float LyingSeconds = 0.4f;

    /// <summary>How a hero that was hit in the air comes down, in units and seconds; about as in the game.</summary>
    private const float DropGravity = 45f, DropSpeed = 20f;

    /// <summary>How long the screen stays black for the camera to find its place before getting up.</summary>
    private const float CameraSeconds = 0.15f;

    /// <summary>A show that has not ended by now is broken off.</summary>
    private const float ShowLimit = 5f;

    /// <summary>The count of the running fall: another one, or none, ends it.</summary>
    private int _show;

    /// <summary>Whether the screen is black because of this.</summary>
    private bool _dark;

    private bool _watchNow;
    private bool _snapCamera;
    private bool _placed;
    private Vector3 _lyingSpot;

    /// <summary>Whether the hero was hit in the air and falls straight down to <see cref="_lyingSpot"/>.</summary>
    private bool _dropping;

    private void Darken() {
        _dark = true;
        Fade(Color.black, FadeSeconds);
    }

    private void Lighten(float seconds = FadeSeconds) {
        if (!_dark) return;

        _dark = false;
        Fade(new Color(0f, 0f, 0f, 0f), seconds);
    }

    private static void Fade(Color color, float seconds) {
        try {
            ScreenFaderUtils.Fade(ScreenFaderUtils.GetColour(), color, seconds);
        } catch (Exception e) {
            Logger.Warn($"Could not fade the screen: {e.Message}");
        }
    }

    /// <summary>The black must never stay: taken away whenever nobody is lying any more.</summary>
    private void UpdateShow() {
        if (_dark && !IsHolding && !_demo && !EventHooks.IsReturningToMainMenu) Lighten();
        else if (_dark && IsAtMenu()) _dark = false;
    }

    /// <summary>Put the lying hero where it belongs.</summary>
    private void Place() {
        if (_placed) return;

        _placed = true;
        var hero = HeroController.SilentInstance;
        if (hero == null || SceneUtil.GetCurrentSceneName() != _downScene) return;

        hero.transform.position = _lyingSpot;
        hero.GetComponent<HeroAnimationController>().PlayClipForced("Prostrate");
    }

    /// <summary>End whatever is shown of going down, at once.</summary>
    private void EndShow() {
        _show++;
        try {
            Place();
        } catch (Exception e) {
            Logger.Warn($"Could not place the lying player: {e.Message}");
        }

        // A quit and the menu have fades of their own
        if (!EventHooks.IsReturningToMainMenu) Lighten();
    }

    private static void Shake(HeroController hero, CameraShakeProfile profile) {
        try {
            // The game's own shake: it brings the controller's rumble and keeps to the settings for both
            GlobalSettings.Camera.MainCameraShakeManager.DoShake(profile, hero, false);
        } catch (Exception e) {
            Logger.Warn($"Could not shake the camera: {e.Message}");
        }
    }

    /// <summary>The fall itself on the own hero, seen by the others as well. Ebbs away with the fall.</summary>
    private IEnumerator FallDown(HeroController hero, int variant, Func<bool> goOn) {
        Shake(hero, GlobalSettings.Camera.BigShake);
        if (_netClient.IsConnected) {
            _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.DownedFall, 0, [(byte) variant]);
        }

        var length = DownShow.Length(variant);
        var controller = hero.GetComponent<HeroAnimationController>();
        var start = Time.time;
        var second = false;
        var third = false;
        var fall = DownShow.Fall(
            hero.GetComponent<tk2dSpriteAnimator>(), variant, controller.GetClip, goOn
        );
        while (fall.MoveNext()) {
            var part = (Time.time - start) / length;
            if (!second && part >= 0.35f) {
                second = true;
                Shake(hero, GlobalSettings.Camera.AverageShake);
            } else if (!third && part >= 0.65f) {
                third = true;
                Shake(hero, GlobalSettings.Camera.SmallShake);
            }

            yield return fall.Current;
        }
    }

    /// <summary>
    /// Down to the ground, faster and faster, while the fall is shown. By hand: the lying hero has no physics, so that
    /// nothing can push her.
    /// </summary>
    private IEnumerator Drop(HeroController hero, Func<bool> goOn) {
        var speed = 0f;
        while (goOn() && !_placed && hero != null) {
            speed = Mathf.Min(speed + DropGravity * Time.deltaTime, DropSpeed);
            var at = hero.transform.position;
            at.y = Mathf.Max(at.y - speed * Time.deltaTime, _lyingSpot.y);
            hero.transform.position = at;
            if (at.y <= _lyingSpot.y) break;

            yield return null;
        }

        _dropping = false;
    }

    /// <summary>Fall, lie, and go over to watching under a short black.</summary>
    private IEnumerator ShowGoingDown(HeroController hero, string scene) {
        var run = ++_show;
        var manager = global::GameManager.instance;
        var start = Time.unscaledTime;
        bool GoOn() => run == _show && !manager.isPaused && Time.unscaledTime - start < ShowLimit;
        TestEventLog.Log("downed_show", ("step", "fall"), ("variant", DownShow.Used));

        if (_dropping) MonoBehaviourUtil.Instance.StartCoroutine(Drop(hero, GoOn));
        var fall = FallDown(hero, DownShow.Used, GoOn);
        while (fall.MoveNext()) yield return fall.Current;
        if (run != _show) yield break;

        // Still on the way down from high up
        while (_dropping && GoOn()) yield return null;
        if (run != _show) yield break;

        // Over a pit, spikes or water the hero stays where the hit was until the screen is dark: no slide through the room
        var away = Vector2.Distance(hero.transform.position, _lyingSpot) >= 0.5f;
        if (!away) Place();

        for (var time = 0f; time < LyingSeconds && GoOn(); time += Time.deltaTime) yield return null;

        // With nobody to watch (all down at once) the picture stays as it is, unless the hero has to be moved
        var watch = GoOn() && _fights.TryGetValue(scene, out var fight) &&
                    fight.Phase == BossFightPhase.Running && fight.Alive.Count > 0;
        if (run != _show) yield break;

        var fade = watch || away;
        if (fade) {
            TestEventLog.Log("downed_show", ("step", "black"));
            Darken();
            for (var time = 0f; time < FadeSeconds && GoOn(); time += Time.deltaTime) yield return null;
            if (run != _show) yield break;
        }

        Place();
        _snapCamera = true;
        _watchNow = true;
        // One frame for the camera to get there
        yield return null;
        if (run != _show) yield break;

        TestEventLog.Log("downed_show", ("step", "watch"), ("faded", fade), ("seconds", Time.unscaledTime - start));
        Lighten();
    }

    private bool _demo;

    /// <summary>
    /// Debug: the whole show on the own hero standing in a room, without any death, so that the falls can be filmed.
    /// </summary>
    public void ShowDemo(int variant) {
        var hero = HeroController.SilentInstance;
        if (_demo || IsHolding || hero == null || !hero.cState.onGround || hero.cState.dead || variant < 1 ||
            variant > DownShow.Variants.Length) {
            return;
        }

        MonoBehaviourUtil.Instance.StartCoroutine(Demo(hero, variant));
    }

    private IEnumerator Demo(HeroController hero, int variant) {
        _demo = true;
        var scene = SceneUtil.GetCurrentSceneName();
        var animation = hero.GetComponent<HeroAnimationController>();
        bool GoOn() => hero != null && SceneUtil.GetCurrentSceneName() == scene && !hero.cState.dead;
        hero.RelinquishControl();
        hero.StopAnimationControl();
        hero.GetComponent<Rigidbody2D>().linearVelocity = Vector2.zero;
        TestEventLog.Log("downed_demo", ("variant", variant), ("seconds", DownShow.Length(variant)));

        var fall = FallDown(hero, variant, GoOn);
        while (fall.MoveNext()) yield return fall.Current;
        if (GoOn()) {
            animation.PlayClipForced("Prostrate");
            yield return new WaitForSeconds(LyingSeconds);
            Darken();
            yield return new WaitForSeconds(FadeSeconds);
            Lighten();
            yield return new WaitForSeconds(1.5f);
            Darken();
            yield return new WaitForSeconds(FadeSeconds);
        }

        // A death or another room meanwhile: nothing more of the demo, and control is theirs
        if (GoOn()) {
            animation.PlayClipForced(RiseClip);
            var rising = Mathf.Max(0f, animation.GetClipDuration(RiseClip));
            Lighten(rising * 0.5f);
            yield return new WaitForSeconds(rising);
        }

        Lighten();
        if (hero != null && !hero.cState.dead) {
            hero.StartAnimationControl();
            hero.RegainControl();
        }

        _demo = false;
    }
}
