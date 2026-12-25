using SSMP.Util;
using UnityEngine;
using W = SSMP.Ui.World.WorldWidgets;

namespace SSMP.Ui;

/// <summary>
/// Why one is back on the title screen (or could not join): a framed line across the top, where neither the title
/// screen nor the multiplayer menu has anything. The chat line alone is small and in a corner.
/// </summary>
internal class TitleNotice {
    /// <summary>Seconds that it stays on show. Time on the way to the menu does not count.</summary>
    private const float ShownTime = 15f;

    private const float Width = 1500f;
    private const float Height = 108f;

    private string _message = "";
    private float _left;
    private RectTransform? _box;

    public void Show(string message) {
        Clear();
        _message = message;
        _left = ShownTime;
        TestEventLog.Log("title_notice", ("message", message));
    }

    public void Clear() {
        _left = 0f;
        if (_box != null) Object.Destroy(_box.gameObject);
        _box = null;
    }

    /// <summary>Call every frame.</summary>
    public void Update(bool inMenu) {
        if (_left <= 0f) return;

        if (!inMenu) {
            if (_box != null) _box.gameObject.SetActive(false);
            return;
        }

        if (_box == null) Create();
        _box!.gameObject.SetActive(true);
        _box.SetAsLastSibling();
        _left -= Time.unscaledDeltaTime;
        if (_left <= 0f) Clear();
    }

    private void Create() {
        _box = W.Box(UiManager.UiGameObject!.transform, "SSMP_TitleNotice", 0f, 0f, Width, Height, W.PanelColor);
        _box.anchorMin = _box.anchorMax = new Vector2(0.5f, 1f);
        _box.anchoredPosition = new Vector2(0f, -Height / 2f - 8f);
        W.Frame(_box, W.Error, 4f);
        W.Paragraph(_box, _message, 0f, 0f, Width - 40f, Height - 8f, 36, W.Plain);
        // It must not take clicks from the menu under it
        foreach (var graphic in _box.GetComponentsInChildren<UnityEngine.UI.Graphic>()) graphic.raycastTarget = false;
    }
}
