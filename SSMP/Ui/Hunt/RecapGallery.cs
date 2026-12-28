// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using W = SSMP.Ui.World.WorldWidgets;
using Object = UnityEngine.Object;

namespace SSMP.Ui.Hunt;

/// <summary>A tool: pictures of the game with their names side by side, to choose the icons of the recap from.</summary>
internal static class RecapGallery {
    private const int PerLine = 8;
    private const float Cell = 230f;

    private static GameObject? _root;

    public static string Show(string names) {
        if (_root != null) Object.Destroy(_root);
        var wanted = names.Split([';'], StringSplitOptions.RemoveEmptyEntries);
        if (wanted.Length == 0) return "hidden";

        var rect = W.Box(UiManager.UiGameObject!.transform, "SSMP_Gallery", 0f, 0f, PerLine * Cell, 1000f,
            new Color(0.1f, 0.1f, 0.12f, 1f));
        _root = rect.gameObject;
        _root.AddComponent<Canvas>().overrideSorting = true;
        _root.GetComponent<Canvas>().sortingOrder = 30000;
        var missing = 0;
        for (var i = 0; i < wanted.Length; i++) {
            var x = (i % PerLine - (PerLine - 1) / 2f) * Cell;
            var y = 380f - i / PerLine * Cell;
            var sprite = RecapIcons.Picture(wanted[i]);
            if (sprite == null) missing++;
            else {
                var image = W.Box(rect, "Picture", x, y, 150f, 150f, Color.white).GetComponent<Image>();
                image.sprite = sprite;
                image.preserveAspect = true;
            }

            W.Line(rect, wanted[i].Length > 26 ? wanted[i].Substring(wanted[i].Length - 26) : wanted[i], x, y - 95f,
                Cell - 6f, 26f, 17, Color.white);
        }

        return $"shown {wanted.Length}, missing {missing}: " +
               string.Join(";", wanted.Where(n => RecapIcons.Picture(n) == null));
    }
}
