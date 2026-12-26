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

    /// <summary>Taken from a cocoon that was laid down to try it: carried on when the window closes.</summary>
    public bool Real;

    public readonly float[] Fill = new float[Most];

    /// <summary>Filling the first at a steady pace, with one spill in between.</summary>
    private const float PlaySeconds = 8f;

    private float _played = -1f, _set;

    public void Play() {
        Cocoons = System.Math.Max(1, Cocoons);
        _played = 0f;
        Fill[0] = _set = 0f;
    }

    public void Tick(float passed) {
        if (_played < 0f) return;

        // Set by hand meanwhile: the hand wins
        if (Cocoons < 1 || !Mathf.Approximately(Fill[0], _set)) {
            _played = -1f;
            return;
        }

        // Up to two thirds, a third spilled, then on to full
        _played += passed;
        var value = _played * (4f / 3f) / PlaySeconds;
        if (value > 0.65f) value -= 1f / 3f;
        Fill[0] = _set = Mathf.Min(1f, value);
        if (Fill[0] >= 1f) _played = -1f;
    }

    public void Clear() {
        _played = -1f;
        Real = false;
        Cocoons = 0;
        Array.Clear(Fill, 0, Fill.Length);
    }

    /// <summary>What a hit taken spills, as in play.</summary>
    public void Spill() {
        if (Real && Fill[0] < 1f) Fill[0] = Mathf.Max(0f, Fill[0] - 0.1f);
    }

    /// <summary>Silk for the first that is not full, as in play.</summary>
    public void Hit() {
        for (var i = 0; i < Cocoons; i++) {
            if (Fill[i] >= 1f) continue;

            // Twelve are full: in twelfths, or the sum stays a hair below
            Fill[i] = Mathf.Min(1f, (Mathf.Round(Fill[i] * 12f) + 1f) / 12f);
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
    public Action Lay = null!;

    private static readonly string[] Tabs = ["Aura", "Colors", "Indicator", "Cocoons", "Infested"];

    /// <summary>The words shown for the ids, which stay in the log and the commands.</summary>
    private static readonly Dictionary<string, string> Words = new() {
        ["ribbon"] = "Silk ribbon", ["outline-fill"] = "Outline", ["tornado"] = "Silk tornado", ["tornado-tight"] = "Silk tornado, tight", ["brew"] = "Flea brew", ["brew-dense"] = "Flea brew, dense",
        ["brew-poison"] = "Flea brew, poison", ["none"] = "None", ["charge-faint"] = "Charge glow, faint", ["charge-strong"] = "Charge glow, strong",
        ["silk-threads"] = "Silk threads, short", ["silk-long"] = "Silk threads, long", ["wisps"] = "Smoke, light",
        ["wisps-dense"] = "Smoke, dense", ["thread"] = "Black thread", ["thread-pulse"] = "Black thread, pulsing",
        ["thread-pooled"] = "Black thread, pooled", ["icons"] = "Small icons", ["ring"] = "Ring around the crest",
        ["second bar"] = "Second silk bar", ["hanging"] = "Hanging cocoons", ["at the hero"] = "Above the head",
        ["aura only"] = "Aura only", ["masks"] = "Heads with names", ["black"] = "Black", ["steel"] = "Steel",
        ["gold"] = "Gold", ["green"] = "Green", ["own"] = "My own", ["white"] = "White",
        ["silver"] = "Silver", ["dark steel"] = "Dark steel", ["bronze"] = "Bronze", ["game"] = "The game's own", ["off"] = "Off"
    };

    /// <summary>An id without words is shown as it is: a missing one closed the window.</summary>
    private static string Word(string id) => Words.TryGetValue(id, out var word) ? word : id;

    private int _tab = 3, _picked = 3;
    private Vector2 _scroll;
    private bool _wasVisible;
    private readonly List<PlayerAction> _muted = [];

    public bool Open { get; private set; }

    private bool _opened;

    public void Toggle() {
        Open = !Open;
        if (Open) {
            // The first time, so that something is seen at once
            if (!_opened) Try.Cocoons = System.Math.Max(1, Try.Cocoons);
            _opened = true;
            _wasVisible = Cursor.visible;
        } else {
            Cursor.visible = _wasVisible;
            Unmute();
            if (!Try.Real) Try.Clear();
        }
    }

    private static float Scale => Mathf.Max(0.5f, Screen.height / Height);

    private static Rect Window => new(Screen.width / Scale - Width - 8f, 8f, Width, Height - 16f);

    private void LateUpdate() {
        if (!Open) return;

        Try.Tick(Time.unscaledDeltaTime);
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
            // Only between two frames, so that both passes of one see the same
            if (Event.current.type == EventType.Layout) _tab = _picked;
            GUILayout.BeginArea(new Rect(window.x + 8f, window.y + 24f, window.width - 16f, window.height - 32f));
            Contents();
            GUILayout.EndArea();
            GUI.matrix = before;
        } catch (ArgumentException) {
            // The layout changed between two passes of the same frame
        } catch (Exception e) {
            Logger.Warn($"The window of the looks failed: {e.Message}");
            Toggle();
            // Otherwise it would open on the page that failed
            _tab = _picked = 3;
        }
    }

    private void Contents() {
        var looks = LooksSettings.Current;
        _picked = GUILayout.Toolbar(_picked, Tabs);
        GUILayout.Space(8f);
        GUI.changed = false;
        // Some pages are longer than the window
        _scroll = GUILayout.BeginScrollView(_scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar);

        var take = false;
        var hit = false;
        var lay = false;
        switch (_tab) {
            case 0:
                GUILayout.Label("Aura while carrying");
                looks.CarryAura = Choice(looks.CarryAura, LooksSettings.Auras, looks.CarryColour == "black");
                GUILayout.Label("Aura when full");
                looks.FullAura = Choice(looks.FullAura, LooksSettings.Auras, false);
                GUILayout.Space(8f);
                AuraSliders(looks);
                break;
            case 1:
                GUILayout.Label("Color while carrying");
                looks.CarryColour = Choice(looks.CarryColour, LooksSettings.CarryColours, false);
                if (looks.CarryColour == "own") Rgb(looks.CarryOwn);
                GUILayout.Space(8f);
                GUILayout.Label("Color when full");
                looks.FullColour = Choice(looks.FullColour, LooksSettings.FullColours, false);
                if (looks.FullColour == "own") Rgb(looks.FullOwn);
                GUILayout.Space(8f);
                looks.MixOver = GUILayout.Toggle(looks.MixOver, "Change over slowly as the cocoon fills");
                break;
            case 2:
                looks.Indicator = 1 + GUILayout.SelectionGrid(
                    looks.Indicator - 1, LooksSettings.Indicators.Select(Word).ToArray(), 1
                );
                GUILayout.Space(8f);
                GUILayout.Label("Size and place of this one");
                var chosen = looks.Indicator - 1;
                looks.Sizes[chosen] = Slider("Size", looks.Sizes[chosen], 0.4f, 2.5f);
                looks.Rights[chosen] = Slider("Right", looks.Rights[chosen], -4f, 8f);
                looks.Ups[chosen] = Slider("Up", looks.Ups[chosen], -4f, 2f);
                break;
            case 4:
                GUILayout.Label("The silk bar and Bind of a carrier until the cocoon is full");
                looks.InfestColour = Choice(looks.InfestColour, LooksSettings.InfestColours, false);
                GUILayout.Space(8f);
                GUI.enabled = LooksSettings.TryBind != null;
                if (GUILayout.Button("Try the Bind")) LooksSettings.TryBind?.Invoke();
                GUI.enabled = true;
                break;
            default:
                lay = GUILayout.Button("Lay a cocoon next to me, to break it");
                GUILayout.Label("Try it on your hero: cocoons carried");
                Try.Cocoons = GUILayout.Toolbar(Try.Cocoons, ["0", "1", "2", "3", "4"]);
                for (var i = 0; i < Try.Cocoons; i++) {
                    Try.Fill[i] = Slider($"Silk in {i + 1}", Try.Fill[i], 0f, 1f);
                }

                if (GUILayout.Button("Play filling")) Try.Play();
                take = GUILayout.Button("Take one more");
                hit = GUILayout.Button("Add silk, like one hit");
                // The tries are not kept
                GUI.changed = false;
                break;
        }

        if (GUI.changed) LooksSettings.Changed();

        GUILayout.EndScrollView();
        GUILayout.FlexibleSpace();
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Copy settings")) GUIUtility.systemCopyBuffer = looks.Describe();
        if (GUILayout.Button("Reset")) LooksSettings.Reset();
        GUILayout.EndHorizontal();

        if (take) Take();
        if (lay) Lay();
        if (hit) Try.Hit();
    }

    /// <summary>Only those that do something for one of the two chosen auras.</summary>
    private static void AuraSliders(LooksSettings looks) {
        var chosen = new[] { looks.CarryAura, looks.FullAura };
        if (chosen.All(a => a == "none")) return;

        var brew = chosen.Any(BrewAura.Is);
        var whirl = chosen.Any(a => a.StartsWith("tornado"));
        var ribbon = chosen.Contains("ribbon");
        var quiet = chosen.Any(ProgressAura.Is);
        // What the other auras have in common: copies of effects and loose silk
        var other = chosen.Any(a => a != "none" && !BrewAura.Is(a) && !a.StartsWith("tornado") && !ProgressAura.Is(a));
        var moving = brew || whirl || other;
        var outline = chosen.Contains("outline-fill");

        if (moving) looks.Amount = Slider("Amount", looks.Amount, 0.2f, 3f);
        if (outline) looks.OutlineWidth = Slider("Width", looks.OutlineWidth, 0.5f, 2f);
        if (moving || ribbon) looks.Size = Slider(brew && !whirl && !other ? "Particle size" : "Size", looks.Size, 0.4f, 2.5f);
        looks.Opacity = Slider("Strength", looks.Opacity, 0.1f, 2f);
        if (moving) looks.Speed = Slider("Speed", looks.Speed, 0.2f, 3f);

        if (brew) {
            looks.BrewLength = Slider("Trail length", looks.BrewLength, 0.2f, 3f);
            looks.BrewSpread = Slider("Spread", looks.BrewSpread, 0.2f, 3f);
            var trails = looks.BrewTrails ?? BrewAura.GameTrails;
            var chosenTrails = GUILayout.Toggle(trails, "Trail behind her");
            if (chosenTrails != trails) looks.BrewTrails = chosenTrails;
            looks.FlashCarrying = GUILayout.Toggle(looks.FlashCarrying, "Flash her sprite while carrying");
            looks.FlashFull = GUILayout.Toggle(looks.FlashFull, "Flash her sprite when full");
            looks.BrewThreads = GUILayout.Toggle(looks.BrewThreads, "Silk threads as well");
            if (looks.BrewThreads) looks.ThreadCount = Slider("Threads", looks.ThreadCount, 0.1f, 2f);
        }

        var silk = whirl || brew && looks.BrewThreads;
        if (silk || ribbon) looks.Thick = Slider("Thread", looks.Thick, 0.5f, 4f);
        // The rim of the whirl, or the pale puffs around a dark copy
        if (silk || quiet || other && looks.Carry.maxColorComponent < 0.4f) {
            looks.Rim = Slider("Pale edge", looks.Rim, 0f, 3f);
        }
    }

    private static string Choice(string now, string[] all, bool black) {
        var index = System.Math.Max(0, Array.IndexOf(all, now));
        var names = all.Select(id => black && id.StartsWith("wisps") ? "Black " + Word(id).ToLowerInvariant() : Word(id))
                       .ToArray();
        return all[GUILayout.SelectionGrid(index, names, all.Length > 2 ? 2 : all.Length)];
    }

    private static float Slider(string name, float value, float least, float most) {
        GUILayout.BeginHorizontal();
        GUILayout.Label($"{name} {value:0.00}", GUILayout.Width(110f));
        value = GUILayout.HorizontalSlider(value, least, most);
        GUILayout.EndHorizontal();
        return value;
    }

    private static void Rgb(float[] colour) {
        colour[0] = Slider("Red", colour[0], 0f, 1f);
        colour[1] = Slider("Green", colour[1], 0f, 1f);
        colour[2] = Slider("Blue", colour[2], 0f, 1f);
    }
}
