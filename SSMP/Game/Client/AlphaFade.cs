// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// Scales the alpha of the sprites and particles below objects, and gives each its own alpha back. An alpha that differs
/// from the one written last was set by the game and counts as its own.
/// </summary>
internal class AlphaFade {
    /// <summary>The alpha each touched sprite has by itself, and the one that was last written to it.</summary>
    private readonly Dictionary<Component, (float Own, float Written)> _sprites = new();

    /// <summary>
    /// The start colour each touched particle system has by itself, and the sum of the alphas last written to it.
    /// </summary>
    private readonly Dictionary<ParticleSystem, (ParticleSystem.MinMaxGradient Own, float Written)> _particles = new();

    private readonly List<tk2dBaseSprite> _foundSprites = [];
    private readonly List<SpriteRenderer> _foundPictures = [];
    private readonly List<ParticleSystem> _foundParticles = [];

    public int Count => _sprites.Count + _particles.Count;

    /// <summary>Call after animations and effects have set their colours.</summary>
    public void Apply(GameObject root, float factor) {
        root.GetComponentsInChildren(false, _foundSprites);
        foreach (var sprite in _foundSprites) {
            var color = sprite.color;
            if (Scale(sprite, ref color.a, factor)) sprite.color = color;
        }

        root.GetComponentsInChildren(false, _foundPictures);
        foreach (var picture in _foundPictures) {
            var color = picture.color;
            if (Scale(picture, ref color.a, factor)) picture.color = color;
        }

        // Only what is emitted from now on: what is in the air already keeps its colour
        root.GetComponentsInChildren(false, _foundParticles);
        foreach (var particles in _foundParticles) {
            Scale(particles, factor);
        }
    }

    private bool Scale(Component sprite, ref float alpha, float factor) {
        var known = _sprites.TryGetValue(sprite, out var state);
        // Colours of tk2d sprites may be kept with 8 bits
        var own = known && Mathf.Abs(alpha - state.Written) < 0.005f ? state.Own : alpha;
        if (!known && factor >= 1f) return false;

        var wanted = own * Mathf.Min(factor, 1f);
        _sprites[sprite] = (own, wanted);
        if (Mathf.Approximately(alpha, wanted)) return false;

        alpha = wanted;
        return true;
    }

    private void Scale(ParticleSystem particles, float factor) {
        var known = _particles.TryGetValue(particles, out var state);
        if (!known && factor >= 1f) return;

        var main = particles.main;
        var now = main.startColor;
        var sum = AlphaSum(now);
        var own = known && Mathf.Abs(sum - state.Written) < 0.01f ? state.Own : now;
        var wanted = Scaled(own, Mathf.Min(factor, 1f));
        var written = AlphaSum(wanted);
        _particles[particles] = (own, written);
        if (Mathf.Abs(sum - written) >= 0.01f) main.startColor = wanted;
    }

    /// <summary>Give every touched sprite and particle system its own alpha again, also inactive ones.</summary>
    public void Restore() {
        foreach (var pair in _sprites) {
            var (own, written) = pair.Value;
            switch (pair.Key) {
                case tk2dBaseSprite sprite when sprite != null && Mathf.Abs(sprite.color.a - written) < 0.005f:
                    sprite.color = new Color(sprite.color.r, sprite.color.g, sprite.color.b, own);
                    break;
                case SpriteRenderer picture when picture != null && Mathf.Abs(picture.color.a - written) < 0.005f:
                    picture.color = new Color(picture.color.r, picture.color.g, picture.color.b, own);
                    break;
            }
        }

        foreach (var pair in _particles) {
            if (pair.Key == null) continue;

            var main = pair.Key.main;
            if (Mathf.Abs(AlphaSum(main.startColor) - pair.Value.Written) < 0.01f) main.startColor = pair.Value.Own;
        }

        _sprites.Clear();
        _particles.Clear();
    }

    private static float AlphaSum(ParticleSystem.MinMaxGradient color) => color.mode switch {
        ParticleSystemGradientMode.Color => color.color.a,
        ParticleSystemGradientMode.TwoColors => color.colorMin.a + color.colorMax.a,
        ParticleSystemGradientMode.TwoGradients => AlphaSum(color.gradientMin) + AlphaSum(color.gradientMax),
        _ => AlphaSum(color.gradient)
    };

    private static float AlphaSum(Gradient? gradient) {
        var sum = 0f;
        if (gradient == null) return sum;

        foreach (var key in gradient.alphaKeys) sum += key.alpha;
        return sum;
    }

    /// <summary>A copy of the colour with scaled alpha: gradients are shared with the prefab.</summary>
    private static ParticleSystem.MinMaxGradient Scaled(ParticleSystem.MinMaxGradient color, float factor) {
        switch (color.mode) {
            case ParticleSystemGradientMode.Color:
                return new ParticleSystem.MinMaxGradient(Fainter(color.color));
            case ParticleSystemGradientMode.TwoColors:
                return new ParticleSystem.MinMaxGradient(Fainter(color.colorMin), Fainter(color.colorMax));
            case ParticleSystemGradientMode.TwoGradients:
                return new ParticleSystem.MinMaxGradient(Copy(color.gradientMin), Copy(color.gradientMax));
            default:
                var scaled = new ParticleSystem.MinMaxGradient(Copy(color.gradient));
                scaled.mode = color.mode;
                return scaled;
        }

        Color Fainter(Color value) => new(value.r, value.g, value.b, value.a * factor);

        Gradient Copy(Gradient gradient) {
            var alphas = gradient.alphaKeys;
            for (var i = 0; i < alphas.Length; i++) alphas[i].alpha *= factor;

            var copy = new Gradient { mode = gradient.mode };
            copy.SetKeys(gradient.colorKeys, alphas);
            return copy;
        }
    }
}
