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
    /// <summary>The start place of each indicator, as measured in the game.</summary>
    private static readonly Vector2 RingPlace = new(-0.87f, 0.2f),
        BarPlace = new(-0.1f, -0.55f),
        HangingPlace = new(1.2f, -0.15f),
        MasksPlace = new(0.55f, -1.15f);

    private const float AbovePlace = 3f, MasksSize = 1.8f;

    private readonly CocoonIcons _icons = new();
    private readonly List<Material> _materials = [];
    private readonly List<IndicatorPatch> _patches = [];

    /// <summary>What is drawn now, and for which choice and number of cocoons it was made.</summary>
    private GameObject? _root;

    private readonly List<Action<IReadOnlyList<CarriedLook>>> _draw = [];
    private string _made = "";
    private readonly Dictionary<ushort, GameObject> _above = new();

    private Material? _plain;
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
        _plain = null;
        foreach (var patch in _patches) patch.Destroy();
        _patches.Clear();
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
            var chosen = looks.Indicator - 1;
            var offset = new Vector3(looks.Rights[chosen], looks.Ups[chosen], 0f);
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
        _root.transform.localPosition += (Vector3) RingPlace + offset;
        var scale = looks.Sizes[1];
        var radius = 0.95f * scale;
        var part = 360f / shown.Count;
        var gap = shown.Count > 1 ? 8f : 0f;
        // Across a line: nothing, full, full, nothing
        (float, float)[] Across(float width) => [
            (-width * scale / 2f - Fade, 0f), (-width * scale / 2f, 1f), (width * scale / 2f, 1f),
            (width * scale / 2f + Fade, 0f)
        ];
        for (var i = 0; i < shown.Count; i++) {
            var index = i;
            var from = i * part + gap / 2f;
            var sweep = part - gap;
            var back = Patch(layer, order);
            back.Arc(from, sweep, radius, Across(0.025f));
            back.Paint(new Color(0.6f, 0.68f, 0.78f, 0.3f));
            var glow = Patch(layer, order + 1);
            glow.Arc(
                from, sweep, radius, (-0.12f * scale, 0f), (-0.05f * scale, 0.25f), (0f, 0.5f), (0.05f * scale, 0.25f),
                (0.12f * scale, 0f)
            );
            var fill = Patch(layer, order + 2);
            var drawn = -1f;
            _draw.Add(now => {
                var amount = Mathf.Clamp01(now[index].Fill);
                if (!Mathf.Approximately(amount, drawn)) {
                    drawn = amount;
                    fill.Arc(from, sweep * amount, radius, Across(0.045f));
                }

                fill.Object.SetActive(amount > 0f);
                fill.Paint(amount >= 1f ? looks.Full : new Color(0.86f, 0.91f, 1f, 1f));
                glow.Object.SetActive(amount >= 1f);
                glow.Paint(Glowing(looks));
            });
        }
    }

    /// <summary>3: a slim steel bar under the silk, one part for each cocoon.</summary>
    private void Bar(IReadOnlyList<CarriedLook> shown, Vector3 offset, int layer, int order) {
        var looks = LooksSettings.Current;
        _root!.transform.localPosition = (Vector3) BarPlace + offset;
        _root.transform.localScale = Vector3.one * looks.Sizes[2];
        const float width = 2f, height = 0.13f, gap = 0.05f;
        var part = width / shown.Count;
        for (var i = 0; i < shown.Count; i++) {
            var index = i;
            var left = i * part;
            var glow = Patch(layer, order);
            glow.SoftBlock(part - gap - 0.04f, height * 0.5f, 0.1f);
            glow.Object.transform.localPosition = new Vector3(left + part / 2f, 0f, 0f);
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
                glow.Object.SetActive(amount >= 1f);
                glow.Paint(Glowing(looks));
            });
        }
    }

    /// <summary>4: the cocoons hanging side by side on silk threads from the silk bar, swaying.</summary>
    private void Hanging(IReadOnlyList<CarriedLook> shown, Vector3 offset, int layer, int order) {
        var looks = LooksSettings.Current;
        _root!.transform.localPosition = (Vector3) HangingPlace + offset;
        _root.transform.localScale = Vector3.one * looks.Sizes[3];
        var size = shown.Count > 1 ? 1.1f : 1.6f;
        const float thread = 0.45f;
        // The middle of the whole cocoon below the point it hangs from
        var bottom = -thread - CocoonIcons.Tall * size;
        for (var i = 0; i < shown.Count; i++) {
            var index = i;
            var one = new GameObject($"Hanging{i}") { layer = _root.layer };
            one.transform.SetParent(_root.transform, false);
            one.transform.localPosition = new Vector3(i * 0.64f, 0f, 0f);

            // To where the thread of the cocoon's own picture begins
            var line = Patch(layer, order, one.transform);
            var length = thread + CocoonIcons.Tall * size * 0.08f;
            line.SoftBlock(0.012f, length, Fade);
            line.Object.transform.localPosition = new Vector3(0f, -length / 2f, 0f);
            line.Paint(new Color(0.84f, 0.88f, 0.95f, 0.9f));

            var glow = Sprite(CocoonIcons.Glow(), layer, order + 1, Color.clear, one.transform);
            glow.transform.localPosition = new Vector3(0f, bottom + CocoonIcons.Tall * size * 0.43f, 0f);
            glow.transform.localScale = Vector3.one * (size * 0.95f);
            var body = Sprite(CocoonIcons.Shape(), layer, order + 2, new Color(0.75f, 0.8f, 0.88f, 0.35f), one.transform);
            body.transform.localPosition = new Vector3(0f, bottom, 0f);
            body.transform.localScale = Vector3.one * size;
            var fill = Sprite(null, layer, order + 3, Color.white, one.transform);
            fill.transform.localPosition = body.transform.localPosition;
            fill.transform.localScale = body.transform.localScale;
            var rows = -1;
            _draw.Add(now => {
                var amount = Mathf.Clamp01(now[index].Fill);
                var wanted = Mathf.RoundToInt(amount * 64);
                if (wanted != rows) {
                    rows = wanted;
                    fill.sprite = rows > 0 ? Lower(CocoonIcons.Shape(), rows / 64f) : null;
                }

                fill.color = amount >= 1f ? looks.Full : new Color(0.84f, 0.89f, 0.97f, 1f);
                glow.color = amount >= 1f ? Glowing(looks) : Color.clear;
                one.transform.localRotation = Quaternion.Euler(
                    0f, 0f, Mathf.Sin(Time.unscaledTime * 1.4f + index * 1.3f) * 4f
                );
            });
        }
    }

    /// <summary>7: the head of whoever is carried with the name below, filling from the bottom.</summary>
    private void Masks(IReadOnlyList<CarriedLook> shown, Vector3 offset, int layer, int order) {
        var looks = LooksSettings.Current;
        _root!.transform.localPosition = (Vector3) MasksPlace + offset;
        _root.transform.localScale = Vector3.one * (MasksSize * looks.Sizes[6]);
        var head = Head();
        var bounds = head.Bounds;
        var scale = 0.7f / Mathf.Max(0.001f, Mathf.Max(bounds.width, bounds.height));
        var material = Plain(head.Texture);
        for (var i = 0; i < shown.Count; i++) {
            var index = i;
            var at = new Vector3(i * 1.15f, 0f, 0f);
            var glow = Sprite(CocoonIcons.Glow(), layer, order, Color.clear);
            glow.transform.localPosition = at;
            var back = Patch(layer, order + 1, material: material);
            back.Picture(head, scale, 1f);
            back.Paint(new Color(0.35f, 0.38f, 0.45f, 0.55f));
            back.Object.transform.localPosition = at;
            var fill = Patch(layer, order + 2, material: material);
            fill.Object.transform.localPosition = at;
            Text(shown[i].Name, at + new Vector3(0f, -0.55f, 0f), layer, order + 3, 2.5f);
            var part = -1;
            _draw.Add(now => {
                var amount = Mathf.Clamp01(now[index].Fill);
                var wanted = Mathf.RoundToInt(amount * 64f);
                if (wanted != part) {
                    part = wanted;
                    fill.Picture(head, scale, part / 64f);
                }

                fill.Paint(amount >= 1f ? looks.Full : now[index].Team);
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
                        made.transform.localPosition = new Vector3(x, part == "Glow" ? 0f : -CocoonIcons.Tall / 2f, 0f);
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
            one.transform.position =
                at.position + new Vector3(looks.Rights[4], AbovePlace + float_ + looks.Ups[4], -0.002f);
            one.transform.localScale = Vector3.one * (0.8f * looks.Sizes[4]);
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
        made = UnityEngine.Sprite.Create(
            whole.texture, rect, new Vector2(0.5f, 0f), whole.pixelsPerUnit, 0, SpriteMeshType.FullRect
        );
        Cuts[key] = made;
        return made;
    }

    /// <summary>
    /// The game's picture of Hornet's head: the compass mark of its map. It may be a sprite or a piece of a tk2d atlas;
    /// either way its own points and their places in the texture are taken. A drawn mask only if there is none.
    /// </summary>
    private static HeadPicture Head() {
        HeadPicture? head = null;
        try {
            var gameManager = global::GameManager.instance;
            var compass = gameManager == null || gameManager.gameMap == null ? null : gameManager.gameMap.compassIcon;
            if (compass != null) head = OfTk2d(compass) ?? OfSprite(compass);
        } catch (Exception e) {
            Logger.Debug($"No picture of the head: {e.Message}");
        }

        head ??= _mask ??= Drawn();
        TestEventLog.Log("looks_head", ("picture", head.Source), ("texture", head.Texture.name));
        return head;
    }

    private static HeadPicture? OfTk2d(GameObject compass) {
        var sprite = compass.GetComponentInChildren<tk2dSprite>(true);
        var definition = sprite == null ? null : sprite.GetCurrentSpriteDef();
        if (definition == null) return null;

        var material = definition.materialInst != null ? definition.materialInst : definition.material;
        if (material == null || material.mainTexture == null || definition.positions.Length == 0) return null;

        return new HeadPicture(
            $"map compass, tk2d {definition.name}", material.mainTexture,
            definition.positions.Select(p => new Vector2(p.x, p.y)).ToArray(), definition.uvs, definition.indices
        );
    }

    private static HeadPicture? OfSprite(GameObject compass) {
        var renderer = compass.GetComponentInChildren<SpriteRenderer>(true);
        var sprite = renderer == null ? null : renderer.sprite;
        return sprite == null
            ? null
            : new HeadPicture(
                $"map compass, sprite {sprite.name}", sprite.texture, sprite.vertices, sprite.uv,
                sprite.triangles.Select(t => (int) t).ToArray()
            );
    }

    /// <summary>A tall pale face with two long horns that curve upwards, and two slanted eyes.</summary>
    private static HeadPicture Drawn() {
        var texture = CocoonIcons.Draw(192, 256, (x, y) => {
            var side = Mathf.Abs(x - 95.5f);
            var face = 56f - new Vector2(side, (y - 66f) * 0.9f).magnitude;
            var up = Mathf.Clamp01((y - 90f) / 160f);
            var horn = y < 90f ? 0f : 22f * (1f - up) - Mathf.Abs(side - (30f + 44f * Mathf.Sin(up * 2.2f)));
            var eye = new Vector2((side - 24f) * 1.5f + (y - 52f) * 0.4f, y - 52f - (side - 24f) * 0.4f).magnitude;
            return eye < 18f ? 0f : Mathf.Max(Mathf.Clamp01(face), Mathf.Clamp01(horn));
        });
        return new HeadPicture(
            "drawn mask", texture,
            [new Vector2(-0.96f, -1.28f), new Vector2(-0.96f, 1.28f), new Vector2(0.96f, 1.28f), new Vector2(0.96f, -1.28f)],
            [Vector2.zero, Vector2.up, Vector2.one, Vector2.right], [0, 1, 2, 0, 2, 3]
        );
    }

    private static HeadPicture? _mask;

    /// <summary>The width over which an edge fades out: more than one dot of a small screen.</summary>
    private const float Fade = 0.035f;

    private Material Plain(Texture texture) {
        var material = new Material(Shader.Find("Sprites/Default")) { mainTexture = texture };
        _materials.Add(material);
        return material;
    }

    private IndicatorPatch Patch(int layer, int order, Transform? parent = null, Material? material = null) {
        var patch = new IndicatorPatch(
            parent ?? _root!.transform, material ?? (_plain ??= Plain(Texture2D.whiteTexture)), layer, order
        );
        _patches.Add(patch);
        return patch;
    }

    private SpriteRenderer Sprite(Sprite? sprite, int layer, int order, Color colour, Transform? parent = null) {
        var part = new GameObject("Part") { layer = _root!.layer };
        part.transform.SetParent(parent ?? _root.transform, false);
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
