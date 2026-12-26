// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-21 to 2026-12-22: Death ends loops and effect objects of the player; guard for a player who left
// 2026-12-23: Shows the silk burst of the death prefab, removes the thrown flier and screen-only effects

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Animation.Effects.Tools;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

/// <summary>
/// Animation effect for the death of the player.
/// </summary>
internal class Death : AnimationEffect {
    /// <summary>
    /// Name of the game object for the death particles.
    /// </summary>
    private const string DeathParticleObjectName = "Low Health Leak";

    /// <summary>
    /// Cached game object for the death particles.
    /// </summary>
    private static GameObject? _deathParticles;

    /// <inheritdoc/>
    public override byte[] GetEffectInfo() {
        var frosted = HeroController.instance.cState.isFrostDeath;

        byte[] info = [
            (byte)(frosted ? 1 : 0)
        ];

        return info;
    }

    /// <inheritdoc/>
    /// TODO: implement Salt death effect from HeroController.DeathTypes.Salt
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        EndLooks(playerObject);

        // Play frost death if applicable (effect info contains a single byte with the value '1')
        if (effectInfo is [1]) {
            MonoBehaviourUtil.Instance.StartCoroutine(PlayFrostDeath(playerObject));
            return;
        } 

        // Otherwise just play the normal animation
        MonoBehaviourUtil.Instance.StartCoroutine(PlayDeath(playerObject));
    }

    /// <summary>
    /// End the sounds, status looks and thrown objects of a player who died.
    /// </summary>
    private static void EndLooks(GameObject playerObject) {
        if (playerObject.TryGetComponent<RemoteMovement>(out var movement)) {
            movement.StopLoops();
        }

        RemoteFlier.Remove(playerObject, "death");

        var effects = GetPlayerEffects(playerObject).transform;
        foreach (Transform child in effects) {
            if (child.name.StartsWith("SSMP ")) {
                Object.Destroy(child.gameObject);
            }
        }
    }

    /// <summary>
    /// Plays the frost death animation.
    /// </summary>
    /// <param name="playerObject">The GameObject representing the player.</param>
    private static IEnumerator PlayFrostDeath(GameObject playerObject) {
        // Find frost death prefab
        var prefab = HeroController.instance.heroDeathFrostPrefab;
        if (prefab == null) {
            yield break;
        }

        // Play freeze audio
        var fsm = prefab.LocateMyFSM("Hero Death Anim");
        var audio = fsm.GetFirstAction<AudioPlayerOneShotSingle>("Start");
        AudioUtil.PlayAudio(audio, playerObject);

        // Spawn the two crystal growth particle systems
        var localCrystalSlow = prefab.FindGameObjectInChildren("Particle_Crystal Slow");
        var localCrystalFinal = prefab.FindGameObjectInChildren("Particle_Crystal Final");

        const float growthTime = 3f;
        var crystalSlow = EffectUtils.SpawnGlobalPoolObject(
            localCrystalSlow, 
            playerObject.transform, 
            growthTime, 
            true
        );
        var crystalFinal = EffectUtils.SpawnGlobalPoolObject(
            localCrystalFinal, 
            playerObject.transform, 
            growthTime, 
            true
        );

        if (crystalSlow == null || crystalFinal == null) {
            yield break;
        }

        // Reset their positions
        crystalSlow.transform.localPosition = new Vector3(-0.32f, 0, -2.22f);
        crystalFinal.transform.localPosition = new Vector3(-0.22f, -0.04f, -2.2f);

        yield return new WaitForSeconds(growthTime);

        // Transition from growing the crystals to exploding them
        var localDestroyEffects = prefab.FindGameObjectInChildren("Destroy Effects");
        var destroyEffects = EffectUtils.SpawnGlobalPoolObject(
            localDestroyEffects, 
            playerObject.transform, 
            5
        );

        destroyEffects?.DestroyComponent<CameraShakeOnEnable>();

        // Hide the player. They're shown as a separate frosted object in the next step
        HidePlayer(playerObject);

        // Spawn the frosted hornet object
        const int frostedDuration = 3;
        var localFrostDeath = prefab.FindGameObjectInChildren("Hornet_Frosted");
        var frostDeath = EffectUtils.SpawnGlobalPoolObject(
            localFrostDeath, 
            playerObject.transform, 
            frostedDuration + 1.1f
        );
        if (frostDeath == null) {
            yield break;
        }

        frostDeath.transform.localPosition = playerObject.transform.position + new Vector3(0.11f, 0, -0.18f);

        // Fade out and play particles
        yield return new WaitForSeconds(frostedDuration);
        frostDeath.AddComponent<SimpleFadeOut>();
        SpawnCocoonParticles(frostDeath);
    }

    /// <summary>
    /// Plays the normal death animation.
    /// </summary>
    /// <param name="playerObject">The GameObject representing the player.</param>
    private static IEnumerator PlayDeath(GameObject playerObject) {
        SpawnBurst(playerObject);

        // Get/create a death particle system
        if (!CreateParticles(playerObject, out var particles)) {
            yield break;
        }

        // Enable the system by turning on emission
        var particleSystem = particles.GetComponent<ParticleSystem>();
        var emission = particleSystem.emission;
        emission.enabled = true;
        
        // Refresh particle system
        particles.SetActive(false);
        particles.SetActive(true);

        // Disable leak particle emission after time, then spawn black particles
        yield return new WaitForSeconds(4);
        // The player may have left the scene since
        if (particleSystem == null || playerObject == null) yield break;

        emission.enabled = false;
        SpawnCocoonParticles(playerObject);
    }

    /// <summary>
    /// Children of the death prefab with these in their name act on the screen or camera of whoever sees them.
    /// </summary>
    private static readonly string[] ScreenNames = ["fade", "black", "screen", "vignette", "cam", "hud", "map"];

    /// <summary>
    /// Show the burst of silk of the game's death sequence: the particles of its prefab and the parts that its FSM
    /// switches on, copied one by one, since the sequence itself would take over the camera and the screen.
    /// </summary>
    private static void SpawnBurst(GameObject playerObject) {
        var prefab = HeroController.instance.heroDeathPrefab;
        if (prefab == null) {
            return;
        }

        var parts = new Dictionary<GameObject, float>();
        var fsm = prefab.LocateMyFSM("Hero Death Anim");
        if (fsm != null) {
            var delay = 0f;
            var visited = new HashSet<string>();
            var name = fsm.Fsm.StartState;
            while (name != null && visited.Add(name)) {
                var state = fsm.FsmStates.FirstOrDefault(s => s.Name == name);
                if (state == null) {
                    break;
                }

                var wait = 0f;
                foreach (var action in state.Actions) {
                    var target = action switch {
                        ActivateGameObject activate when activate.activate is { Value: true } =>
                            activate.gameObject?.GameObject?.Value,
                        PlayParticleEmitter emitter => emitter.gameObject?.GameObject?.Value,
                        _ => null
                    };
                    if (target && target != prefab && target!.transform.IsChildOf(prefab.transform)) {
                        parts.TryAdd(target, delay);
                    }

                    if (action is Wait timer) {
                        wait = timer.time.Value;
                    }
                }

                delay += wait;
                var next = state.Transitions.FirstOrDefault(t => t.EventName == "FINISHED") ??
                           state.Transitions.FirstOrDefault();
                name = next?.ToState;
            }
        }

        foreach (Transform child in prefab.transform) {
            if (child.gameObject.activeSelf && child.GetComponentInChildren<ParticleSystem>(true)) {
                parts.TryAdd(child.gameObject, 0f);
            }
        }

        var shown = new List<string>();
        foreach (var (part, delay) in parts) {
            if (ScreenNames.Any(word => part.name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)) {
                continue;
            }

            shown.Add($"{part.name}@{delay:0.0}");
            MonoBehaviourUtil.Instance.StartCoroutine(
                ShowPart(playerObject, part, part.transform.position - prefab.transform.position, delay));
        }

        TestEventLog.Log(
            "remote_death_burst",
            ("player", playerObject.transform.parent?.name),
            ("parts", string.Join(",", shown)));
    }

    private static IEnumerator ShowPart(GameObject playerObject, GameObject part, Vector3 offset, float delay) {
        var position = playerObject.transform.position + offset;
        var sceneName = SceneUtil.GetCurrentSceneName();
        yield return new WaitForSeconds(delay);
        // The room may be another one by now
        if (SceneUtil.GetCurrentSceneName() != sceneName || playerObject == null) yield break;

        var copy = RemoteCopy.Create(part, GetPlayerEffects(playerObject).transform);
        copy.transform.SetParent(null, true);
        copy.transform.position = position;
        foreach (var particles in copy.GetComponentsInChildren<ParticleSystem>()) {
            particles.Play();
        }

        copy.DestroyAfterTime(4f);
    }

    /// <summary>
    /// Spawns the particle system that is created when a player hits their cocoon.
    /// </summary>
    /// <param name="playerObject">The player object to spawn the particles on</param>
    private static void SpawnCocoonParticles(GameObject playerObject) {
        // Get the cocoon prefab
        var manager = GameManager.instance.GetSceneManager().GetComponent<CustomSceneManager>();
        var localCocoon = manager.heroCorpsePrefab;

        // Find the particle systems inside of it
        var localCocoonParticles = localCocoon
                                   .FindGameObjectInChildren("Core")?
                                   .FindGameObjectInChildren("Pt Spider Fall");
        if (localCocoonParticles == null) {
            Logger.Info("No particles");
            return;
        }

        // Spawn the particles
        EffectUtils.SpawnGlobalPoolObject(localCocoonParticles, playerObject.transform, 10f);
    }

    /// <summary>
    /// Attempts to locate and bind the 'Low Health Leak' GameObject to the specified player object.
    /// </summary>
    /// <param name="playerObject">The player's object.</param>
    /// <param name="deathParticles">The player's 'Low Health Leak' object, or null if not found.</param>
    /// <returns>true if the 'Low Health Leak' GameObject is successfully found and bound; otherwise, false.</returns>
    private static bool CreateParticles(
        GameObject playerObject, 
        [MaybeNullWhen(false)] out GameObject deathParticles
    ) {
        // Find the reference object
        _deathParticles ??= HeroController.instance.gameObject.FindGameObjectInChildren(DeathParticleObjectName);
        if (_deathParticles == null) {
            Logger.Warn("Could not find local Bind Effects object in hero object");
            deathParticles = null;
            return false;
        }

        // Find the existing particles for the player object
        deathParticles = playerObject.FindGameObjectInChildren(DeathParticleObjectName);

        // If not found, make it!
        if (deathParticles == null) {
            deathParticles = Object.Instantiate(_deathParticles);
            deathParticles.transform.SetParentReset(playerObject.transform);
            deathParticles.transform.SetLocalPositionZ(0.2f);
            deathParticles.name = DeathParticleObjectName;
            OwnScreen.Strip(deathParticles);
            
            // Add timer to turn off
            var deactivator = deathParticles.AddComponent<DeactivateAfterDelay>();
            deactivator.time = 4f;

            // Ensure the particle system turns on automatically
            var particleSystem = deathParticles.GetComponent<ParticleSystem>();
            var main = particleSystem.main;
            main.playOnAwake = true;
        }

        // Particles were found or created!
        return true;
    }
}
