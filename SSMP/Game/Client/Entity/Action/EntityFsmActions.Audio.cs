// Part of SSMP. First written by contributors of the original project on its entity-sync branch,
// modified in this fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-12-21: Added replay of one-shot, table and voice sounds, and of stopping and fading audio on copies
// 2026-12-22: Added replay of enemy singing with its threads, lyrics and looped voice
// 2026-12-22: Added looped and conditional in-state sounds, with the source's loop setting restored on exit
// 2026-12-23: No silk threads or lyrics on copies for the sing forced by the black thread
// 2026-12-23: Sounds use the scene host's spawn position and still play when the copy lacks the spawn point

using System.Collections;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Random = UnityEngine.Random;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local
#pragma warning disable CS0618
#pragma warning disable CS8600
#pragma warning disable CS8618

namespace SSMP.Game.Client.Entity.Action;

internal static partial class EntityFsmActions {
    #region AudioPlay

    ///<summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlay action) {
        return true;
    }

    ///<summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlay action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var audioSource = gameObject.GetComponent<AudioSource>();
        if (audioSource == null || !audioSource.enabled) {
            return;
        }

        var audioClip = action.oneShotClip.Value as AudioClip;
        if (audioClip == null) {
            audioSource.Play();

            if (action.volume.IsNone) {
                return;
            }

            audioSource.volume = action.volume.Value;
            return;
        }

        if (!action.volume.IsNone) {
            audioSource.PlayOneShot(audioClip, action.volume.Value);
            return;
        }

        audioSource.PlayOneShot(audioClip);
    }

    #endregion

    #region AudioPlaySimple

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlaySimple action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlaySimple action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var audioSource = gameObject.GetComponent<AudioSource>();
        if (audioSource == null) {
            return;
        }

        var audioClip = action.oneShotClip.Value as AudioClip;
        if (audioClip == null) {
            if (!audioSource.isPlaying) {
                audioSource.Play();
            }

            if (!action.volume.IsNone) {
                audioSource.volume = action.volume.Value;
            }
        } else {
            if (!action.volume.IsNone) {
                audioSource.PlayOneShot(audioClip, action.volume.Value);
            } else {
                audioSource.PlayOneShot(audioClip);
            }
        }
    }

    #endregion

    #region Spawn points

    /// <summary>Scene host: send where the sound is played. False without a place, as the game plays nothing then.</summary>
    private static bool WriteSpawnPosition(EntityNetworkData data, GameObject? point) {
        if (point == null) return false;

        var position = point.transform.position;
        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);
        return true;
    }

    /// <summary>
    /// Where a spawned sound belongs: where the scene host played it. The copy's object can still be on its way there
    /// (a Conchfly screams as it comes out of the wall), or not be there at all (an entity of its own, such as the head
    /// of Fourth Chorus): without the scene host's place, the sound then comes from the object that plays it.
    /// </summary>
    private static Vector3 SpawnPosition(EntityNetworkData? data, FsmStateAction action, GameObject? point) {
        if (data != null) {
            return new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        }

        if (point != null) return point.transform.position;

        var owner = action.Fsm.GameObject;
        TestEventLog.Log(
            "sound_spawn_point_gone",
            ("object", owner.name), ("fsm", action.Fsm.Name), ("state", action.State.Name)
        );
        return owner.transform.position;
    }

    /// <summary>Whether a spawn point that was set has been destroyed, rather than never having been there.</summary>
    private static bool IsGone(FsmOwnerDefault spawnPoint) {
        if (spawnPoint.OwnerOption != OwnerDefaultOption.SpecifyGameObject) return false;

        var point = spawnPoint.GameObject?.Value;
        return !ReferenceEquals(point, null) && point == null;
    }

    #endregion

    #region AudioPlayerOneShot

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlayerOneShot action) {
        return WriteSpawnPosition(data, action.spawnPoint.Value);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlayerOneShot action) {
        // TODO: delay?

        if (action.audioClips.Length == 0) {
            return;
        }

        var audioPlayerPrefab = action.audioPlayer.Value;
        var audioPlayer = audioPlayerPrefab.Spawn(
            SpawnPosition(data, action, action.spawnPoint.Value), Quaternion.Euler(Vector3.up)
        );

        var audioSource = audioPlayer.GetComponent<AudioSource>();

        action.storePlayer.Value = audioPlayer;

        var randomWeightedIndex = ActionHelpers.GetRandomWeightedIndex(action.weights);
        if (randomWeightedIndex != -1) {
            var audioClip = action.audioClips[randomWeightedIndex];
            if (audioClip != null) {
                audioSource.pitch = Random.Range(action.pitchMin.Value, action.pitchMax.Value);
                audioSource.PlayOneShot(audioClip);
            }
        }

        audioSource.volume = action.volume.Value;
    }

    #endregion

    #region AudioPlayerOneShotSingle

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlayerOneShotSingle action) {
        return !action.audioPlayer.IsNone && !action.spawnPoint.IsNone &&
               WriteSpawnPosition(data, action.spawnPoint.Value);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlayerOneShotSingle action) {
        // TODO: delay?

        if (action.audioPlayer.IsNone || action.spawnPoint.IsNone) {
            return;
        }

        var audioPlayer = action.audioPlayer.Value;
        var position = SpawnPosition(data, action, action.spawnPoint.Value);
        var up = Vector3.up;

        if (audioPlayer == null) {
            return;
        }

        audioPlayer = audioPlayer.Spawn(position, Quaternion.Euler(up));
        var audioSource = audioPlayer.GetComponent<AudioSource>();
        action.storePlayer.Value = audioPlayer;

        var audioClip = action.audioClip.Value as AudioClip;
        audioSource.pitch = Random.Range(action.pitchMin.Value, action.pitchMax.Value);
        audioSource.volume = action.volume.Value;

        if (audioClip == null) {
            return;
        }

        audioSource.PlayOneShot(audioClip);
    }

    #endregion

    #region SetAudioClip

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetAudioClip action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetAudioClip action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var audioSource = gameObject.GetComponent<AudioSource>();
        if (audioSource == null) {
            return;
        }

        audioSource.clip = action.audioClip.Value as AudioClip;
    }

    #endregion

    #region SetAudioPitch

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetAudioPitch action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetAudioPitch action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var audioSource = gameObject.GetComponent<AudioSource>();
        if (audioSource == null) {
            return;
        }

        audioSource.pitch = action.pitch.Value;
    }

    #endregion

    #region AudioStop

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioStop action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioStop action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var audioSource = gameObject.GetComponent<AudioSource>();
        if (audioSource == null) {
            return;
        }

        audioSource.Stop();
    }

    #endregion

    #region SetAudioVolume

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetAudioVolume action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetAudioVolume action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var audioSource = gameObject.GetComponent<AudioSource>();
        if (audioSource == null) {
            return;
        }

        audioSource.volume = action.volume.Value;
    }

    #endregion

    #region AudioPlayRandom

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlayRandom action) {
        return action.audioClips.Length != 0;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlayRandom action) {
        if (action.audioClips.Length == 0) {
            return;
        }

        var audioSource = action.gameObject.Value.GetComponent<AudioSource>();

        var randomWeightedIndex = ActionHelpers.GetRandomWeightedIndex(action.weights);
        if (randomWeightedIndex == -1) {
            return;
        }

        var audioClip = action.audioClips[randomWeightedIndex];
        if (audioClip == null) {
            return;
        }

        audioSource.pitch = Random.Range(action.pitchMin.Value, action.pitchMax.Value);
        audioSource.PlayOneShot(audioClip);
    }

    #endregion

    #region EnemySingControl

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, EnemySingControl action) {
        // The sing that the black thread forces before its attack: the game shows no threads and no lyrics for it
        var enemy = action.Fsm.GetOwnerDefaultTarget(action.enemyGameObject);
        var state = enemy == null ? null : enemy.GetComponent<BlackThreadState>();
        data.Packet.Write(state != null && state.IsInForcedSing);
        return true;
    }

    /// <summary>
    /// The singing voice and silk threads of a singing enemy, until its state is left. The singing itself (clip,
    /// duration) is synced or decided by the scene host.
    /// </summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, EnemySingControl action) {
        var enemy = action.Fsm.GetOwnerDefaultTarget(action.enemyGameObject);
        if (enemy == null) {
            return;
        }

        var player = action.audioPlayer.Value;
        var source = player != null ? player.GetComponent<AudioSource>() : null;
        if (source == null) {
            var voice = enemy.transform.Find("Audio Loop Voice");
            source = voice != null ? voice.GetComponent<AudioSource>() : null;
        }

        var loops = false;
        var threaded = enemy.GetComponent<BlackThreadState>() is { } state &&
                       (state.IsVisiblyThreaded || state.IsBlackThreaded);
        if (source != null && !threaded) {
            loops = source.loop;
            source.loop = true;
            if (action.singAudioTable.Value is RandomAudioClipTable table) {
                source.clip = table.SelectClip(true);
                source.pitch = table.SelectPitch();
                source.volume = table.SelectVolume();
            }

            source.Play();
        }

        // Only the scene host's game knows of a forced sing. Without this the clients got the threads and their shake
        if (data != null && data.Packet.Remaining >= 1 && data.Packet.ReadBool()) {
            TestEventLog.Log("enemy_sing_forced", ("object", enemy.name), ("state", action.State.Name));
            return;
        }

        var lyrics = enemy.GetComponent<NeedolinTextOwner>();
        if (lyrics != null) {
            lyrics.AddNeedolinText();
        }

        GameObject? threads = null;
        var offset = Vector2.zero;
        if (!action.noThreadEffects.Value) {
            var prefab = !action.noPuppetString.Value && !global::GameManager.instance.playerData.blackThreadWorld
                ? GlobalSettings.Effects.SilkPossesionObjSing
                : GlobalSettings.Effects.SilkPossesionObjSingNoPuppet;
            var effects = enemy.GetComponent<EnemyHitEffectsRegular>();
            var origin = effects != null ? effects.EffectOrigin : Vector3.zero;
            threads = prefab.Spawn(enemy.transform.TransformPoint(origin));
            EnemySingControl.MatchEffectsToObject(enemy, threads, out offset);
        }

        TestEventLog.Log("enemy_sing_shown", ("object", enemy.name), ("state", action.State.Name));
        var ended = false;

        void ExitAction() {
            if (ended) {
                return;
            }

            ended = true;
            // As scene host now, the FSM sings itself and owns the voice
            var isHost = action.Fsm.FsmComponent != null && action.Fsm.FsmComponent.enabled;
            if (source != null && !action.dontStopAudioOnExit.Value && !threaded && !isHost) {
                source.Stop();
                source.loop = loops;
            }

            if (threads != null) {
                threads.Recycle();
                if (enemy != null) {
                    var end = GlobalSettings.Effects.SilkPossesionObjSingEnd.Spawn(enemy.transform.position);
                    end.transform.parent = enemy.transform;
                }
            }

            if (lyrics != null) {
                lyrics.RemoveNeedolinText();
            }
        }

        // An enemy that dies singing changes no state any more
        IEnumerator Follow() {
            var health = enemy.GetComponent<HealthManager>();
            while (enemy != null && enemy.activeInHierarchy && (health == null || !health.isDead) &&
                   (action.Fsm.FsmComponent == null || !action.Fsm.FsmComponent.enabled)) {
                if (threads != null) {
                    threads.transform.position = enemy.transform.TransformPoint(offset);
                }

                yield return null;
            }

            ExitAction();
        }

        new ActionInState {
            Fsm = action.Fsm,
            StateName = action.State.Name,
            Coroutine = MonoBehaviourUtil.Instance.StartCoroutine(Follow()),
            ExitAction = ExitAction
        }.Register();
    }

    #endregion

    #region AudioPlayInState

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlayInState action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlayInState action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var audioSource = gameObject.GetComponent<AudioSource>();
        if (audioSource == null) {
            return;
        }

        if (!audioSource.isPlaying) {
            audioSource.Play();
        }

        if (!action.volume.IsNone) {
            audioSource.volume = action.volume.Value;
        }

        void ExitAction() {
            audioSource.Stop();
        }

        new ActionInState {
            Fsm = action.Fsm,
            StateName = action.State.Name,
            ExitAction = ExitAction
        }.Register();
    }

    #endregion

    #region LoopAudioClipInState

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, LoopAudioClipInState action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, LoopAudioClipInState action) {
        if (data == null || !EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        var source = target == null ? null : target.GetComponent<AudioSource>();
        var clip = action.audioClip.Value as AudioClip;
        if (source == null || clip == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        TrackLoopedSound(action, source, clip);

        if (source.clip != clip || !source.isPlaying) {
            source.clip = clip;
            source.time = 0f;
            source.Play();
        }

        source.loop = true;
        EffectReplay.LogReplayed(action, "replayed", clip.name);
    }

    #endregion

    #region AudioPlayInStateConditional

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlayInStateConditional action) {
        // The condition is a variable of the scene host
        return BoolValue(action.activeBool);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlayInStateConditional action) {
        if (data == null || !EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        var source = target == null ? null : target.GetComponent<AudioSource>();
        if (source == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        TrackLoopedSound(action, source, source.clip);

        if (!source.isPlaying) {
            source.Play();
        }

        if (!action.volume.IsNone) {
            source.volume = action.volume.Value;
        }

        EffectReplay.LogReplayed(action, "replayed");
    }

    /// <summary>
    /// Stop the sound of a source when the state is left, unless another sound was put on it since.
    /// </summary>
    private static void TrackLoopedSound(FsmStateAction action, AudioSource source, AudioClip clip) {
        // As it was before: the source may be a loop of its own
        var loop = source.loop;
        TrackEffect(action, true, 0f, reason => {
            if (reason != "restarted" && source != null && source.clip == clip) {
                source.Stop();
                source.loop = loop;
            }
        });
    }

    #endregion

    #region One-shot sounds

    // The client copies run no FSM, so every sound an enemy's FSM starts has to be played by the replay. Random
    // choices (clip, pitch) are made by every game on its own.

    private static readonly MethodInfo SpawnAudioEventMethod = typeof(PlayAudioEventBase).GetMethod(
        "SpawnAudioEvent",
        BindingFlags.Instance | BindingFlags.NonPublic
    );

    /// <summary>Play the sound of a PlayAudioEvent action without finishing the action on the idle client FSM.</summary>
    private static void ReplayAudioEvent(EntityNetworkData data, PlayAudioEventBase action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var position = action.spawnPosition.Value;
        var spawnPoint = action.spawnPoint.GetSafe(action);
        if (spawnPoint != null) {
            position += spawnPoint.transform.position;
        } else if (IsGone(action.spawnPoint)) {
            position += SpawnPosition(null, action, null);
        }

        var source = SpawnAudioEventMethod.Invoke(action, [position, null]) as AudioSource;
        // A later action may stop the spawned player through this variable
        if (source != null && !action.SpawnedPlayerRef.IsNone) {
            action.SpawnedPlayerRef.Value = source.gameObject;
        }

        EffectReplay.LogReplayed(action, source == null ? "skipped_no_clip" : "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayAudioEvent action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayAudioEvent action) {
        ReplayAudioEvent(data, action);
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayAudioEventRandom action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayAudioEventRandom action) {
        ReplayAudioEvent(data, action);
    }

    /// <summary>Get the audio source on the target of an action, if this is a replay that should happen.</summary>
    private static bool TryGetSoundSource(
        EntityNetworkData data,
        FsmStateAction action,
        GameObject gameObject,
        out AudioSource source
    ) {
        source = null;
        if (!EffectReplay.ShouldReplay(data, action)) {
            return false;
        }

        source = gameObject == null ? null : gameObject.GetComponent<AudioSource>();
        if (source == null) {
            EffectReplay.LogReplayed(action, "skipped_no_source");
            return false;
        }

        return true;
    }

    /// <summary>Play a clip from a table on the audio source of the target.</summary>
    private static void ReplayTableVoice(
        EntityNetworkData data,
        FsmStateAction action,
        FsmOwnerDefault target,
        RandomAudioClipTable table,
        FsmFloat pitchOffset,
        bool stopPrevious,
        bool force
    ) {
        if (!TryGetSoundSource(data, action, action.Fsm.GetOwnerDefaultTarget(target), out var source)) {
            return;
        }

        if (stopPrevious) {
            source.Stop();
        }

        if (table != null) {
            table.PlayOneShot(source, FloatValue(pitchOffset), force);
        }

        EffectReplay.LogReplayed(action, "replayed", table == null ? null : table.name);
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlayRandomVoiceFromTable action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlayRandomVoiceFromTable action) {
        ReplayTableVoice(
            data, action, action.gameObject, action.audioClipTable, action.pitchOffset, action.stopPreviousSound,
            action.forcePlay
        );
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlayRandomVoiceFromTableV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlayRandomVoiceFromTableV2 action) {
        ReplayTableVoice(
            data, action, action.gameObject, action.audioClipTable.Value as RandomAudioClipTable, action.pitchOffset,
            action.stopPreviousSound, action.forcePlay
        );
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlayRandomVoice action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlayRandomVoice action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (!TryGetSoundSource(data, action, target, out var source)) {
            return;
        }

        if (action.stopPreviousSound) {
            source.Stop();
        }

        var index = ActionHelpers.GetRandomWeightedIndex(action.weights);
        if (index != -1 && action.audioClips[index] != null) {
            source.pitch = Random.Range(action.pitchMin.Value, action.pitchMax.Value);
            source.PlayOneShot(action.audioClips[index]);
        }

        EffectReplay.LogReplayed(action, "replayed");
    }

    /// <summary>Spawn an audio player with a clip from a table at the spawn point of the action.</summary>
    private static void ReplayTableSpawn(
        EntityNetworkData data,
        FsmStateAction action,
        FsmObject tableReference,
        FsmObject prefabReference,
        FsmOwnerDefault spawnPoint,
        FsmVector3 spawnPosition,
        bool force
    ) {
        if (!EffectReplay.ShouldReplay(data, action) || tableReference.Value is not RandomAudioClipTable table) {
            return;
        }

        var position = spawnPosition.Value;
        var point = spawnPoint.GetSafe(action);
        if (point != null) {
            position += point.transform.position;
        } else if (IsGone(spawnPoint)) {
            position += SpawnPosition(null, action, null);
        }

        if (prefabReference.Value as AudioSource is { } prefab && prefab != null) {
            table.SpawnAndPlayOneShot(prefab, position, force);
        } else {
            table.SpawnAndPlayOneShot(position, force);
        }

        EffectReplay.LogReplayed(action, "replayed", table.name);
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayRandomAudioClipTable action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayRandomAudioClipTable action) {
        ReplayTableSpawn(
            data, action, action.Table, action.AudioPlayerPrefab, action.SpawnPoint, action.SpawnPosition, false
        );
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayRandomAudioClipTableV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayRandomAudioClipTableV2 action) {
        ReplayTableSpawn(
            data, action, action.Table, action.AudioPlayerPrefab, action.SpawnPoint, action.SpawnPosition,
            BoolValue(action.ForcePlay)
        );
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayRandomAudioClipTableV3 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayRandomAudioClipTableV3 action) {
        ReplayTableSpawn(
            data, action, action.Table, action.AudioPlayerPrefab, action.SpawnPoint, action.SpawnPosition,
            BoolValue(action.ForcePlay)
        );
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetRandomAudioClipFromTable action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetRandomAudioClipFromTable action) {
        if (!TryGetSoundSource(data, action, action.AudioSource.Value, out var source) ||
            action.Table.Value is not RandomAudioClipTable table) {
            return;
        }

        source.clip = table.SelectClip(true);
        source.volume = table.SelectVolume();
        source.pitch = table.SelectPitch();
        source.loop = true;
        if (action.AutoPlay.Value) {
            source.Play();
        }

        EffectReplay.LogReplayed(action, "replayed", table.name);
    }

    /// <summary>Play the clip on the source, or the source's own clip when there is none.</summary>
    private static void ReplayClip(FsmStateAction action, AudioSource source, AudioClip clip, FsmFloat volume) {
        if (clip == null) {
            if (volume != null && !volume.IsNone) {
                source.volume = volume.Value;
            }

            if (!source.isPlaying) {
                source.Play();
            }
        } else if (volume != null && !volume.IsNone) {
            source.PlayOneShot(clip, volume.Value);
        } else {
            source.PlayOneShot(clip);
        }

        EffectReplay.LogReplayed(action, "replayed", clip == null ? null : clip.name);
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlayV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlayV2 action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (TryGetSoundSource(data, action, target, out var source)) {
            ReplayClip(action, source, action.oneShotClip.Value as AudioClip, action.volume);
        }
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlaySimpleV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlaySimpleV2 action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (TryGetSoundSource(data, action, target, out var source)) {
            ReplayClip(action, source, action.oneShotClip.Value as AudioClip, action.volume);
        }
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlayRandomSingle action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlayRandomSingle action) {
        if (TryGetSoundSource(data, action, action.gameObject.Value, out var source)) {
            source.pitch = Random.Range(action.pitchMin.Value, action.pitchMax.Value);
            ReplayClip(action, source, action.audioClip.Value as AudioClip, null);
        }
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioPlayerOneShotSingleV2 action) {
        return WriteSpawnPosition(data, action.spawnPoint.Value);
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioPlayerOneShotSingleV2 action) {
        if (!EffectReplay.ShouldReplay(data, action) || action.audioPlayer.Value == null ||
            action.audioClip.Value is not AudioClip clip) {
            return;
        }

        var player = action.audioPlayer.Value.Spawn(
            SpawnPosition(data, action, action.spawnPoint.Value), Quaternion.Euler(Vector3.up)
        );
        var source = player.GetComponent<AudioSource>();
        action.storePlayer.Value = player;
        source.pitch = Random.Range(action.pitchMin.Value, action.pitchMax.Value);
        source.volume = action.volume.Value;
        source.PlayOneShot(clip);
        EffectReplay.LogReplayed(action, "replayed", clip.name);
    }

    #endregion

    #region Stopping and fading

    // Loops that a replay started (AudioPlaySimple, SetAudioClip) have to end again on the client

    private static bool GetNetworkDataFromAction(EntityNetworkData data, AudioStopV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AudioStopV2 action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (!TryGetSoundSource(data, action, target, out var source)) {
            return;
        }

        var fadeTime = FloatValue(action.fadeTime);
        if (fadeTime < 0.01f || !source.isPlaying) {
            source.Stop();
        } else {
            MonoBehaviourUtil.Instance.StartCoroutine(FadeOut(source, fadeTime));
        }

        EffectReplay.LogReplayed(action, "replayed");

        static IEnumerator FadeOut(AudioSource source, float duration) {
            var clip = source.clip;
            var volume = source.volume;
            var end = Time.time + duration;
            while (source != null && source.isPlaying && source.clip == clip && Time.time < end) {
                var left = (end - Time.time) / duration;
                source.volume = volume * left * left;
                yield return null;
            }

            // A new clip on the source belongs to a later action
            if (source != null && source.clip == clip) {
                source.Stop();
            }
        }
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, FadeAudio action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FadeAudio action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (!TryGetSoundSource(data, action, target, out var source)) {
            return;
        }

        var blend = source.GetComponent<VolumeBlendController>();
        var modifier = blend == null ? null : blend.GetSharedFSMModifier();

        void Set(float volume) {
            if (modifier != null) {
                modifier.Volume = volume;
            } else if (source != null) {
                source.volume = volume;
            }
        }

        var current = modifier?.Volume ?? source.volume;
        var start = action.startVolume.IsNone ? current : action.startVolume.Value;
        var end = action.endVolume.Value;
        var duration = action.time.Value;
        Set(start);

        // The action sets the end volume when its state is left
        var tracked = TrackEffect(action, true, EffectReplay.MaxShakeSeconds, _ => Set(end));

        IEnumerator Run() {
            for (var elapsed = 0f; elapsed < duration; elapsed += Time.deltaTime) {
                Set(Mathf.Lerp(start, end, elapsed / duration));
                yield return null;
            }

            Set(end);
        }

        EffectReplay.StartRoutine(tracked, Run());
        EffectReplay.LogReplayed(action, "replayed");
    }

    #endregion
}
