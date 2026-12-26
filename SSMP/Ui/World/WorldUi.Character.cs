// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Game.World;
using CharacterInfo = SSMP.Game.World.CharacterInfo;
using T = SSMP.Ui.World.WorldUiTexts;

namespace SSMP.Ui.World;

/// <summary>
/// Making a character (in a world with rules: see them first, then name and difficulty), and asking for the difficulty
/// of a character that has none. Going back one step keeps what was chosen.
/// </summary>
internal partial class WorldUi {
    private const string DifficultyPage = "difficulty";
    private const string RulesInfoPage = "rules";

    /// <summary>The name and the difficulty of the character that is being made.</summary>
    private string? _newName;

    private DifficultyRows? _newDifficulty;

    /// <summary>Whether the list of characters or a page that belongs to it is open.</summary>
    private bool InCharacterFlow => _screen.PageId is CharactersPage or DifficultyPage or RulesInfoPage;

    private void ForgetNewCharacter() {
        _newName = null;
        _newDifficulty = null;
    }

    /// <summary>The line above the list: the run, the gamemode with its rules, and what else there is to say.</summary>
    private string CharactersNotice() {
        var world = _list.World;
        if (world.Gamemode == Gamemode.Standard) return _notice;

        var line = world.RunOver ? T.RunOverNotice : WorldPageRows.ModeLine(world.Gamemode, world.Preset);
        return _notice.Length == 0 ? line : $"{line}. {_notice}";
    }

    /// <summary>The rules of the world, to read.</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="back">Where going back leads.</param>
    /// <param name="proceed">Not null: a button to go on.</param>
    private void ShowRules(WorldRules rules, Action back, Action? proceed) {
        var page = new Page {
            Id = RulesInfoPage,
            Title = T.WorldRulesTitle,
            Rows = WorldPageRows.Rules(_list.World.Gamemode, rules),
            Notice = WorldPageRows.ModeLine(_list.World.Gamemode, _list.World.Preset),
            Help = row => RuleCatalog.Find(row.Key)?.Help ?? "",
            TwoLineHelp = true,
            Back = back,
            Buttons = [new PageButton { Label = T.Back }]
        };
        if (proceed != null) {
            page.Buttons.Add(new PageButton { Label = T.Continue, Press = proceed });
            page.Focus = 1;
        }

        _screen.Show(page);
    }

    private void NewCharacter() {
        ClearError();
        BeforeCharacterName(true);
    }

    /// <summary>
    /// The step before the name: in a world with rules they are shown first, so nobody makes a character without having
    /// seen them.
    /// </summary>
    /// <param name="onwards">Coming from the list; otherwise going back from the name.</param>
    private void BeforeCharacterName(bool onwards) {
        if (_list.World.Gamemode != Gamemode.Standard && _list.Rules is { } rules) {
            ShowRules(rules, ShowCharacters, AskCharacterName);
        } else if (onwards) {
            AskCharacterName();
        } else {
            ShowCharacters();
        }
    }

    private void AskCharacterName() {
        var proposal = _newName ?? Unused(_ownName, _list.Characters.Select(c => c.Name));
        _screen.AskName(T.NewCharacterTitle, proposal, name => {
            _newName = name;
            _newDifficulty ??= new DifficultyRows(null, _list.Rules);
            ShowDifficulty(_newDifficulty, T.Create, () => {
                // The name over the list again, with the question on top of it
                ShowCharacters();
                AskCharacterName();
            }, profile => Send(new CharacterPick { NewName = _newName, Difficulty = profile }));
        }, () => BeforeCharacterName(false));
    }

    /// <summary>Go on with an existing character, asking for its difficulty if it has none.</summary>
    private void Continue(CharacterInfo character) {
        if (character.Difficulty != null) {
            Send(new CharacterPick { Id = character.Id });
            return;
        }

        // What the player used until now
        var rows = new DifficultyRows(_ownDifficulty(), _list.Rules);
        ShowDifficulty(rows, T.Continue, ShowCharacters,
            profile => Send(new CharacterPick { Id = character.Id, Difficulty = profile }));
    }

    private void ShowDifficulty(
        DifficultyRows difficulty, string confirm, Action back, Action<Game.Settings.DifficultyProfile> done
    ) {
        _screen.Show(new Page {
            Id = DifficultyPage,
            Title = T.DifficultyTitle,
            Short = true,
            OneClick = true,
            Rows = difficulty.Rows(true),
            Notice = _list.World.Gamemode == Gamemode.Standard ? T.DifficultyAdmin : T.DifficultyFixed,
            Error = difficulty.Refusal ?? "",
            Help = row => difficulty.Help(row.Key),
            Adjust = (row, direction) => Step(row.Key, direction),
            Choose = row => Step(row.Key, 1),
            Back = back,
            Buttons = [
                new PageButton { Label = T.Back },
                new PageButton {
                    Label = confirm, Enabled = difficulty.Refusal == null,
                    Press = () => done(difficulty.Profile.Clone())
                }
            ]
        });

        void Step(string key, int direction) {
            difficulty.Step(key, direction);
            ShowDifficulty(difficulty, confirm, back, done);
        }
    }
}
