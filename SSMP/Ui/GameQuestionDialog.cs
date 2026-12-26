// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using UnityEngine.UI;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Ui;

/// <summary>
/// A copy of the game's own yes/no dialog ("Quit game?") with other texts. Only what is to be seen is left in the
/// copy: every component that could act is removed before the copy has ever been active, so nothing in it can quit the
/// game or lead anywhere. Whoever uses it reads the input and calls <see cref="Select"/>.
/// </summary>
internal class GameQuestionDialog {
    private static readonly int Show = Animator.StringToHash("show");
    private static readonly int Hide = Animator.StringToHash("hide");

    private Animator?[] _yesCursors = [];
    private Animator?[] _noCursors = [];
    private bool? _selected;

    public RectTransform Yes { get; private set; } = null!;
    public RectTransform No { get; private set; } = null!;

    /// <summary>Whether the answers are below each other, not side by side.</summary>
    public bool Stacked { get; private set; }

    /// <summary>Whether "yes" is the upper or left answer.</summary>
    public bool YesFirst { get; private set; }

    /// <summary>
    /// Copy the dialog into an empty object, which covers the canvas of the mod and is destroyed with the copy.
    /// </summary>
    /// <returns>Null if the dialog is not as expected; the holder is then left empty.</returns>
    public static GameQuestionDialog? Copy(MenuScreen source, RectTransform holder, string title, string message,
        string yes, string no) {
        try {
            var dialog = Build(source, holder, title, message, yes, no);
            TestEventLog.Log("game_question", ("source", source.name), ("copied", dialog != null));
            if (dialog != null) return dialog;
        } catch (Exception e) {
            Logger.Warn($"Could not copy the game's yes/no dialog: {e}");
            TestEventLog.Log("game_question", ("source", source.name), ("copied", false));
        }

        // At once: a copy that is not stripped must be gone before the holder is active again
        for (var i = holder.childCount - 1; i >= 0; i--) Object.DestroyImmediate(holder.GetChild(i).gameObject);
        holder.gameObject.SetActive(true);
        return null;
    }

    private static GameQuestionDialog? Build(MenuScreen source, RectTransform holder, string title, string message,
        string yes, string no) {
        var canvas = source.GetComponentInParent<Canvas>(true);
        if (canvas == null) return null;

        // The game's questions set no back button, their answers are told apart by name. Which is which only decides the
        // arrangement, the copy does nothing by itself
        var originals = source.GetComponentsInChildren<MenuButton>(true);
        var noIndex = Array.FindIndex(originals, b => b.name == "NoButton");
        if (originals.Length != 2 || noIndex < 0 || originals[1 - noIndex].name != "YesButton") return null;

        // As large as the game's canvas and scaled to ours, so that the copy sits where the original does. Inactive,
        // so that nothing in the copy wakes up before it is stripped
        var gameCanvas = (RectTransform) canvas.rootCanvas.transform;
        var parentHeight = ((RectTransform) holder.parent).rect.height;
        holder.gameObject.SetActive(false);
        holder.sizeDelta = gameCanvas.rect.size;
        holder.localScale = Vector3.one * (parentHeight / gameCanvas.rect.height);

        var clone = Object.Instantiate(source.gameObject, holder, false);
        clone.name = "SSMP_Question";

        var screen = clone.GetComponent<MenuScreen>();
        var buttons = clone.GetComponentsInChildren<MenuButton>(true);
        if (screen == null || buttons.Length != 2) return null;

        var yesButton = buttons[1 - noIndex];
        var noButton = buttons[noIndex];
        var fleurs = new[] { screen.topFleur, screen.bottomFleur };
        var result = new GameQuestionDialog {
            Yes = (RectTransform) yesButton.transform,
            No = (RectTransform) noButton.transform,
            _yesCursors = [yesButton.leftCursor, yesButton.rightCursor],
            _noCursors = [noButton.leftCursor, noButton.rightCursor]
        };

        var yesLabel = yesButton.GetComponentInChildren<Text>(true);
        var noLabel = noButton.GetComponentInChildren<Text>(true);
        var texts = clone.GetComponentsInChildren<Text>(true)
            .Where(t => !t.transform.IsChildOf(yesButton.transform) && !t.transform.IsChildOf(noButton.transform))
            .OrderByDescending(t => t.fontSize).ToArray();
        if (yesLabel == null || noLabel == null || texts.Length == 0) return null;

        if (!Strip(clone)) return null;

        Write(yesLabel, yes);
        Write(noLabel, no);
        Write(texts[0], title);
        for (var i = 1; i < texts.Length; i++) Write(texts[i], i == 1 ? message : "");

        foreach (var group in clone.GetComponentsInChildren<CanvasGroup>(true)) group.alpha = 1f;
        foreach (var graphic in clone.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
        foreach (var animator in clone.GetComponentsInChildren<Animator>(true)) {
            animator.updateMode = AnimatorUpdateMode.UnscaledTime;
        }

        foreach (var cursor in result._yesCursors.Concat(result._noCursors)) {
            if (cursor != null) cursor.gameObject.SetActive(false);
        }

        clone.SetActive(true);
        holder.gameObject.SetActive(true);
        foreach (var fleur in fleurs) Unfold(fleur);

        // No second text of its own for the message: between the title and the answers
        if (message.Length > 0 && texts.Length == 1) {
            var upper = result.Yes.position.y > result.No.position.y ? result.Yes : result.No;
            var row = Mathf.Abs(result.Yes.position.y - result.No.position.y);
            if (row > Mathf.Abs(result.Yes.position.x - result.No.position.x)) {
                // Answers below each other start right under the title: make room for the message
                var parent = result.Yes.parent;
                if (parent == result.No.parent && parent.GetComponent<LayoutGroup>() != null) {
                    parent.position += Vector3.down * row;
                } else {
                    result.Yes.position += Vector3.down * row;
                    result.No.position += Vector3.down * row;
                }
            }

            var between = (texts[0].transform.position + upper.position) / 2f;
            between.x = texts[0].transform.position.x;
            var extra = Object.Instantiate(texts[0].gameObject, texts[0].transform.parent).GetComponent<Text>();
            extra.transform.position = between;
            extra.fontSize = Mathf.RoundToInt(extra.fontSize * 0.7f);
            Write(extra, message);
        }

        var apart = result.Yes.position - result.No.position;
        result.Stacked = Mathf.Abs(apart.y) >= Mathf.Abs(apart.x);
        result.YesFirst = result.Stacked ? apart.y > 0f : apart.x < 0f;
        return result;
    }

    /// <summary>Remove all that could do something. False if anything of that is left.</summary>
    private static bool Strip(GameObject clone) {
        // Several passes: a component that another one needs can only go after it
        for (var pass = 0; pass < 4; pass++) {
            var acting = clone.GetComponentsInChildren<UnityEngine.Component>(true).Where(Acts).ToArray();
            if (acting.Length == 0) return true;

            for (var i = acting.Length - 1; i >= 0; i--) {
                if (acting[i] != null) Object.DestroyImmediate(acting[i]);
            }
        }

        return !clone.GetComponentsInChildren<UnityEngine.Component>(true).Any(Acts);
    }

    /// <summary>A list of what may stay, so that nothing unknown does.</summary>
    private static bool Acts(UnityEngine.Component component) => component switch {
        Graphic or BaseMeshEffect or LayoutGroup or ContentSizeFitter or LayoutElement or AspectRatioFitter or Mask
            or RectMask2D or FixVerticalAlign => false,
        MonoBehaviour or AudioSource => true,
        _ => false
    };

    private static void Write(Text text, string content) {
        text.text = content;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.gameObject.SetActive(content.Length > 0);
    }

    private static void Unfold(Animator? animator) {
        if (animator == null) return;

        animator.gameObject.SetActive(false);
        animator.gameObject.SetActive(true);
        animator.ResetTrigger(Hide);
        animator.SetTrigger(Show);
    }

    /// <summary>Show the game's cursors beside one of the answers.</summary>
    public void Select(bool yes) {
        if (_selected == yes) return;

        _selected = yes;
        foreach (var cursor in yes ? _noCursors : _yesCursors) {
            if (cursor != null) cursor.gameObject.SetActive(false);
        }

        foreach (var cursor in yes ? _yesCursors : _noCursors) Unfold(cursor);
    }
}
