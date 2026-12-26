// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The dark particles around whoever carries cocoons, in another colour once one of them is full. There are several
/// candidates to choose from (<c>/debug aura</c>): copies of particle systems that the game has loaded, and one that is
/// made here.
/// </summary>
internal class CarrierAura {
    private static readonly Color Black = new(0f, 0f, 0f, 0.85f), Full = new(0.75f, 0.06f, 0.12f, 0.9f);

    /// <summary>Behind the hero.</summary>
    private const float Depth = 0.01f;

    private record Candidate(string Name, string From, float Scale, Func<HeroController, GameObject?>? Source);

    private static readonly Candidate[] Candidates = [
        new("smoke", "made here: soft dots that rise", 1f, null),
        new("leak", "hero: Low Health Leak", 1.6f, h => h.gameObject.FindGameObjectInChildren("Low Health Leak")),
        new("maggot", "hero: maggotEffectPrefab", 1f, h => Of(h.maggotEffectPrefab)),
        new("quicken", "hero: quickeningEffectPrefab", 1f, h => Of(h.quickeningEffectPrefab)),
        new("poison", "hero: quickeningPoisonEffectPrefab", 1f, h => Of(h.quickeningPoisonEffectPrefab)),
        new("frost", "hero: frostedEffect", 1f, h => Of(h.frostedEffect)),
        new("threads", "cocoon: Core/Pt Spider Fall", 1f,
            _ => CocoonVisual.Prefab()?.FindGameObjectInChildren("Core")?.FindGameObjectInChildren("Pt Spider Fall")),
        new("death", "hero: particles of heroDeathPrefab", 0.8f,
            h => h.heroDeathPrefab == null ? null
                : h.heroDeathPrefab.GetComponentInChildren<ParticleSystem>(true)?.gameObject),
        new("blackhit", "hero: takeHitDoubleBlackThreadEffectPrefab", 1f, h => h.takeHitDoubleBlackThreadEffectPrefab),
        new("void", "first loaded system named black thread, void or abyss", 1f, _ => Loaded())
    ];

    private static Texture2D? _dot;

    private readonly Dictionary<ushort, (GameObject Object, bool Full, int Candidate)> _auras = new();

    /// <summary>The candidate in use.</summary>
    private int _chosen;

    /// <summary>Tried out on the own hero without any cocoon: whether with the colour of a full one.</summary>
    public bool? Trying { get; private set; }

    private static GameObject? Of(Component? component) => component == null ? null : component.gameObject;

    private static GameObject? Loaded() {
        string[] names = ["black thread", "blackthread", "void", "abyss"];
        var all = Resources.FindObjectsOfTypeAll<ParticleSystem>();
        return names.Select(n => all.FirstOrDefault(p => p.name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0))
                    .FirstOrDefault(p => p != null)?.gameObject;
    }

    /// <summary><c>/debug aura &lt;number|name|off&gt; [full]</c>. Returns the line for the chat.</summary>
    public string Choose(string what, bool full) {
        if (what == "off") {
            Trying = null;
            return "Aura: trying out is off.";
        }

        var index = int.TryParse(what, out var number)
            ? number - 1
            : Array.FindIndex(Candidates, c => c.Name.Equals(what, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index >= Candidates.Length) {
            return "Auras: " + string.Join(", ", Candidates.Select((c, i) => $"{i + 1} {c.Name}"));
        }

        _chosen = index;
        Trying = full;
        Clear();
        return $"Aura {index + 1} {Candidates[index].Name}{(full ? ", full" : "")}";
    }

    /// <summary>Who has an aura now: the player, where they are, and whether one of their cocoons is full.</summary>
    public void Update(IReadOnlyList<(ushort Player, Transform At, bool Full)> carriers) {
        foreach (var (player, at, full) in carriers) {
            if (!_auras.TryGetValue(player, out var aura) || aura.Object == null || aura.Full != full ||
                aura.Candidate != _chosen) {
                if (aura.Object != null) Object.Destroy(aura.Object);
                _auras.Remove(player);
                if (Make(full) is not { } made) continue;

                _auras[player] = aura = (made, full, _chosen);
            }

            var position = at.position;
            aura.Object.transform.position = new Vector3(position.x, position.y, position.z + Depth);
        }

        foreach (var player in _auras.Keys.Where(p => carriers.All(c => c.Player != p)).ToList()) {
            if (_auras[player].Object != null) Object.Destroy(_auras[player].Object);
            _auras.Remove(player);
        }
    }

    public void Clear() {
        foreach (var aura in _auras.Values) {
            if (aura.Object != null) Object.Destroy(aura.Object);
        }

        _auras.Clear();
    }

    private GameObject? Make(bool full) {
        var candidate = Candidates[_chosen];
        var tint = full ? Full : Black;
        try {
            var hero = HeroController.SilentInstance;
            if (hero == null) return null;

            GameObject made;
            if (candidate.Source == null) {
                made = Smoke(hero);
            } else {
                var source = candidate.Source(hero);
                if (source == null) {
                    Log(candidate, full, null, []);
                    // Something is better than nothing to see
                    made = Smoke(hero);
                } else {
                    made = Copy(source);
                    made.transform.localScale = Vector3.one * candidate.Scale;
                }
            }

            made.name = "SSMP Aura";
            var systems = made.GetComponentsInChildren<ParticleSystem>(true);
            foreach (var system in systems) Adjust(system, tint);
            made.SetActive(true);
            foreach (var system in systems) system.Play();
            Log(candidate, full, made, systems);
            return made;
        } catch (Exception e) {
            Logger.Warn($"Could not make the aura {candidate.Name}: {e.Message}");
            return null;
        }
    }

    private void Log(Candidate candidate, bool full, GameObject? made, ParticleSystem[] systems) =>
        TestEventLog.Log(
            "run_aura_candidate", ("number", _chosen + 1), ("name", candidate.Name), ("from", candidate.From),
            ("scale", candidate.Scale), ("full", full), ("found", made != null),
            ("systems", systems.Select(s => {
                var renderer = s.GetComponent<ParticleSystemRenderer>();
                var material = renderer == null ? null : renderer.sharedMaterial;
                return $"{s.name}:{(material == null ? "" : material.mainTexture?.name)}";
            }).ToList())
        );

    /// <summary>The particle systems of an object of the game, with nothing else of it.</summary>
    private static GameObject Copy(GameObject source) {
        var holder = new GameObject("SSMP Aura Holder");
        holder.SetActive(false);
        try {
            var made = Object.Instantiate(source, holder.transform);
            for (var pass = 0; pass < 5; pass++) {
                var others = made.GetComponentsInChildren<Component>(true)
                                 .Where(c => c != null && c is not (Transform or ParticleSystem or ParticleSystemRenderer))
                                 .Reverse()
                                 .ToList();
                if (others.Count == 0) break;

                foreach (var other in others) {
                    if (other != null) Object.DestroyImmediate(other);
                }
            }

            foreach (var part in made.GetComponentsInChildren<Transform>(true)) part.gameObject.SetActive(true);
            made.SetActive(false);
            made.transform.SetParent(null, false);
            made.transform.rotation = source.transform.rotation;
            return made;
        } finally {
            Object.Destroy(holder);
        }
    }

    /// <summary>Running for ever, in the colour asked for.</summary>
    private static void Adjust(ParticleSystem system, Color tint) {
        var main = system.main;
        main.loop = true;
        main.playOnAwake = true;
        main.startDelay = 0f;
        main.stopAction = ParticleSystemStopAction.None;
        main.startColor = tint;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;

        var emission = system.emission;
        emission.enabled = true;
        // Systems that only burst once would show nothing after that
        if (emission.rateOverTime.constantMax <= 0f) emission.rateOverTime = 18f;

        // Additive materials cannot show black
        var renderer = system.GetComponent<ParticleSystemRenderer>();
        var shader = Shader.Find("Sprites/Default");
        if (renderer == null || shader == null || renderer.sharedMaterial == null) return;

        renderer.material = new Material(shader) { mainTexture = renderer.sharedMaterial.mainTexture };
    }

    private static GameObject Smoke(HeroController hero) {
        var made = new GameObject("SSMP Aura");
        made.SetActive(false);
        made.layer = hero.gameObject.layer == 2 ? 0 : hero.gameObject.layer;
        var system = made.AddComponent<ParticleSystem>();
        var main = system.main;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.6f, 1.1f);
        main.startSpeed = 0f;
        main.startSize = new ParticleSystem.MinMaxCurve(0.25f, 0.65f);
        main.maxParticles = 120;

        var emission = system.emission;
        emission.rateOverTime = 45f;
        var shape = system.shape;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.7f;

        var velocity = system.velocityOverLifetime;
        velocity.enabled = true;
        velocity.space = ParticleSystemSimulationSpace.World;
        velocity.x = new ParticleSystem.MinMaxCurve(-0.2f, 0.2f);
        velocity.y = new ParticleSystem.MinMaxCurve(0.6f, 1.4f);
        velocity.z = new ParticleSystem.MinMaxCurve(0f, 0f);

        var fade = system.colorOverLifetime;
        fade.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(
            [new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f)],
            [new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(0f, 1f)]
        );
        fade.color = gradient;

        var renderer = made.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = new Material(Shader.Find("Sprites/Default")) { mainTexture = Dot() };
        var heroRenderer = hero.GetComponent<MeshRenderer>();
        renderer.sortingLayerID = heroRenderer.sortingLayerID;
        renderer.sortingOrder = heroRenderer.sortingOrder - 1;
        return made;
    }

    private static Texture2D Dot() {
        if (_dot != null) return _dot;

        const int size = 32;
        _dot = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var pixels = new Color[size * size];
        for (var y = 0; y < size; y++) {
            for (var x = 0; x < size; x++) {
                var far = new Vector2(x - (size - 1) / 2f, y - (size - 1) / 2f).magnitude / (size / 2f);
                pixels[y * size + x] = new Color(1f, 1f, 1f, Mathf.Clamp01((1f - far) * 1.6f));
            }
        }

        _dot.SetPixels(pixels);
        _dot.Apply();
        return _dot;
    }
}
