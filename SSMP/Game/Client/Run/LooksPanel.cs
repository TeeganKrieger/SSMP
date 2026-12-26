// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using InControl;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Run;

/// <summary>Cocoons that are only pretended, to try the looks out on the own hero.</summary>
internal class LooksTry {
    public const int Most = 4;

    public int Cocoons;
    public readonly float[] Fill = new float[Most];

    public void Clear() {
        Cocoons = 0;
        Array.Clear(Fill, 0, Fill.Length);
    }

    /// <summary>Silk for the first that is not full, as in play.</summary>
    public void Hit() {
        for (var i = 0; i < Cocoons; i++) {
            if (Fill[i] >= 1f) continue;

            Fill[i] = Mathf.Min(1f, Fill[i] + 1f / 12f);
            return;
        }
    }
}

/// <summary>
/// The window of <c>/debug looks</c> at the right edge: a tool to choose how carried cocoons look, used with the mouse
/// while the game goes on.
/// </summary>
internal class LooksPanel : MonoBehaviour {
    private const float Width = 340f;

    /// <summary>The height of the screen that the window is drawn for; it grows with the screen.</summary>
    private const float Height = 720f;

    public LooksTry Try = null!;
    public Action Take = null!;

    private Vector2 _scroll;
    private bool _wasVisible;
    private readonly List<PlayerAction> _muted = [];

    public bool Open { get; private set; }

    public void Toggle() {
        Open = !Open;
        if (Open) {
            _wasVisible = Cursor.visible;
        } else {
            Cursor.visible = _wasVisible;
            Unmute();
            Try.Clear();
        }
    }

    private static float Scale => Mathf.Max(0.5f, Screen.height / Height);

    private static Rect Window => new(Screen.width / Scale - Width - 8f, 8f, Width, Height - 16f);

    private void LateUpdate() {
        if (!Open) return;

        // The game hides the cursor again and again
        Cursor.visible = true;
        Cursor.lockState = CursorLockMode.None;

        var mouse = Input.mousePosition;
        var over = Window.Contains(new Vector2(mouse.x, Screen.height - mouse.y) / Scale);
        if (!over) Unmute();
        else if (_muted.Count == 0) Mute();
    }

    /// <summary>A click on the window is no attack: what is bound to the mouse is off while the pointer is on it.</summary>
    private void Mute() {
        var input = InputHandler.Instance == null ? null : InputHandler.Instance.inputActions;
        if (input == null) return;

        foreach (var action in input.Actions) {
            if (!action.Enabled || action.Bindings.All(b => b.BindingSourceType != BindingSourceType.MouseBindingSource)) {
                continue;
            }

            action.Enabled = false;
            _muted.Add(action);
        }
    }

    private void Unmute() {
        foreach (var action in _muted) action.Enabled = true;
        _muted.Clear();
    }

    private void OnDestroy() => Unmute();

    private void OnGUI() {
        if (!Open) return;

        try {
            var before = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(Scale, Scale, 1f));
            var window = Window;
            GUI.Box(window, GUIContent.none);
            GUI.Box(window, "Looks of carried cocoons (F7 closes)");
            GUILayout.BeginArea(new Rect(window.x + 8f, window.y + 24f, window.width - 16f, window.height - 32f));
            _scroll = GUILayout.BeginScrollView(_scroll);
            Contents();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
            GUI.matrix = before;
        } catch (ArgumentException) {
            // The layout changed between two passes of the same frame
        } catch (Exception e) {
            Logger.Warn($"The window of the looks failed: {e.Message}");
            Toggle();
        }
    }

    private void Contents() {
        var looks = LooksSettings.Current;
        GUI.changed = false;

        GUILayout.Label("Tried out on your hero: cocoons carried");
        Try.Cocoons = GUILayout.Toolbar(Try.Cocoons, ["0", "1", "2", "3", "4"]);
        for (var i = 0; i < Try.Cocoons; i++) Try.Fill[i] = Slider($"fill {i + 1}", Try.Fill[i], 0f, 1f);
        GUILayout.BeginHorizontal();
        var take = GUILayout.Button("take");
        var hit = GUILayout.Button("hit");
        GUILayout.EndHorizontal();
        // The tries are not kept: only what follows is a change
        GUI.changed = false;

        GUILayout.Label("Aura while carrying");
        looks.CarryAura = Choice(looks.CarryAura, LooksSettings.Auras);
        GUILayout.Label("Colour while carrying");
        looks.CarryColour = Choice(looks.CarryColour, LooksSettings.CarryColours);
        if (looks.CarryColour == "own") Rgb(looks.CarryOwn);

        GUILayout.Label("Aura when full");
        looks.FullAura = Choice(looks.FullAura, LooksSettings.Auras);
        GUILayout.Label("Colour when full");
        looks.FullColour = Choice(looks.FullColour, LooksSettings.FullColours);
        if (looks.FullColour == "own") Rgb(looks.FullOwn);
        looks.MixOver = GUILayout.Toggle(looks.MixOver, "mix over as the cocoon fills");

        looks.Amount = Slider("amount", looks.Amount, 0.2f, 3f);
        looks.Size = Slider("size", looks.Size, 0.4f, 2.5f);
        looks.Opacity = Slider("opacity", looks.Opacity, 0.1f, 2f);
        looks.Speed = Slider("speed", looks.Speed, 0.2f, 3f);
        looks.Rim = Slider("pale rim", looks.Rim, 0f, 3f);

        GUILayout.Label("Indicator");
        looks.Indicator = 1 + GUILayout.SelectionGrid(looks.Indicator - 1, LooksSettings.Indicators, 2);
        looks.IndicatorSize = Slider("size", looks.IndicatorSize, 0.4f, 2.5f);
        looks.OffsetX = Slider("right", looks.OffsetX, -4f, 8f);
        looks.OffsetY = Slider("up", looks.OffsetY, -4f, 2f);

        if (GUI.changed) LooksSettings.Changed();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Copy settings")) GUIUtility.systemCopyBuffer = looks.Describe();
        if (GUILayout.Button("Reset")) LooksSettings.Reset();
        GUILayout.EndHorizontal();

        if (take) Take();
        if (hit) Try.Hit();
    }

    private static string Choice(string now, string[] all) {
        var index = System.Math.Max(0, Array.IndexOf(all, now));
        return all[GUILayout.SelectionGrid(index, all, all.Length > 4 ? 2 : all.Length)];
    }

    private static float Slider(string name, float value, float least, float most) {
        GUILayout.BeginHorizontal();
        GUILayout.Label($"{name} {value:0.00}", GUILayout.Width(110f));
        value = GUILayout.HorizontalSlider(value, least, most);
        GUILayout.EndHorizontal();
        return value;
    }

    private static void Rgb(float[] colour) {
        colour[0] = Slider("red", colour[0], 0f, 1f);
        colour[1] = Slider("green", colour[1], 0f, 1f);
        colour[2] = Slider("blue", colour[2], 0f, 1f);
    }
}
