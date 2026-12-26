// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Looping movers that carry things (the sea of Pharloom Bay with the submarine on it) in step for all players of a
/// room. The game moves them only while they are on screen and slows them with every freeze frame, so each game drifts
/// by its own. While others are in the room they run all the time and in real time; a player who enters takes over the
/// scene host's place in the loop, gradually if the hero is near, so that nothing jumps.
/// </summary>
internal class MoverClock {
    /// <summary>Seconds of the loop that are made up or waited per second while the hero is near.</summary>
    private const float CatchUpRate = 0.5f;

    private const float NearCheckSeconds = 0.25f;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly FieldInfo? CullingField = typeof(VectorCurveAnimator).GetField("cullingMode", Members);
    private static readonly FieldInfo? RealtimeField = typeof(VectorCurveAnimator).GetField("isRealtime", Members);
    private static readonly FieldInfo? NextUpdateField =
        typeof(VectorCurveAnimator).GetField("nextUpdateTime", Members);
    private static readonly FieldInfo? ElapsedField = typeof(VectorCurveAnimator).GetField("elapsed", Members);
    private static readonly FieldInfo? DelayField = typeof(VectorCurveAnimator).GetField("delayLeft", Members);

    private class Target {
        public VectorCurveAnimator Mover = null!;
        public float Elapsed;
        public float Delay;
        public float Since;
        public float Duration;
        public Func<bool> IsNear = null!;
        public bool Near = true;
        public float NextNearCheck;
    }

    /// <summary>The movers that run for everyone, with their own settings.</summary>
    private readonly Dictionary<VectorCurveAnimator, (object Culling, object Realtime)> _shared = new();

    private readonly List<Target> _targets = [];

    /// <summary>Let a mover run all the time and in real time.</summary>
    public void Share(VectorCurveAnimator mover) {
        if (_shared.ContainsKey(mover) || CullingField == null || RealtimeField == null) return;

        _shared[mover] = (CullingField.GetValue(mover), RealtimeField.GetValue(mover));
        // The first value is "None": never culled
        CullingField.SetValue(mover, Enum.ToObject(CullingField.FieldType, 0));
        RealtimeField.SetValue(mover, true);
    }

    /// <summary>Bring a mover to where the scene host's one is.</summary>
    /// <param name="mover">The mover.</param>
    /// <param name="elapsed">The place of the host's one in its loop.</param>
    /// <param name="delay">How long the host's one still waits to start.</param>
    /// <param name="age">How old these values are, in seconds.</param>
    /// <param name="duration">The length of the loop.</param>
    /// <param name="isNear">Whether the hero is near enough to feel a jump.</param>
    public void Follow(
        VectorCurveAnimator mover, float elapsed, float delay, float age, float duration, Func<bool> isNear
    ) {
        Share(mover);
        _targets.RemoveAll(t => t.Mover == mover);
        _targets.Add(new Target {
            Mover = mover, Elapsed = elapsed, Delay = delay, Since = Time.unscaledTime - age, Duration = duration,
            IsNear = isNear
        });
    }

    /// <summary>Move the movers that are not yet in step.</summary>
    /// <param name="together">Whether others are in the room; if not, the game gets its movers back.</param>
    public void Update(bool together) {
        if (!together) {
            Release();
            return;
        }

        for (var i = _targets.Count - 1; i >= 0; i--) {
            if (Step(_targets[i])) _targets.RemoveAt(i);
        }
    }

    public void Release() {
        _targets.Clear();
        foreach (var pair in _shared) {
            if (!pair.Key) continue;

            CullingField?.SetValue(pair.Key, pair.Value.Culling);
            RealtimeField?.SetValue(pair.Key, pair.Value.Realtime);
            // It was a time of the real time clock, which is ahead of the game's
            NextUpdateField?.SetValue(pair.Key, 0d);
        }

        _shared.Clear();
    }

    /// <returns>Whether the mover is in step (or gone).</returns>
    private static bool Step(Target target) {
        var mover = target.Mover;
        if (!mover || ElapsedField?.GetValue(mover) is not float elapsed) return true;

        var running = Mathf.Max(Time.unscaledTime - target.Since - target.Delay, 0f);
        var wanted = target.Elapsed + running * mover.SpeedMultiplier;
        // The shortest way round the loop
        var diff = Mathf.Repeat(wanted - elapsed + target.Duration / 2f, target.Duration) - target.Duration / 2f;

        if (Time.unscaledTime >= target.NextNearCheck) {
            target.NextNearCheck = Time.unscaledTime + NearCheckSeconds;
            target.Near = target.IsNear();
        }

        var max = target.Near ? CatchUpRate * Time.unscaledDeltaTime : target.Duration;
        DelayField?.SetValue(mover, 0f);
        ElapsedField.SetValue(mover, Mathf.Repeat(elapsed + Mathf.Clamp(diff, -max, max), target.Duration));
        return Mathf.Abs(diff) <= max;
    }
}
