// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using TMProOld;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>A carried cocoon as an indicator shows it.</summary>
internal record CarriedLook(string Name, float Fill, Color Team);

/// <summary>
/// The ways of showing carried cocoons, chosen in <see cref="LooksSettings"/>. Those of the display are part of the silk
/// spool and so move and hide with it, also while watching; "at the hero" stands in the world above each carrier. All
/// pictures are the game's own or made here.
/// </summary>
internal class CocoonIndicators {
    private const int RingPoints = 24;

    private readonly CocoonIcons _icons = new();
    private readonly List<Material> _materials = [];

    /// <summary>What is drawn now, and for which choice and number of cocoons it was made.</summary>
    private GameObject? _root;

    private readonly List<Action<IReadOnlyList<CarriedLook>>> _draw = [];
    private string _made = "";
    private readonly Dictionary<ushort, GameObject> _above = new();

    private static Sprite? _white;

    /// <param name="shown">The cocoons of whose display this is.</param>
    /// <param name="carriers">Every carrier that is to be seen in the room.</param>
    public void Update(
        IReadOnlyList<CarriedLook> shown, IReadOnlyList<(ushort Player, Transform At, List<CarriedLook> Cocoons)> carriers
    ) {
        try {
            var looks = LooksSettings.Current;
            _icons.Update(looks.Indicator == 1 ? shown.Select(c => c.Fill).ToList() : []);
            Above(looks.Indicator == 5 ? carriers : []);
            Display(looks, shown);
        } catch (Exception e) {
            Logger.Warn($"Could not show the carried cocoons: {e.Message}");
        }
    }

    public void Clear() {
        _icons.Clear();
        ClearDisplay();
        foreach (var one in _above.Values) {
            if (one != null) Object.Destroy(one);
        }

        _above.Clear();
    }

    private void ClearDisplay() {
        if (_root != null) Object.Destroy(_root);
        _root = null;
        _made = "";
        _draw.Clear();
        foreach (var material in _materials) Object.Destroy(material);
        _materials.Clear();
    }

    private void Display(LooksSettings looks, IReadOnlyList<CarriedLook> shown) {
        var cameras = GameCameras.SilentInstance;
        var spool = cameras == null ? null : cameras.silkSpool;
        var wanted = looks.Indicator is 2 or 3 or 4 or 7 && shown.Count > 0 && spool != null;
        if (!wanted) {
            if (_made.Length > 0) ClearDisplay();
            return;
        }

        var key = $"{LooksSettings.Version}:{string.Join(",", shown.Select(c => c.Name))}";
        if (_root == null || key != _made) {
            ClearDisplay();
            _made = key;
            _root = new GameObject("SSMP Cocoon Indicator") { layer = spool!.gameObject.layer };
            _root.transform.SetParent(spool.transform, false);
            var beside = spool.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault();
            var layer = beside == null ? 0 : beside.sortingLayerID;
            var order = (beside == null ? 0 : beside.sortingOrder) + 10;
            var offset = new Vector3(looks.OffsetX, looks.OffsetY, 0f);
            switch (looks.Indicator) {
                case 2:
                    Ring(spool, shown, offset, layer, order);
                    break;
                case 3:
                    Bar(shown, offset, layer, order);
                    break;
                case 4:
                    Hanging(shown, offset, layer, order);
                    break;
                default:
                    Masks(shown, offset, layer, order);
                    break;
            }

            TestEventLog.Log(
                "looks_indicator", ("number", looks.Indicator), ("cocoons", shown.Count),
                ("viewport", cameras!.hudCamera.WorldToViewportPoint(_root.transform.position).ToString())
            );
        }

        foreach (var draw in _draw) draw(shown);
    }

    /// <summary>2: a thin ring around the crest, one segment for each cocoon, filling clockwise from the top.</summary>
    private void Ring(SilkSpool spool, IReadOnlyList<CarriedLook> shown, Vector3 offset, int layer, int order) {
        var looks = LooksSettings.Current;
        var crest = spool.bindOrb != null ? spool.bindOrb.transform.position : spool.transform.position;
        _root!.transform.position = crest;
        _root.transform.localPosition += offset;
        var radius = 0.95f * looks.IndicatorSize;
        var part = 360f / shown.Count;
        var gap = shown.Count > 1 ? 8f : 0f;
        for (var i = 0; i < shown.Count; i++) {
            var index = i;
            var from = i * part + gap / 2f;
            var sweep = part - gap;
            var back = Line(layer, order, 0.05f);
            Arc(back, from, sweep, radius);
            Paint(back, new Color(0.6f, 0.68f, 0.78f, 0.3f));
            var glow = Line(layer, order + 1, 0.2f);
            Arc(glow, from, sweep, radius);
            var fill = Line(layer, order + 2, 0.08f);
            _draw.Add(now => {
                var amount = Mathf.Clamp01(now[index].Fill);
                fill.enabled = amount > 0f;
                Arc(fill, from, sweep * amount, radius);
                Paint(fill, amount >= 1f ? looks.Full : new Color(0.86f, 0.91f, 1f, 1f));
                glow.enabled = amount >= 1f;
                Paint(glow, Glowing(looks));
            });
        }
    }

    /// <summary>3: a slim steel bar under the silk, one part for each cocoon.</summary>
    private void Bar(IReadOnlyList<CarriedLook> shown, Vector3 offset, int layer, int order) {
        var looks = LooksSettings.Current;
        _root!.transform.localPosition = new Vector3(0.3f, -0.55f, 0f) + offset;
        _root.transform.localScale = Vector3.one * looks.IndicatorSize;
        const float width = 2f, height = 0.13f, gap = 0.05f;
        var part = width / shown.Count;
        for (var i = 0; i < shown.Count; i++) {
            var index = i;
            var left = i * part;
            var glow = Block(layer, order, new Color(1f, 1f, 1f, 0f));
            Set(glow, left + gap / 2f - 0.04f, 0f, part - gap + 0.08f, height + 0.12f);
            var rim = Block(layer, order + 1, new Color(0.62f, 0.68f, 0.76f, 0.95f));
            Set(rim, left + gap / 2f, 0f, part - gap, height);
            var back = Block(layer, order + 2, new Color(0.08f, 0.09f, 0.12f, 0.9f));
            Set(back, left + gap / 2f + 0.025f, 0f, part - gap - 0.05f, height - 0.05f);
            var fill = Block(layer, order + 3, Color.white);
            _draw.Add(now => {
                var amount = Mathf.Clamp01(now[index].Fill);
                fill.enabled = amount > 0f;
                Set(fill, left + gap / 2f + 0.025f, 0f, (part - gap - 0.05f) * amount, height - 0.05f);
                fill.color = amount >= 1f ? looks.Full : new Color(0.84f, 0.89f, 0.97f, 1f);
                glow.color = amount >= 1f ? Glowing(looks) : Color.clear;
            });
        }
    }

    /// <summary>4: one bigger cocoon hanging on threads from the silk bar, swaying, with the number if several.</summary>
    private void Hanging(IReadOnlyList<CarriedLook> shown, Vector3 offset, int layer, int order) {
        var looks = LooksSettings.Current;
        _root!.transform.localPosition = new Vector3(1.2f, -0.15f, 0f) + offset;
        _root.transform.localScale = Vector3.one * looks.IndicatorSize;
        foreach (var side in new[] { -0.08f, 0.08f }) {
            var thread = Block(layer, order, new Color(0.8f, 0.85f, 0.93f, 0.7f));
            thread.transform.localPosition = new Vector3(side, -0.22f, 0f);
            thread.transform.localScale = new Vector3(0.02f, 0.46f, 1f);
        }

        var body = Sprite(CocoonIcons.Shape(), layer, order + 2, new Color(0.75f, 0.8f, 0.88f, 0.35f));
        body.transform.localPosition = new Vector3(0f, -1.45f, 0f);
        body.transform.localScale = Vector3.one * 1.6f;
        var glow = Sprite(CocoonIcons.Glow(), layer, order + 1, Color.clear);
        glow.transform.localPosition = new Vector3(0f, -0.95f, 0f);
        glow.transform.localScale = Vector3.one * 1.5f;
        var fill = Sprite(null, layer, order + 3, Color.white);
        fill.transform.localPosition = body.transform.localPosition;
        fill.transform.localScale = body.transform.localScale;
        if (shown.Count > 1) Text(shown.Count.ToString(), new Vector3(0.55f, -1.2f, 0f), layer, order + 4, 4f);
        var rows = -1;
        _draw.Add(now => {
            // The one that is being filled
            var amount = Mathf.Clamp01(now.FirstOrDefault(c => c.Fill < 1f)?.Fill ?? 1f);
            var wanted = Mathf.RoundToInt(amount * 64);
            if (wanted != rows) {
                rows = wanted;
                fill.sprite = rows > 0 ? Lower(CocoonIcons.Shape(), rows / 64f) : null;
            }

            var full = now.Any(c => c.Fill >= 1f);
            fill.color = amount >= 1f ? looks.Full : new Color(0.84f, 0.89f, 0.97f, 1f);
            glow.color = full ? Glowing(looks) : Color.clear;
            _root!.transform.localRotation = Quaternion.Euler(0f, 0f, Mathf.Sin(Time.unscaledTime * 1.4f) * 5f);
        });
    }

    /// <summary>7: the head of whoever is carried with the name below, filling from the bottom.</summary>
    private void Masks(IReadOnlyList<CarriedLook> shown, Vector3 offset, int layer, int order) {
        var looks = LooksSettings.Current;
        _root!.transform.localPosition = new Vector3(0.55f, -0.95f, 0f) + offset;
        _root.transform.localScale = Vector3.one * looks.IndicatorSize;
        var head = Head();
        for (var i = 0; i < shown.Count; i++) {
            var index = i;
            var at = new Vector3(i * 1.1f, 0f, 0f);
            var size = head.bounds.size.y > 0f ? 0.7f / head.bounds.size.y : 1f;
            var back = Sprite(head, layer, order + 1, new Color(0.35f, 0.38f, 0.45f, 0.55f));
            var glow = Sprite(CocoonIcons.Glow(), layer, order, Color.clear);
            glow.transform.localPosition = at;
            back.transform.localPosition = at;
            back.transform.localScale = Vector3.one * size;
            var fill = Sprite(null, layer, order + 2, Color.white);
            fill.transform.localScale = back.transform.localScale;
            Text(shown[i].Name, at + new Vector3(0f, -0.55f, 0f), layer, order + 3, 2.2f);
            var part = -1;
            _draw.Add(now => {
                var amount = Mathf.Clamp01(now[index].Fill);
                var wanted = Mathf.RoundToInt(amount * 40f);
                if (wanted != part) {
                    part = wanted;
                    fill.sprite = part > 0 ? Lower(head, part / 40f) : null;
                    // Standing on the bottom of the whole head
                    fill.transform.localPosition = at + new Vector3(0f, head.bounds.min.y * size, 0f);
                }

                fill.color = amount >= 1f ? looks.Full : now[index].Team;
                glow.color = amount >= 1f ? Glowing(looks) : Color.clear;
            });
        }
    }

    /// <summary>5: small cocoons floating above the head of every carrier.</summary>
    private void Above(IReadOnlyList<(ushort Player, Transform At, List<CarriedLook> Cocoons)> carriers) {
        var looks = LooksSettings.Current;
        foreach (var (player, at, cocoons) in carriers) {
            var name = $"SSMP Above {cocoons.Count}";
            if (!_above.TryGetValue(player, out var one) || one == null || one.name != name) {
                if (one != null) Object.Destroy(one);
                var hero = HeroController.SilentInstance;
                if (hero == null) continue;

                var look = hero.GetComponent<MeshRenderer>();
                _above[player] = one = new GameObject(name);
                for (var i = 0; i < cocoons.Count; i++) {
                    var x = (i - (cocoons.Count - 1) / 2f) * 0.45f;
                    foreach (var part in new[] { "Glow", "Back", "Fill" }) {
                        var made = new GameObject($"{part}{i}");
                        made.transform.SetParent(one.transform, false);
                        made.transform.localPosition = new Vector3(x, part == "Glow" ? 0f : -0.32f, 0f);
                        var renderer = made.AddComponent<SpriteRenderer>();
                        renderer.sortingLayerID = look.sortingLayerID;
                        renderer.sortingOrder = look.sortingOrder + (part == "Glow" ? 1 : part == "Back" ? 2 : 3);
                        if (part == "Glow") renderer.sprite = CocoonIcons.Glow();
                        if (part == "Back") {
                            renderer.sprite = CocoonIcons.Shape();
                            renderer.color = new Color(0.75f, 0.8f, 0.88f, 0.4f);
                        }
                    }
                }
            }

            for (var i = 0; i < cocoons.Count; i++) {
                var amount = Mathf.Clamp01(cocoons[i].Fill);
                var glow = one.transform.Find($"Glow{i}").GetComponent<SpriteRenderer>();
                var fill = one.transform.Find($"Fill{i}").GetComponent<SpriteRenderer>();
                glow.color = amount >= 1f ? Glowing(looks) : Color.clear;
                fill.sprite = amount > 0f ? Lower(CocoonIcons.Shape(), Mathf.RoundToInt(amount * 32f) / 32f) : null;
                fill.color = amount >= 1f ? looks.Full : new Color(0.84f, 0.89f, 0.97f, 1f);
            }

            var float_ = Mathf.Sin(Time.time * 2f) * 0.07f;
            one.transform.position = at.position + new Vector3(looks.OffsetX, 1.55f + float_ + looks.OffsetY, -0.002f);
            one.transform.localScale = Vector3.one * (0.8f * looks.IndicatorSize);
        }

        foreach (var player in _above.Keys.Where(p => carriers.All(c => c.Player != p)).ToList()) {
            if (_above[player] != null) Object.Destroy(_above[player]);
            _above.Remove(player);
        }
    }

    private static Color Glowing(LooksSettings looks) {
        var colour = looks.Full;
        colour.a = 0.55f + 0.3f * Mathf.Sin(Time.unscaledTime * 4f);
        return colour;
    }

    private static readonly Dictionary<(Sprite, int), Sprite> Cuts = new();

    /// <summary>The lower part of a picture, with its pivot at its own bottom.</summary>
    private static Sprite? Lower(Sprite whole, float part) {
        var key = (whole, Mathf.RoundToInt(part * 64f));
        if (Cuts.TryGetValue(key, out var made) && made != null) return made;

        var rect = whole.textureRect;
        rect.height = Mathf.Max(1f, rect.height * part);
        made = UnityEngine.Sprite.Create(whole.texture, rect, new Vector2(0.5f, 0f), whole.pixelsPerUnit);
        Cuts[key] = made;
        return made;
    }

    /// <summary>The game's picture of Hornet's head on the map; a plain mask where it cannot be cut to size.</summary>
    private static Sprite Head() {
        try {
            var gameManager = global::GameManager.instance;
            var compass = gameManager == null || gameManager.gameMap == null ? null : gameManager.gameMap.compassIcon;
            var picture = compass == null ? null : compass.GetComponentInChildren<SpriteRenderer>(true);
            if (picture != null && picture.sprite != null) {
                // Throws for a picture that is packed tightly, which cannot be filled in part
                _ = picture.sprite.textureRect;
                return picture.sprite;
            }
        } catch (Exception e) {
            Logger.Debug($"No picture of the head: {e.Message}");
        }

        return _mask ??= UnityEngine.Sprite.Create(
            CocoonIcons.Draw(56, 64, (x, y) => {
                // A round face with two horns
                var face = 22f - new Vector2(x - 27.5f, (y - 22f) * 1.1f).magnitude;
                var horn = 7f * (1f - Mathf.Clamp01((y - 30f) / 32f)) -
                           Mathf.Abs(Mathf.Abs(x - 27.5f) - (11f + (y - 30f) * 0.25f));
                var eye = new Vector2(Mathf.Abs(x - 27.5f) - 9f, y - 17f).magnitude < 5f;
                return eye ? 0f : Mathf.Max(Mathf.Clamp01(face), y > 30 ? Mathf.Clamp01(horn) : 0f);
            }), new Rect(0, 0, 56, 64), new Vector2(0.5f, 0.5f), 100f
        );
    }

    private static Sprite? _mask;

    private SpriteRenderer Sprite(Sprite? sprite, int layer, int order, Color colour) {
        var part = new GameObject("Part") { layer = _root!.layer };
        part.transform.SetParent(_root.transform, false);
        var renderer = part.AddComponent<SpriteRenderer>();
        renderer.sprite = sprite;
        renderer.color = colour;
        renderer.sortingLayerID = layer;
        renderer.sortingOrder = order;
        return renderer;
    }

    /// <summary>A plain block, one unit in size before it is scaled.</summary>
    private SpriteRenderer Block(int layer, int order, Color colour) {
        _white ??= UnityEngine.Sprite.Create(
            Texture2D.whiteTexture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f
        );
        return Sprite(_white, layer, order, colour);
    }

    private static void Set(SpriteRenderer block, float left, float y, float width, float height) {
        block.transform.localPosition = new Vector3(left + width / 2f, y, 0f);
        block.transform.localScale = new Vector3(width, height, 1f);
    }

    private LineRenderer Line(int layer, int order, float width) {
        var part = new GameObject("Line") { layer = _root!.layer };
        part.transform.SetParent(_root.transform, false);
        var line = part.AddComponent<LineRenderer>();
        var material = new Material(Shader.Find("Sprites/Default"));
        _materials.Add(material);
        line.sharedMaterial = material;
        line.useWorldSpace = false;
        line.widthMultiplier = width * LooksSettings.Current.IndicatorSize;
        line.sortingLayerID = layer;
        line.sortingOrder = order;
        return line;
    }

    private static void Arc(LineRenderer line, float from, float sweep, float radius) {
        line.positionCount = RingPoints;
        for (var i = 0; i < RingPoints; i++) {
            var angle = (from + sweep * i / (RingPoints - 1)) * Mathf.Deg2Rad;
            line.SetPosition(i, new Vector3(Mathf.Sin(angle), Mathf.Cos(angle), 0f) * radius);
        }
    }

    private static void Paint(LineRenderer line, Color colour) {
        line.startColor = colour;
        line.endColor = colour;
    }

    /// <summary>Words in the display, in a font that the game's display has loaded; nothing without one.</summary>
    private void Text(string words, Vector3 at, int layer, int order, float size) {
        var source = Resources.FindObjectsOfTypeAll<TextMeshPro>().FirstOrDefault(t => t.font != null);
        if (source == null) return;

        var part = new GameObject("Words") { layer = _root!.layer };
        part.transform.SetParent(_root.transform, false);
        var text = part.AddComponent<TextMeshPro>();
        text.font = source.font;
        text.fontSize = size;
        text.alignment = TextAlignmentOptions.Center;
        text.enableWordWrapping = false;
        text.text = words;
        part.transform.localPosition = at;
        var renderer = part.GetComponent<MeshRenderer>();
        renderer.sortingLayerID = layer;
        renderer.sortingOrder = order;
    }
}
