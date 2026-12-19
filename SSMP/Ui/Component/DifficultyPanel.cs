using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Settings;
using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.Component;

/// <summary>
/// A modal panel in the multiplayer connect menu for choosing the local player's own difficulty (assist) profile.
/// Shows a preset selector and a stepper for every individual setting, plus reset/cancel/save buttons. Values can
/// only be changed in steps from a fixed list, and are additionally clamped by <see cref="DifficultyProfile"/>, so no
/// invalid value can be entered.
/// </summary>
internal class DifficultyPanel : PanelComponent {
    /// <summary>Height of the header text.</summary>
    private const float HeaderHeight = 30f;

    /// <summary>Height of each setting row.</summary>
    private const float RowHeight = 34f;

    /// <summary>Vertical spacing between rows.</summary>
    private const float RowSpacing = 6f;

    /// <summary>Height of the action buttons.</summary>
    private const float ButtonHeight = 40f;

    /// <summary>Padding around the panel edges and between buttons.</summary>
    private const float Padding = 10f;

    /// <summary>Width of the value text between the step buttons.</summary>
    private const float ValueWidth = 90f;

    /// <summary>Size of the step buttons.</summary>
    private const float StepButtonSize = 28f;

    /// <summary>Color for values that differ from normal game behaviour.</summary>
    private static readonly Color ModifiedColor = new(0.5f, 1f, 0.5f, 1f);

    /// <summary>The preset names in the order the preset selector cycles through them.</summary>
    private static readonly string[] Presets = DifficultyProfile.PresetNames.ToArray();

    /// <summary>The profile being edited. Only stored when Save is pressed.</summary>
    private DifficultyProfile _profile = new();

    /// <summary>Callbacks that refresh the displayed values from <see cref="_profile"/>.</summary>
    private readonly List<Action> _refreshers = [];

    /// <summary>Callback invoked with the edited profile when Save is pressed.</summary>
    private Action<DifficultyProfile>? _onSave;

    /// <summary>Callback invoked when Cancel is pressed.</summary>
    private Action? _onCancel;

    /// <summary>
    /// Whether the player adopts the host's story progress into their own save (decision D1). Only stored when Save
    /// is pressed.
    /// </summary>
    public bool AdoptStory { get; private set; }

    /// <summary>
    /// Creates a new difficulty panel.
    /// </summary>
    /// <param name="parent">Parent component group.</param>
    /// <param name="position">Position of the top-center of the panel.</param>
    /// <param name="size">Panel size.</param>
    public DifficultyPanel(
        ComponentGroup parent,
        Vector2 position,
        Vector2 size
    ) : base("DifficultyPanel", parent, position, size) {
        var currentY = 0f;

        var header = CreateText(
            "DIFFICULTY",
            new Vector2(0f, currentY),
            size.x,
            HeaderHeight,
            18,
            new Color(1f, 0.85f, 0.6f, 1f)
        );
        header.transform.SetParent(GameObject.transform, false);
        currentY -= HeaderHeight + RowSpacing;

        AddStepRow(
            "Preset",
            size.x,
            ref currentY,
            step => StepPreset(step),
            () => (Capitalize(_profile.Preset), _profile.Preset != DifficultyProfile.NormalPresetName)
        );
        currentY -= RowSpacing;

        AddStepRow(
            "Damage taken",
            size.x,
            ref currentY,
            step => _profile.SetDamageTaken(
                DifficultyProfile.Step(DifficultyProfile.DamageTakenSteps, _profile.DamageTakenMultiplier, step)
            ),
            () => (FormatPercent(_profile.DamageTakenMultiplier), !IsOne(_profile.DamageTakenMultiplier))
        );
        AddStepRow(
            "Max damage per hit",
            size.x,
            ref currentY,
            step => _profile.SetMaxDamagePerHit((int) DifficultyProfile.Step(
                DifficultyProfile.MaxDamagePerHitSteps, _profile.MaxDamagePerHit, step
            )),
            () => (
                _profile.MaxDamagePerHit == 0
                    ? "No cap"
                    : $"{_profile.MaxDamagePerHit} mask{(_profile.MaxDamagePerHit == 1 ? "" : "s")}",
                _profile.MaxDamagePerHit != 0
            )
        );
        AddStepRow(
            "Damage dealt",
            size.x,
            ref currentY,
            step => _profile.SetDamageDealt(
                DifficultyProfile.Step(DifficultyProfile.DamageDealtSteps, _profile.DamageDealtMultiplier, step)
            ),
            () => (FormatPercent(_profile.DamageDealtMultiplier), !IsOne(_profile.DamageDealtMultiplier))
        );
        AddStepRow(
            "Hazard protection",
            size.x,
            ref currentY,
            _ => _profile.SetHazardProtection(!_profile.HazardProtection),
            () => (_profile.HazardProtection ? "On" : "Off", _profile.HazardProtection)
        );
        AddStepRow(
            "Invulnerability time",
            size.x,
            ref currentY,
            step => _profile.SetInvulnerability(
                DifficultyProfile.Step(DifficultyProfile.InvulnerabilitySteps, _profile.InvulnerabilityMultiplier, step)
            ),
            () => (FormatPercent(_profile.InvulnerabilityMultiplier), !IsOne(_profile.InvulnerabilityMultiplier))
        );
        AddStepRow(
            "Adopt host's story",
            size.x,
            ref currentY,
            _ => AdoptStory = !AdoptStory,
            () => (AdoptStory ? "On" : "Off", AdoptStory)
        );
        currentY -= RowSpacing;

        // Buttons row: reset, cancel, save
        var buttonRow = CreateRow("Buttons", size.x, currentY, ButtonHeight);
        var buttonWidth = (size.x - Padding * 4) / 3f;
        var buttonStep = buttonWidth + Padding;

        CreateButton(
            "RESET",
            new Vector2(-buttonStep, 0f),
            new Vector2(buttonWidth, ButtonHeight),
            () => {
                _profile = new DifficultyProfile();
                AdoptStory = false;
                Refresh();
            },
            new Color(0.4f, 0.4f, 0.4f, 1f)
        ).transform.SetParent(buttonRow.transform, false);
        CreateButton(
            "CANCEL",
            Vector2.zero,
            new Vector2(buttonWidth, ButtonHeight),
            () => _onCancel?.Invoke(),
            new Color(0.4f, 0.4f, 0.4f, 1f)
        ).transform.SetParent(buttonRow.transform, false);
        CreateButton(
            "SAVE",
            new Vector2(buttonStep, 0f),
            new Vector2(buttonWidth, ButtonHeight),
            () => _onSave?.Invoke(_profile.Clone()),
            new Color(0.2f, 0.6f, 0.3f, 1f)
        ).transform.SetParent(buttonRow.transform, false);

        Refresh();
        Register();
    }

    /// <summary>
    /// The total height that the panel needs for its content.
    /// </summary>
    public static float RequiredHeight =>
        HeaderHeight + RowSpacing + 7 * (RowHeight + RowSpacing) + 2 * RowSpacing + ButtonHeight;

    #region Public API

    /// <summary>
    /// Sets the callback invoked with the edited profile when Save is pressed.
    /// </summary>
    /// <param name="callback">The callback.</param>
    public void SetOnSave(Action<DifficultyProfile> callback) => _onSave = callback;

    /// <summary>
    /// Sets the callback invoked when Cancel is pressed.
    /// </summary>
    /// <param name="callback">The callback.</param>
    public void SetOnCancel(Action callback) => _onCancel = callback;

    /// <summary>
    /// Set the profile to edit. A copy is edited, so the given profile is never modified.
    /// </summary>
    /// <param name="profile">The profile.</param>
    public void SetProfile(DifficultyProfile profile, bool adoptStory = false) {
        AdoptStory = adoptStory;
        _profile = profile.Clone();
        _profile.Sanitize();
        Refresh();
    }

    /// <summary>
    /// Whether the panel is currently open.
    /// </summary>
    public bool IsOpen => ActiveSelf;

    /// <inheritdoc />
    public override void Show() {
        GameObject.SetActive(true);
        ActiveSelf = true;
    }

    /// <inheritdoc />
    public override void Hide() {
        GameObject.SetActive(false);
        ActiveSelf = false;
    }

    #endregion

    #region Private Helpers

    /// <summary>
    /// Add a row with a label on the left and a "&lt; value &gt;" stepper on the right.
    /// </summary>
    /// <param name="label">The label text.</param>
    /// <param name="width">The width of the panel.</param>
    /// <param name="currentY">The current y position, moved down by the row.</param>
    /// <param name="onStep">Callback with -1 or +1 when a step button is pressed.</param>
    /// <param name="getValue">Function returning the value text and whether it differs from normal.</param>
    private void AddStepRow(
        string label,
        float width,
        ref float currentY,
        Action<int> onStep,
        Func<(string Text, bool Modified)> getValue
    ) {
        var labelGo = CreateText(
            label,
            new Vector2(-width / 4f + Padding / 2f, currentY),
            width / 2f - Padding,
            RowHeight,
            14,
            Color.white,
            TextAnchor.MiddleLeft
        );
        labelGo.transform.SetParent(GameObject.transform, false);

        var row = CreateRow(label, width / 2f, currentY, RowHeight);
        row.GetComponent<RectTransform>().anchoredPosition = new Vector2(width / 4f, currentY - RowHeight / 2f);

        var stepOffset = ValueWidth / 2f + StepButtonSize / 2f + 4f;
        CreateButton(
            "<",
            new Vector2(-stepOffset, 0f),
            new Vector2(StepButtonSize, StepButtonSize),
            () => {
                onStep(-1);
                Refresh();
            }
        ).transform.SetParent(row.transform, false);

        // The value text is centered in the row, its y position is relative to the row's top
        var valueGo = CreateText("", Vector2.zero, ValueWidth, RowHeight, 14, Color.white);
        valueGo.transform.SetParent(row.transform, false);
        var valueText = valueGo.GetComponent<Text>();

        CreateButton(
            ">",
            new Vector2(stepOffset, 0f),
            new Vector2(StepButtonSize, StepButtonSize),
            () => {
                onStep(1);
                Refresh();
            }
        ).transform.SetParent(row.transform, false);

        _refreshers.Add(() => {
            var (text, modified) = getValue();
            valueText.text = text;
            valueText.color = modified ? ModifiedColor : Color.white;
        });

        currentY -= RowHeight + RowSpacing;
    }

    /// <summary>
    /// Create an empty row container anchored to the top-center of the panel.
    /// </summary>
    /// <param name="name">The name of the GameObject.</param>
    /// <param name="width">The width of the row.</param>
    /// <param name="y">The y position of the top of the row.</param>
    /// <param name="height">The height of the row.</param>
    /// <returns>The row GameObject, parented to the panel.</returns>
    private GameObject CreateRow(string name, float width, float y, float height) {
        var row = new GameObject(name);
        var rect = row.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(0f, y - height / 2f);
        rect.sizeDelta = new Vector2(width, height);
        row.transform.SetParent(GameObject.transform, false);
        return row;
    }

    /// <summary>
    /// Step the preset selector, replacing all values with those of the new preset. From a custom profile, stepping
    /// forward selects the first preset and stepping backward the last.
    /// </summary>
    /// <param name="step">+1 for next, -1 for previous.</param>
    private void StepPreset(int step) {
        var index = Array.IndexOf(Presets, _profile.Preset);
        if (index < 0) {
            index = step > 0 ? 0 : Presets.Length - 1;
        } else {
            index = (index + step + Presets.Length) % Presets.Length;
        }

        if (DifficultyProfile.TryCreateFromPreset(Presets[index], out var profile)) {
            _profile = profile;
        }
    }

    /// <summary>
    /// Refresh all displayed values.
    /// </summary>
    private void Refresh() {
        foreach (var refresher in _refreshers) {
            refresher();
        }
    }

    /// <summary>
    /// Format a multiplier as a percentage.
    /// </summary>
    private static string FormatPercent(float multiplier) {
        return $"{System.Math.Round(multiplier * 100f)}%";
    }

    /// <summary>
    /// Whether the given multiplier is (approximately) 1.
    /// </summary>
    private static bool IsOne(float value) {
        return System.Math.Abs(value - 1f) < 0.0001f;
    }

    /// <summary>
    /// Capitalize the first letter of the given string.
    /// </summary>
    private static string Capitalize(string value) {
        return value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value.Substring(1);
    }

    #endregion
}
