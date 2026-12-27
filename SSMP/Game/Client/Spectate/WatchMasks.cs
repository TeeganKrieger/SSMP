// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Spectate;

/// <summary>
/// The darkness that hides parts of a room is lifted by the own hero walking into its triggers. While watching, the
/// hero is far away: what is watched lifts it instead.
/// </summary>
internal class WatchMasks {
    private const float FadeSeconds = 0.5f;

    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;

    private static readonly FieldInfo? AllField = typeof(MaskerBase).GetField("_maskerList", Hidden);
    private static readonly FieldInfo? InsideField = typeof(Remasker).GetField("isInside", Hidden);
    private static readonly MethodInfo? EnterMethod = typeof(Remasker).GetMethod("Entered", Hidden);
    private static readonly FieldInfo? UncoveredField = typeof(Unmasker).GetField("isUncovered", Hidden);

    private readonly Dictionary<MaskerBase, Collider2D[]> _triggers = new();

    /// <summary>Those that were opened here, to be closed at the end.</summary>
    private readonly HashSet<MaskerBase> _opened = [];

    /// <summary>Open what a hero at this point would have open, close the rest.</summary>
    public void Follow(Vector2 point) {
        if (AllField?.GetValue(null) is not List<MaskerBase> all) return;

        try {
            foreach (var masker in all) {
                if (masker == null || masker is not (Remasker or Unmasker)) continue;

                if (!_triggers.TryGetValue(masker, out var triggers)) {
                    _triggers[masker] = triggers = masker.GetComponents<Collider2D>();
                }

                var inside = false;
                foreach (var trigger in triggers) {
                    inside |= trigger != null && trigger.enabled && trigger.OverlapPoint(point);
                }

                if (masker is Remasker remasker) {
                    if (InsideField?.GetValue(remasker) is not bool was || was == inside) continue;

                    if (inside) {
                        EnterMethod?.Invoke(remasker, null);
                        _opened.Add(remasker);
                    } else {
                        remasker.Exited(false);
                    }
                } else if (inside && !_opened.Contains(masker) && UncoveredField?.GetValue(masker) is false) {
                    // As in the game it stays open. Not uncovered for good: no secret found, nothing to save
                    masker.FadeTo(0f, FadeSeconds);
                    _opened.Add(masker);
                }
            }
        } catch (Exception e) {
            Logger.Warn($"Could not lift the darkness of the watched room: {e.Message}");
        }
    }

    /// <summary>Close what was opened here, as far as its room is still there.</summary>
    public void Restore() {
        try {
            foreach (var masker in _opened) {
                if (masker == null) continue;

                if (masker is Remasker remasker) {
                    if (InsideField?.GetValue(remasker) is true) remasker.Exited(false);
                } else {
                    masker.FadeTo(1f, 0f);
                }
            }
        } catch (Exception e) {
            Logger.Warn($"Could not put the darkness of the watched room back: {e.Message}");
        }

        _opened.Clear();
        _triggers.Clear();
    }
}
