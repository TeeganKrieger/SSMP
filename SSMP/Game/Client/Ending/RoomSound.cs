// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SSMP.Util;
using UnityEngine;
using UnityEngine.Audio;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Ending;

/// <summary>
/// The music after the way back from an ending: it has to be what the room plays after a normal load, whatever the
/// cutscenes, the watching or the last fight left behind. A game that watched and followed came back with the music of
/// the boss's lair. Only a cue that was heard in the boss room is taken as left over: some rooms start their music by
/// a script, which the room's own settings say nothing about.
/// </summary>
internal static class RoomSound {
    /// <summary>Given to the load and to what starts music late.</summary>
    private const float Wait = 4f;

    private const float FadeSeconds = 1f;

    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static IEnumerator Check(HashSet<MusicCue> bossRoom) {
        var scene = SceneUtil.GetCurrentSceneName();
        yield return new WaitForSecondsRealtime(Wait);
        if (SceneUtil.GetCurrentSceneName() != scene) yield break;

        try {
            Apply(scene, bossRoom);
        } catch (Exception e) {
            Logger.Warn($"Could not check the music after the ending: {e.Message}");
        }
    }

    private static void Apply(string scene, HashSet<MusicCue> bossRoom) {
        var gameManager = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        if (gameManager == null || gameManager.sm == null || hero == null) return;

        var audio = gameManager.AudioManager;
        var own = Field<MusicCue>(gameManager.sm, "musicCue");
        var expected = own != null ? own.ResolveAlternatives() : null;
        var played = audio.CurrentMusicCue;
        // A cue without any music counts as none
        var same = played == expected || expected == null && played != null && played.name == "None";

        var leftOver = !same && played != null && bossRoom.Contains(played);

        // A part of the room with music of its own, which the hero stands in, plays as it should
        var inRegion = Object.FindObjectsByType<MusicRegion>(FindObjectsSortMode.None).Any(
            r => r.GetComponents<Collider2D>().Any(c => c.enabled && c.OverlapPoint(hero.transform.position))
        );

        var change = !same && !inRegion && (expected != null || leftOver);
        if (change) {
            if (expected != null) audio.ApplyMusicCue(expected, 0f, FadeSeconds, false);
            else audio.StopAndClearMusic();

            var snapshot = Field<AudioMixerSnapshot>(gameManager.sm, "musicSnapshot");
            if (snapshot != null) snapshot.TransitionTo(FadeSeconds);
        }

        TestEventLog.Log(
            "ending_sound_checked", ("scene", scene), ("room", expected == null ? "none" : expected.name),
            ("played", played == null ? "none" : played.name), ("inRegion", inRegion),
            ("changed", change)
        );
    }

    private static T? Field<T>(CustomSceneManager manager, string name) where T : class =>
        typeof(CustomSceneManager).GetField(name, Private | BindingFlags.Public)?.GetValue(manager) as T;
}
