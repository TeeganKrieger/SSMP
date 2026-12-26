// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-23: Added small icons inside a text line that fade with it and are placed for the screen scale

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Sprites;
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
    private readonly List<Icon> _icons = [];

    private class Icon {
        public Image Image = null!;
        public string Through = "";
        public string Room = "";
        /// <summary>The offset of what is drawn from the middle of the sprite, which may have an empty border.</summary>
        public Vector2 Offset;
        /// <summary>The scale of the screen that the place was worked out for.</summary>
        public float Scale;
    }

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
    /// Put a picture into the line. It moves, hides and fades with the text.
    /// </summary>
    /// <param name="sprite">The picture.</param>
    /// <param name="through">The text up to and with the room kept for the picture, without tags.</param>
    /// <param name="room">The text that keeps the room, without tags.</param>
    /// <param name="side">How large what is drawn may be.</param>
    public void AddIcon(Sprite sprite, string through, string room, float side) {
        // The game's sprites often have a wide empty border: only what is drawn counts for the size
        var full = sprite.rect.size;
        var padding = DataUtility.GetPadding(sprite);
        var drawn = full - new Vector2(padding.x + padding.z, padding.y + padding.w);
        var factor = side / Mathf.Max(1f, Mathf.Max(drawn.x, drawn.y));

        var child = CreateChildObject(full * factor);
        var image = child.AddComponent<Image>();
        image.sprite = sprite;
        image.preserveAspect = true;
        image.raycastTarget = false;

        var rect = image.rectTransform;
        rect.anchorMin = rect.anchorMax = new Vector2(0f, 0.5f);

        _icons.Add(new Icon {
            Image = image, Through = through, Room = room,
            Offset = new Vector2(padding.x - padding.z, padding.y - padding.w) * (factor / 2f)
        });
        RefreshIcons();
    }

    /// <summary>
    /// Give the pictures the alpha of the text, and hide one whose sprite the game has unloaded (an image without a
    /// sprite draws a white box).
    /// </summary>
    public void RefreshIcons() {
        foreach (var icon in _icons) {
            var image = icon.Image;
            if (image == null) continue;

            PlaceIcon(icon);

            image.enabled = image.sprite != null;
            image.color = new Color(1f, 1f, 1f, _textObject.color.a);
        }
    }

    /// <summary>
    /// The letters are drawn for the pixels of the screen, so their widths do not simply scale with it: the place is
    /// measured the way the text itself is drawn, and again when the scale changes.
    /// </summary>
    private void PlaceIcon(Icon icon) {
        var scale = _textObject.pixelsPerUnit;
        if (scale <= 0f || Mathf.Approximately(scale, icon.Scale)) return;

        icon.Scale = scale;
        var settings = _textObject.GetGenerationSettings(Vector2.zero);
        settings.horizontalOverflow = HorizontalWrapMode.Overflow;
        var generator = new TextGenerator();
        var end = generator.GetPreferredWidth(icon.Through, settings) / scale;
        var room = generator.GetPreferredWidth(icon.Room, settings) / scale;
        icon.Image.rectTransform.anchoredPosition = new Vector2(end - room / 2f, 0f) - icon.Offset;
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
