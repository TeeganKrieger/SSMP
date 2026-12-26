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
/// The particles of the game's Flea Brew as an aura: a copy of the effect that the game hangs on the hero while the brew
/// works, with its own simulation space, sizes and sorting. It grows with the silk, and takes other colours particle by
/// particle. With the game's colours and the sliders at 1 it is the effect as the game has it, only thinner until full.
/// </summary>
internal class BrewAura : MonoBehaviour {
    private const float Step = 0.001f;

    /// <summary>The part of the effect that stays while the brew works.</summary>
    private const string LoopName = "quickening_loop";

    /// <summary>One particle system and what it was made with.</summary>
    private class Source {
        public ParticleSystem System = null!;
        public ParticleSystemRenderer Renderer = null!;
        public ParticleSystem.MinMaxCurve Rate, Distance, Life, Size;
        public ParticleSystem.MinMaxGradient Colour, OverLife;
        public bool HasOverLife, HasBySpeed;
        public short[] Bursts = [];
        public ParticleSystemSimulationSpace Space;
        public int Most;
        public Vector3 Spread;
        public Material? Own, OwnTrail, Plain, PlainTrail;
    }

    private static readonly Dictionary<Texture, Texture2D> Shapes = new();
    private static bool _logged;

    private readonly List<Source> _sources = [];
    private SpriteRenderer _light = null!;
    private float _dense = 1f;

    private Color _carry = Color.black, _whenFull = Color.white;
    private bool _carryGame, _fullGame, _full;
    private float _turn, _fill;
    private (int Fill, int Turn, bool Full, int Weight, Color Carry, Color Whole)? _applied;

    public float Weight = 1f;

    /// <summary>Whether the game's effect leaves its particles behind; known once one has been made.</summary>
    public static bool GameTrails { get; private set; }

    public static bool Is(string name) => name is "brew" or "brew-dense" or "brew-poison";

    /// <summary>Make the aura, inactive still; null when the game has no such effect.</summary>
    public static GameObject? Make(string name, Renderer look) {
        var hero = HeroController.SilentInstance;
        if (hero == null) return null;

        LogSources(hero);
        var prefab = name == "brew-poison" ? hero.quickeningPoisonEffectPrefab : hero.quickeningEffectPrefab;
        if (prefab == null) return null;

        var made = new GameObject("SSMP Aura");
        made.SetActive(false);
        var copy = CarrierAura.Copy(prefab.gameObject);
        copy.transform.SetParent(made.transform, false);
        copy.transform.localPosition = Vector3.zero;
        copy.SetActive(true);
        var fade = copy.GetComponent<NestedFadeGroupBase>();
        if (fade != null) fade.AlphaSelf = 1f;

        var aura = made.AddComponent<BrewAura>();
        aura._dense = name == "brew-dense" ? 3f : 1f;

        // Only what lasts. The rest is the moment of drinking (waves, splashes, and two flashes over the whole screen
        // that a script of the game takes away again, which the copy does not have)
        foreach (var flash in copy.GetComponentsInChildren<SpriteRenderer>(true)) flash.enabled = false;
        var copies = copy.GetComponentsInChildren<ParticleSystem>(true);
        var lasting = copies.Where(c => c.name.StartsWith(LoopName, StringComparison.Ordinal)).ToList();
        if (lasting.Count == 0) lasting = copies.Where(c => c.main.loop).ToList();
        foreach (var system in copies) {
            if (lasting.Contains(system)) {
                aura.Keep(system);
                continue;
            }

            var emission = system.emission;
            emission.enabled = false;
            var renderer = system.GetComponent<ParticleSystemRenderer>();
            if (renderer != null) renderer.enabled = false;
        }

        var light = new GameObject("Light") { layer = look.gameObject.layer == 2 ? 0 : look.gameObject.layer };
        light.transform.SetParent(made.transform, false);
        light.transform.localPosition = new Vector3(0f, 0f, 2f * Step);
        aura._light = light.AddComponent<SpriteRenderer>();
        aura._light.sprite = CocoonIcons.Glow();
        aura._light.sortingLayerID = look.sortingLayerID;
        aura._light.sortingOrder = look.sortingOrder;
        aura._light.enabled = false;

        if (aura._sources.Count > 0) return made;

        Object.Destroy(made);
        return null;
    }

    private void Keep(ParticleSystem system) {
        var main = system.main;
        main.loop = true;
        main.playOnAwake = true;
        main.stopAction = ParticleSystemStopAction.None;
        var emission = system.emission;
        var over = system.colorOverLifetime;
        var renderer = system.GetComponent<ParticleSystemRenderer>();
        if (main.simulationSpace == ParticleSystemSimulationSpace.World) GameTrails = true;
        var bursts = new short[emission.burstCount];
        for (var i = 0; i < bursts.Length; i++) bursts[i] = (short) emission.GetBurst(i).count.constant;

        _sources.Add(new Source {
            System = system, Renderer = renderer, Rate = emission.rateOverTime, Distance = emission.rateOverDistance,
            Life = main.startLifetime, Size = main.startSize, Colour = main.startColor, OverLife = over.color,
            HasOverLife = over.enabled, HasBySpeed = system.colorBySpeed.enabled, Bursts = bursts,
            Most = main.maxParticles, Spread = system.shape.scale, Space = main.simulationSpace,
            Own = renderer == null ? null : renderer.sharedMaterial,
            OwnTrail = renderer == null ? null : renderer.trailMaterial
        });
    }

    /// <summary>What it shows now. A colour of the game is left as the effect has it.</summary>
    public void Feed(
        Color carry, bool carryGame, Color whenFull, bool fullGame, float turn, float fill, bool full
    ) {
        _carry = carry;
        _carryGame = carryGame;
        _whenFull = whenFull;
        _fullGame = fullGame;
        _turn = Mathf.Clamp01(turn);
        _fill = Mathf.Clamp01(fill);
        _full = full;
    }

    private void Update() {
        var looks = LooksSettings.Current;
        _light.enabled = _full && Weight > 0f;
        if (_light.enabled) {
            var colour = _fullGame ? looks.Full : _whenFull;
            colour.a = (0.4f + 0.1f * Mathf.Sin(Time.time * 4f)) * Mathf.Clamp01(looks.Opacity * Weight);
            _light.color = colour;
            _light.transform.localScale = new Vector3(3.4f, 4.3f, 1f);
        }

        // Anew only when something shows: every change of a system costs
        var now = (Mathf.RoundToInt(_fill * 40f), Mathf.RoundToInt(_turn * 40f), _full, Mathf.RoundToInt(Weight * 20f),
            _carry, _whenFull);
        if (now == _applied) return;

        _applied = now;
        try {
            foreach (var source in _sources) Apply(source, looks);
        } catch (Exception e) {
            Logger.Warn($"Could not set the particles of the brew: {e.Message}");
        }
    }

    private void Apply(Source source, LooksSettings looks) {
        if (source.System == null) return;

        // A few sparse ones at first; full is clearly more
        var density = (_full ? 1.5f : 0.15f + 0.85f * _fill) * looks.Amount * _dense * Weight;
        var grown = (0.75f + 0.25f * _fill) * looks.Size;
        var alpha = Mathf.Clamp01(looks.Opacity * (0.7f + 0.3f * _fill));

        var main = source.System.main;
        main.simulationSpeed = looks.Speed;
        // As the game has it until chosen otherwise
        main.simulationSpace = looks.BrewTrails switch {
            true => ParticleSystemSimulationSpace.World,
            false => ParticleSystemSimulationSpace.Local,
            _ => source.Space
        };
        main.startLifetime = Times(source.Life, looks.BrewLength);
        main.startSize = Times(source.Size, grown);
        main.maxParticles = Mathf.CeilToInt(source.Most * Mathf.Max(1f, density) * Mathf.Max(1f, looks.BrewLength));

        var emission = source.System.emission;
        emission.rateOverTime = Times(source.Rate, density);
        emission.rateOverDistance = Times(source.Distance, density);
        for (var i = 0; i < source.Bursts.Length; i++) {
            var burst = emission.GetBurst(i);
            burst.count = Mathf.Round(source.Bursts[i] * density);
            emission.SetBurst(i, burst);
        }

        var shape = source.System.shape;
        shape.scale = source.Spread * looks.BrewSpread;

        var game = _carryGame && (_fullGame || _turn <= 0f) || _fullGame && _turn >= 1f;
        var over = source.System.colorOverLifetime;
        var bySpeed = source.System.colorBySpeed;
        if (game) {
            main.startColor = Faded(source.Colour, alpha);
            over.color = source.OverLife;
            bySpeed.enabled = source.HasBySpeed;
            SetMaterials(source, false);
            return;
        }

        // The effect's own colour stands for "the game's" beside another one
        var own = Sample(source.Colour);
        var carry = _carryGame ? own : _carry;
        var whenFull = _fullGame ? own : _whenFull;
        carry.a = whenFull.a = own.a * alpha;
        main.startColor = Between(carry, whenFull, _turn);
        if (source.HasOverLife) over.color = Whitened(source.OverLife);
        bySpeed.enabled = false;
        SetMaterials(source, true);
    }

    /// <summary>Each particle gets one of the two, the second as often as the fill says: never a mixed grey.</summary>
    private static ParticleSystem.MinMaxGradient Between(Color carry, Color whenFull, float part) {
        if (part <= 0.02f) return carry;
        if (part >= 0.98f) return whenFull;

        var gradient = new Gradient { mode = GradientMode.Fixed };
        gradient.SetKeys(
            [new GradientColorKey(carry, 1f - part), new GradientColorKey(whenFull, 1f)],
            [new GradientAlphaKey(carry.a, 0f), new GradientAlphaKey(carry.a, 1f)]
        );
        return new ParticleSystem.MinMaxGradient(gradient) { mode = ParticleSystemGradientMode.RandomColor };
    }

    private static ParticleSystem.MinMaxCurve Times(ParticleSystem.MinMaxCurve curve, float by) {
        switch (curve.mode) {
            case ParticleSystemCurveMode.Constant:
                curve.constant *= by;
                break;
            case ParticleSystemCurveMode.TwoConstants:
                curve.constantMin *= by;
                curve.constantMax *= by;
                break;
            default:
                curve.curveMultiplier *= by;
                break;
        }

        return curve;
    }

    private static Gradient Keys(Gradient from, float alpha, bool white) {
        var made = new Gradient { mode = from.mode };
        made.SetKeys(
            white
                ? [new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f)]
                : from.colorKeys,
            from.alphaKeys.Select(k => new GradientAlphaKey(k.alpha * alpha, k.time)).ToArray()
        );
        return made;
    }

    private static Color Faded(Color colour, float alpha) => new(colour.r, colour.g, colour.b, colour.a * alpha);

    private static ParticleSystem.MinMaxGradient Faded(ParticleSystem.MinMaxGradient colour, float alpha) =>
        colour.mode switch {
            ParticleSystemGradientMode.Color => Faded(colour.color, alpha),
            ParticleSystemGradientMode.TwoColors => new ParticleSystem.MinMaxGradient(
                Faded(colour.colorMin, alpha), Faded(colour.colorMax, alpha)
            ),
            ParticleSystemGradientMode.TwoGradients => new ParticleSystem.MinMaxGradient(
                Keys(colour.gradientMin, alpha, false), Keys(colour.gradientMax, alpha, false)
            ),
            _ => new ParticleSystem.MinMaxGradient(Keys(colour.gradient, alpha, false)) { mode = colour.mode }
        };

    private static ParticleSystem.MinMaxGradient Whitened(ParticleSystem.MinMaxGradient colour) {
        var from = colour.mode is ParticleSystemGradientMode.Gradient ? colour.gradient
            : colour.mode is ParticleSystemGradientMode.TwoGradients ? colour.gradientMax : null;
        return from == null ? Color.white : new ParticleSystem.MinMaxGradient(Keys(from, 1f, true));
    }

    private static Color Sample(ParticleSystem.MinMaxGradient colour) => colour.mode switch {
        ParticleSystemGradientMode.Color => colour.color,
        ParticleSystemGradientMode.TwoColors => Color.Lerp(colour.colorMin, colour.colorMax, 0.5f),
        ParticleSystemGradientMode.TwoGradients => colour.gradientMax.Evaluate(0.3f),
        _ => colour.gradient.Evaluate(0.3f)
    };

    /// <summary>
    /// The effect's own materials, or ones that blend over and take only the shape of its picture: black stays black,
    /// which an additive material cannot show.
    /// </summary>
    private static void SetMaterials(Source source, bool plain) {
        var renderer = source.Renderer;
        if (renderer == null) return;

        if (source.Own != null) {
            renderer.sharedMaterial = plain ? source.Plain ??= Plain(source.Own) : source.Own;
        }

        if (source.OwnTrail != null) {
            renderer.trailMaterial = plain ? source.PlainTrail ??= Plain(source.OwnTrail) : source.OwnTrail;
        }
    }

    private static Material Plain(Material own) {
        var made = new Material(Shader.Find("Sprites/Default"));
        var texture = own.mainTexture;
        if (texture == null) return made;

        made.mainTexture = ShapeOf(texture);
        made.mainTextureScale = own.mainTextureScale;
        made.mainTextureOffset = own.mainTextureOffset;
        return made;
    }

    /// <summary>
    /// The picture's shape in white: its alpha, or its brightness where it has none, as pictures for additive drawing.
    /// </summary>
    private static Texture2D ShapeOf(Texture texture) {
        if (Shapes.TryGetValue(texture, out var made) && made != null) return made;

        var before = RenderTexture.active;
        var copy = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGB32);
        try {
            Graphics.Blit(texture, copy);
            RenderTexture.active = copy;
            made = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false) {
                wrapMode = texture.wrapMode
            };
            made.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
        } finally {
            RenderTexture.active = before;
            RenderTexture.ReleaseTemporary(copy);
        }

        var pixels = made.GetPixels32();
        var hasAlpha = pixels.Count(p => p.a < 250) > pixels.Length / 20;
        for (var i = 0; i < pixels.Length; i++) {
            var p = pixels[i];
            var alpha = hasAlpha ? p.a : System.Math.Max(p.r, System.Math.Max(p.g, p.b));
            pixels[i] = new Color32(255, 255, 255, (byte) alpha);
        }

        made.SetPixels32(pixels);
        made.Apply();
        Shapes[texture] = made;
        return made;
    }

    private void OnDestroy() {
        foreach (var source in _sources) {
            if (source.Plain != null) Destroy(source.Plain);
            if (source.PlainTrail != null) Destroy(source.PlainTrail);
        }
    }

    /// <summary>What the game's two effects hold, once, to read what there is to work with.</summary>
    private static void LogSources(HeroController hero) {
        if (_logged) return;

        _logged = true;
        try {
            foreach (var prefab in new[] { hero.quickeningEffectPrefab, hero.quickeningPoisonEffectPrefab }) {
                if (prefab == null) continue;

                TestEventLog.Log(
                    "looks_brew_source", ("prefab", prefab.name), ("scale", prefab.transform.localScale.ToString()),
                    ("played", prefab.particleEffects?.Length ?? 0), ("useChildren", prefab.useChildren),
                    ("deparent", prefab.deparentOnPlay), ("useEmission", prefab.useEmission),
                    ("components", prefab.GetComponentsInChildren<Component>(true)
                                         .Where(c => c != null && c is not (Transform or ParticleSystemRenderer))
                                         .Select(c => $"{c.name}:{c.GetType().Name}").ToList()),
                    ("systems", prefab.GetComponentsInChildren<ParticleSystem>(true).Select(Describe).ToList()),
                    ("spawned", prefab.GetComponentsInChildren<SpawnRepeatingSmart>(true)
                                      .Where(s => s.prefab != null)
                                      .SelectMany(s => s.prefab.GetComponentsInChildren<ParticleSystem>(true))
                                      .Select(Describe).ToList())
                );
            }
        } catch (Exception e) {
            Logger.Warn($"Could not describe the particles of the brew: {e.Message}");
        }
    }

    private static string Describe(ParticleSystem system) {
        var main = system.main;
        var emission = system.emission;
        var over = system.colorOverLifetime;
        var renderer = system.GetComponent<ParticleSystemRenderer>();
        var material = renderer == null ? null : renderer.sharedMaterial;

        string Curve(ParticleSystem.MinMaxCurve curve) =>
            curve.mode == ParticleSystemCurveMode.Constant ? $"{curve.constant:0.##}"
            : curve.mode == ParticleSystemCurveMode.TwoConstants ? $"{curve.constantMin:0.##}-{curve.constantMax:0.##}"
            : $"curve x{curve.curveMultiplier:0.##}";

        var tint = material == null ? ""
            : material.HasProperty("_TintColor") ? $"tint {material.GetColor("_TintColor")}"
            : material.HasProperty("_Color") ? $"color {material.GetColor("_Color")}"
            : "";
        return $"{system.name}; space {main.simulationSpace}; scaling {main.scalingMode}; " +
               $"rate {Curve(emission.rateOverTime)}; perDistance {Curve(emission.rateOverDistance)}; " +
               $"bursts {emission.burstCount}; life {Curve(main.startLifetime)}; size {Curve(main.startSize)}; " +
               $"speed {Curve(main.startSpeed)}; max {main.maxParticles}; " +
               $"start {main.startColor.mode} {Sample(main.startColor)}; " +
               $"overLife {(over.enabled ? Sample(over.color).ToString() : "off")}; " +
               $"shape {(system.shape.enabled ? $"{system.shape.shapeType} {system.shape.scale}" : "off")}; " +
               $"material {material?.name} {material?.shader.name} {tint}; texture {material?.mainTexture?.name}; " +
               $"trails {system.trails.enabled}; order {renderer?.sortingLayerName} {renderer?.sortingOrder}";
    }
}

/// <summary>
/// The game's repeating flash of a carrier's sprite, as while the brew works, on a handle of its own: whatever else
/// flashes her goes first, and it is always taken away again.
/// </summary>
internal class AuraFlash {
    private SpriteFlash? _flash;
    private SpriteFlash.FlashHandle _handle;
    private Color? _colour;

    public void Show(Transform carrier, Color? colour) {
        if (_colour == colour && (colour == null || _flash != null && _flash.IsFlashing(true, _handle))) return;

        Stop();
        if (colour is not { } wanted || !carrier.TryGetComponent<SpriteFlash>(out var flash)) return;

        _flash = flash;
        _colour = colour;
        // As the game flashes for the brew, but behind its other flashes
        _handle = flash.Flash(wanted, 0.7f, 0.2f, 0.01f, 0.22f, 0f, true, 0, 0, true);
    }

    public void Stop() {
        if (_flash != null) _flash.CancelRepeatingFlash(_handle);
        _flash = null;
        _colour = null;
    }

    public static Color Poison => Gameplay.PoisonPouchHeroTintColour;
}
