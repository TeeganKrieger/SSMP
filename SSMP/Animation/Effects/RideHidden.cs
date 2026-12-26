// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Animation.Effects;

/// <summary>
/// A traveller that a ride has taken. At the Ventrica tubes, Bellway stations and the submarine the game can hide the
/// own hero while it has no control; the others would go on seeing the last pose, so their picture is hidden as long.
/// Only those rooms: elsewhere the game hides the hero to draw something else in its place.
/// </summary>
internal class RideHidden : AnimationEffect {
    /// <summary>How long the hero has to be gone before it counts, against flicker.</summary>
    private const float Settle = 0.2f;

    /// <summary>How often "hidden" is said again, for players who come into the room.</summary>
    private const float RepeatSeconds = 0.5f;

    private const string SubmarineScene = "Bay_Submersible";

    private static float _goneSince = -1f;
    private static float _nextRepeat;
    private static bool _sentHidden;

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() => null;

    public static void Reset() {
        _goneSince = -1f;
        _sentHidden = false;
    }

    /// <summary>Report the own hero if a ride hid or showed it.</summary>
    /// <param name="hero">The own hero.</param>
    /// <param name="send">Sends the effect info to the others.</param>
    public static void Tick(HeroController hero, Action<byte[]> send) {
        var now = Time.unscaledTime;
        if (!IsTaken(hero)) {
            _goneSince = -1f;
            if (!_sentHidden) return;

            _sentHidden = false;
            TestEventLog.Log("ride_hidden", ("hidden", false), ("side", "sent"));
            send([0]);
            return;
        }

        if (_goneSince < 0f) _goneSince = now;
        if (now - _goneSince < Settle || _sentHidden && now < _nextRepeat) return;

        if (!_sentHidden) {
            TestEventLog.Log("ride_hidden", ("hidden", true), ("side", "sent"),
                ("scene", SceneManager.GetActiveScene().name));
        }

        _sentHidden = true;
        _nextRepeat = now + RepeatSeconds;
        send([1]);
    }

    private static bool IsTaken(HeroController hero) {
        if (!hero.TryGetComponent<MeshRenderer>(out var renderer) || renderer.enabled) return false;
        if (!hero.controlReqlinquished || hero.cState.dead || hero.cState.hazardDeath) return false;

        // A tool that stands in for the hero is shown to the others as a pose
        var tool = hero.transform.Find("Tool Effects/Tool Hornet");
        if (tool && tool.gameObject.activeInHierarchy) return false;

        var scene = SceneManager.GetActiveScene().name;
        return PlayerData.instance.travelling || scene == SubmarineScene ||
               FastTravelScenes._scenes.Values.Contains(scene) || FastTravelScenes._tubeScenes.Values.Contains(scene);
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (effectInfo is not { Length: > 0 }) return;

        var hider = playerObject.GetComponent<Hider>();
        if (effectInfo[0] == 0) {
            if (hider) hider.Show();
            return;
        }

        if (!hider) {
            hider = playerObject.AddComponent<Hider>();
            TestEventLog.Log("ride_hidden", ("hidden", true), ("side", "shown_to_me"),
                ("player", playerObject.transform.parent?.name));
        }

        hider.Hide();
    }

    /// <summary>
    /// Keeps the picture of one other player hidden. It comes back without a further report: when the player leaves
    /// the room or disconnects too.
    /// </summary>
    private class Hider : MonoBehaviour {
        private const float TimeoutSeconds = 2f;

        private float _until;

        public void Hide() {
            _until = Time.unscaledTime + TimeoutSeconds;
            Set(false);
        }

        public void Show() {
            Set(true);
            TestEventLog.Log("ride_hidden", ("hidden", false), ("side", "shown_to_me"));
            Destroy(this);
        }

        /// <summary>The figure and its name tag.</summary>
        private void Set(bool visible) {
            if (TryGetComponent<MeshRenderer>(out var own)) own.enabled = visible;

            var parent = transform.parent;
            var tag = parent ? parent.Find("Username") : null;
            if (tag && tag!.TryGetComponent<UprightNameTag>(out var name)) name.Hidden = !visible;
        }

        private void Update() {
            if (Time.unscaledTime > _until) Show();
        }

        private void OnDisable() => Show();
    }
}
