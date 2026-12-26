// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// Draws the game's cursed vines from their recoloured pictures (<see cref="InfestMetal"/>), as
/// <see cref="LooksSettings.InfestColour"/> says. Runs after the game's animators, which set the own picture back with
/// each new frame.
/// </summary>
[DefaultExecutionOrder(32000)]
internal class InfestTint : MonoBehaviour {
    private static readonly int MainTexture = Shader.PropertyToID("_MainTex");
    private static readonly List<Renderer> Found = [];
    private static MaterialPropertyBlock? _block;

    /// <summary>The tk2d sprites drawn from a recoloured picture now, and as what.</summary>
    private readonly Dictionary<tk2dBaseSprite, tk2dSpriteDefinition> _metal = new();

    private readonly Dictionary<SpriteRenderer, (Sprite Own, Sprite Ours)> _sprites = new();
    private readonly Dictionary<ParticleSystem, ParticleSystem.MinMaxGradient> _particles = new();

    /// <summary>Whether what is drawn here is an infestation, and no real curse of the game.</summary>
    public bool On;

    /// <summary>Whether the camera of the room draws this, not that of the display.</summary>
    private bool _world;

    public static void Set(GameObject? target, bool on, bool world = true) {
        if (target == null) return;

        var tint = target.GetComponent<InfestTint>();
        if (tint == null) {
            if (!on) return;

            tint = target.AddComponent<InfestTint>();
        }

        // Applied by its own late update: a part that is not shown is left as the game made it, also for copies of it
        tint.On = on;
        tint._world = world;
    }

    private void LateUpdate() => Apply();

    private void OnDisable() => Restore();

    private void Apply() {
        var tone = On ? LooksSettings.Current.InfestColour : null;
        if (tone == null || !InfestMetal.Has(tone)) {
            Restore();
            return;
        }

        GetComponentsInChildren(true, Found);
        foreach (var part in Found) {
            switch (part) {
                case ParticleSystemRenderer:
                    var particles = part.GetComponent<ParticleSystem>();
                    if (particles == null) break;

                    var main = particles.main;
                    if (!_particles.ContainsKey(particles)) _particles[particles] = main.startColor;
                    main.startColor = (Color) InfestMetal.ParticleColour(tone);
                    break;
                case SpriteRenderer sprite:
                    Draw(sprite);
                    break;
                default:
                    if (part.GetComponent<tk2dBaseSprite>() is { } frame && frame != null) Draw(frame, part);
                    break;
            }
        }
    }

    private void Draw(tk2dBaseSprite sprite, Renderer part) {
        var collection = sprite.Collection;
        var filter = part.GetComponent<MeshFilter>();
        if (collection == null || filter == null || filter.sharedMesh == null) return;

        var definition = collection.inst.spriteDefinitions[sprite.spriteId];
        var mesh = filter.sharedMesh;
        if (!InfestMetal.TryGet(definition, _world, out var texture, out var uvs) || mesh.vertexCount != uvs.Length) {
            // A frame that is not made yet shows as the game has it
            if (_metal.Remove(sprite)) Own(sprite, part);
            return;
        }

        mesh.uv = uvs;
        _block ??= new MaterialPropertyBlock();
        part.GetPropertyBlock(_block);
        _block.SetTexture(MainTexture, texture);
        part.SetPropertyBlock(_block);
        _metal[sprite] = definition;
    }

    private static void Own(tk2dBaseSprite sprite, Renderer part) {
        part.SetPropertyBlock(null);
        var collection = sprite.Collection;
        var filter = part.GetComponent<MeshFilter>();
        if (collection == null || filter == null || filter.sharedMesh == null) return;

        var uvs = collection.inst.spriteDefinitions[sprite.spriteId].uvs;
        if (filter.sharedMesh.vertexCount == uvs.Length) filter.sharedMesh.uv = uvs;
    }

    private void Draw(SpriteRenderer renderer) {
        var current = renderer.sprite;
        // Empty where the picture that was set is gone, made anew for another room
        var own = _sprites.TryGetValue(renderer, out var pair) && (current == pair.Ours || current == null)
            ? pair.Own
            : current;
        if (own == null || InfestMetal.Get(own, _world) is not { } ours) return;

        if (current != ours) renderer.sprite = ours;
        _sprites[renderer] = (own, ours);
    }

    private void Restore() {
        foreach (var sprite in _metal.Keys) {
            if (sprite != null) Own(sprite, sprite.GetComponent<Renderer>());
        }

        foreach (var entry in _sprites) {
            if (entry.Key != null) entry.Key.sprite = entry.Value.Own;
        }

        foreach (var entry in _particles) {
            if (entry.Key == null) continue;

            var main = entry.Key.main;
            main.startColor = entry.Value;
        }

        _metal.Clear();
        _sprites.Clear();
        _particles.Clear();
    }
}
