// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The light of binding a body, after the game's binding of the dead for a crest: beams through her at each stroke of
/// the needle, a column over the body that stays, loops of silk that close in on her and the burst at the end of a
/// bind. All of it is drawn here (the game's own objects for it are part of the rooms that have such a body). It stays
/// for as long as she is drawn hanging (<see cref="Feed"/>) and then fades and is gone.
/// </summary>
internal class BindLight : MonoBehaviour {
    /// <summary>How long after the last frame of her it begins to fade.</summary>
    private const float HungrySeconds = 0.3f;

    private const float FadeSeconds = 0.4f;

    /// <summary>How long the loops take to close in, in step with a bind.</summary>
    public const float LoopSeconds = 1.2f;

    private const int LoopPoints = 40;

    private static readonly Dictionary<GameObject, BindLight> Lights = new();
    private static Sprite? _glow;
    private static Material? _soft, _adding;

    /// <summary>A transient part: drawn by its age until its life is over.</summary>
    private class Part {
        public GameObject Object = null!;
        public float Born, Life;
        public Action<float, float> Draw = (_, _) => { };
    }

    private readonly List<Part> _parts = [];
    private GameObject _who = null!;
    private LineRenderer _column = null!, _core = null!;
    private SpriteRenderer _aura = null!;
    private int _layer, _order;
    private float _fed, _alpha = 1f, _thick;
    private bool _great;
    private AudioSource? _voice;
    private float _mistAt;

    /// <summary>The light around somebody, made if there is none.</summary>
    /// <param name="made">Whether it was made now: the needle has just gone in.</param>
    public static BindLight For(GameObject who, out bool made) {
        made = false;
        if (Lights.TryGetValue(who, out var light) && light != null) {
            light._fed = Time.time;
            return light;
        }

        made = true;
        light = new GameObject("SSMP Bind Light").AddComponent<BindLight>();
        light.Build(who);
        Lights[who] = light;
        return light;
    }

    /// <summary>Whether somebody is being bound at a place.</summary>
    public static bool Near(Vector3 place) {
        foreach (var light in Lights.Values) {
            if (light != null && Vector2.Distance(light.transform.position, place) < 2f) return true;
        }

        return false;
    }

    /// <summary>She is still hanging.</summary>
    public static void Feed(GameObject who) {
        if (Lights.TryGetValue(who, out var light) && light != null) light._fed = Time.time;
    }

    private void Build(GameObject who) {
        _who = who;
        _fed = Time.time;
        var look = who.GetComponent<MeshRenderer>();
        _layer = look != null ? look.sortingLayerID : 0;
        _order = look != null ? look.sortingOrder : 0;
        transform.position = who.transform.position;

        _column = Line("Column", transform, 2);
        _core = Line("Core", transform, 2);
        // Thinning upwards
        _column.widthCurve = _core.widthCurve =
            new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.6f, 0.8f), new Keyframe(1f, 0f));
        _aura = Glow("Aura", new Vector3(0f, 0.2f, 0.003f));
        Stand();
    }

    /// <summary>A stroke: the beams through her from top to bottom, splinters and a glow.</summary>
    public void Strike(int strength) {
        for (var i = 0; i < 2; i++) {
            var lean = (i == 0 ? 0.35f : -0.25f) * UnityEngine.Random.Range(0.6f, 1.4f);
            var width = i == 0 ? 0.55f + 0.1f * strength : 0.3f;
            var beam = Line("Beam", transform, 3);
            beam.SetPosition(0, new Vector3(lean, 11f, -0.004f));
            beam.SetPosition(1, new Vector3(0f, 0f, -0.004f));
            beam.SetPosition(2, new Vector3(-lean, -11f, -0.004f));
            Add(beam.gameObject, 0.55f, (age, fade) => {
                beam.widthMultiplier = width * (1f - 0.7f * age);
                Colour(beam, fade * (1f - age * age));
            });
        }

        Splinters(12 + 4 * strength, 13f, 0.45f);
        Flare(4f + 1.5f * strength, 0.6f);
    }

    /// <summary>Loops of silk that start wide around her and close in.</summary>
    public void Loops(int strength, bool drawn) {
        // The last one: the column goes up thick and stays
        if (strength >= BindShow.Binds) _great = true;
        if (!drawn) return;

        var count = 1 + Mathf.Clamp(strength, 1, 3);
        for (var i = 0; i < count; i++) {
            var loop = Line("Loop", transform, LoopPoints);
            loop.widthCurve = new AnimationCurve(
                new Keyframe(0f, 0f), new Keyframe(0.3f, 0.7f), new Keyframe(0.85f, 1f), new Keyframe(1f, 0.1f)
            );
            var radius = UnityEngine.Random.Range(5.5f, 7.5f);
            var flat = UnityEngine.Random.Range(0.14f, 0.24f);
            var tilt = UnityEngine.Random.Range(-14f, 14f) * Mathf.Deg2Rad;
            var height = (i - (count - 1) * 0.5f) * 0.9f;
            var start = i * 6.283f / count;
            var turn = (i % 2 == 0 ? 1f : -1f) * UnityEngine.Random.Range(3.5f, 5.5f);
            Add(loop.gameObject, LoopSeconds, (age, fade) => {
                var close = age * age * age;
                var wide = Mathf.Lerp(radius, 0.9f, close);
                var head = start + turn * age * (1f + age) * LoopSeconds * 0.7f;
                for (var p = 0; p < LoopPoints; p++) {
                    var angle = head - Mathf.Sign(turn) * 5.2f * (1f - p / (LoopPoints - 1f));
                    var x = Mathf.Cos(angle) * wide;
                    var y = Mathf.Sin(angle) * wide * flat;
                    loop.SetPosition(p, new Vector3(
                        x * Mathf.Cos(tilt) - y * Mathf.Sin(tilt),
                        x * Mathf.Sin(tilt) + y * Mathf.Cos(tilt) + height * (1f - close),
                        -0.003f
                    ));
                }

                loop.widthMultiplier = 0.16f + 0.02f * strength;
                Colour(loop, fade * Mathf.Clamp01(age * 8f));
            });
        }
    }

    /// <summary>The end of a bind.</summary>
    public void Burst(int strength) {
        // Also for who came in only now
        if (strength >= BindShow.Binds) _great = true;
        Splinters(10 + 8 * strength, 16f + 2f * strength, 0.5f);
        // A hard core and a wide light over what is around, both growing from bind to bind
        Flare(4f + 2f * strength, 0.6f, 1f);
        Flare(14f + 8f * strength, 0.9f, 0.35f + 0.15f * strength);
    }

    /// <summary>Her voice over the dead while she hangs, the game's loop; it ends with the light.</summary>
    public void Voice(bool on) {
        if (!on) {
            if (_voice != null) _voice.Stop();
            return;
        }

        var clip = ChapelArt.Sound(ChapelArt.Loop);
        if (clip == null) return;

        if (_voice == null) {
            _voice = gameObject.AddComponent<AudioSource>();
            var hero = HeroController.SilentInstance;
            var charge = hero == null || hero.audioCtrl == null ? null : hero.audioCtrl.nailArtCharge;
            if (charge != null) _voice.outputAudioMixerGroup = charge.outputAudioMixerGroup;
            _voice.loop = true;
            _voice.spatialBlend = 0f;
            _voice.clip = clip;
            _voice.volume = Loudness();
        }

        if (!_voice.isPlaying) _voice.Play();
    }

    /// <summary>Less the farther somebody else is, and going with the light.</summary>
    private float Loudness() {
        var hero = HeroController.SilentInstance;
        if (hero == null || _who == hero.gameObject) return _alpha;

        return _alpha * Mathf.Clamp01(1f - Vector2.Distance(hero.transform.position, transform.position) / 30f);
    }

    private void Splinters(int count, float speed, float life) {
        for (var i = 0; i < count; i++) {
            var line = Line("Splinter", transform, 2);
            var angle = (i + UnityEngine.Random.value) * 6.283f / count;
            var way = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
            var reach = speed * UnityEngine.Random.Range(0.55f, 1.2f) * life;
            var length = UnityEngine.Random.Range(0.6f, 1.8f);
            line.widthCurve = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.6f, 1f), new Keyframe(1f, 0f));
            line.widthMultiplier = UnityEngine.Random.Range(0.1f, 0.18f);
            Add(line.gameObject, life, (age, fade) => {
                var out_ = 0.5f + reach * (1f - (1f - age) * (1f - age));
                var at = way * out_ + Vector3.back * 0.003f;
                line.SetPosition(0, at);
                line.SetPosition(1, at + way * length * (1f - age * 0.6f));
                Colour(line, fade * (1f - age * age));
            });
        }
    }

    private void Flare(float size, float life, float strength = 1f) {
        var flare = Glow("Flare", new Vector3(0f, 0.2f, -0.002f));
        // Light that is added lights what lies behind it
        if (_adding == null && Shader.Find("Legacy Shaders/Particles/Additive (Soft)") is { } shader) {
            _adding = new Material(shader);
        }

        if (_adding != null) flare.sharedMaterial = _adding;
        Add(flare.gameObject, life, (age, fade) => {
            flare.transform.localScale = Vector3.one * size * (0.5f + 0.5f * Mathf.Sqrt(age));
            flare.color = new Color(1f, 1f, 1f, strength * fade * (1f - age) * (1f - age));
        });
    }

    private void Add(GameObject made, float life, Action<float, float> draw) {
        _parts.Add(new Part { Object = made, Born = Time.time, Life = life, Draw = draw });
        draw(0f, _alpha);
    }

    /// <summary>The column over the body and the glow around her.</summary>
    private void Stand() {
        var flicker = Mathf.PerlinNoise(Time.time * 7f, 0.3f);
        var width = Mathf.Lerp(0.8f, 2.2f, _thick) * (0.85f + 0.3f * flicker);
        var height = Mathf.Lerp(3.8f, 16f, _thick);
        foreach (var (line, part, strength) in new[] { (_column, 1f, 0.35f), (_core, 0.35f, 0.55f) }) {
            line.SetPosition(0, new Vector3(0f, -0.6f, 0.002f));
            line.SetPosition(1, new Vector3(0f, height, 0.002f));
            line.widthMultiplier = width * part;
            Colour(line, _alpha * Mathf.Lerp(strength, 1f, _thick));
        }

        _aura.transform.localScale = Vector3.one * Mathf.Lerp(3.5f, 5.5f, _thick) * (0.95f + 0.1f * flicker);
        _aura.color = new Color(1f, 1f, 1f, _alpha * Mathf.Lerp(0.3f, 0.6f, _thick));
    }

    private void LateUpdate() {
        var hungry = _who == null || !_who.activeInHierarchy || Time.time - _fed > HungrySeconds;
        _alpha = Mathf.MoveTowards(_alpha, hungry ? 0f : 1f, Time.deltaTime / FadeSeconds);
        if (hungry && _alpha <= 0f) {
            Destroy(gameObject);
            return;
        }

        if (_who != null) transform.position = _who.transform.position;
        _thick = Mathf.MoveTowards(_thick, _great ? 1f : 0f, Time.deltaTime / 0.5f);
        for (var i = _parts.Count - 1; i >= 0; i--) {
            var part = _parts[i];
            var age = (Time.time - part.Born) / part.Life;
            if (age < 1f) {
                part.Draw(age, _alpha);
                continue;
            }

            Destroy(part.Object);
            _parts.RemoveAt(i);
        }

        Stand();
        if (_great && !hungry) Mist();
        if (_voice != null) _voice.volume = Loudness();
    }

    /// <summary>Wisps of silk that drift up around the great column.</summary>
    private void Mist() {
        if (Time.time < _mistAt || ChapelArt.Mist() is not { } wisp) return;

        _mistAt = Time.time + 0.12f;
        var made = new GameObject("Mist").AddComponent<SpriteRenderer>();
        made.transform.SetParent(transform, false);
        made.sprite = wisp;
        made.sortingLayerID = _layer;
        made.sortingOrder = _order;
        var from = new Vector3(UnityEngine.Random.Range(-1.3f, 1.3f), UnityEngine.Random.Range(-0.5f, 6f), -0.001f);
        var size = UnityEngine.Random.Range(1.6f, 3f);
        var turn = UnityEngine.Random.Range(0f, 360f);
        Add(made.gameObject, 1.1f, (age, fade) => {
            made.transform.localPosition = from + Vector3.up * age * 1.8f;
            made.transform.localScale = Vector3.one * size * (0.7f + 0.5f * age);
            made.transform.localRotation = Quaternion.Euler(0f, 0f, turn + 30f * age);
            made.color = new Color(1f, 1f, 1f, 0.5f * fade * Mathf.Sin(age * Mathf.PI));
        });
    }

    private void OnDestroy() {
        if (_who is not null && Lights.TryGetValue(_who, out var light) && ReferenceEquals(light, this)) {
            Lights.Remove(_who);
        }
    }

    private static void Colour(LineRenderer line, float alpha) =>
        line.startColor = line.endColor = new Color(1f, 1f, 1f, alpha);

    /// <summary>A white line with soft sides.</summary>
    private LineRenderer Line(string name, Transform parent, int points) {
        if (_soft == null) {
            const int across = 32;
            var texture = new Texture2D(1, across, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (var y = 0; y < across; y++) {
                var away = Mathf.Abs((y + 0.5f) / across * 2f - 1f);
                texture.SetPixel(0, y, new Color(1f, 1f, 1f, Mathf.Clamp01((1f - away) * 1.8f)));
            }

            texture.Apply();
            _soft = new Material(Shader.Find("Sprites/Default")) { mainTexture = texture };
        }

        var line = new GameObject(name).AddComponent<LineRenderer>();
        line.transform.SetParent(parent, false);
        line.sharedMaterial = _soft;
        line.useWorldSpace = false;
        line.positionCount = points;
        line.sortingLayerID = _layer;
        line.sortingOrder = _order;
        return line;
    }

    private SpriteRenderer Glow(string name, Vector3 at) {
        if (_glow == null) {
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (var x = 0; x < size; x++) {
                for (var y = 0; y < size; y++) {
                    var away = new Vector2(x - size / 2f, y - size / 2f).magnitude / (size / 2f);
                    var strength = Mathf.Clamp01(1f - away);
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, strength * strength));
                }
            }

            texture.Apply();
            _glow = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), size);
        }

        var made = new GameObject(name).AddComponent<SpriteRenderer>();
        made.transform.SetParent(transform, false);
        made.transform.localPosition = at;
        made.sprite = _glow;
        made.sortingLayerID = _layer;
        made.sortingOrder = _order;
        return made;
    }
}
