// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using UnityEngine;

#pragma warning disable CS8600
#pragma warning disable CS8604

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Sounds, fades, rumbles and shivers that only a few enemies use.
/// </summary>
internal static partial class EntityFsmActions {
    // The conditions of the "Bool" actions are variables of the scene host

    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlayRandomVoiceFromTableBool action) {
        return BoolValue(action.activeBool);
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlayRandomVoiceFromTableBool action) {
        ReplayTableVoice(
            data, action, action.gameObject, action.audioClipTable.Value as RandomAudioClipTable, action.pitchOffset,
            action.stopPreviousSound, action.forcePlay
        );
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayAudioEventRandomBool action) {
        return BoolValue(action.doPlay);
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayAudioEventRandomBool action) {
        // The action looks at it again, and only the scene host's FSM ever sets it
        if (action.doPlay != null) action.doPlay.Value = true;

        ReplayAudioEvent(data, action);
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayEnemySingAudio action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayEnemySingAudio action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (!TryGetSoundSource(data, action, target, out var source) || action.singAudioTable == null) {
            return;
        }

        source.clip = action.singAudioTable.SelectClip(true);
        source.pitch = action.singAudioTable.SelectPitch();
        source.Stop();
        source.time = Random.Range(0f, 0.2f);
        source.Play();

        // The song ends with its state
        TrackEffect(action, true, EffectReplay.MaxShakeSeconds, _ => {
            if (source != null) source.Stop();
        });
        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPause action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPause action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (!TryGetSoundSource(data, action, target, out var source)) {
            return;
        }

        source.Pause();
        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetAudioLoop action) {
        data.Packet.Write(BoolValue(action.loop));
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetAudioLoop action) {
        var loop = data.Packet.ReadBool();
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (!TryGetSoundSource(data, action, target, out var source)) {
            return;
        }

        source.loop = loop;
        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, RandomiseAudioPosition action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, RandomiseAudioPosition action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (!TryGetSoundSource(data, action, target, out var source) || source.clip == null) {
            return;
        }

        action.OnEnter();
        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, FadeAudioV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FadeAudioV2 action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.Target);
        if (!TryGetSoundSource(data, action, target, out var source)) {
            return;
        }

        var start = action.StartVolume.IsNone ? source.volume : action.StartVolume.Value;
        var end = action.EndVolume.Value;
        var duration = action.Time.Value;
        var delay = FloatValue(action.StartDelay);
        source.volume = start;

        var tracked = TrackEffect(action, true, EffectReplay.MaxShakeSeconds, _ => {
            if (BoolValue(action.SetOnExit) && source != null) source.volume = end;
        });

        IEnumerator Run() {
            if (delay > 0f) yield return new WaitForSeconds(delay);

            for (var elapsed = 0f; elapsed < duration && source != null; elapsed += Time.deltaTime) {
                source.volume = Mathf.Lerp(start, end, elapsed / duration);
                yield return null;
            }

            if (source != null) source.volume = end;
        }

        EffectReplay.StartRoutine(tracked, Run());
        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, ActivateWorldRumble action) {
        data.Packet.Write(BoolValue(action.SetActive));
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, ActivateWorldRumble action) {
        var active = data.Packet.ReadBool();
        var cameras = GameCameras.instance;
        var manager = cameras == null ? null : cameras.worldRumbleManager;
        if (!EffectReplay.ShouldReplay(data, action) || manager == null) {
            return;
        }

        if (active) {
            manager.AllowRumbles();
        } else {
            manager.PreventRumbles();
        }

        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, ObjectJitterOnRender action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, ObjectJitterOnRender action) {
        if (!EffectReplay.ShouldReplay(data, action) || action.Fsm.GetOwnerDefaultTarget(action.Target) == null) {
            return;
        }

        // It moves the object only while the camera draws, so the action itself can run, also on a synced enemy
        action.OnEnter();
        var tracked = TrackEffect(action, true, EffectReplay.MaxShakeSeconds, _ => action.OnExit());

        IEnumerator Run() {
            while (true) {
                yield return null;
                action.OnUpdate();
            }
        }

        EffectReplay.StartRoutine(tracked, Run());
        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, Tk2dPlayAnimationDelay action) {
        // The enemy's own animation is synced as it plays
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        return target != null && target != action.Fsm.GameObject;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, Tk2dPlayAnimationDelay action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        var animator = target == null ? null : target.GetComponent<tk2dSpriteAnimator>();
        if (!EffectReplay.ShouldReplay(data, action) || animator == null) {
            return;
        }

        var clip = action.clipName.Value;
        var delay = FloatValue(action.delay);
        var tracked = TrackEffect(action, true, EffectReplay.MaxShakeSeconds, _ => { });

        IEnumerator Run() {
            yield return new WaitForSeconds(delay);
            if (animator != null) animator.Play(clip);
            tracked.End("done");
        }

        EffectReplay.StartRoutine(tracked, Run());
        EffectReplay.LogReplayed(action, "replayed", clip);
    }
}
