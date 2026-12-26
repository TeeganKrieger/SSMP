// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// Draws the game's cursed vines black or white, as <see cref="LooksSettings.InfestColour"/> says. A multiplied colour
/// cannot make anything white, so the material is swapped for one with the shader of the hero, which can mix a colour
/// into the picture: enough of it for the tint, and the rest of the picture stays as light and shade. Runs after the
/// game's animators, which set the material back with each new frame.
/// </summary>
[DefaultExecutionOrder(32000)]
internal class InfestTint : MonoBehaviour {
    private const string AmountName = "_FlashAmount", ColourName = "_FlashColor";

    private static readonly Dictionary<(Material, bool), Material> Made = new();
    private static readonly List<Renderer> Found = [];
    private static MaterialPropertyBlock? _block;

    private readonly Dictionary<Renderer, (Material Own, Material Ours)> _swapped = new();
    private readonly Dictionary<ParticleSystem, ParticleSystem.MinMaxGradient> _particles = new();

    /// <summary>Whether what is drawn here is an infestation, and no real curse of the game.</summary>
    public bool On;

    public static void Set(GameObject? target, bool on) {
        if (target == null) return;

        var tint = target.GetComponent<InfestTint>();
        if (tint == null) {
            if (!on) return;

            tint = target.AddComponent<InfestTint>();
        }

        // Applied by its own late update: a part that is not shown is left as the game made it, also for copies of it
        tint.On = on;
    }

    private void LateUpdate() => Apply();

    private void OnDisable() => Restore();

    private void Apply() {
        var colour = On ? LooksSettings.Current.InfestColour : null;
        if (colour is not ("black" or "white")) {
            Restore();
            return;
        }

        var white = colour == "white";
        GetComponentsInChildren(true, Found);
        foreach (var part in Found) {
            if (part is ParticleSystemRenderer) {
                var particles = part.GetComponent<ParticleSystem>();
                if (particles == null) continue;

                var main = particles.main;
                if (!_particles.ContainsKey(particles)) _particles[particles] = main.startColor;
                main.startColor = white ? Color.white : new Color(0.04f, 0.03f, 0.07f);
                continue;
            }

            var current = part.sharedMaterial;
            if (current == null) continue;

            var swapped = _swapped.TryGetValue(part, out var pair);
            // Ours already, unless the colour was changed
            var own = swapped && current == pair.Ours ? pair.Own : current;
            var ours = Tinted(own, white);
            if (current != ours) part.sharedMaterial = ours;
            _swapped[part] = (own, ours);
            if (ours.HasProperty(AmountName)) Override(part, ours.GetFloat(AmountName), ours.GetColor(ColourName));
        }
    }

    private void Restore() {
        foreach (var entry in _swapped) {
            if (entry.Key != null && entry.Key.sharedMaterial == entry.Value.Ours) {
                entry.Key.sharedMaterial = entry.Value.Own;
                if (entry.Value.Ours.HasProperty(AmountName)) Override(entry.Key, 0f, Color.clear);
            }
        }

        foreach (var entry in _particles) {
            if (entry.Key == null) continue;

            var main = entry.Key.main;
            main.startColor = entry.Value;
        }

        _swapped.Clear();
        _particles.Clear();
    }

    /// <summary>
    /// The mix is also set on the renderer itself. The game's sprite flash writes an amount of none there, among others
    /// when the object is hidden, and that wins over the material: without this only the first Bind is tinted.
    /// </summary>
    private static void Override(Renderer part, float amount, Color colour) {
        _block ??= new MaterialPropertyBlock();
        part.GetPropertyBlock(_block);
        _block.SetFloat(AmountName, amount);
        _block.SetColor(ColourName, colour);
        part.SetPropertyBlock(_block);
    }

    private static void Mix(Material made) {
        if (made.HasProperty(AmountName)) made.SetFloat(AmountName, Mathf.Clamp01(LooksSettings.Current.InfestAmount));
    }

    private static Material Tinted(Material own, bool white) {
        if (Made.TryGetValue((own, white), out var made) && made != null) {
            Mix(made);
            return made;
        }

        var hero = HeroController.SilentInstance;
        var renderer = hero == null ? null : hero.GetComponent<MeshRenderer>();
        var shader = renderer == null || renderer.sharedMaterial == null ? null : renderer.sharedMaterial.shader;
        made = new Material(own);
        if (shader != null) made.shader = shader;
        if (made.HasProperty(AmountName) && made.HasProperty(ColourName)) {
            made.SetColor(ColourName, white ? new Color(0.95f, 0.96f, 1f) : new Color(0.03f, 0.02f, 0.05f));
            Mix(made);
        } else {
            // Without such a shader only darkening is possible
            made.shader = own.shader;
            if (!white && made.HasProperty("_Color")) made.color = new Color(0.16f, 0.14f, 0.2f, made.color.a);
        }

        TestEventLog.Log(
            "run_infest_material", ("of", own.name), ("shader", own.shader.name), ("used", made.shader.name),
            ("flash", made.HasProperty(AmountName))
        );
        Made[(own, white)] = made;
        return made;
    }
}
