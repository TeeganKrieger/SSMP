// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using System.Reflection;
using SSMP.Util;
using TMProOld;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The game's own prompt over a thing one can act on ("Claim" over the dead of a crest), with our word over a body.
/// </summary>
internal class BindPrompt {
    private const float Height = 2.3f;

    private PromptMarker? _marker;
    private string _scene = "";
    private bool _broken;

    /// <summary>Show it over a body. False if the game's prompt is not to be had.</summary>
    public bool Show(Transform body) {
        if (_broken) return false;
        if (_marker != null && _scene == SceneUtil.GetCurrentSceneName() && _marker.IsVisible) return true;

        try {
            var manager = Resources.FindObjectsOfTypeAll<InteractManager>()
                                   .FirstOrDefault(m => m.gameObject.scene.IsValid());
            var prefab = manager == null ? null : Field<PromptMarker>(manager, "interactPromptPrefab");
            if (prefab == null) return false;

            var marker = prefab.Spawn();
            // Its own words are from the game's sheet, which has none for this
            var label = Field<TMP_Text>(marker, "label");
            if (label != null) label.text = Texts.Get("cocoons.bind_marker");
            marker.SetOwner(body.gameObject);
            marker.SetFollowing(body, Vector3.up * Height);
            marker.Show();
            _marker = marker;
            _scene = SceneUtil.GetCurrentSceneName();
            return true;
        } catch (Exception e) {
            Logger.Warn($"Could not show the prompt over a body: {e.Message}");
            _broken = true;
            return false;
        }
    }

    public void Hide() {
        var marker = _marker;
        _marker = null;
        // After a change of room it is back in the game's pool and may be another's by now
        if (marker == null || _scene != SceneUtil.GetCurrentSceneName()) return;

        try {
            if (marker.IsVisible) marker.Hide();
        } catch (Exception e) {
            Logger.Warn($"Could not take the prompt over a body away: {e.Message}");
        }
    }

    private static T? Field<T>(object owner, string name) where T : class => owner.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(owner) as T;
}
