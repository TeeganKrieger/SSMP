// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changed 2026-12-27: ornaments can be unfolded and folded for the fades between menus.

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

    /// <summary>Ornaments have the size they have in the game; this only keeps a surprise off the page.</summary>
    private const float MaxHeight = 220f;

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

    private Scrollbar? _barSource;

    private Scrollbar? _bar;
    private RectTransform? _barSlider;

    private MenuScreen? _question;

    public Font? TitleFont { get; private set; }
    public Font? EntryFont { get; private set; }
    public bool HasCursors => _leftSource != null && _rightSource != null;

    /// <summary>Whether the game's yes/no question has its two answers below each other.</summary>
    public bool StackedAnswers { get; private set; } = true;

    /// <summary>Look the assets up. Null if the game's menus are not there.</summary>
    public static GameMenuLook? Load() {
        var ui = global::UIManager.instance;
        if (ui == null) return null;

        var look = new GameMenuLook();
        try {
            foreach (var screen in new[] { ui.gameOptionsMenuScreen, ui.optionsMenuScreen }) {
                if (screen == null) continue;

                look._topSource ??= Drawn(screen.topFleur);
                look._bottomSource ??= Drawn(screen.bottomFleur);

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

            // An option page without an ornament of its own: the one of the pause menu
            if (ui.pauseMenuScreen != null) {
                look._topSource ??= Drawn(ui.pauseMenuScreen.topFleur);
                look._bottomSource ??= Drawn(ui.pauseMenuScreen.bottomFleur);
            }

            // The only scroll bar of the game's menus (Extras, content packs). Its sprites show that it is loaded
            look._barSource = ui.GetComponentsInChildren<ScrollBarHandle>(true)
                .Select(h => h.scrollBar != null ? h.scrollBar : h.GetComponentInParent<Scrollbar>(true))
                .FirstOrDefault(b => b != null && b.GetComponentsInChildren<Image>(true).Any(i => i.sprite != null));

            // The shorter of the game's two questions
            look._question = ui.quitGamePrompt != null ? ui.quitGamePrompt : ui.returnMainMenuPrompt;

            if (look._question != null) {
                var answers = look._question.GetComponentsInChildren<MenuButton>(true);
                if (answers.Length == 2) {
                    var apart = answers[0].transform.position - answers[1].transform.position;
                    look.StackedAnswers = Mathf.Abs(apart.y) >= Mathf.Abs(apart.x);
                }
            }
        } catch (Exception e) {
            Logger.Warn($"Could not take the look of the game's menus: {e.Message}");
        }

        TestEventLog.Log("server_settings_assets", ("cursors", look.HasCursors),
            ("topFleur", look._topSource != null ? look._topSource.name : ""),
            ("bottomFleur", look._bottomSource != null ? look._bottomSource.name : ""),
            ("scrollbar", look._barSource != null), ("stackedAnswers", look.StackedAnswers), ("titleFont", look.TitleFont?.name ?? ""),
            ("entryFont", look.EntryFont?.name ?? ""));
        foreach (var (part, found) in new[] {
                     ("cursors", look.HasCursors), ("topFleur", look._topSource != null),
                     ("bottomFleur", look._bottomSource != null), ("scrollbar", look._barSource != null),
                     ("question", look._question != null), ("titleFont", look.TitleFont != null),
                     ("entryFont", look.EntryFont != null)
                 }) {
            if (!found) TestEventLog.Log("menu_look_missing", ("part", part), ("scene", SceneUtil.GetCurrentSceneName()));
        }

        return look;
    }

    private const string OrnamentName = "SSMP_MenuOrnament";

    /// <summary>Unfold the ornaments and cursors under a part of a menu from their start, or fold them away.</summary>
    public static void Animate(Transform root, bool show) {
        foreach (var animator in root.GetComponentsInChildren<Animator>()) {
            if (animator.name != OrnamentName) continue;

            if (show) {
                animator.gameObject.SetActive(false);
                animator.gameObject.SetActive(true);
            }

            animator.ResetTrigger(show ? Hide : Show);
            animator.SetTrigger(show ? Show : Hide);
        }
    }

    /// <summary>An ornament only counts if there is something to see in it.</summary>
    private static Animator? Drawn(Animator? fleur) =>
        fleur != null && fleur.GetComponentInChildren<Graphic>(true) != null ? fleur : null;

    /// <summary>The ornaments of a page; they unfold again when the page changes.</summary>
    public void Fleurs(Transform parent, string page, float top, float bottom) {
        var again = _fleurAt != page;
        _fleurAt = page;
        _top = Place(_topSource, _top, parent, 0f, top, again);
        _bottom = Place(_bottomSource, _bottom, parent, 0f, bottom, again);
    }

    /// <summary>The game's own yes/no dialog with these texts, or null; see <see cref="GameQuestionDialog"/>.</summary>
    public GameQuestionDialog? Question(RectTransform holder, string title, string message, string yes, string no) =>
        _question != null ? GameQuestionDialog.Copy(_question, holder, title, message, yes, no) : null;

    public void HideFleurs() {
        _fleurAt = "";
        if (_top != null) _top.gameObject.SetActive(false);
        if (_bottom != null) _bottom.gameObject.SetActive(false);
    }

    /// <summary>The cursors to both sides of the selected entry; they unfold again on another entry.</summary>
    public void Cursors(Transform parent, string entry, float left, float right, float y) {
        var again = _cursorAt != entry;
        _cursorAt = entry;
        _left = Place(_leftSource, _left, parent, left, y, again);
        _right = Place(_rightSource, _right, parent, right, y, again);
    }

    public void HideCursors() {
        _cursorAt = "";
        if (_left != null) _left.gameObject.SetActive(false);
        if (_right != null) _right.gameObject.SetActive(false);
    }

    /// <summary>
    /// The game's scroll bar beside a list, as long as the list. Its ornament does not grow, it slides along.
    /// </summary>
    /// <param name="position">0 at the top of the list, 1 at its end.</param>
    /// <returns>The copy, for the mouse, or null if the game offers none.</returns>
    public RectTransform? Scrollbar(Transform parent, float x, float y, float height, float position) {
        if (_barSource == null || _barSource.transform is not RectTransform original) return null;

        if (_bar == null) {
            var clone = Object.Instantiate(_barSource.gameObject, parent, false);
            clone.name = "SSMP_MenuScrollbar";
            _bar = clone.GetComponent<Scrollbar>();
            if (_bar == null) {
                Object.Destroy(clone);
                _barSource = null;
                return null;
            }

            // Only to look at: the menu moves it and reads the mouse itself
            _bar.transition = Selectable.Transition.None;
            _bar.navigation = new Navigation { mode = Navigation.Mode.None };
            _bar.interactable = false;
            foreach (var graphic in clone.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
            foreach (var group in clone.GetComponentsInChildren<CanvasGroup>(true)) group.alpha = 1f;

            // What the game's component does is done below, without waiting for its Start
            _barSlider = null;
            foreach (var handle in clone.GetComponentsInChildren<ScrollBarHandle>(true)) {
                _barSlider = (RectTransform) handle.transform;
                Object.Destroy(handle);
            }

            var canvas = original.GetComponentInParent<Canvas>(true);
            var root = canvas != null ? canvas.rootCanvas.transform.lossyScale : Vector3.one;
            var scale = new Vector3(Ratio(original.lossyScale.x, root.x), Ratio(original.lossyScale.y, root.y), 1f);
            var rect = (RectTransform) clone.transform;
            var width = original.rect.width;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.localScale = scale;
            rect.sizeDelta = new Vector2(width, height / Mathf.Abs(scale.y));
        }

        _bar.gameObject.SetActive(true);
        var transform = (RectTransform) _bar.transform;
        transform.anchoredPosition = new Vector2(x, y);
        var value = _bar.direction == UnityEngine.UI.Scrollbar.Direction.TopToBottom ? position : 1f - position;
        _bar.value = value;
        if (_barSlider != null) {
            _barSlider.pivot = _barSlider.anchorMin = _barSlider.anchorMax = new Vector2(0.5f, value);
        }

        return transform;
    }

    public void HideScrollbar() {
        if (_bar != null) _bar.gameObject.SetActive(false);
    }

    /// <summary>Forget the copies, which are destroyed with their parent.</summary>
    public void Clear() {
        _left = _right = _top = _bottom = null;
        _bar = null;
        _barSlider = null;
        _cursorAt = _fleurAt = "";
    }

    private static RectTransform? Place(Animator? source, RectTransform? copy, Transform parent, float x, float y,
        bool again) {
        if (source == null || source.transform is not RectTransform original) return null;

        var fresh = copy == null;
        if (copy == null) {
            var clone = Object.Instantiate(source.gameObject, parent, false);
            clone.name = OrnamentName;
            copy = (RectTransform) clone.transform;

            var size = original.rect.size;
            if (size.x <= 0f || size.y <= 0f) size = new Vector2(MaxHeight / 4f, MaxHeight / 4f);

            // The size it has on the game's own canvas, mirrored as there
            var canvas = original.GetComponentInParent<Canvas>(true);
            var root = canvas != null ? canvas.rootCanvas.transform.lossyScale : Vector3.one;
            var scale = new Vector3(Ratio(original.lossyScale.x, root.x), Ratio(original.lossyScale.y, root.y), 1f);
            var shrink = Mathf.Min(1f, MaxHeight / Mathf.Abs(size.y * scale.y));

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
    }

    private static float Ratio(float value, float by) =>
        Mathf.Abs(by) > 0.0001f && Mathf.Abs(value) > 0.0001f ? value / by : 1f;
}
