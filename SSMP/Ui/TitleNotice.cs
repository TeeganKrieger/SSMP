// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Util;
using UnityEngine;
using W = SSMP.Ui.World.WorldWidgets;

namespace SSMP.Ui;

/// <summary>
/// Why one is back on the title screen (or could not join): a line across the top of it. The
/// multiplayer menu takes it over as its own message. The chat line alone is small and in a corner.
/// </summary>
internal class TitleNotice {
    /// <summary>Seconds that it stays on show. Time on the way to the menu does not count.</summary>
    private const float ShownTime = 15f;

    private const float Width = 1500f;
    private const float Height = 96f;

    private float _left;
    private RectTransform? _box;

    /// <summary>What is on show, or empty.</summary>
    public string Message { get; private set; } = "";

    public void Show(string message) {
        Clear();
        Message = message;
        _left = ShownTime;
        TestEventLog.Log("title_notice", ("message", message));
    }

    public void Clear() {
        _left = 0f;
        Message = "";
        if (_box != null) Object.Destroy(_box.gameObject);
        _box = null;
    }

    /// <summary>Call every frame.</summary>
    /// <param name="onTitle">Whether the title screen itself is to be seen.</param>
    public void Update(bool onTitle) {
        if (_left <= 0f) return;

        if (!onTitle) {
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
        _box = W.Empty(UiManager.UiGameObject!.transform, "SSMP_TitleNotice", 0f, 0f, Width, Height);
        _box.anchorMin = _box.anchorMax = new Vector2(0.5f, 1f);
        _box.anchoredPosition = new Vector2(0f, -Height / 2f - 16f);
        var text = W.Paragraph(_box, Message, 0f, 0f, Width - 40f, Height - 8f, 38, W.Error);
        if (GameMenuLook.Load()?.EntryFont is { } font) text.font = font;
        // The title's picture behind it is bright in places
        var shadow = text.gameObject.AddComponent<UnityEngine.UI.Outline>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.9f);
        shadow.effectDistance = new Vector2(2f, -2f);
    }
}
