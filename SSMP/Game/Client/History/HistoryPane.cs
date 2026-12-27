// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changed 2026-12-27: left and right leave the page, as on the game's panes.

using System;
using System.Collections.Generic;
using SSMP.Util;
using TeamCherry.NestedFadeGroup;
using TMProOld;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.History;

/// <summary>
/// The History pane of the inventory: a scrolling list beside the game's own panes, in the game's own font and fade.
/// Any failure makes the pane unavailable and leaves the inventory as it was.
/// </summary>
internal class HistoryPane : InventoryPane {
    public const string Title = "History";

    private const int Rows = 9;

    /// <summary>Place of the content, relative to the inventory: centred under the pane name.</summary>
    private const float CentreX = 4.05f;

    private const float PictureX = CentreX - 7f;

    private const float FirstRowY = -3.2f;
    private const float RowHeight = 1.12f;

    private static readonly Color HeadingColour = new(0.86f, 0.76f, 0.55f, 1f);

    private class Row {
        public TextMeshPro Text = null!;
        public TextMeshPro Time = null!;
        public SpriteRenderer Icon = null!;
    }

    private readonly List<Row> _rows = [];

    /// <summary>Every text of the page, with its renderer: their fade is done here, see <see cref="Fade"/>.</summary>
    private readonly List<(TextMeshPro Text, MeshRenderer Renderer)> _texts = [];

    private NestedFadeGroup _group = null!;

    private readonly Dictionary<HistoryText.Sign, Sprite?> _signs = new();
    private TextMeshPro _empty = null!;
    private SpriteRenderer _more = null!;
    private SpriteRenderer _less = null!;
    private List<HistoryText.Line> _lines = [];
    private int _offset;

    public Func<bool> HasSomething = () => false;

    /// <summary>The lines to show, asked for each time the pane opens or the history changes.</summary>
    public Func<List<HistoryText.Line>> Lines = () => [];

    public bool Broken { get; private set; }

    public override bool IsAvailable => !Broken && HasSomething();

    /// <summary>
    /// Make the pane as a child of the inventory, inactive. Text is copied from the description of the Tasks pane, for
    /// the game's font in the player's language.
    /// </summary>
    public static HistoryPane Create(InventoryPaneList list) {
        var tasks = list.GetPane(InventoryPaneList.PaneTypes.Quests).transform;
        var source = tasks.Find("Description Pane/Text Desc");
        if (source == null || source.GetComponent<TextMeshPro>() == null) {
            throw new InvalidOperationException("no text to copy in the Tasks pane");
        }

        var gameObject = new GameObject(Title);
        try {
            gameObject.SetActive(false);
            gameObject.layer = tasks.gameObject.layer;
            gameObject.transform.SetParent(list.transform, false);
            var group = gameObject.AddComponent<NestedFadeGroup>();

            var pane = gameObject.AddComponent<HistoryPane>();
            pane._group = group;
            var input = gameObject.AddComponent<InventoryPaneInput>();
            // The inventory button closes, the other inventory buttons go to their pane
            input.paneControl = InventoryPaneList.PaneTypes.Inv;
            input.allowVerticalSelection = true;
            input.allowHorizontalSelection = true;
            input.allowRepeat = true;
            input.allowRightStickSpeed = true;

            // A name the game can resolve; the list shows Title instead
            pane.displayName = list.GetPane(InventoryPaneList.PaneTypes.Quests).displayName;
            pane.listIcon = MakeListIcon(list.GetPane(InventoryPaneList.PaneTypes.Quests).ListIcon);
            foreach (var (sign, type) in new[] {
                         (HistoryText.Sign.Inventory, InventoryPaneList.PaneTypes.Inv),
                         (HistoryText.Sign.Tools, InventoryPaneList.PaneTypes.Tools),
                         (HistoryText.Sign.Tasks, InventoryPaneList.PaneTypes.Quests),
                         (HistoryText.Sign.Journal, InventoryPaneList.PaneTypes.Journal),
                         (HistoryText.Sign.Map, InventoryPaneList.PaneTypes.Map)
                     }) {
                pane._signs[sign] = list.GetPane(type).ListIcon;
            }

            pane.BuildContent(source.GetComponent<TextMeshPro>());
            pane.OnPaneStart += pane.Open;
            pane.OnInputUp += () => pane.Scroll(-1);
            pane.OnInputDown += () => pane.Scroll(1);
            pane.OnInputLeft += () => pane.Leave(list, -1);
            pane.OnInputRight += () => pane.Leave(list, 1);
            return pane;
        } catch {
            Object.Destroy(gameObject);
            throw;
        }
    }

    private void BuildContent(TextMeshPro source) {
        for (var i = 0; i < Rows; i++) {
            var y = FirstRowY - i * RowHeight;
            _rows.Add(new Row {
                Text = MakeText(source, TextAlignmentOptions.Left),
                Time = MakeText(source, TextAlignmentOptions.Right),
                Icon = MakeSprite(source, null, new Vector2(PictureX, y))
            });
            Place(_rows[i].Time, CentreX + 6.6f, y, 1.8f);
        }

        _empty = MakeText(source, TextAlignmentOptions.Center);
        Place(_empty, CentreX, FirstRowY - 4 * RowHeight, 14f);
        _empty.text = "Nothing has happened yet. Your deeds, and those of your friends, will be written here.";

        var triangle = MakeTriangle();
        _less = MakeSprite(source, triangle, new Vector2(CentreX, FirstRowY + 0.85f));
        _more = MakeSprite(source, triangle, new Vector2(CentreX, FirstRowY - (Rows - 1) * RowHeight - 0.85f));
        _more.flipY = true;
    }

    private TextMeshPro MakeText(TextMeshPro source, TextAlignmentOptions alignment) {
        var copy = Object.Instantiate(source.gameObject, transform);
        copy.SetActive(true);
        var text = copy.GetComponent<TextMeshPro>();
        text.alignment = alignment;
        text.enableWordWrapping = false;
        text.richText = true;
        text.enableAutoSizing = true;
        text.fontSizeMin = 3f;
        text.fontSizeMax = 4.6f;
        text.text = "";

        // The copy starts with the colour of the hidden Tasks pane, fully clear, and its own fade bridge did not
        // bring it back. The bridge goes, so that only Fade writes the alpha. The fitter would resize the box
        var bridge = copy.GetComponent<NestedFadeGroupTextMeshPro>();
        if (bridge != null) Object.DestroyImmediate(bridge);
        var fitter = copy.GetComponent<TextMeshProContainerFitter>();
        if (fitter != null) Object.DestroyImmediate(fitter);

        _texts.Add((text, copy.GetComponent<MeshRenderer>()));
        return text;
    }

    /// <summary>
    /// Give the texts the alpha of the pane, which the inventory fades when it opens, closes and switches panes.
    /// </summary>
    private void Fade() {
        var alpha = _group.AlphaTotal;
        foreach (var (text, renderer) in _texts) {
            var colour = text.color;
            if (!Mathf.Approximately(colour.a, alpha)) {
                colour.a = alpha;
                text.color = colour;
            }

            renderer.enabled = alpha > Mathf.Epsilon;
        }
    }

    // After the fade coroutines of the frame, before it is drawn
    private void LateUpdate() {
        if (!Broken) Guard(Fade);
    }

    private static void Place(TextMeshPro text, float x, float y, float width) {
        var size = new Vector2(width, RowHeight);
        var container = text.GetComponent<TextContainer>();
        if (container != null) container.size = size;
        text.rectTransform.sizeDelta = size;
        text.transform.localPosition = new Vector3(x, y, 0f);
    }

    private SpriteRenderer MakeSprite(TextMeshPro source, Sprite? sprite, Vector2 position) {
        var gameObject = new GameObject("Picture") { layer = source.gameObject.layer };
        gameObject.transform.SetParent(transform, false);
        gameObject.transform.localPosition = position;
        var renderer = gameObject.AddComponent<SpriteRenderer>();
        var like = source.GetComponent<MeshRenderer>();
        renderer.sortingLayerID = like.sortingLayerID;
        renderer.sortingOrder = like.sortingOrder;
        renderer.sprite = sprite;
        gameObject.AddComponent<NestedFadeGroupSpriteRenderer>();
        return renderer;
    }

    private void Open() {
        _offset = 0;
        Refresh();
        TestEventLog.Log("history_pane_opened", ("lines", _lines.Count));
    }

    /// <summary>Read the history again, keeping the place in the list.</summary>
    public void Refresh() {
        Guard(() => {
            _lines = Lines();
            Render();
        });
    }

    /// <summary>
    /// Left and right go to the neighbouring pane. On the game's panes that is a press past the last item, which this
    /// page has none of; on a keyboard it is otherwise only the two bracket keys.
    /// </summary>
    private void Leave(InventoryPaneList list, int direction) {
        Guard(() => {
            var actions = ManagerSingleton<InputHandler>.Instance.inputActions;
            // A held key repeats: only a press of its own goes on to the next pane
            var pressed = direction < 0
                ? actions.Left.WasPressed || actions.RsLeft.WasPressed
                : actions.Right.WasPressed || actions.RsRight.WasPressed;
            if (!pressed || !IsPaneActive) return;

            // The inventory ignores this unless it is open and at rest
            var control = PlayMakerFSM.FindFsmOnGameObject(list.gameObject, "Inventory Control");
            if (control == null) return;

            TestEventLog.Log("history_pane_leave", ("direction", direction), ("state", control.ActiveStateName));
            control.SendEvent(direction < 0 ? "MOVE PANE L" : "MOVE PANE R");
        });
    }

    private void Scroll(int by) {
        Guard(() => {
            var offset = Mathf.Clamp(_offset + by, 0, Mathf.Max(0, _lines.Count - Rows));
            if (offset == _offset) return;

            _offset = offset;
            Render();
        });
    }

    private void Render() {
        _offset = Mathf.Clamp(_offset, 0, Mathf.Max(0, _lines.Count - Rows));
        for (var i = 0; i < Rows; i++) {
            var row = _rows[i];
            var line = _offset + i < _lines.Count ? _lines[_offset + i] : null;
            var y = FirstRowY - i * RowHeight;

            if (line is { Heading: true }) {
                Place(row.Text, CentreX - 1f, y, 13f);
            } else {
                Place(row.Text, CentreX - 0.4f, y, 12f);
            }

            row.Text.text = line?.Text ?? "";
            SetColour(row.Text, line is { Heading: true } ? HeadingColour : Color.white);
            row.Time.text = line?.Time ?? "";
            SetColour(row.Time, new Color(0.6f, 0.6f, 0.6f, 1f));

            ShowPicture(row.Icon, line, y);
        }

        Fade();
        _empty.gameObject.SetActive(_lines.Count == 0);
        _less.gameObject.SetActive(_offset > 0);
        _more.gameObject.SetActive(_offset + Rows < _lines.Count);
    }

    /// <summary>The line's own picture, else the sign of its kind; a heading has none.</summary>
    private void ShowPicture(SpriteRenderer renderer, HistoryText.Line? line, float y) {
        Sprite? sprite = null;
        var height = 0.9f;
        if (line is { Heading: false }) {
            sprite = line.Icon?.Value;
            if (sprite == null) {
                _signs.TryGetValue(line.Sign, out sprite);
                // The pane signs are ornamented and weigh more than the small pictures
                height = 0.75f;
            }
        }

        renderer.sprite = sprite;
        if (sprite == null) return;

        var bounds = sprite.bounds;
        var scale = height / Mathf.Max(0.01f, Mathf.Max(bounds.size.x, bounds.size.y));
        renderer.transform.localScale = new Vector3(scale, scale, 1f);
        // Some pictures of the inventory are drawn off their pivot
        renderer.transform.localPosition = new Vector3(PictureX, y, 0f) - bounds.center * scale;
    }

    /// <summary>Colour without the alpha, which <see cref="Fade"/> sets.</summary>
    private static void SetColour(TextMeshPro text, Color colour) {
        colour.a = text.color.a;
        text.color = colour;
    }

    private void Guard(Action action) {
        try {
            action();
        } catch (Exception e) {
            Broken = true;
            Logger.Warn($"History page failed and is switched off: {e}");
            TestEventLog.Log("history_pane_failed", ("error", e.GetType().Name), ("message", e.Message));
        }
    }

    /// <summary>A white hourglass, as large as the game's own pane icons.</summary>
    private static Sprite MakeListIcon(Sprite? like) {
        const int pixels = 64;
        var extent = like == null ? 1f : Mathf.Max(like.bounds.size.x, like.bounds.size.y);
        return Draw(pixels, extent, (x, y) => {
            var dx = Mathf.Abs(x - 0.5f);
            var dy = Mathf.Abs(y - 0.5f);
            var cap = dy is > 0.34f and < 0.42f && dx < 0.32f;
            var glass = dy <= 0.34f && Mathf.Abs(dx - (0.04f + dy * 0.66f)) < 0.04f;
            var sand = y < 0.34f && y > 0.16f && dx < (0.34f - y) * 1.1f;
            return cap || glass || sand;
        });
    }

    private static Sprite MakeTriangle() => Draw(32, 0.5f, (x, y) =>
        y is > 0.25f and < 0.75f && Mathf.Abs(x - 0.5f) < (0.75f - y) * 0.9f);

    private static Sprite Draw(int pixels, float worldSize, Func<float, float, bool> filled) {
        var texture = new Texture2D(pixels, pixels, TextureFormat.RGBA32, false) {
            hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        for (var x = 0; x < pixels; x++) {
            for (var y = 0; y < pixels; y++) {
                var inside = filled((x + 0.5f) / pixels, (y + 0.5f) / pixels);
                texture.SetPixel(x, y, inside ? Color.white : Color.clear);
            }
        }

        texture.Apply();
        var sprite = Sprite.Create(
            texture, new Rect(0, 0, pixels, pixels), new Vector2(0.5f, 0.5f), pixels / Mathf.Max(0.01f, worldSize)
        );
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return sprite;
    }
}
