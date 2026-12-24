using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.World;

/// <summary>
/// The plain Unity objects of the world menus. Positions are in the 1920x1080 units of the canvas, from the middle of
/// the parent.
/// </summary>
internal static class WorldWidgets {
    public static readonly Color Gold = new(1f, 0.85f, 0.6f, 1f);
    public static readonly Color Plain = Color.white;
    public static readonly Color Faint = new(1f, 1f, 1f, 0.78f);
    public static readonly Color Disabled = new(1f, 1f, 1f, 0.4f);
    public static readonly Color Warning = new(1f, 0.65f, 0.25f, 1f);
    public static readonly Color Error = new(1f, 0.45f, 0.4f, 1f);

    public static readonly Color Dim = new(0f, 0f, 0f, 0.92f);
    public static readonly Color PanelColor = new(0.05f, 0.05f, 0.06f, 0.98f);
    public static readonly Color Edge = new(1f, 1f, 1f, 0.25f);
    public static readonly Color Item = new(0.11f, 0.11f, 0.12f, 1f);
    public static readonly Color ItemSelected = new(0.16f, 0.14f, 0.12f, 1f);
    public static readonly Color ItemFocused = new(0.3f, 0.22f, 0.13f, 1f);

    public static RectTransform Box(Transform parent, string name, float x, float y, float width, float height,
        Color color) {
        var rect = Empty(parent, name, x, y, width, height);
        var image = rect.gameObject.AddComponent<Image>();
        image.color = color;
        return rect;
    }

    public static RectTransform Empty(Transform parent, string name, float x, float y, float width, float height) {
        var obj = new GameObject(name);
        var rect = obj.AddComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(x, y);
        rect.sizeDelta = new Vector2(width, height);
        return rect;
    }

    /// <summary>A line around a box, inside it, so that it never leaves the box.</summary>
    public static void Frame(RectTransform box, Color color, float thickness = 2f) {
        var size = box.sizeDelta;
        Box(box, "Top", 0f, (size.y - thickness) / 2f, size.x, thickness, color);
        Box(box, "Bottom", 0f, -(size.y - thickness) / 2f, size.x, thickness, color);
        Box(box, "Left", -(size.x - thickness) / 2f, 0f, thickness, size.y, color);
        Box(box, "Right", (size.x - thickness) / 2f, 0f, thickness, size.y, color);
    }

    /// <summary>One line of text; what does not fit is cut off with dots. Names are never read as markup.</summary>
    public static Text Line(Transform parent, string content, float x, float y, float width, float height, int size,
        Color color, TextAnchor alignment = TextAnchor.MiddleCenter) {
        var text = Create(parent, x, y, width, height, size, color, alignment);
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        Fit(text, content, width);
        return text;
    }

    /// <summary>Text over several lines inside its box.</summary>
    public static Text Paragraph(Transform parent, string content, float x, float y, float width, float height,
        int size, Color color) {
        var text = Create(parent, x, y, width, height, size, color, TextAnchor.MiddleCenter);
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        // A name without spaces must not make the message run out of its box: it shrinks instead
        text.resizeTextForBestFit = true;
        text.resizeTextMinSize = 18;
        text.resizeTextMaxSize = size;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        text.text = content;
        return text;
    }

    public static void Fit(Text text, string content, float width) {
        text.text = content;
        if (text.preferredWidth <= width) return;

        var low = 0;
        var high = content.Length;
        while (low < high) {
            var middle = (low + high + 1) / 2;
            text.text = content.Substring(0, middle).TrimEnd() + "...";
            if (text.preferredWidth <= width) low = middle;
            else high = middle - 1;
        }

        text.text = content.Substring(0, low).TrimEnd() + "...";
    }

    private static Text Create(Transform parent, float x, float y, float width, float height, int size, Color color,
        TextAnchor alignment) {
        var rect = Empty(parent, "Text", x, y, width, height);
        var text = rect.gameObject.AddComponent<Text>();
        text.font = Resources.FontManager.UIFontRegular;
        text.fontSize = size;
        text.color = color;
        text.alignment = alignment;
        text.supportRichText = false;
        text.raycastTarget = false;
        return text;
    }
}
