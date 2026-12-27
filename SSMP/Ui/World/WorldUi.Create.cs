// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-27: A new Steel Soul world starts with shared traps off

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Game.World;
using T = SSMP.Ui.World.WorldUiTexts;

namespace SSMP.Ui.World;

/// <summary>
/// Creating a world: name, gamemode, then for a gamemode with rules the preset (or every rule), the locked server
/// settings and a summary. Going back one step keeps what was chosen.
/// </summary>
internal partial class WorldUi {
    private const string ModePage = "new-world-mode";
    private const string PresetPage = "new-world-preset";
    private const string NewRulesPage = "new-world-rules";
    private const string SettingsPage = "new-world-settings";
    private const string SummaryPage = "new-world-summary";

    /// <summary>What was chosen so far, null before a world is made.</summary>
    private NewWorld? _draft;

    /// <summary>Back to the worlds, and what to do with the finished choice.</summary>
    private Action _draftBack = () => { };

    private Action<NewWorld> _draftDone = _ => { };

    private void NewWorldName(string proposal, Action back, Action<NewWorld> done) {
        _draftBack = back;
        _draftDone = done;
        AskWorldName(_draft?.Name ?? proposal);
    }

    private void AskWorldName(string proposal) => _screen.AskName(T.NewWorldTitle, proposal, name => {
        _draft ??= new NewWorld { Settings = _hostSettings().GetCopy() };
        _draft.Name = name;
        ShowModes();
    });

    private void ShowModes() {
        var draft = _draft!;
        _screen.Show(new Page {
            Id = ModePage,
            Title = T.ModeTitle,
            Kind = PageKind.Entries,
            Rows = [ModeRow(Gamemode.Standard), ModeRow(Gamemode.SteelSoul), ModeRow(Gamemode.Manhunt)],
            Select = draft.Mode.ToString(),
            Help = row => row.Key switch {
                nameof(Gamemode.SteelSoul) => T.SteelSoulHelp,
                nameof(Gamemode.Manhunt) => T.ManhuntHelp,
                _ => T.StandardHelp
            },
            Choose = row => {
                var mode = (Gamemode) Enum.Parse(typeof(Gamemode), row.Key);
                // The presets of one gamemode mean nothing in another
                if (mode != draft.Mode) {
                    draft.Preset = "standard";
                    // Chosen on the settings page, and off unless chosen there
                    if (mode == Gamemode.SteelSoul) draft.Settings.SharedTraps = false;
                    RuleCatalog.ApplyModeDefaults(mode, draft.Settings, _hostSettings());
                }
                draft.Mode = mode;
                Log("new-world", "gamemode", ("gamemode", row.Key));
                if (draft.Mode != Gamemode.Standard) {
                    ShowPresets();
                    return;
                }

                // What was changed for a world with rules does not come along
                draft.Settings = _hostSettings().GetCopy();
                _draftDone(draft);
            },
            Back = () => {
                _draftBack();
                AskWorldName(draft.Name);
            },
            Buttons = [new PageButton { Label = T.Back }]
        });

        static PageRow ModeRow(Gamemode mode) => new() { Key = mode.ToString(), Title = WorldPageRows.ModeName(mode) };
    }

    private void ShowPresets() {
        var draft = _draft!;
        var presets = RuleCatalog.Presets(draft.Mode);
        // Manhunt's rules are changed in the lobby, with everybody there
        var lobby = draft.Mode == Gamemode.Manhunt;
        _screen.Show(new Page {
            Id = PresetPage,
            Title = T.PresetTitle,
            Kind = PageKind.Entries,
            Rows = [
                .. presets.Select(p => new PageRow { Key = p.Id, Title = p.Name }),
                .. lobby ? [] : new[] { new PageRow { Key = RuleCatalog.CustomPreset, Title = T.Custom } }
            ],
            Select = draft.Preset,
            Help = row => presets.FirstOrDefault(p => p.Id == row.Key)?.Help ?? T.CustomHelp,
            Choose = row => {
                draft.Preset = row.Key;
                Log("new-world", "preset", ("preset", row.Key));
                if (presets.FirstOrDefault(p => p.Id == row.Key) is { } preset) {
                    draft.Rules = preset.Create();
                    if (lobby) ShowSummary();
                    else ShowSettings();
                } else {
                    // Starts from the preset that was chosen before, or keeps the own values
                    ShowNewRules();
                }
            },
            Back = ShowModes,
            Buttons = [new PageButton { Label = T.Back }]
        });
    }

    private void ShowNewRules() {
        var draft = _draft!;
        _screen.Show(new Page {
            Id = NewRulesPage,
            Title = T.RulesTitle,
            Rows = WorldPageRows.EditableRules(draft.Mode, draft.Rules),
            Help = row => RuleCatalog.Find(row.Key)?.Help ?? "",
            TwoLineHelp = true,
            Adjust = (row, direction) => Step(row.Key, direction),
            Choose = row => Step(row.Key, 1),
            Back = ShowPresets,
            Buttons = [new PageButton { Label = T.Back }, new PageButton { Label = T.Next, Press = ShowSettings }]
        });

        void Step(string id, int direction) {
            if (RuleCatalog.Find(id) is not { } rule) return;

            WorldPageRows.StepRule(rule, draft.Rules, direction);
            ShowNewRules();
        }
    }

    private void ShowSettings() {
        var draft = _draft!;
        var shown = draft.Settings.GetCopy();
        RuleCatalog.ApplyFixed(draft.Mode, shown);
        _screen.Show(new Page {
            Id = SettingsPage,
            Title = T.SettingsTitle,
            Rows = WorldPageRows.LockedSettings(draft.Mode, shown),
            Notice = T.SettingsNotice,
            Help = row => SettingCatalog.Find(row.Key) is { } info
                ? RuleCatalog.LockOf(draft.Mode, info.Id) == SettingLock.Fixed
                    ? $"{info.Help} {WorldPageRows.LockedHelp}"
                    : info.HelpFor(draft.Mode)
                : "",
            TwoLineHelp = true,
            Adjust = (row, direction) => Step(row.Key, direction),
            Choose = row => {
                if (row.Enabled) Step(row.Key, 1);
            },
            Back = () => {
                if (draft.Preset == RuleCatalog.CustomPreset) ShowNewRules();
                else ShowPresets();
            },
            Focus = 1,
            Buttons = [new PageButton { Label = T.Back }, new PageButton { Label = T.Next, Press = ShowSummary }]
        });

        void Step(string id, int direction) {
            if (SettingCatalog.Find(id) is not { } info ||
                RuleCatalog.LockOf(draft.Mode, info.Id) == SettingLock.Fixed) return;

            info.Write(draft.Settings, WorldPageRows.Stepped(info, info.Read(draft.Settings), direction));
            ShowSettings();
        }
    }

    private void ShowSummary() {
        var draft = _draft!;
        var rows = new List<PageRow> {
            new() {
                Key = "mode", Title = T.Gamemode, Right = WorldPageRows.ModeName(draft.Mode), Heading = T.WorldGroup
            },
            new() {
                Key = "preset", Title = T.Preset,
                Right = WorldPageRows.PresetName(draft.Mode, RuleCatalog.PresetOf(draft.Mode, draft.Rules)),
                Heading = T.WorldGroup
            }
        };
        rows.AddRange(WorldPageRows.Rules(draft.Mode, draft.Rules));
        _screen.Show(new Page {
            Id = SummaryPage,
            Title = draft.Name,
            Rows = rows,
            Notice = draft.Mode == Gamemode.Manhunt ? T.ChangeInLobby : T.NoLaterChange,
            Help = row => RuleCatalog.Find(row.Key)?.Help ?? "",
            TwoLineHelp = true,
            Back = () => {
                if (draft.Mode == Gamemode.Manhunt) ShowPresets();
                else ShowSettings();
            },
            Focus = 1,
            Buttons = [
                new PageButton { Label = T.Back },
                new PageButton { Label = T.CreateWorld, Press = () => _draftDone(draft) }
            ]
        });
    }
}
