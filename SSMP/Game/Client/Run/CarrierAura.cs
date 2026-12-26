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
/// The dark aura of whoever carries cocoons, in another colour once one of them is full. There are several candidates to
/// choose from (<c>/debug aura</c>): soft wisps made here, the black thread of the game's Act 3 enemies, and particle
/// systems of the hero.
/// </summary>
internal class CarrierAura {
    private static readonly Color Black = new(0f, 0f, 0f, 1f);

    /// <summary>The colours to choose from for a full cocoon, the first is used without a choice.</summary>
    private static readonly (string Name, Color Colour)[] FullColours = [
        ("red", new Color(0.8f, 0.05f, 0.1f, 1f)),
        ("silver", new Color(0.86f, 0.92f, 1f, 1f)),
        ("gold", new Color(1f, 0.76f, 0.2f, 1f))
    ];

    /// <summary>A pale rim around the black wisps: black alone is lost in a dark room.</summary>
    private static readonly Color Rim = new(0.45f, 0.42f, 0.6f, 1f);

    /// <summary>The size of a hero, which the effects are fitted to.</summary>
    private static readonly Vector2 HeroSize = new(1.3f, 2.4f);

    /// <summary>How far behind and in front of its carrier a part of the wisps is drawn.</summary>
    private const float Step = 0.001f;

    private enum Kind {
        Wisps,
        DenseWisps,
        Thread,
        ThreadPulse,
        ThreadPooled,
        HeroParticles
    }

    private record Candidate(string Name, Kind Kind, string From, Func<HeroController, Component?>? Source = null);

    private static readonly Candidate[] Candidates = [
        new("wisps", Kind.Wisps, "made here: light"),
        new("wisps-dense", Kind.DenseWisps, "made here: dense"),
        new("thread", Kind.Thread, "Effects.BlackThreadEnemyEffect"),
        new("thread-pulse", Kind.ThreadPulse, "Effects.BlackThreadEnemyEffect and the pulsing dark tint"),
        new("thread-pooled", Kind.ThreadPooled, "Effects.BlackThreadPooledEffect"),
        new("quicken", Kind.HeroParticles, "hero: quickeningEffectPrefab", h => h.quickeningEffectPrefab),
        new("poison", Kind.HeroParticles, "hero: quickeningPoisonEffectPrefab", h => h.quickeningPoisonEffectPrefab)
    ];

    private class Aura {
        public GameObject Object = null!;
        public bool Full;
        public int Candidate;
        /// <summary>The sprite of the carrier that pulses dark, and its own colour.</summary>
        public tk2dBaseSprite? Tinted;
        public Color Own;
    }

    private static Texture2D? _wisp;
    private static bool _sourcesLogged;

    private readonly Dictionary<ushort, Aura> _auras = new();

    /// <summary>The candidate in use, and the colour for a full cocoon.</summary>
    private int _chosen = 1, _colour;

    /// <summary>Tried out on the own hero without any cocoon: whether with the colour of a full one.</summary>
    public bool? Trying { get; private set; }

    /// <summary>
    /// <c>/debug aura &lt;number|name|off|burst&gt; [full [red|silver|gold]]</c>. Returns the line for the chat.
    /// </summary>
    public string Choose(string what, string[] rest) {
        if (what == "off") {
            Trying = null;
            return "Aura: trying out is off.";
        }

        if (what == "burst") {
            var hero = HeroController.SilentInstance;
            if (hero != null) Burst(hero.transform);
            return "Aura: the burst of taking a cocoon.";
        }

        var index = int.TryParse(what, out var number)
            ? number - 1
            : Array.FindIndex(Candidates, c => c.Name.Equals(what, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index >= Candidates.Length) {
            return "Auras: " + string.Join(", ", Candidates.Select((c, i) => $"{i + 1} {c.Name}"));
        }

        var full = rest.Length > 0 && rest[0] == "full";
        var colour = rest.Length > 1
            ? Array.FindIndex(FullColours, c => c.Name.Equals(rest[1], StringComparison.OrdinalIgnoreCase))
            : -1;
        if (colour >= 0) _colour = colour;

        _chosen = index;
        Trying = full;
        Clear();
        return $"Aura {index + 1} {Candidates[index].Name}{(full ? $", full {FullColours[_colour].Name}" : "")}";
    }

    /// <summary>Who has an aura now: the player, where they are, and whether one of their cocoons is full.</summary>
    public void Update(IReadOnlyList<(ushort Player, Transform At, bool Full)> carriers) {
        foreach (var (player, at, full) in carriers) {
            if (!_auras.TryGetValue(player, out var aura) || aura.Object == null || aura.Full != full ||
                aura.Candidate != _chosen) {
                Remove(player);
                if (Make(at, full) is not { } made) continue;

                _auras[player] = aura = made;
            }

            var centre = Centre(at);
            aura.Object.transform.position = new Vector3(centre.x, centre.y, at.position.z);
            Pulse(aura, at);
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
        if (aura.Tinted != null) aura.Tinted.color = aura.Own;
        if (aura.Object != null) Object.Destroy(aura.Object);
    }

    private static Vector2 Centre(Transform at) {
        var body = at.GetComponent<Collider2D>();
        return body != null && body.enabled ? body.bounds.center : at.position;
    }

    /// <summary>The dark tint that comes and goes on the game's black-threaded enemies.</summary>
    private void Pulse(Aura aura, Transform at) {
        if (Candidates[aura.Candidate].Kind != Kind.ThreadPulse) return;

        if (aura.Tinted == null) {
            var sprite = at.GetComponent<tk2dBaseSprite>();
            if (sprite == null) return;

            aura.Tinted = sprite;
            aura.Own = sprite.color;
        }

        var duration = Effects.BlackThreadEnemyPulseTintDuration;
        var curve = Effects.BlackThreadEnemyPulseTintCurve;
        if (curve == null || duration <= 0f) return;

        var tint = aura.Full ? FullColours[_colour].Colour : Black;
        var part = curve.Evaluate(Time.time % duration / duration);
        var colour = Color.Lerp(aura.Own, tint, part);
        colour.a = aura.Own.a;
        aura.Tinted.color = colour;
    }

    private Aura? Make(Transform at, bool full) {
        var candidate = Candidates[_chosen];
        try {
            var hero = HeroController.SilentInstance;
            if (hero == null) return null;

            LogSources();
            var tint = full ? FullColours[_colour].Colour : Black;
            GameObject? made = candidate.Kind switch {
                Kind.Wisps => Wisps(at, tint, full, 1f),
                Kind.DenseWisps => Wisps(at, tint, full, 2.2f),
                Kind.Thread or Kind.ThreadPulse => Thread(Effects.BlackThreadEnemyEffect, full ? tint : null),
                Kind.ThreadPooled => Thread(Effects.BlackThreadPooledEffect, full ? tint : null),
                _ => HeroSystems(candidate.Source!(hero), tint)
            };
            if (made == null) {
                TestEventLog.Log("run_aura_candidate", ("name", candidate.Name), ("found", false));
                return null;
            }

            made.name = "SSMP Aura";
            made.SetActive(true);
            var systems = made.GetComponentsInChildren<ParticleSystem>(true);
            foreach (var system in systems) system.Play();
            TestEventLog.Log(
                "run_aura_candidate", ("number", _chosen + 1), ("name", candidate.Name), ("from", candidate.From),
                ("full", full ? FullColours[_colour].Name : ""), ("found", true), ("systems", Describe(systems))
            );
            return new Aura { Object = made, Full = full, Candidate = _chosen };
        } catch (Exception e) {
            Logger.Warn($"Could not make the aura {candidate.Name}: {e.Message}");
            return null;
        }
    }

    private static List<string> Describe(IEnumerable<ParticleSystem> systems) =>
        systems.Select(s => {
            var renderer = s.GetComponent<ParticleSystemRenderer>();
            var material = renderer == null ? null : renderer.sharedMaterial;
            return material == null
                ? s.name
                : $"{s.name}:{material.mainTexture?.name}:{material.shader.name}:{renderer!.sortingOrder}";
        }).ToList();

    /// <summary>What the game has of the black thread, once.</summary>
    private static void LogSources() {
        if (_sourcesLogged) return;

        _sourcesLogged = true;
        TestEventLog.Log(
            "run_aura_sources",
            ("effect", Effects.BlackThreadEnemyEffect == null ? null : Effects.BlackThreadEnemyEffect.name),
            ("pooled", Effects.BlackThreadPooledEffect == null ? null : Effects.BlackThreadPooledEffect.name),
            ("start", Effects.BlackThreadEnemyStartEffect == null ? null : Effects.BlackThreadEnemyStartEffect.name),
            ("pulseSeconds", Effects.BlackThreadEnemyPulseTintDuration),
            ("strandsLoaded", Resources.FindObjectsOfTypeAll<BlackThreadStrand>().Length),
            ("coresLoaded", Resources.FindObjectsOfTypeAll<BlackThreadCore>().Length)
        );
    }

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

    /// <summary>The black thread of an enemy, fitted to the size of a hero as the game fits it to an enemy.</summary>
    private static GameObject? Thread(GameObject? prefab, Color? colour) {
        if (prefab == null) return null;

        var made = Copy(prefab);
        // The game measures a collider: one that is switched off is read by its size and touches nothing
        var measure = new GameObject("SSMP Aura Measure");
        try {
            var box = measure.AddComponent<BoxCollider2D>();
            box.enabled = false;
            box.size = HeroSize;
            BlackThreadState.MatchEffectsToObject(measure, made, out _);
        } finally {
            Object.Destroy(measure);
        }

        foreach (var part in made.GetComponentsInChildren<Transform>(true)) part.gameObject.SetActive(true);
        var fade = made.GetComponent<NestedFadeGroupBase>();
        if (fade != null) fade.AlphaSelf = 1f;
        foreach (var system in made.GetComponentsInChildren<ParticleSystem>(true)) {
            var main = system.main;
            main.loop = true;
            main.stopAction = ParticleSystemStopAction.None;
            var emission = system.emission;
            emission.enabled = true;
            if (colour is { } tint) Colour(system, tint);
        }

        return made;
    }

    /// <summary>
    /// Another colour for a system whose picture is black: a shader that takes the shape of the picture only.
    /// </summary>
    private static void Colour(ParticleSystem system, Color tint) {
        var main = system.main;
        main.startColor = tint;

        var over = system.colorOverLifetime;
        if (over.enabled && over.color.gradient is { } own) {
            var white = new Gradient();
            white.SetKeys(
                [new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f)], own.alphaKeys
            );
            over.color = white;
        }

        var renderer = system.GetComponent<ParticleSystemRenderer>();
        if (renderer == null || renderer.sharedMaterial == null) return;

        var shader = Shader.Find("GUI/Text Shader") ?? Shader.Find("Sprites/Default");
        if (shader != null) renderer.material = new Material(shader) { mainTexture = renderer.sharedMaterial.mainTexture };
    }

    /// <summary>The particle systems of one of the hero's effects, running for ever.</summary>
    private static GameObject? HeroSystems(Component? source, Color tint) {
        if (source == null) return null;

        var made = Copy(source.gameObject);
        made.transform.rotation = source.transform.rotation;
        foreach (var part in made.GetComponentsInChildren<Transform>(true)) part.gameObject.SetActive(true);
        var shader = Shader.Find("Sprites/Default");
        foreach (var system in made.GetComponentsInChildren<ParticleSystem>(true)) {
            var main = system.main;
            main.loop = true;
            main.playOnAwake = true;
            main.startDelay = 0f;
            main.stopAction = ParticleSystemStopAction.None;
            main.startColor = tint;
            main.simulationSpace = ParticleSystemSimulationSpace.World;

            var emission = system.emission;
            emission.enabled = true;
            // Systems that only burst once would show nothing after that
            if (emission.rateOverTime.constantMax <= 0f) emission.rateOverTime = 18f;

            // Additive materials cannot show black
            var renderer = system.GetComponent<ParticleSystemRenderer>();
            if (renderer != null && shader != null && renderer.sharedMaterial != null) {
                renderer.material = new Material(shader) { mainTexture = renderer.sharedMaterial.mainTexture };
            }
        }

        return made;
    }

    /// <summary>
    /// Wide soft wisps behind the whole body and a few thin ones in front, slowly rising and curling; they stay where
    /// they were made and so trail behind who runs.
    /// </summary>
    private static GameObject Wisps(Transform carrier, Color tint, bool full, float amount) {
        var made = new GameObject("SSMP Aura");
        made.SetActive(false);
        var look = carrier.GetComponent<MeshRenderer>() ??
                   HeroController.SilentInstance.GetComponent<MeshRenderer>();

        // Back to front
        if (!full) Layer("Rim", Rim, 0.16f, 6f * amount, 1.2f, 1.9f, 2f * Step, new Vector2(1.1f, 1.8f));
        Layer("Behind", tint, full ? 0.7f : 0.8f, 16f * amount, 0.7f, 1.4f, Step, new Vector2(0.9f, 1.7f));
        Layer("Front", tint, 0.35f, 3f * amount, 0.3f, 0.7f, -Step, new Vector2(1f, 1.6f));
        return made;

        void Layer(
            string name, Color colour, float alpha, float rate, float smallest, float largest, float depth, Vector2 area
        ) {
            var part = new GameObject(name) { layer = look.gameObject.layer == 2 ? 0 : look.gameObject.layer };
            part.transform.SetParent(made.transform, false);
            part.transform.localPosition = new Vector3(0f, -0.2f, depth);
            var system = part.AddComponent<ParticleSystem>();

            var main = system.main;
            main.loop = true;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1f, 1.8f);
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(smallest, largest);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, 2f * Mathf.PI);
            main.startColor = new Color(colour.r, colour.g, colour.b, alpha);
            main.maxParticles = 300;

            var emission = system.emission;
            emission.rateOverTime = rate;
            // Or running would tear the trail into single puffs
            emission.rateOverDistance = rate * 0.25f;

            var shape = system.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(area.x, area.y, 0f);

            var velocity = system.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.World;
            velocity.x = new ParticleSystem.MinMaxCurve(-0.1f, 0.1f);
            velocity.y = new ParticleSystem.MinMaxCurve(0.2f, 0.7f);
            velocity.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            var noise = system.noise;
            noise.enabled = true;
            noise.strength = 0.35f;
            noise.frequency = 0.6f;
            noise.scrollSpeed = 0.4f;
            noise.separateAxes = true;
            noise.strengthX = 0.35f;
            noise.strengthY = 0.25f;
            noise.strengthZ = 0f;

            var spin = system.rotationOverLifetime;
            spin.enabled = true;
            spin.z = new ParticleSystem.MinMaxCurve(-0.6f, 0.6f);

            var grow = system.sizeOverLifetime;
            grow.enabled = true;
            grow.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 1.3f));

            var fade = system.colorOverLifetime;
            fade.enabled = true;
            var gradient = new Gradient();
            gradient.SetKeys(
                [new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f)],
                [new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.25f), new GradientAlphaKey(0f, 1f)]
            );
            fade.color = gradient;

            var renderer = part.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = new Material(Shader.Find("Sprites/Default")) { mainTexture = Wisp() };
            // As the hero is drawn: the little step in depth decides who is in front, the scenery stays behind both
            renderer.sortingLayerID = look.sortingLayerID;
            renderer.sortingOrder = look.sortingOrder;
        }
    }

    /// <summary>A soft ragged cloud.</summary>
    private static Texture2D Wisp() {
        if (_wisp != null) return _wisp;

        const int size = 64;
        _wisp = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var pixels = new Color[size * size];
        for (var y = 0; y < size; y++) {
            for (var x = 0; x < size; x++) {
                // Narrower than high
                var far = new Vector2((x - 31.5f) / 24f, (y - 31.5f) / 31f).magnitude;
                var ragged = 0.2f + 1.2f * Mathf.PerlinNoise(x * 0.11f, y * 0.07f) +
                             0.4f * (Mathf.PerlinNoise(x * 0.29f + 7f, y * 0.23f) - 0.5f);
                var soft = Mathf.Clamp01(1f - far);
                pixels[y * size + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(soft * ragged * 1.5f));
            }
        }

        _wisp.SetPixels(pixels);
        _wisp.Apply();
        return _wisp;
    }
}
