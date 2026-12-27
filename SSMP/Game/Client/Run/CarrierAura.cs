// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using GlobalSettings;
using SSMP.Util;
using TeamCherry.NestedFadeGroup;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The aura of whoever carries cocoons: an outline around them that shows how full their fullest cocoon is
/// (<see cref="OutlineFill"/>).
/// </summary>
internal class CarrierAura {
    /// <summary>Who has one, null where it could not be made: that is not tried again.</summary>
    private readonly Dictionary<ushort, OutlineFill?> _auras = new();

    /// <summary>
    /// Who has an aura now: the player, where they are, how full their fullest cocoon is and whether it is full.
    /// </summary>
    public void Update(IReadOnlyList<(ushort Player, Transform At, float Fill, bool Full)> carriers) {
        foreach (var (player, at, fill, full) in carriers) {
            // One that the game destroyed with the room is made anew
            if (!_auras.TryGetValue(player, out var aura) || aura is not null && aura == null) {
                _auras[player] = aura = Make(player, at);
            }

            if (aura == null) continue;

            aura.Fill = Mathf.Clamp01(fill);
            aura.Full = full;
        }

        foreach (var player in _auras.Keys.Where(p => carriers.All(c => c.Player != p)).ToList()) Remove(player);
    }

    public void Clear() {
        foreach (var player in _auras.Keys.ToList()) Remove(player);
    }

    /// <summary>The game's own start of the black thread, once: for taking a cocoon.</summary>
    public void Burst(Transform at) {
        try {
            var prefab = Effects.BlackThreadEnemyStartEffect;
            if (prefab == null) return;

            var made = Copy(prefab);
            var centre = Centre(at);
            made.transform.position = new Vector3(centre.x, centre.y, at.position.z);
            made.SetActive(true);
            var systems = made.GetComponentsInChildren<ParticleSystem>(true);
            foreach (var system in systems) system.Play();
            Object.Destroy(made, 4f);
            TestEventLog.Log("run_aura_burst", ("source", prefab.name), ("systems", Describe(systems)));
        } catch (Exception e) {
            Logger.Warn($"Could not show the burst of the aura: {e.Message}");
        }
    }

    private void Remove(ushort player) {
        if (!_auras.TryGetValue(player, out var aura)) return;

        _auras.Remove(player);
        if (aura != null) Object.Destroy(aura.gameObject);
    }

    private static OutlineFill? Make(ushort player, Transform at) {
        try {
            var hero = HeroController.SilentInstance;
            if (hero == null) return null;

            var look = at.GetComponent<MeshRenderer>() ?? hero.GetComponent<MeshRenderer>();
            var made = new GameObject("SSMP Aura");
            made.SetActive(false);
            var aura = made.AddComponent<OutlineFill>();
            aura.Make(look, at);
            made.SetActive(true);
            TestEventLog.Log("run_aura", ("player", player));
            return aura;
        } catch (Exception e) {
            Logger.Warn($"Could not make the aura: {e.Message}");
            return null;
        }
    }

    private static Vector2 Centre(Transform at) {
        // Not the bounds: they stand where the last step of the physics put her, the picture between two steps
        var body = at.GetComponent<Collider2D>();
        return body != null && body.enabled ? at.TransformPoint(body.offset) : at.position;
    }

    private static List<string> Describe(IEnumerable<ParticleSystem> systems) =>
        systems.Select(s => {
            var renderer = s.GetComponent<ParticleSystemRenderer>();
            var material = renderer == null ? null : renderer.sharedMaterial;
            return material == null
                ? s.name
                : $"{s.name}:{material.mainTexture?.name}:{material.shader.name}:{renderer!.sortingOrder}";
        }).ToList();

    /// <summary>
    /// A copy of an effect with nothing but what draws: none of its scripts, sounds or things that hurt comes with it.
    /// It is inactive still.
    /// </summary>
    private static GameObject Copy(GameObject source) {
        var holder = new GameObject("SSMP Aura Holder");
        holder.SetActive(false);
        try {
            var made = Object.Instantiate(source, holder.transform);
            // Some parts need others, which can only go after them
            for (var pass = 0; pass < 5; pass++) {
                var others = made.GetComponentsInChildren<Component>(true)
                                 .Where(c => c != null && c is not (Transform or ParticleSystem or ParticleSystemRenderer
                                     or MeshFilter or MeshRenderer or SpriteRenderer or tk2dBaseSprite
                                     or tk2dSpriteAnimator or NestedFadeGroupBase))
                                 .Reverse()
                                 .ToList();
                if (others.Count == 0) break;

                foreach (var other in others) {
                    if (other != null) Object.DestroyImmediate(other);
                }
            }

            made.SetActive(false);
            made.transform.SetParent(null, false);
            return made;
        } finally {
            Object.Destroy(holder);
        }
    }
}
