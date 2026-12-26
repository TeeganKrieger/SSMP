// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Ui;

/// <summary>
/// Hides the game's title menu for as long as a screen of the mod lies over it, whatever the game does meanwhile: a
/// fade-in that ends late once left "Start Game" drawn over a lobby and usable. Nothing of the game's own fades is
/// touched: the entries are hidden by canvas groups of their own, the logo by switching its drawing off.
/// </summary>
internal class TitleCover {
    /// <summary>The groups that were hidden, with how they were before.</summary>
    private readonly Dictionary<CanvasGroup, (float Alpha, bool Interactable, bool Raycasts)> _groups = new();

    private readonly HashSet<Renderer> _renderers = [];
    private bool _acted;

    /// <summary>Call every frame.</summary>
    /// <param name="covered">Whether a screen of the mod lies over the title.</param>
    public void Update(bool covered) {
        var um = covered ? global::UIManager.instance : null;
        if (um == null) {
            Restore();
            return;
        }

        var screen = um.mainMenuScreen;
        if (screen != null) {
            if (!_acted && screen.gameObject.activeInHierarchy && screen.alpha > 0f) Act(screen);

            foreach (Transform child in screen.transform) {
                var group = child.GetComponent<CanvasGroup>();
                if (group == null) group = child.gameObject.AddComponent<CanvasGroup>();
                if (!_groups.ContainsKey(group)) {
                    _groups[group] = (group.alpha, group.interactable, group.blocksRaycasts);
                }

                group.alpha = 0f;
                group.interactable = false;
                group.blocksRaycasts = false;
            }

            // The game selects "Start Game" when its fade ends
            var events = EventSystem.current;
            var selected = events == null ? null : events.currentSelectedGameObject;
            if (selected != null && selected.transform.IsChildOf(screen.transform)) {
                events!.SetSelectedGameObject(null);
            }
        }

        if (um.gameTitle != null) Hide(um.gameTitle);
        if (um.subtitleFSM != null) {
            foreach (var renderer in um.subtitleFSM.GetComponentsInChildren<SpriteRenderer>(true)) Hide(renderer);
        }
    }

    private void Act(CanvasGroup screen) {
        _acted = true;
        var um = global::UIManager.instance;
        TestEventLog.Log("title_menu_covered", ("alpha", screen.alpha), ("state", um.menuState.ToString()));
        Logger.Info("The title menu showed under a menu of the mod, it is hidden until that one closes");
    }

    private void Hide(Renderer renderer) {
        if (!renderer.enabled) return;

        renderer.enabled = false;
        _renderers.Add(renderer);
    }

    private void Restore() {
        _acted = false;
        if (_groups.Count == 0 && _renderers.Count == 0) return;

        foreach (var pair in _groups.Where(p => p.Key != null)) {
            pair.Key.alpha = pair.Value.Alpha;
            pair.Key.interactable = pair.Value.Interactable;
            pair.Key.blocksRaycasts = pair.Value.Raycasts;
        }

        foreach (var renderer in _renderers.Where(r => r != null)) renderer.enabled = true;

        _groups.Clear();
        _renderers.Clear();
    }
}
