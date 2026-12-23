using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.Component;

/// <inheritdoc cref="ITextComponent" />
internal class TextComponent : Component, ITextComponent {
    /// <summary>
    /// The Unity Text component.
    /// </summary>
    private readonly Text _textObject;

    /// <summary>
    /// Small pictures inside the line of text.
    /// </summary>
    private readonly List<Image> _icons = [];

    public TextComponent(
        ComponentGroup componentGroup,
        Vector2 position,
        Vector2 size,
        string text,
        int fontSize,
        FontStyle fontStyle = FontStyle.Normal,
        TextAnchor alignment = TextAnchor.MiddleCenter,
        bool wrap = false
    ) : this(componentGroup, position, size, new Vector2(0.5f, 0.5f), text, fontSize, fontStyle, alignment, wrap) {
    }

    public TextComponent(
        ComponentGroup componentGroup,
        Vector2 position,
        Vector2 size,
        Vector2 pivot,
        string text,
        int fontSize,
        FontStyle fontStyle = FontStyle.Normal,
        TextAnchor alignment = TextAnchor.MiddleCenter,
        bool wrap = false
    ) : base(componentGroup, position, size) {
        _textObject = CreateTextObject(text, fontSize, fontStyle, alignment, pivot, wrap);
        AddSizeFitter();
        AddOutline();
    }

    /// <inheritdoc />
    public void SetText(string text) {
        _textObject.text = text;
    }

    /// <inheritdoc />
    public void SetColor(Color color) {
        _textObject.color = color;
        RefreshIcons();
    }

    /// <summary>
    /// Put a picture into the line, centred at the given distance from the left edge. It moves, hides and fades with
    /// the text.
    /// </summary>
    public void AddIcon(Sprite sprite, float x, float side) {
        var child = CreateChildObject(new Vector2(side, side));
        var image = child.AddComponent<Image>();
        image.sprite = sprite;
        image.preserveAspect = true;
        image.raycastTarget = false;

        var rect = image.rectTransform;
        rect.anchorMin = rect.anchorMax = new Vector2(0f, 0.5f);
        rect.anchoredPosition = new Vector2(x, 0f);

        _icons.Add(image);
        RefreshIcons();
    }

    /// <summary>
    /// Give the pictures the alpha of the text, and hide one whose sprite the game has unloaded (an image without a
    /// sprite draws a white box).
    /// </summary>
    public void RefreshIcons() {
        foreach (var image in _icons) {
            if (image == null) continue;

            image.enabled = image.sprite != null;
            image.color = new Color(1f, 1f, 1f, _textObject.color.a);
        }
    }

    /// <summary>
    /// Get the current color of the text.
    /// </summary>
    /// <returns>The color of the text.</returns>
    public Color GetColor() {
        return _textObject.color;
    }
    
    /// <summary>
    /// Gets the preferred width required to render the component's text without wrapping.
    /// </summary>
    /// <returns>The preferred width in pixels.</returns>
    /// <remarks>
    /// <para>
    /// <strong>NOTE:</strong> This method is currently unused by the ChatBox implementation.
    /// ChatBox performs dynamic text measurement on arbitrary strings during its wrapping algorithm,
    /// which requires direct use of <see cref="TextGenerator"/> with custom settings rather than
    /// querying an existing component's preferred width.
    /// </para>
    /// <para>
    /// This method is retained for potential future use cases where measuring the preferred width
    /// of an already-instantiated text component may be needed, such as:
    /// <list type="bullet">
    /// <item><description>Dynamic UI layout systems</description></item>
    /// <item><description>Tooltip sizing</description></item>
    /// <item><description>Button auto-sizing based on text content</description></item>
    /// </list>
    /// </para>
    /// </remarks>
    public float GetPreferredWidth() {
        var textGen = new TextGenerator();
        var settings = _textObject.GetGenerationSettings(_textObject.rectTransform.rect.size);
        return textGen.GetPreferredWidth(_textObject.text, settings);
    }

    /// <summary>
    /// Create the Unity Text object with all the parameters.
    /// </summary>
    /// <returns>The Unity <see cref="Text"/> object.</returns>
    private Text CreateTextObject(
        string text,
        int fontSize,
        FontStyle fontStyle,
        TextAnchor alignment,
        Vector2 pivot,
        bool wrap
    ) {
        var textObj = GameObject.AddComponent<Text>();
        
        textObj.supportRichText = true;
        textObj.text = text;
        textObj.font = Resources.FontManager.UIFontRegular;
        textObj.fontSize = fontSize;
        textObj.fontStyle = fontStyle;
        textObj.alignment = alignment;
        textObj.horizontalOverflow = wrap ? HorizontalWrapMode.Wrap : HorizontalWrapMode.Overflow;
        textObj.verticalOverflow = VerticalWrapMode.Overflow;
        textObj.rectTransform.pivot = pivot;
        textObj.raycastTarget = false; // do not block input
        
        return textObj;
    }

    /// <summary>
    /// Add a size fitter to the game object for this text.
    /// </summary>
    private void AddSizeFitter() {
        var sizeFitter = GameObject.AddComponent<ContentSizeFitter>();
        sizeFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        sizeFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
    }

    /// <summary>
    /// Add an outline to the text.
    /// </summary>
    private void AddOutline() {
        var outline = GameObject.AddComponent<Outline>();
        outline.effectColor = Color.black;
    }
}
