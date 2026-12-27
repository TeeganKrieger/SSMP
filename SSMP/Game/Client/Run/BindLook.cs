// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using SSMP.Game.Client.BossDeath;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Run;

/// <summary>The parts of binding a body that are seen and heard, one after the other.</summary>
internal enum BindPhase : byte { Jump = 6, Stab = 7, Hang = 8, Bind = 9, Burst = 10 }

/// <summary>
/// What every game shows of somebody who binds a body, the own hero as the copies of others: her clips drawn frame by
/// frame, so that no event of theirs reaches anybody's scripts, the game's sounds and the silk.
/// </summary>
internal static class BindLook {
    /// <summary>The first of the variants of <see cref="DownShow"/>'s message that mean these.</summary>
    public const int First = (int) BindPhase.Jump;

    private static readonly Dictionary<string, AudioClip> Clips = new();

    /// <summary>The silk of the shrine is this much wider than that of her own Bind (seen beside each other).</summary>
    private const float SilkScale = 2f;

    /// <summary>The copies of others on which a binding is being drawn, and when last.</summary>
    private static readonly Dictionary<GameObject, float> Drawn = new();

    /// <summary>
    /// Whether this copy of another player is shown binding a body. Their own game may draw them as the shrine's
    /// stand-in and hide them for it; here they are only hidden if that stand-in can be drawn.
    /// </summary>
    public static bool Draws(GameObject who) =>
        Drawn.TryGetValue(who, out var at) && Time.unscaledTime - at < 0.5f;

    /// <summary>When another player's binding of a body was last drawn here, in unscaled time.</summary>
    public static float LastSeenAt { get; private set; } = float.NegativeInfinity;

    private static (string Clip, bool Loop) ClipOf(BindPhase phase) => phase switch {
        BindPhase.Jump => ("Airborne", true),
        BindPhase.Stab => ("DownSpike", false),
        // Hanging on the needle
        BindPhase.Hang => ("DownSpike", false),
        BindPhase.Bind => ("Bind First", true),
        _ => ("BindBurst First", false)
    };

    /// <summary>Draw the frame of a phase at a time in it.</summary>
    public static void Draw(
        tk2dSpriteAnimator animator, Func<string, tk2dSpriteAnimationClip?> find, BindPhase phase, float seconds,
        bool standIn = true
    ) {
        // The light stays for as long as she hangs
        if (phase >= BindPhase.Hang) BindLight.Feed(animator.gameObject);

        var (name, loop) = ClipOf(phase);
        // The game's own stand-in of the shrine in her place, where it is to be had
        if (standIn && ChapelArt.StandIn(
                animator.gameObject,
                phase switch { BindPhase.Jump => "Stab Antic", BindPhase.Stab => "Stab", _ => "Stab Land" }
            )) {
            animator.Stop();
            return;
        }

        var clip = find(name);
        if (clip?.frames is not { Length: > 0 } frames) return;

        var frame = phase == BindPhase.Hang ? frames.Length - 1 : (int) (seconds * clip.fps);
        frame = loop ? frame % frames.Length : Mathf.Min(frame, frames.Length - 1);
        animator.Stop();
        animator.Sprite.SetSprite(frames[frame].spriteCollection, frames[frame].spriteId);
    }

    /// <summary>The sounds and effects at the start of a phase.</summary>
    /// <param name="who">The hero or the copy of another player.</param>
    /// <param name="bind">Which bind it is, from 1: each is stronger than the one before.</param>
    public static void Begin(GameObject who, BindPhase phase, bool own, int bind) {
        try {
            var hero = HeroController.SilentInstance;
            if (hero == null) return;

            switch (phase) {
                case BindPhase.Jump:
                    Voice(who, hero.gruntAudioTable, own);
                    Sound(who, ChapelArt.Jump, own);
                    break;
                case BindPhase.Stab:
                    Voice(who, hero.attackAudioTable, own);
                    Sound(who, ChapelArt.Sword, own);
                    break;
                case BindPhase.Hang:
                    // The needle has just gone in, unless she only hangs again after a bind
                    var light = BindLight.For(who, out var stabbed);
                    if (stabbed) {
                        if (!ChapelArt.Stroke(who, true)) light.Strike(0);
                        Sound(who, ChapelArt.Hit, own);
                    }

                    light.Voice(true);

                    break;
                case BindPhase.Bind:
                    Voice(who, hero.attackAudioTable, own);
                    Sound(who, ChapelArt.Hit, own);
                    var around = BindLight.For(who, out _);
                    around.Voice(false);
                    if (!ChapelArt.Stroke(who, false)) around.Strike(bind);
                    // Drawn loops only where the game's silk is not to be had
                    around.Loops(bind, !TakeEffect.BindSilk(who.transform, who.transform, "Bind Silk", 2f, SilkScale));
                    break;
                case BindPhase.Burst:
                    ChapelArt.Flash(who);
                    BindLight.For(who, out _).Burst(bind);
                    Voice(who, hero.woundHeavyAudioTable, own);
                    break;
            }
        } catch (Exception e) {
            Logger.Warn($"Could not show a step of binding a body: {e.Message}");
        }
    }

    private static void Voice(GameObject who, RandomAudioClipTable? table, bool own) {
        if (table == null) return;

        if (own) {
            table.SpawnAndPlayOneShot(who.transform.position, true);
            return;
        }

        var clip = table.SelectClip(true);
        if (clip != null) SSMP.Animation.RemoteSound.Play(who, clip, volume: table.SelectVolume());
    }

    /// <summary>A clip of the game by name; most are loaded with the rooms that have bodies to bind.</summary>
    private static void Sound(GameObject who, string name, bool own) {
        // Searching all loaded clips is not cheap
        if (!Clips.TryGetValue(name, out var clip) || clip == null) {
            foreach (var loaded in Resources.FindObjectsOfTypeAll<AudioClip>()) {
                if (loaded.name != name) continue;

                Clips[name] = clip = loaded;
                break;
            }
        }

        var art = ChapelArt.Sound(name);
        if (art != null) clip = art;
        clip ??= HeroController.SilentInstance?.nailArtChargeComplete;
        if (clip == null) return;

        if (own) Util.AudioUtil.PlayAudio(clip, who);
        else SSMP.Animation.RemoteSound.Play(who, clip);
    }

    /// <summary>Another player's phase, drawn until the next message or clip of theirs.</summary>
    public static IEnumerator Remote(
        GameObject player, tk2dSpriteAnimator animator, BindPhase phase, int bind,
        Func<string, tk2dSpriteAnimationClip?> find, Func<bool> goOn, bool atShrine = false
    ) {
        // Before the start, so that its sounds and silk are made on the body
        if (atShrine) ShrinePlace.Hold(player, phase == BindPhase.Jump);
        Drawn[player] = Time.unscaledTime;
        Begin(player, phase, false, bind);
        for (var time = 0f; time < 30f && animator != null && goOn(); time += Time.deltaTime) {
            if (atShrine) ShrinePlace.Hold(player, phase == BindPhase.Jump);
            Draw(animator, find, phase, time);
            LastSeenAt = Drawn[player] = Time.unscaledTime;
            yield return null;
        }
    }
}
