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
/// The aura of whoever carries cocoons: one look while carrying and one when a cocoon is full, each chosen from the same
/// list (<see cref="LooksSettings"/>): a whirl of silk threads made here, the glow of a charging needle art, loose silk, soft wisps, and the black thread of
/// the game's Act 3 enemies.
/// </summary>
internal class CarrierAura {
    /// <summary>A pale rim around a dark aura: black alone is lost in a dark room.</summary>
    private static readonly Color Rim = new(0.45f, 0.42f, 0.6f, 1f);

    /// <summary>The size of a hero, which the effects are fitted to.</summary>
    private static readonly Vector2 HeroSize = new(1.3f, 2.4f);

    /// <summary>How far behind and in front of its carrier a part of the wisps is drawn.</summary>
    private const float Step = 0.001f;

    /// <summary>Changes are not followed more often than this: a slider that is dragged would restart it all.</summary>
    private const float RemakeSeconds = 0.2f;

    /// <summary>One of the two looks of a carrier, and how strongly it shows now.</summary>
    private class Layer {
        public GameObject Object = null!;
        public string Name = "";
        public float Weight = -1f;
        public readonly List<Action<float>> Weigh = [];
        public AuraTornado? Tornado;
        public BrewAura? Brew;
        public ProgressAura? Progress;
    }

    private class Aura {
        public Layer? Carry, Full;
        /// <summary>The whirl of threads that is shown beside the brew.</summary>
        public Layer? Silk;
        public readonly AuraFlash Flash = new();
        public int Version;
        public float MadeAt;
        /// <summary>The sprite of the carrier that pulses dark, and its own colour.</summary>
        public tk2dBaseSprite? Tinted;
        public Color Own;
    }

    private static Texture2D? _wisp;
    private static bool _sourcesLogged;

    private readonly Dictionary<ushort, Aura> _auras = new();

    /// <summary>
    /// Who has an aura now: the player, where they are, how full their fullest cocoon is and whether it is full.
    /// </summary>
    public void Update(IReadOnlyList<(ushort Player, Transform At, float Fill, bool Full)> carriers) {
        var looks = LooksSettings.Current;
        foreach (var (player, at, fill, full) in carriers) {
            if (!_auras.TryGetValue(player, out var aura)) _auras[player] = aura = new Aura { Version = -1 };

            if (aura.Version != LooksSettings.Version && Time.unscaledTime - aura.MadeAt >= RemakeSeconds) {
                Destroy(aura);
                aura.Version = LooksSettings.Version;
                aura.MadeAt = Time.unscaledTime;
            }

            // The aura alone has to tell how full it is
            var mix = looks.MixOver || looks.Indicator == 6;
            var weight = full ? 1f : mix ? Mathf.Clamp01(fill) : 0f;
            bool carryGame = looks.CarryColour == "game", fullGame = looks.FullColour == "game";
            if (looks.CarryAura == looks.FullAura && Grows(looks.CarryAura)) {
                // One throughout: it grows with the fill and takes the full color when full
                Show(ref aura.Carry, at, looks.CarryAura, looks.Carry, 1f);
                Show(ref aura.Full, at, "none", looks.Full, 0f);
                Turn(aura.Carry, looks.Carry, looks.Full, looks.MixOver, fill, full);
                Feed(aura.Carry, looks.Carry, carryGame, looks.Full, fullGame, looks.MixOver, fill, full);
            } else {
                Show(ref aura.Carry, at, looks.CarryAura, looks.Carry, 1f - weight);
                Show(ref aura.Full, at, looks.FullAura, looks.Full, weight);
                Turn(aura.Carry, looks.Carry, looks.Carry, false, fill, false);
                Turn(aura.Full, looks.Full, looks.Full, false, fill, full);
                Feed(aura.Carry, looks.Carry, carryGame, looks.Carry, carryGame, false, fill, false);
                Feed(aura.Full, looks.Full, fullGame, looks.Full, fullGame, false, fill, full);
            }

            var shownAura = full ? looks.FullAura : looks.CarryAura;
            var brews = BrewAura.Is(shownAura);
            Show(ref aura.Silk, at, brews && looks.BrewThreads ? "tornado-tight" : "none", looks.Carry, 1f);
            Turn(aura.Silk, looks.Carry, looks.Full, looks.MixOver, fill, full);
            if (aura.Silk?.Tornado is { } silk) silk.Amount = looks.ThreadCount;

            Color? flash = null;
            if (brews && (full ? looks.FlashFull : looks.FlashCarrying)) {
                flash = (full ? fullGame : carryGame)
                    ? shownAura == "brew-poison" ? AuraFlash.Poison : new Color(1f, 0.85f, 0.47f, 1f)
                    : full ? looks.Full : looks.Carry;
            }

            aura.Flash.Show(at, flash);

            Pulse(aura, at, weight);
        }

        foreach (var player in _auras.Keys.Where(p => carriers.All(c => c.Player != p)).ToList()) Remove(player);
    }

    /// <summary>The auras that show the fill by themselves.</summary>
    private static bool Grows(string name) =>
        name is "tornado" or "tornado-tight" || BrewAura.Is(name) || ProgressAura.Is(name);

    private static void Feed(
        Layer? layer, Color carry, bool carryGame, Color whenFull, bool fullGame, bool mix, float fill, bool full
    ) {
        if (layer?.Brew == null) return;

        // Short of full, a few particles stay as they were
        layer.Brew.Feed(carry, carryGame, whenFull, fullGame, full ? 1f : mix ? 0.92f * fill : 0f, fill, full);
    }

    /// <summary>What a whirl shows changes as it goes, without making it anew.</summary>
    private static void Turn(Layer? layer, Color carry, Color whenFull, bool mix, float fill, bool full) {
        // These always tell by their colours how far the cocoon is
        if (layer?.Progress is { } quiet) {
            quiet.Carry = carry;
            quiet.Whole = whenFull;
            quiet.Fill = Mathf.Clamp01(fill);
            quiet.Full = full;
        }

        if (layer?.Tornado == null) return;

        layer.Tornado.Colour = carry;
        layer.Tornado.FullColour = whenFull;
        layer.Tornado.Mix = mix;
        layer.Tornado.Fill = Mathf.Clamp01(fill);
        layer.Tornado.Full = full;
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
        Destroy(aura);
    }

    private static void Destroy(Aura aura) {
        if (aura.Tinted != null) aura.Tinted.color = aura.Own;
        aura.Tinted = null;
        aura.Flash.Stop();
        if (aura.Carry?.Object != null) Object.Destroy(aura.Carry.Object);
        if (aura.Full?.Object != null) Object.Destroy(aura.Full.Object);
        if (aura.Silk?.Object != null) Object.Destroy(aura.Silk.Object);
        aura.Carry = aura.Full = aura.Silk = null;
    }

    /// <summary>Make a layer when it is needed, place it on its carrier and give it its strength.</summary>
    private void Show(ref Layer? layer, Transform at, string name, Color colour, float weight) {
        if (weight <= 0.01f || name == "none") {
            if (layer?.Object != null) Object.Destroy(layer.Object);
            layer = null;
            return;
        }

        if (layer == null || layer.Object == null) {
            // A name without a source is not tried again until something changes
            if (layer != null && layer.Name == name && layer.Weight < -1f) return;

            layer = Make(at, name, colour) ?? new Layer { Name = name, Weight = -2f };
            if (layer.Object == null) return;
        }

        AuraAnchor.Hold(layer.Object, at, layer.Brew != null);
        if (Mathf.Abs(layer.Weight - weight) < 0.02f) return;

        layer.Weight = weight;
        foreach (var weigh in layer.Weigh) weigh(weight);
    }

    internal static Vector2 Centre(Transform at) {
        // Not the bounds: they stand where the last step of the physics put her, the picture between two steps
        var body = at.GetComponent<Collider2D>();
        return body != null && body.enabled ? at.TransformPoint(body.offset) : at.position;
    }

    /// <summary>The dark tint that comes and goes on the game's black-threaded enemies.</summary>
    private static void Pulse(Aura aura, Transform at, float weight) {
        var looks = LooksSettings.Current;
        var full = weight >= 0.5f;
        if ((full ? looks.FullAura : looks.CarryAura) != "thread-pulse") {
            if (aura.Tinted != null) aura.Tinted.color = aura.Own;
            aura.Tinted = null;
            return;
        }

        if (aura.Tinted == null) {
            var sprite = at.GetComponent<tk2dBaseSprite>();
            if (sprite == null) return;

            aura.Tinted = sprite;
            aura.Own = sprite.color;
        }

        var duration = Effects.BlackThreadEnemyPulseTintDuration;
        var curve = Effects.BlackThreadEnemyPulseTintCurve;
        if (curve == null || duration <= 0f) return;

        var part = curve.Evaluate(Time.time * looks.Speed % duration / duration) * Mathf.Clamp01(looks.Opacity);
        var colour = Color.Lerp(aura.Own, full ? looks.Full : looks.Carry, part);
        colour.a = aura.Own.a;
        aura.Tinted.color = colour;
    }

    private Layer? Make(Transform at, string name, Color colour) {
        try {
            var hero = HeroController.SilentInstance;
            if (hero == null) return null;

            LogSources();
            var looks = LooksSettings.Current;
            var dark = colour.maxColorComponent < 0.4f;
            // The game's thread is black by itself
            Color? other = colour.maxColorComponent > 0.01f ? colour : null;
            var look = at.GetComponent<MeshRenderer>() ?? hero.GetComponent<MeshRenderer>();
            var made = name switch {
                "brew" or "brew-dense" or "brew-poison" => BrewAura.Make(name, look),
                "ribbon" => Quiet<SilkRibbon>(look, at),
                "outline-fill" => Quiet<OutlineFill>(look, at),
                "tornado" => Tornado(at, false),
                "tornado-tight" => Tornado(at, true),
                "charge-faint" => Animated(hero, colour, 0.28f, hero.artChargeEffect, hero.artChargedEffect),
                "charge-strong" => Animated(hero, colour, 0.85f, hero.artChargeEffect, hero.artChargedEffect),
                "silk-threads" => Threads(at, colour, false, looks.Amount),
                "silk-long" => Threads(at, colour, true, looks.Amount),
                "wisps" => Wisps(at, colour, 1f),
                "wisps-dense" => Wisps(at, colour, 2.2f),
                "thread" or "thread-pulse" => Thread(Effects.BlackThreadEnemyEffect, other),
                "thread-pooled" => Thread(Effects.BlackThreadPooledEffect, other),
                _ => null
            };
            if (made == null) {
                TestEventLog.Log("run_aura_candidate", ("name", name), ("found", false));
                return null;
            }

            made.name = "SSMP Aura";
            // The whirl has a rim of its own
            var tornado = made.GetComponent<AuraTornado>();
            var brew = made.GetComponent<BrewAura>();
            var quiet = made.GetComponent<ProgressAura>();
            if (dark && looks.Rim > 0f && tornado == null && brew == null && quiet == null) {
                AddRim(made, at, looks.Rim);
            }
            // On top of the size that the game fitted it to; the brew's slider sizes its particles instead
            if (brew == null && quiet == null) made.transform.localScale *= looks.Size;
            var layer = new Layer { Object = made, Name = name, Tornado = tornado, Brew = brew, Progress = quiet };
            made.SetActive(true);
            if (quiet != null) {
                quiet.Size = quiet is OutlineFill ? looks.OutlineWidth : looks.Size;
                quiet.Thick = looks.Thick;
                quiet.Rim = looks.Rim;
                layer.Weigh.Add(weight => quiet.Strength = Mathf.Clamp01(looks.Opacity * weight));
            } else if (brew == null) {
                Prepare(layer, looks);
            } else {
                layer.Weigh.Add(weight => brew.Weight = weight);
            }
            var systems = made.GetComponentsInChildren<ParticleSystem>(true);
            foreach (var system in systems) system.Play();
            TestEventLog.Log(
                "run_aura_candidate", ("name", name), ("found", true), ("systems", Describe(systems)),
                ("renderers", made.GetComponentsInChildren<Renderer>(true)
                    .Select(r => $"{r.name}:{r.sharedMaterial?.shader.name}").Distinct().ToList())
            );
            return layer;
        } catch (Exception e) {
            Logger.Warn($"Could not make the aura {name}: {e.Message}");
            return null;
        }
    }

    /// <summary>Apply the sliders, and note how each part is made weaker or stronger.</summary>
    private static void Prepare(Layer layer, LooksSettings looks) {
        foreach (var system in layer.Object.GetComponentsInChildren<ParticleSystem>(true)) {
            var main = system.main;
            main.simulationSpeed = looks.Speed;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.maxParticles = Mathf.CeilToInt(main.maxParticles * Mathf.Max(1f, looks.Amount));
            var emission = system.emission;
            var overTime = emission.rateOverTimeMultiplier * looks.Amount;
            var overDistance = emission.rateOverDistanceMultiplier * looks.Amount;
            Color? own = main.startColor.mode == ParticleSystemGradientMode.Color ? main.startColor.color : null;
            layer.Weigh.Add(weight => {
                if (system == null) return;

                var rate = system.emission;
                rate.rateOverTimeMultiplier = overTime * weight;
                rate.rateOverDistanceMultiplier = overDistance * weight;
                if (own is not { } colour) return;

                var settings = system.main;
                colour.a = Mathf.Clamp01(colour.a * looks.Opacity * Mathf.Sqrt(weight));
                settings.startColor = colour;
            });
        }

        foreach (var sprite in layer.Object.GetComponentsInChildren<AuraSprite>(true)) {
            var alpha = sprite.Tint.a;
            layer.Weigh.Add(weight => {
                if (sprite != null) sprite.Tint.a = Mathf.Clamp01(alpha * looks.Opacity * weight);
            });
        }

        if (layer.Tornado is { } tornado) {
            tornado.Speed = looks.Speed;
            tornado.Amount = looks.Amount;
            tornado.Rim = looks.Rim;
            tornado.Thick = looks.Thick;
            layer.Weigh.Add(weight => {
                if (tornado != null) tornado.Strength = Mathf.Clamp01(looks.Opacity * weight);
            });
        }

        foreach (var threads in layer.Object.GetComponentsInChildren<AuraThreads>(true)) {
            threads.Speed = looks.Speed;
            threads.Size = looks.Size;
            layer.Weigh.Add(weight => {
                if (threads != null) threads.Alpha(looks.Opacity * weight);
            });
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
    internal static GameObject Copy(GameObject source) {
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

    private static GameObject? BindSilk(HeroController hero) =>
        hero.gameObject.FindGameObjectInChildren("Bind Effects")?.FindGameObjectInChildren("Bind Silk");

    /// <summary>
    /// Copies of animated effects of the hero, where they sit on the hero, in one colour. Only what draws is copied, so
    /// no sound starts, and the hero's own objects are only read: a real charge or bind is not disturbed.
    /// </summary>
    private static GameObject? Animated(HeroController hero, Color tint, float alpha, params GameObject?[] sources) {
        var made = new GameObject("SSMP Aura");
        made.SetActive(false);
        var centre = (Vector3) Centre(hero.transform);
        centre.z = hero.transform.position.z;
        var colour = new Color(tint.r, tint.g, tint.b, alpha);
        foreach (var source in sources) {
            if (source == null) continue;

            var copy = Copy(source);
            copy.transform.SetParent(made.transform, false);
            copy.transform.localPosition = source.transform.position - centre;
            var scale = source.transform.lossyScale;
            copy.transform.localScale = new Vector3(Mathf.Abs(scale.x), scale.y, scale.z);
            foreach (var part in copy.GetComponentsInChildren<Transform>(true)) part.gameObject.SetActive(true);
            foreach (var renderer in copy.GetComponentsInChildren<Renderer>(true)) {
                renderer.enabled = true;
                var sprite = renderer.gameObject.AddComponent<AuraSprite>();
                sprite.Tint = colour;
                sprite.Speed = LooksSettings.Current.Speed;
            }

            foreach (var system in copy.GetComponentsInChildren<ParticleSystem>(true)) {
                var main = system.main;
                main.loop = true;
                main.playOnAwake = true;
                main.startColor = Color.white;
            }
        }

        if (made.transform.childCount > 0) return made;

        Object.Destroy(made);
        return null;
    }

    private static GameObject Quiet<T>(Renderer look, Transform carrier) where T : ProgressAura {
        var made = new GameObject("SSMP Aura");
        made.SetActive(false);
        made.AddComponent<T>().Make(look, carrier);
        return made;
    }

    private static GameObject Tornado(Transform carrier, bool tight) {
        var made = new GameObject("SSMP Aura");
        made.SetActive(false);
        var look = carrier.GetComponent<MeshRenderer>() ??
                   HeroController.SilentInstance.GetComponent<MeshRenderer>();
        made.AddComponent<AuraTornado>().Make(look, tight, carrier);
        return made;
    }

    private static GameObject Threads(Transform carrier, Color tint, bool longer, float amount) {
        var made = new GameObject("SSMP Aura");
        made.SetActive(false);
        var look = carrier.GetComponent<MeshRenderer>() ??
                   HeroController.SilentInstance.GetComponent<MeshRenderer>();
        made.AddComponent<AuraThreads>().Make(tint, look, longer, amount);
        return made;
    }

    /// <summary>
    /// Wide soft wisps behind the whole body and a few thin ones in front, slowly rising and curling; they stay where
    /// they were made and so trail behind who runs.
    /// </summary>
    private static GameObject Wisps(Transform carrier, Color tint, float amount) {
        var made = new GameObject("SSMP Aura");
        made.SetActive(false);
        // Back to front
        Puffs(made, carrier, "Behind", tint, 0.75f, 16f * amount, 0.7f, 1.4f, Step, new Vector2(0.9f, 1.7f));
        Puffs(made, carrier, "Front", tint, 0.35f, 3f * amount, 0.3f, 0.7f, -Step, new Vector2(1f, 1.6f));
        return made;
    }

    private static void AddRim(GameObject made, Transform carrier, float strength) =>
        Puffs(made, carrier, "Rim", Rim, 0.16f * strength, 10f, 1.2f, 1.9f, 2f * Step, new Vector2(1.1f, 1.8f));

    private static void Puffs(
        GameObject made, Transform carrier, string name, Color colour, float alpha, float rate, float smallest,
        float largest, float depth, Vector2 area
    ) {
        var look = carrier.GetComponent<MeshRenderer>() ??
               HeroController.SilentInstance.GetComponent<MeshRenderer>();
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
