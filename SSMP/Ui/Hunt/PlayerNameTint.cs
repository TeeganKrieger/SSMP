// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Ui.Hunt;

/// <summary>
/// Colours that the names over the players have in place of those of the server's teams. Names are unique on a server.
/// </summary>
internal static class PlayerNameTint {
    private static readonly Dictionary<string, Color> Colors = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The colour of this name, null where nothing is set for it.</summary>
    public static Color? Of(string name) => Colors.TryGetValue(name, out var color) ? color : null;

    public static void Set(IReadOnlyList<(string Name, Color Color)> players) {
        var same = players.Count == Colors.Count;
        foreach (var (name, color) in players) same &= Of(name) == color;
        if (same) return;

        var before = new HashSet<string>(Colors.Keys, StringComparer.OrdinalIgnoreCase);
        Colors.Clear();
        foreach (var (name, color) in players) Colors[name] = color;
        Repaint(before);
    }

    public static void Clear() {
        if (Colors.Count == 0) return;

        var before = new HashSet<string>(Colors.Keys, StringComparer.OrdinalIgnoreCase);
        Colors.Clear();
        Repaint(before);
    }

    /// <summary>The name tags that are there already; new ones ask when they are made.</summary>
    private static void Repaint(HashSet<string> before) {
        foreach (var text in Object.FindObjectsByType<TextMeshPro>(FindObjectsSortMode.None)) {
            if (text.gameObject.name != Game.Client.PlayerManager.UsernameObjectName) continue;

            if (Of(text.text) is { } color) text.color = color;
            else if (before.Contains(text.text)) text.color = Color.white;
        }
    }
}
