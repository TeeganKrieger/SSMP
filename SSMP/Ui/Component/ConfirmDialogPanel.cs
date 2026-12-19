using System;
using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.Component;

/// <summary>
/// A simple modal panel with a title, a message and Yes/No buttons, shown in place of the tab content of the
/// multiplayer connect menu.
/// </summary>
internal class ConfirmDialogPanel : PanelComponent {
    /// <summary>Height of the title text.</summary>
    private const float TitleHeight = 30f;

    /// <summary>Height of the message text.</summary>
    private const float MessageHeight = 120f;

    /// <summary>Height of the buttons.</summary>
    private const float ButtonHeight = 45f;

    /// <summary>Padding between elements.</summary>
    private const float Padding = 15f;

    /// <summary>The title text.</summary>
    private readonly Text _title;

    /// <summary>The message text.</summary>
    private readonly Text _message;

    /// <summary>Callback invoked with the answer, cleared after it was invoked once.</summary>
    private Action<bool>? _onAnswer;

    /// <summary>
    /// The total height that the panel needs for its content.
    /// </summary>
    public static float RequiredHeight => TitleHeight + Padding + MessageHeight + Padding + ButtonHeight;

    /// <summary>
    /// Whether the panel is currently open.
    /// </summary>
    public bool IsOpen => ActiveSelf;

    /// <summary>
    /// Creates a new confirmation dialog panel.
    /// </summary>
    /// <param name="parent">Parent component group.</param>
    /// <param name="position">Position of the top-center of the panel.</param>
    /// <param name="size">Panel size.</param>
    public ConfirmDialogPanel(
        ComponentGroup parent,
        Vector2 position,
        Vector2 size
    ) : base("ConfirmDialogPanel", parent, position, size) {
        var currentY = 0f;

        var titleGo = CreateText("", new Vector2(0f, currentY), size.x, TitleHeight, 18, new Color(1f, 0.85f, 0.6f, 1f));
        titleGo.transform.SetParent(GameObject.transform, false);
        _title = titleGo.GetComponent<Text>();
        currentY -= TitleHeight + Padding;

        var messageGo = CreateText("", new Vector2(0f, currentY), size.x - Padding, MessageHeight, 15, Color.white);
        messageGo.transform.SetParent(GameObject.transform, false);
        _message = messageGo.GetComponent<Text>();
        _message.horizontalOverflow = HorizontalWrapMode.Wrap;
        _message.verticalOverflow = VerticalWrapMode.Truncate;
        currentY -= MessageHeight + Padding;

        // Buttons row container anchored at the top, so the buttons are positioned relative to its center
        var row = new GameObject("Buttons");
        var rect = row.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(0f, currentY - ButtonHeight / 2f);
        rect.sizeDelta = new Vector2(size.x, ButtonHeight);
        row.transform.SetParent(GameObject.transform, false);

        var buttonWidth = (size.x - Padding * 3) / 2f;
        CreateButton(
            "NO",
            new Vector2(-buttonWidth / 2f - Padding / 2f, 0f),
            new Vector2(buttonWidth, ButtonHeight),
            () => Answer(false),
            new Color(0.4f, 0.4f, 0.4f, 1f)
        ).transform.SetParent(row.transform, false);
        CreateButton(
            "YES",
            new Vector2(buttonWidth / 2f + Padding / 2f, 0f),
            new Vector2(buttonWidth, ButtonHeight),
            () => Answer(true),
            new Color(0.2f, 0.6f, 0.3f, 1f)
        ).transform.SetParent(row.transform, false);

        Register();
    }

    /// <summary>
    /// Set the content of the dialog and the callback for the answer. The callback is invoked at most once.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="message">The message.</param>
    /// <param name="onAnswer">The callback, with true for Yes and false for No.</param>
    public void SetContent(string title, string message, Action<bool> onAnswer) {
        _title.text = title;
        _message.text = message;
        _onAnswer = onAnswer;
    }

    /// <inheritdoc />
    public override void Show() {
        GameObject.SetActive(true);
        ActiveSelf = true;
    }

    /// <inheritdoc />
    public override void Hide() {
        GameObject.SetActive(false);
        ActiveSelf = false;
    }

    /// <summary>
    /// Invoke the answer callback once.
    /// </summary>
    private void Answer(bool answer) {
        var callback = _onAnswer;
        _onAnswer = null;
        callback?.Invoke(answer);
    }
}
