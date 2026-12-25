using System;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using UnityEngine.UI;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Ui;

/// <summary>
/// The looks of the game's own option pages, taken from the running game: their fonts, the ornaments under the title
/// and at the bottom, and the cursors beside the selected entry. Copies are made under the given parent; whatever the
/// game does not offer stays null and the plain look is used instead.
/// </summary>
internal class GameMenuLook {
    private static readonly int Show = Animator.StringToHash("show");
    private static readonly int Hide = Animator.StringToHash("hide");

    /// <summary>The cursors are never larger than this, so that they fit beside a row.</summary>
    private const float CursorSize = 58f;

    private const float FleurHeight = 60f;

    private Animator? _leftSource;
    private Animator? _rightSource;
    private Animator? _topSource;
    private Animator? _bottomSource;

    private RectTransform? _left;
    private RectTransform? _right;
    private RectTransform? _top;
    private RectTransform? _bottom;
    private string _cursorAt = "";
    private string _fleurAt = "";

    public Font? TitleFont { get; private set; }
    public Font? EntryFont { get; private set; }
    public bool HasCursors => _leftSource != null && _rightSource != null;

    /// <summary>Look the assets up. Null if the game's menus are not there.</summary>
    public static GameMenuLook? Load() {
        var ui = global::UIManager.instance;
        if (ui == null) return null;

        var look = new GameMenuLook();
        try {
            foreach (var screen in new[] { ui.gameOptionsMenuScreen, ui.optionsMenuScreen }) {
                if (screen == null) continue;

                look._topSource ??= screen.topFleur;
                look._bottomSource ??= screen.bottomFleur;

                var entries = screen.GetComponentsInChildren<MenuSelectable>(true);
                var entry = entries.FirstOrDefault(e => e.leftCursor != null && e.rightCursor != null);
                if (entry != null && look._leftSource == null) {
                    look._leftSource = entry.leftCursor;
                    look._rightSource = entry.rightCursor;
                }

                var texts = screen.GetComponentsInChildren<Text>(true).Where(t => t.font != null).ToArray();
                look.TitleFont ??= texts.OrderByDescending(t => t.fontSize).FirstOrDefault()?.font;
                look.EntryFont ??= entries.Select(e => e.GetComponentInChildren<Text>(true))
                    .FirstOrDefault(t => t != null && t.font != null)?.font;
            }
        } catch (Exception e) {
            Logger.Warn($"Could not take the look of the game's menus: {e.Message}");
        }

        TestEventLog.Log("server_settings_assets", ("cursors", look.HasCursors),
            ("fleurs", look._topSource != null), ("titleFont", look.TitleFont?.name ?? ""),
            ("entryFont", look.EntryFont?.name ?? ""));
        return look;
    }

    /// <summary>The ornaments of a page; they unfold again when the page changes.</summary>
    public void Fleurs(Transform parent, string page, float top, float bottom) {
        var again = _fleurAt != page;
        _fleurAt = page;
        _top = Place(_topSource, _top, parent, 0f, top, FleurHeight, again);
        _bottom = Place(_bottomSource, _bottom, parent, 0f, bottom, FleurHeight, again);
    }

    /// <summary>The cursors to both sides of the selected entry; they unfold again on another entry.</summary>
    public void Cursors(Transform parent, string entry, float left, float right, float y) {
        var again = _cursorAt != entry;
        _cursorAt = entry;
        _left = Place(_leftSource, _left, parent, left, y, CursorSize, again);
        _right = Place(_rightSource, _right, parent, right, y, CursorSize, again);
    }

    public void HideCursors() {
        _cursorAt = "";
        if (_left != null) _left.gameObject.SetActive(false);
        if (_right != null) _right.gameObject.SetActive(false);
    }

    /// <summary>Forget the copies, which are destroyed with their parent.</summary>
    public void Clear() {
        _left = _right = _top = _bottom = null;
        _cursorAt = _fleurAt = "";
    }

    private static RectTransform? Place(Animator? source, RectTransform? copy, Transform parent, float x, float y,
        float maxHeight, bool again) {
        if (source == null || source.transform is not RectTransform original) return null;

        var fresh = copy == null;
        if (copy == null) {
            var clone = Object.Instantiate(source.gameObject, parent, false);
            clone.name = "SSMP_MenuOrnament";
            copy = (RectTransform) clone.transform;

            var size = original.rect.size;
            if (size.x <= 0f || size.y <= 0f) size = new Vector2(maxHeight, maxHeight);

            // The size it has on the game's own canvas, mirrored as there
            var canvas = original.GetComponentInParent<Canvas>(true);
            var root = canvas != null ? canvas.rootCanvas.transform.lossyScale : Vector3.one;
            var scale = new Vector3(Ratio(original.lossyScale.x, root.x), Ratio(original.lossyScale.y, root.y), 1f);
            var shrink = Mathf.Min(1f, maxHeight / Mathf.Abs(size.y * scale.y));

            copy.anchorMin = copy.anchorMax = copy.pivot = new Vector2(0.5f, 0.5f);
            copy.sizeDelta = size;
            copy.localScale = new Vector3(scale.x * shrink, scale.y * shrink, 1f);
            foreach (var graphic in clone.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
        }

        copy.anchoredPosition = new Vector2(x, y);
        if (!fresh && !again && copy.gameObject.activeSelf) return copy;

        // Off and on puts the animation back to its start
        copy.gameObject.SetActive(false);
        copy.gameObject.SetActive(true);
        var animator = copy.GetComponent<Animator>();
        if (animator != null) {
            animator.updateMode = AnimatorUpdateMode.UnscaledTime;
            animator.ResetTrigger(Hide);
            animator.SetTrigger(Show);
        }

        return copy;

        static float Ratio(float value, float by) => Mathf.Abs(by) > 0.0001f && Mathf.Abs(value) > 0.0001f
            ? value / by
            : 1f;
    }
}
