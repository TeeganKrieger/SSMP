// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Runtime.CompilerServices;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// The fall of a player who goes down (docs/design/downed.md), for the own hero and for the copies of others alike.
/// It is made of the game's own clips, shown frame by frame: so a clip can be slowed or played backwards, which the
/// animator cannot, and no clip event or animation sync runs along.
/// </summary>
internal static class DownShow {
    /// <summary>One piece of a fall: a clip of the hero, stretched to a time.</summary>
    public readonly record struct Step(string Clip, float Seconds, bool Backwards = false);

    /// <summary>The falls to choose from; the debug command plays each of them.</summary>
    public static readonly Step[][] Variants = [
        // 1: the slow get-up backwards: over the knees, and it ends exactly in the lying pose
        [new Step("Prostrate Rise Slow", 1.3f, true)],
        // 2: hurt, the legs give way, from the knees to the ground
        [new Step("Wound", 0.3f), new Step("Weak Fall", 0.55f), new Step("Kneel To Prostrate", 0.45f)],
        // 3: dazed, then down
        [new Step("Weakened Stun", 0.6f), new Step("FallToProstrate", 0.6f)],
        // 4: the third one, quicker: for taking a cocoon
        [new Step("Weakened Stun", 0.4f), new Step("FallToProstrate", 0.55f)]
    ];

    /// <summary>The fall that is used.</summary>
    public const int Used = 3;

    /// <summary>The fall of a player who takes a cocoon.</summary>
    public const int Taken = 4;

    /// <summary>The fall that each copy is showing; any other clip ends it.</summary>
    private static readonly ConditionalWeakTable<GameObject, object> Falling = new();

    public static float Length(int variant) {
        var seconds = 0f;
        foreach (var step in Variants[variant - 1]) seconds += step.Seconds;
        return seconds;
    }

    /// <summary>
    /// Show a fall on an animator, for as long as <paramref name="goOn"/> says. Stops with the game's time.
    /// </summary>
    public static IEnumerator Fall(
        tk2dSpriteAnimator animator, int variant, Func<string, tk2dSpriteAnimationClip?> find, Func<bool> goOn
    ) {
        foreach (var step in Variants[variant - 1]) {
            var clip = find(step.Clip);
            if (clip?.frames is not { Length: > 0 }) {
                TestEventLog.Log("downed_fall_clip_missing", ("clip", step.Clip));
                continue;
            }

            for (var time = 0f; time < step.Seconds; time += Time.deltaTime) {
                if (animator == null || !goOn()) yield break;

                var frame = Mathf.Min((int) (time / step.Seconds * clip.frames.Length), clip.frames.Length - 1);
                if (step.Backwards) frame = clip.frames.Length - 1 - frame;
                Draw(animator, clip.frames[frame]);
                yield return null;
            }
        }
    }

    private static void Draw(tk2dSpriteAnimator animator, tk2dSpriteAnimationFrame frame) {
        try {
            animator.Stop();
            animator.Sprite.SetSprite(frame.spriteCollection, frame.spriteId);
        } catch (Exception e) {
            Logger.Debug($"Could not draw a frame of a fall: {e.Message}");
        }
    }

    /// <summary>The fall of another player, at normal speed and without shake or fades.</summary>
    public static void PlayRemote(GameObject player, int variant, Func<string, tk2dSpriteAnimationClip?> find) {
        var animator = player.GetComponent<tk2dSpriteAnimator>();
        if (animator == null || variant < 1 || variant > Variants.Length) return;

        var token = new object();
        Falling.Remove(player);
        Falling.Add(player, token);
        TestEventLog.Log("downed_fall_shown", ("variant", variant), ("player", player.transform.parent?.name));
        MonoBehaviourUtil.Instance.StartCoroutine(Fall(
            animator, variant, find,
            () => player != null && player.activeInHierarchy && Falling.TryGetValue(player, out var now) && now == token
        ));
    }

    public static void StopRemote(GameObject player) => Falling.Remove(player);
}
