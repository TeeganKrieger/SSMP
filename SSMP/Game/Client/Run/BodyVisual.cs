// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Util;
using TMProOld;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The dead Hornet of a player, lying where their character lies: her own picture, a little duller than alive, with the
/// player's name. Only a picture: nothing of it blocks, is hit or draws enemies.
/// </summary>
internal class BodyVisual : MonoBehaviour {
    /// <summary>The pose of the dead, from the hero's own clips.</summary>
    private const string Clip = "Prostrate";

    private static readonly Color Dull = new(0.66f, 0.68f, 0.76f, 1f);

    /// <summary>Behind the living.</summary>
    private const float Behind = 0.003f;

    private const float DissolveSeconds = 1.2f, Rise = 0.8f;

    private tk2dSprite _sprite = null!;
    private TextMeshPro? _name;
    private MeshRenderer? _light;
    private float _gone = -1f, _rise;

    /// <summary>Where the character lies, as a position of the hero.</summary>
    public Vector3 Spot { get; private set; }

    /// <summary>The middle of what is drawn.</summary>
    public Vector3 Middle => _sprite != null ? _sprite.GetComponent<MeshRenderer>().bounds.center : Spot;

    public bool Dissolving => _gone >= 0f;

    /// <param name="crest">The config of the player's crest, empty if not known.</param>
    public static BodyVisual? Create(string name, string crest, Vector2 at) {
        try {
            var hero = HeroController.SilentInstance;
            if (hero == null) return null;

            var own = hero.GetComponent<tk2dSpriteAnimator>();
            tk2dSpriteAnimationClip? clip = null;
            foreach (var group in hero.configs) {
                var config = group?.Config;
                if (config != null && crest.Length > 0 && config.name == crest && config.heroAnimOverrideLib != null) {
                    clip = config.heroAnimOverrideLib.GetClipByName(Clip);
                }
            }

            clip ??= own.Library.GetClipByName(Clip);
            if (clip?.frames is not { Length: > 0 }) return null;

            var made = new GameObject("SSMP Body");
            var position = new Vector3(at.x, at.y, hero.transform.position.z + Behind);
            made.transform.position = position;
            made.transform.localScale = new Vector3(
                Mathf.Abs(hero.transform.lossyScale.x), hero.transform.lossyScale.y, 1f
            );
            var body = made.AddComponent<BodyVisual>();
            body.Spot = new Vector3(at.x, at.y, hero.transform.position.z);
            var frame = clip.frames[clip.frames.Length - 1];
            body._sprite = tk2dSprite.AddComponent(made, frame.spriteCollection, frame.spriteId);
            body._sprite.color = Dull;
            var look = made.GetComponent<MeshRenderer>();
            var heroLook = hero.GetComponent<MeshRenderer>();
            look.sortingLayerID = heroLook.sortingLayerID;
            look.sortingOrder = heroLook.sortingOrder;
            if (name.Length > 0) body.Label(name);
            return body;
        } catch (Exception e) {
            Logger.Warn($"Could not show a body: {e.Message}");
            return null;
        }
    }

    private void Label(string name) {
        var holder = new GameObject("Name");
        holder.transform.SetParent(transform, false);
        holder.transform.position = transform.position + new Vector3(0f, 0.15f, -0.01f);
        holder.transform.localScale = new Vector3(0.25f, 0.25f, 1f);
        _name = holder.AddComponent<TextMeshPro>();
        _name.text = name;
        _name.alignment = TextAlignmentOptions.Center;
        _name.font = Ui.Resources.FontManager.InGameNameFont;
        _name.fontSize = 22;
        _name.outlineWidth = 0.2f;
        _name.outlineColor = Color.black;
        _name.color = new Color(1f, 1f, 1f, 0.8f);
    }

    public void SetName(string name) {
        if (_name != null) _name.text = name;
        else if (name.Length > 0) Label(name);
    }

    /// <summary>The name is shown only if nothing is against it.</summary>
    public void ShowName(bool free, bool unlit) {
        if (_name != null) _name.gameObject.SetActive(free && unlit);
    }

    /// <summary>Go: she turns to light, rises if asked to, and is gone.</summary>
    public void Dissolve(bool rise) {
        if (Dissolving) return;

        _gone = 0f;
        _rise = rise ? Rise : 0f;
        var shader = Shader.Find("GUI/Text Shader");
        if (shader == null) return;

        // The same picture once more, all white
        var made = new GameObject("Light");
        made.transform.SetParent(transform, false);
        made.transform.localPosition = new Vector3(0f, 0f, -0.0005f);
        made.AddComponent<MeshFilter>().sharedMesh = GetComponent<MeshFilter>().sharedMesh;
        _light = made.AddComponent<MeshRenderer>();
        var look = GetComponent<MeshRenderer>();
        _light.sortingLayerID = look.sortingLayerID;
        _light.sortingOrder = look.sortingOrder;
        var definition = _sprite.CurrentSprite;
        _light.material = new Material(shader) {
            mainTexture = (definition.materialInst != null ? definition.materialInst : definition.material).mainTexture,
            color = new Color(1f, 1f, 1f, 0f)
        };
    }

    private void Update() {
        if (!Dissolving) return;

        _gone += Time.deltaTime;
        var part = _gone / DissolveSeconds;
        if (part >= 1f) {
            Destroy(gameObject);
            return;
        }

        transform.position += new Vector3(0f, _rise * Time.deltaTime / DissolveSeconds, 0f);
        var colour = Dull;
        colour.a = 1f - part;
        _sprite.color = colour;
        if (_light != null) _light.material.color = new Color(1f, 1f, 1f, Mathf.Sin(part * Mathf.PI));
        if (_name != null) _name.alpha = 0.8f * (1f - part);
    }

    private void OnDestroy() {
        if (_light != null) Object.Destroy(_light.material);
    }
}
