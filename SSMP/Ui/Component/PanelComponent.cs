using System;
using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.Component;

/// <summary>
/// Base class for overlay panels that own a root GameObject and register with a parent component group.
/// </summary>
internal abstract class PanelComponent : IComponent {
    /// <summary>The root GameObject for this panel.</summary>
    protected internal GameObject GameObject { get; }

    /// <summary>Tracks the panel's own active state.</summary>
    protected bool ActiveSelf;

    /// <summary>Parent component group for visibility management.</summary>
    private readonly ComponentGroup _componentGroup;

    /// <summary>
    /// Creates the root GameObject, anchored at the given position with a top-center pivot.
    /// </summary>
    /// <param name="name">The name of the root GameObject.</param>
    /// <param name="parent">Parent component group.</param>
    /// <param name="position">The position of the panel.</param>
    /// <param name="size">The size of the panel.</param>
    protected PanelComponent(string name, ComponentGroup parent, Vector2 position, Vector2 size) {
        _componentGroup = parent;

        GameObject = new GameObject(name);
        var rect = GameObject.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(position.x / 1920f, position.y / 1080f);
        rect.sizeDelta = size;
        rect.pivot = new Vector2(0.5f, 1f);
    }

    /// <summary>
    /// Registers the panel with its component group and parents it (inactive) to the UI root.
    /// Call once all children have been created.
    /// </summary>
    protected void Register() {
        _componentGroup.AddComponent(this);
        GameObject.transform.SetParent(UiManager.UiGameObject!.transform, false);
        GameObject.SetActive(false);
    }

    /// <summary>
    /// Shows the panel.
    /// </summary>
    public abstract void Show();

    /// <summary>
    /// Hides the panel.
    /// </summary>
    public abstract void Hide();

    /// <summary>
    /// Put the panel inside another one.
    /// </summary>
    /// <param name="parent">The panel to put it in.</param>
    /// <param name="top">The height of this panel's top, from the top of the other one (negative: below).</param>
    public void PlaceIn(Transform parent, float top) {
        var rect = GameObject.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, top);
    }

    /// <inheritdoc />
    public void SetGroupActive(bool groupActive) {
        if (GameObject == null) return;
        GameObject.SetActive(ActiveSelf && groupActive);
    }

    /// <inheritdoc />
    public void SetActive(bool active) {
        ActiveSelf = active;
        GameObject.SetActive(ActiveSelf && _componentGroup.IsActive());
    }

    /// <inheritdoc />
    public Vector2 GetPosition() {
        var position = GameObject.GetComponent<RectTransform>().anchorMin;
        return new Vector2(position.x * 1920f, position.y * 1080f);
    }

    /// <inheritdoc />
    public void SetPosition(Vector2 position) {
        var rect = GameObject.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(position.x / 1920f, position.y / 1080f);
    }

    /// <inheritdoc />
    public Vector2 GetSize() => GameObject.GetComponent<RectTransform>().sizeDelta;

    /// <summary>
    /// Creates a text object anchored to the top-center of its parent.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="pos">The position of the top of the text relative to the parent's top-center.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <param name="fontSize">The font size.</param>
    /// <param name="color">The text color.</param>
    /// <param name="alignment">The text alignment.</param>
    /// <returns>The created GameObject, not yet parented.</returns>
    protected static GameObject CreateText(
        string text,
        Vector2 pos,
        float width,
        float height,
        int fontSize,
        Color color,
        TextAnchor alignment = TextAnchor.MiddleCenter
    ) {
        var go = new GameObject("Text");
        var rect = go.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(pos.x, pos.y - height / 2f);
        rect.sizeDelta = new Vector2(width, height);

        var txt = go.AddComponent<Text>();
        txt.text = text;
        txt.font = Resources.FontManager.UIFontRegular;
        txt.fontSize = fontSize;
        txt.alignment = alignment;
        txt.color = color;

        return go;
    }

    /// <summary>
    /// Creates a simple button with a colored background and centered text.
    /// </summary>
    /// <param name="text">The button text.</param>
    /// <param name="pos">The position of the center relative to the parent's center.</param>
    /// <param name="size">The size.</param>
    /// <param name="onClick">The click callback.</param>
    /// <param name="bgColor">The background color, or null for the default.</param>
    /// <returns>The created GameObject, not yet parented.</returns>
    protected static GameObject CreateButton(
        string text,
        Vector2 pos,
        Vector2 size,
        Action onClick,
        Color? bgColor = null
    ) {
        var go = new GameObject("Button");
        var rect = go.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = pos;
        rect.sizeDelta = size;

        var bg = go.AddComponent<Image>();
        bg.color = bgColor ?? new Color(0.25f, 0.25f, 0.28f, 1f);

        var textGo = new GameObject("Text");
        var textRect = textGo.AddComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = Vector2.zero;
        textRect.offsetMax = Vector2.zero;
        var txt = textGo.AddComponent<Text>();
        txt.text = text;
        txt.font = Resources.FontManager.UIFontRegular;
        txt.fontSize = 14;
        txt.color = Color.white;
        txt.alignment = TextAnchor.MiddleCenter;
        textGo.transform.SetParent(go.transform, false);

        var btn = go.AddComponent<Button>();
        btn.targetGraphic = bg;
        btn.onClick.AddListener(onClick.Invoke);

        return go;
    }
}
