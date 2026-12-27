// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Animation.Effects;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// What the breaking of a cocoon looks and sounds like. The game's cocoon does it in its own script, which would also
/// pay out: so the script of the prefab is only read, from the state that a hit leads to, and its sounds, particles and
/// spawned effects are shown one by one.
/// </summary>
internal static class CocoonBreak {
    private const float LastingSeconds = 4f;

    private static bool _described;

    public static void Play(Vector3 at) {
        try {
            var prefab = CocoonVisual.Prefab();
            if (prefab == null) return;

            var anchor = new GameObject("SSMP Cocoon Break");
            anchor.transform.position = at;
            Object.Destroy(anchor, LastingSeconds);

            var shown = new List<string>();
            foreach (var action in QuietHitActions(prefab)) {
                try {
                    Show(action, prefab, anchor.transform, shown);
                } catch (Exception e) {
                    Logger.Debug($"Part of a breaking cocoon: {e.Message}");
                }
            }

            // The threads that fall, which the others are shown after a death as well
            var fall = prefab.transform.Find("pivot/Core/Pt Spider Fall")?.gameObject;
            if (fall != null && !shown.Contains(fall.name)) Copy(fall, prefab, anchor.transform, shown);

            TestEventLog.Log("run_cocoon_break", ("x", at.x), ("y", at.y), ("shown", string.Join(",", shown)));
        } catch (Exception e) {
            Logger.Warn($"Could not show the breaking of a cocoon: {e.Message}");
        }
    }

    // A prefab's scripts are not set up, and reading their actions writes some hundred "Fsm not initialized" errors.
    // What is read is right as it is (setting them up could change what is shown), so only the log is held still.
    private static List<FsmStateAction> QuietHitActions(GameObject prefab) {
        var logged = Debug.unityLogger.logEnabled;
        Debug.unityLogger.logEnabled = false;
        try {
            return HitActions(prefab);
        } finally {
            Debug.unityLogger.logEnabled = logged;
        }
    }

    /// <summary>The actions of the states that follow a hit, in every script of the prefab.</summary>
    private static List<FsmStateAction> HitActions(GameObject prefab) {
        var found = new List<FsmStateAction>();
        foreach (var fsm in prefab.GetComponentsInChildren<PlayMakerFSM>(true)) {
            var states = fsm.FsmStates;
            if (!_described) {
                foreach (var state in states) {
                    TestEventLog.Log(
                        "run_cocoon_fsm", ("state", $"{fsm.gameObject.name}/{fsm.FsmName}/{state.Name}"),
                        ("to", string.Join(",", state.Transitions.Select(t => $"{t.EventName}>{t.ToState}"))),
                        ("actions", string.Join(",", state.Actions.Select(a => a.GetType().Name)))
                    );
                }
            }

            var next = new Queue<string>(
                states.SelectMany(s => s.Transitions).Concat(fsm.FsmGlobalTransitions)
                    .Where(t => IsHit(t.EventName))
                    .Select(t => t.ToState)
            );
            var seen = new HashSet<string>();
            while (next.Count > 0 && seen.Count < 8) {
                var name = next.Dequeue();
                if (!seen.Add(name) || states.FirstOrDefault(s => s.Name == name) is not { } state) continue;

                found.AddRange(state.Actions);
                foreach (var transition in state.Transitions) {
                    if (transition.EventName == "FINISHED") next.Enqueue(transition.ToState);
                }
            }
        }

        _described = true;
        return found;
    }

    private static bool IsHit(string name) =>
        name.Contains("HIT") || name.Contains("DAMAGE") || name.Contains("BREAK");

    private static void Show(FsmStateAction action, GameObject prefab, Transform anchor, List<string> shown) {
        switch (action) {
            case AudioPlayerOneShotSingle one:
                Sound(one.audioClip?.Value as AudioClip, anchor, shown);
                break;
            case AudioPlayerOneShot many when many.audioClips is { Length: > 0 }:
                Sound(many.audioClips[UnityEngine.Random.Range(0, many.audioClips.Length)], anchor, shown);
                break;
            case PlayAudioEvent audio:
                Sound(audio.audioClip?.Value as AudioClip, anchor, shown);
                break;
            case ActivateGameObject { activate.Value: true } activate:
                Copy(activate.gameObject?.GameObject?.Value, prefab, anchor, shown);
                break;
            case PlayParticleEmitter emitter:
                Copy(emitter.gameObject?.GameObject?.Value, prefab, anchor, shown);
                break;
            case SpawnObjectFromGlobalPool spawn:
                Copy(spawn.gameObject?.Value, null, anchor, shown);
                break;
            case CreateObject create:
                Copy(create.gameObject?.Value, null, anchor, shown);
                break;
        }
    }

    private static void Sound(AudioClip? clip, Transform anchor, List<string> shown) {
        if (clip == null) return;

        AudioUtil.GetAudioSourceObject(anchor.gameObject).PlayOneShot(clip);
        shown.Add(clip.name);
    }

    /// <summary>
    /// Show one effect object. A part of the prefab keeps its place in it; rosaries and other things that can be picked
    /// up are left out.
    /// </summary>
    private static void Copy(GameObject? source, GameObject? prefab, Transform anchor, List<string> shown) {
        if (source == null || source == prefab || source.GetComponentInChildren<CurrencyObjectBase>(true) != null) {
            return;
        }

        var copy = RemoteCopy.Create(source, anchor);
        var inPrefab = prefab != null && source.transform.IsChildOf(prefab.transform);
        copy.transform.position = anchor.position +
                                  (inPrefab ? source.transform.position - prefab!.transform.position : Vector3.zero);
        foreach (var particles in copy.GetComponentsInChildren<ParticleSystem>(true)) particles.Play();
        shown.Add(source.name);
    }
}
