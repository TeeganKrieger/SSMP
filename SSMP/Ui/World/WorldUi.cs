// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Util;
using CharacterInfo = SSMP.Game.World.CharacterInfo;
using Logger = SSMP.Logging.Logger;
using T = SSMP.Ui.World.WorldUiTexts;

namespace SSMP.Ui.World;

/// <summary>The menus around worlds and characters, see <see cref="IWorldUi"/>.</summary>
internal partial class WorldUi : IWorldUi {
    private readonly WorldScreen _screen = new();
    private readonly Func<string> _username;
    private readonly Func<ServerSettings> _hostSettings;
    private readonly Func<DifficultyProfile> _ownDifficulty;

    private readonly Action _hideMenu;

    private readonly Action _showMenu;

    private CharacterList _list = new();
    private string? _lastUsed;
    private string _ownName = "";
    private bool _canEdit;
    private string _notice = "";
    private string _error = "";
    private bool _waiting;
    private Action<CharacterPick?>? _onPicked;
    private Action<CharacterEdit>? _onEdit;
    /// <summary>Tells whoever waits for a choice that there will be none.</summary>
    private Action? _giveUp;
    /// <summary>Counts the lists that were opened: an import only goes on in its own.</summary>
    private int _importNumber;
    private bool _importFromMenu;

    private const string WorldsPage = "worlds";
    private const string CharactersPage = "characters";
    private const string ImportWorldsPage = "import-worlds";
    private const string ImportCharactersPage = "import-characters";

    /// <summary>The key of the empty slot that starts something new.</summary>
    private const string NewKey = "new:";

    /// <param name="username">The own name.</param>
    /// <param name="hostSettings">The server settings a new world starts from.</param>
    /// <param name="ownDifficulty">The difficulty from before it belonged to characters, filled in for one without.</param>
    /// <param name="hideMenu">Hides the multiplayer menu.</param>
    /// <param name="showMenu">Shows it again.</param>
    public WorldUi(
        Func<string> username, Func<ServerSettings> hostSettings, Func<DifficultyProfile> ownDifficulty,
        Action hideMenu, Action showMenu
    ) {
        _username = username;
        _hostSettings = hostSettings;
        _ownDifficulty = ownDifficulty;
        _hideMenu = hideMenu;
        _showMenu = showMenu;
        _screen.TakenOver = GiveUp;
    }

    public bool IsOpen => _screen.IsOpen;

    /// <inheritdoc />
    public void PickWorld(WorldStore store, Action<string?> onPicked) => PickWorld(new StoreWorldSource(store), onPicked);

    internal void PickWorld(IWorldSource source, Action<string?> onPicked) {
        Open(WorldsPage);
        _giveUp = () => onPicked(null);
        _draft = null;
        ShowWorlds(source, onPicked, null, "");
    }

    private void ShowWorlds(IWorldSource source, Action<string?> onPicked, string? select, string error) {
        var worlds = Attempt(source.List, ref error) ?? [];
        var page = new Page {
            Id = WorldsPage,
            Title = T.WorldsTitle,
            Kind = PageKind.Slots,
            Warning = row => BackupWarning(worlds, row),
            Error = error,
            Rows = [NewRow(T.NewWorld), .. worlds.Select(w => WorldRow(source, worlds, w))],
            // The last played one, not the empty slot above it
            Select = select ?? worlds.FirstOrDefault()?.Folder,
            Help = row => row.Key == NewKey
                ? T.NewWorldHelp
                : WorldHelp(source, worlds, row),
            Choose = row => {
                if (row.Key == NewKey) New();
                else Choose(row.Key);
            },
            Back = () => Pick(null),
            Buttons = [new PageButton { Label = T.Back }],
            Actions = [
                new PageButton { Label = T.Rename, For = NotNew, Press = Rename },
                new PageButton { Label = T.Delete, For = NotNew, Press = Delete }
            ]
        };
        _screen.Show(page);
        Log("worlds", "shown", ("count", worlds.Count));
        return;

        void Choose(string folder) {
            var world = worlds.FirstOrDefault(w => w.Folder == folder);
            var newest = worlds.FirstOrDefault(w => w.Age == CopyAge.Newest && w.Meta.WorldId == world?.Meta.WorldId);
            if (world is not { Age: CopyAge.Older } || newest == null) {
                Pick(folder);
                return;
            }

            _screen.Ask(T.OlderCopyTitle, T.OlderCopyQuestion(newest.PlayedHere), yes => {
                Log("worlds", "older_copy_question", ("answer", yes));
                if (yes) Pick(folder);
            });
        }

        void Pick(string? folder) {
            Log("worlds", folder == null ? "back" : "picked");
            // Also with a world: the server starts from the multiplayer menu, which shows what goes wrong
            Leave(true);
            onPicked(folder);
        }

        void New() => NewWorldName(
            ProposeWorld(worlds),
            () => ShowWorlds(source, onPicked, null, ""),
            world => {
                var failed = "";
                var folder = Attempt(() => source.Create(world), ref failed);
                Log("worlds", "created", ("ok", folder != null), ("gamemode", world.Mode.ToString()));
                if (folder == null) ShowWorlds(source, onPicked, null, failed);
                else Pick(folder);
            }
        );

        void Rename() {
            if (Selected() is not { } world) return;

            _screen.AskName(T.RenameWorldTitle, world.Meta.Name, name => {
                var failed = "";
                if (!Attempt(() => source.Rename(world.Folder, name), ref failed) && failed.Length == 0) {
                    failed = T.StoreFailed;
                }

                Log("worlds", "renamed", ("ok", failed.Length == 0));
                ShowWorlds(source, onPicked, world.Folder, failed);
            });
        }

        void Delete() {
            if (Selected() is not { } world) return;

            _screen.Ask(T.DeleteWorldTitle, T.WorldDeleteQuestion(world.Meta.Name), yes => {
                if (!yes) {
                    ShowWorlds(source, onPicked, world.Folder, "");
                    return;
                }

                var failed = "";
                if (!Attempt(() => source.Delete(world.Folder), ref failed) && failed.Length == 0) {
                    failed = T.StoreFailed;
                }

                Log("worlds", "deleted", ("ok", failed.Length == 0));
                ShowWorlds(source, onPicked, null, failed);
            });
        }

        WorldEntry? Selected() => worlds.FirstOrDefault(w => w.Folder == _screen.Selected?.Key);
    }

    private static bool NotNew(PageRow? row) => row != null && row.Key != NewKey;

    private static PageRow NewRow(string title) => new() {
        Key = NewKey, Title = title, Slot = new SlotInfo { Name = title, Empty = true }
    };

    private static PageRow WorldRow(IWorldSource source, List<WorldEntry> worlds, WorldEntry world) => new() {
        Key = world.Folder,
        Title = world.Meta.Name,
        Slot = new SlotInfo {
            Name = world.Meta.Name,
            World = new WorldMarks(world.Meta.Act, !source.HostedHere(world.Meta), world.FromBackup, world.Age),
            Line = WorldLine(world.Meta),
            // Where the one who played last rests
            Picture = world.Characters.Where(c => c.Summary.PlayTime > 0f).OrderByDescending(c => c.LastPlayed)
                .FirstOrDefault()?.Summary
        }
    };

    /// <summary>What the icons of the selected world stand for, and the rest that is not on its card.</summary>
    private static string WorldHelp(IWorldSource source, List<WorldEntry> worlds, PageRow row) =>
        worlds.FirstOrDefault(w => w.Folder == row.Key) is { } world
            ? (world.Meta.Gamemode == Gamemode.Standard
                  ? ""
                  : WorldPageRows.ModeLine(world.Meta.Gamemode, world.Meta.Preset) + ". ") +
              T.WorldHelp(world.Meta.Act, Origin(source, world), world.PlayedHere, world.Characters.Count)
            : "";

    /// <summary>What the card of a world says under its name: nothing for a Standard world.</summary>
    private static string WorldLine(WorldMeta meta) {
        if (meta.Gamemode == Gamemode.Standard) return "";

        var second = meta.RunOver ? T.RunOver : WorldPageRows.PresetName(meta.Gamemode, meta.Preset);
        return $"{WorldPageRows.ModeName(meta.Gamemode)}\n{second}";
    }

    private static string BackupWarning(List<WorldEntry> worlds, PageRow row) =>
        worlds.Any(w => w.Folder == row.Key && w.FromBackup) ? T.FromBackupNotice : "";

    private static PageRow CharacterRow(
        string id, string name, CharacterSummary summary, bool played, bool inUse, bool enabled, string tag = "",
        bool warns = false
    ) => new() {
        Key = id,
        Title = name,
        Enabled = enabled,
        Slot = new SlotInfo {
            Name = name,
            Line = inUse ? T.InUse : played ? T.CharacterLine(summary) : T.NotPlayed,
            Stats = played ? summary : null,
            Picture = played ? summary : null,
            Tag = tag,
            TagWarns = warns,
            Taken = !enabled
        }
    };

    /// <summary>Which copy of a world this is: whose server it came from, or an own save.</summary>
    private static string Origin(IWorldSource source, WorldEntry world) =>
        !source.HostedHere(world.Meta) ? T.CopyFrom(world.Meta.HostName)
        : world.Age == CopyAge.Only ? T.OwnWorld
        : T.OwnCopy;

    private string ProposeWorld(List<WorldEntry> worlds) {
        var name = _username().Length > 0 ? Texts.Get("new_world.default_name", ("player", _username())) : Texts.Get("new_world.default_name_unnamed");
        return Unused(name, worlds.Select(w => w.Meta.Name));
    }

    private static string Unused(string name, IEnumerable<string> used) {
        var taken = new HashSet<string>(used, StringComparer.OrdinalIgnoreCase);
        var result = name;
        for (var i = 2; taken.Contains(result); i++) result = $"{name} {i}";
        return result;
    }

    /// <inheritdoc />
    public void PickCharacter(
        CharacterList list, string? lastUsedId, string username, bool canEdit, string? notice,
        Action<CharacterPick?> onPicked, Action<CharacterEdit> onEdit
    ) {
        // A Manhunt world has its lobby instead, and the match gives everyone their character
        if (list.World.Gamemode == Gamemode.Manhunt) {
            Log("characters", "manhunt");
            return;
        }

        if (!InCharacterFlow) _error = "";
        Open(CharactersPage);
        _giveUp = () => onPicked(null);

        _list = list;
        _lastUsed = lastUsedId;
        _ownName = username;
        _canEdit = canEdit;
        _notice = notice ?? "";
        _onPicked = onPicked;
        _onEdit = onEdit;
        _waiting = false;
        ForgetNewCharacter();
        ShowCharacters();
        Log("characters", "shown", ("count", list.Characters.Count), ("canEdit", canEdit));
    }

    /// <inheritdoc />
    public void UpdateCharacters(CharacterList list) {
        if (!InCharacterFlow) return;

        _list = list;
        if (_error == T.ErrorInUse && !list.Characters.Any(c => c.InUse)) _error = "";
        // Whoever is making a character goes on undisturbed
        if (_screen.PageId == CharactersPage) ShowCharacters();
        Log("characters", "updated", ("count", list.Characters.Count));
    }

    /// <inheritdoc />
    public void ShowPickError(CharacterPickError error) {
        if (!InCharacterFlow) return;

        _error = error switch {
            CharacterPickError.InUse => T.ErrorInUse,
            CharacterPickError.Unknown => T.ErrorUnknown,
            CharacterPickError.BadName => T.ErrorBadName,
            CharacterPickError.NoWorld => T.ErrorNoWorld,
            CharacterPickError.NoDifficulty => T.ErrorNoDifficulty,
            CharacterPickError.DifficultyNotAllowed => T.ErrorDifficulty,
            CharacterPickError.OwnCharacterDead => T.ErrorOwnDead,
            _ => ""
        };
        _waiting = false;
        ShowCharacters();
        Log("characters", "error", ("error", error.ToString()));
    }

    /// <inheritdoc />
    public void CloseCharacters() {
        if (!InCharacterFlow) return;

        Log("characters", "closed");
        _giveUp = null;
        _onPicked = null;
        _onEdit = null;
        _screen.Close();
    }

    /// <summary>The session ended while a character was being chosen.</summary>
    public void OnDisconnected() {
        if (!InCharacterFlow) return;

        Log("characters", "disconnected");
        _onPicked = null;
        _onEdit = null;
        Leave(true);
    }

    /// <summary>Close whatever is open and go to the multiplayer menu, without an answer.</summary>
    public void Cancel() {
        if (!_screen.IsOpen) return;

        _onPicked = null;
        _onEdit = null;
        Leave(true);
    }

    /// <summary>
    /// Another menu takes the place of whatever is open: as going back, but that menu shows itself.
    /// </summary>
    public void GiveUp() {
        var answer = _giveUp;
        _giveUp = null;
        _onPicked = null;
        _onEdit = null;
        _screen.Close();
        if (answer == null) return;

        TestEventLog.Log("world_ui", ("screen", "any"), ("action", "given_up"));
        answer();
    }

    /// <summary>The game left the main menu.</summary>
    public void Dismiss() {
        _giveUp = null;
        _onPicked = null;
        _onEdit = null;
        _screen.Close();
    }

    private void ShowCharacters() {
        var characters = _list.Characters.OrderByDescending(c => c.LastPlayed).ThenBy(c => c.Name).ToList();
        var first = characters.FirstOrDefault(c => c.Id == _lastUsed && !c.InUse) ??
                    characters.FirstOrDefault(c => !c.InUse);
        var mode = _list.World.Gamemode;
        var page = new Page {
            Id = CharactersPage,
            Title = T.CharactersTitle,
            Kind = PageKind.Slots,
            Notice = CharactersNotice(),
            Error = _error,
            Busy = _waiting,
            Rows = [
                NewRow(T.NewCharacter),
                .. characters.Select(c => CharacterRow(
                    c.Id, c.Name, c.Summary, c.Summary.PlayTime > 0f, c.InUse, !c.InUse, T.CharacterTag(c),
                    c.Life != LifeState.Alive))
            ],
            Select = first?.Id ?? NewKey,
            Help = row => row.Key == NewKey
                ? T.NewCharacterHelp
                : Find(row.Key) is { } c ? T.CharacterHelp(c) : "",
            Choose = row => {
                if (row.Key == NewKey) NewCharacter();
                else Choose(row.Key);
            },
            Back = () => {
                var picked = _onPicked;
                _onPicked = null;
                _onEdit = null;
                Log("characters", "back");
                Leave(true);
                picked?.Invoke(null);
            }
        };

        page.Buttons = [new PageButton { Label = T.Back }];
        if (mode != Gamemode.Standard && _list.Rules is { } rules) {
            page.Buttons.Add(new PageButton { Label = T.Rules, Press = () => ShowRules(rules, ShowCharacters, null) });
        }

        // The host of this computer's server, or authorized on a dedicated one
        if (_canEdit || _list.CanEdit) {
            // Not for a character that somebody is playing; the server sends the list anew when it is let go
            Func<PageRow?, bool> free = row => NotNew(row) && row!.Enabled;
            page.Actions = [
                new PageButton { Label = T.Rename, For = free, Press = () => Edit(false) },
                new PageButton { Label = T.Delete, For = free, Press = () => Edit(true) }
            ];
        }

        _screen.Show(page);
    }

    private CharacterInfo? Find(string? id) => _list.Characters.FirstOrDefault(c => c.Id == id);

    private void Choose(string? id) {
        if (Find(id) is not { } character) return;

        if (character.InUse) {
            _error = T.ErrorInUse;
            ShowCharacters();
            return;
        }

        ClearError();
        // A dead character can be picked, but only to watch
        if (character.Life == LifeState.Alive) {
            TakeOver(character);
            return;
        }

        var fallen = character.Life == LifeState.Fallen;
        _screen.Ask(
            fallen ? T.FallenTitle : T.BoundTitle,
            fallen ? T.FallenQuestion(character.Name) : T.BoundQuestion(character.Name), yes => {
                Log("characters", "watch_question", ("answer", yes), ("life", character.Life.ToString()));
                if (yes) TakeOver(character);
                else ShowCharacters();
            }
        );
    }

    /// <summary>Ask if somebody else played it last.</summary>
    private void TakeOver(CharacterInfo character) {
        if (character.LastPlayedBy.Length == 0 ||
            string.Equals(character.LastPlayedBy, _ownName, StringComparison.OrdinalIgnoreCase)) {
            Continue(character);
            return;
        }

        _screen.Ask(T.TakeOverTitle, T.TakeOverQuestion(character.LastPlayedBy), yes => {
            Log("characters", "take_over_question", ("answer", yes));
            if (yes) Continue(character);
            else ShowCharacters();
        });
    }

    /// <summary>A message is about the action before: it goes with the next one.</summary>
    private void ClearError() {
        if (_error.Length == 0) return;

        _error = "";
        ShowCharacters();
    }

    private void Edit(bool delete) {
        if (Find(_screen.Selected?.Key) is not { } character) return;

        if (character.InUse) {
            _error = T.ErrorInUse;
            ShowCharacters();
            return;
        }

        ClearError();
        if (delete) {
            _screen.Ask(T.DeleteCharacterTitle, T.CharacterDeleteQuestion(character.Name), yes => {
                if (yes) SendEdit(new CharacterEdit { Id = character.Id });
                ShowCharacters();
            });
        } else {
            _screen.AskName(T.RenameCharacterTitle, character.Name, name => {
                SendEdit(new CharacterEdit { Id = character.Id, NewName = name });
                ShowCharacters();
            });
        }
    }

    private void SendEdit(CharacterEdit edit) {
        Log("characters", edit.NewName == null ? "delete" : "rename");
        _onEdit?.Invoke(edit);
    }

    private void Send(CharacterPick pick) {
        Log("characters", "picked", ("new", pick.NewName != null));
        _error = "";
        _waiting = true;
        ShowCharacters();
        // May answer at once, also with an error or by closing the menu
        _onPicked?.Invoke(pick);
    }

    /// <summary>Whether the lists of an import are open, which belong to the game's save selection.</summary>
    public bool IsImport => ImportOpen && !_importFromMenu;

    private bool ImportOpen => _screen.PageId is ImportWorldsPage or ImportCharactersPage;

    /// <summary>
    /// Import to single player: world, character, question. Going back leaves everything as it was and leads to
    /// whatever is behind, not to the multiplayer menu.
    /// </summary>
    /// <param name="source">The worlds, or null if they cannot be read.</param>
    /// <param name="slot">The number of the empty slot.</param>
    /// <param name="import">Writes the choice, returns null or a reason for the player.</param>
    /// <param name="imported">Called after it is written and the lists are closed.</param>
    /// <param name="fromMenu">Opened from the multiplayer menu and leading back there, only to look at the lists.</param>
    public void PickImport(
        IWorldSource? source, int slot, Func<ImportChoice, string?> import, Action imported, bool fromMenu = false
    ) {
        _importFromMenu = fromMenu;
        Open(ImportWorldsPage);
        ImportWorlds(source, slot, import, imported, null);
    }

    private void ImportWorlds(
        IWorldSource? source, int slot, Func<ImportChoice, string?> import, Action imported, string? select
    ) {
        var error = source == null ? T.StoreFailed : "";
        var worlds = source != null ? Attempt(source.List, ref error) ?? [] : [];
        _screen.Show(new Page {
            Id = ImportWorldsPage,
            Title = T.ImportWorldTitle,
            Kind = PageKind.Slots,
            Notice = T.ImportNotice(slot),
            Error = error,
            Empty = error.Length > 0 ? "" : T.ImportEmpty,
            Rows = worlds.Select(w => WorldRow(source!, worlds, w)).ToList(),
            Select = select,
            Choose = row => ImportCharacters(source!, slot, import, imported, row.Key),
            Help = row => WorldHelp(source!, worlds, row),
            Warning = row => BackupWarning(worlds, row),
            Back = () => {
                Log("import", "back");
                Leave(true);
            },
            Buttons = [new PageButton { Label = T.Back }]
        });
        Log("import", "worlds", ("count", worlds.Count));
    }

    private void ImportCharacters(
        IWorldSource source, int slot, Func<ImportChoice, string?> import, Action imported, string folder
    ) {
        var error = "";
        var characters = (Attempt(() => source.Characters(folder), ref error) ?? [])
            .OrderByDescending(c => c.Value.LastPlayed).ToList();
        Show("");
        return;

        void Show(string locked) => _screen.Show(new Page {
            Id = ImportCharactersPage,
            Title = T.ImportCharacterTitle,
            Error = error,
            Empty = error.Length > 0 ? "" : T.ImportNoCharacters,
            Kind = PageKind.Slots,
            Locked = locked,
            // A character that was never saved has nothing to copy
            Rows = characters.Select(c => CharacterRow(
                c.Key, c.Value.Name, c.Value.Summary, c.Value.Save != null, false, c.Value.Save != null)).ToList(),
            Help = row => characters.FirstOrDefault(c => c.Key == row.Key).Value is { } c
                ? T.CharacterHelp(c.LastPlayedBy, c.LastPlayed)
                : "",
            Choose = row => Choose(row.Key),
            Back = () => ImportWorlds(source, slot, import, imported, folder),
            Buttons = [new PageButton { Label = T.Back }]
        });

        void Choose(string id) {
            var character = characters.FirstOrDefault(c => c.Key == id);
            if (character.Value?.Save == null) return;

            _screen.Ask(T.ImportQuestionTitle, T.ImportQuestion(character.Value.Name, slot), yes => {
                Log("import", "question", ("answer", yes), ("slot", slot));
                if (!yes) return;

                Show(T.Importing);
                MonoBehaviourUtil.Instance.StartCoroutine(Import(id));
            });
        }

        IEnumerator Import(string id) {
            var number = _importNumber;
            // The text first, as reading a large save takes a moment
            yield return null;
            yield return null;
            // Closed meanwhile, whatever by
            if (number != _importNumber || !ImportOpen) yield break;

            var failed = import(new ImportChoice(folder, id));
            Log("import", "result", ("ok", failed == null));
            if (failed == null) {
                Leave(true);
                imported();
                yield break;
            }

            Show("");
            _screen.Tell(T.ImportFailedTitle, failed, () => { });
        }
    }

    private void Open(string page) {
        // Another list, as after a Steam invite: whoever waits for the old one learns that it is over
        if (_screen.IsOpen && _screen.PageId != page) GiveUp();

        _importNumber++;
        _screen.Cover = page == ImportWorldsPage && !_importFromMenu;
        // Also when this list is open already: the menu may have come up since
        if (!_screen.Cover) _hideMenu();
    }

    /// <summary>The slot of the game that the lists are drawn after, to look at from tools.</summary>
    internal string DescribeSlots() => _screen.DescribeSlots();

    /// <summary>The page on show as text, for tools.</summary>
    internal string Describe() => _screen.Describe();

    /// <summary>Select an entry, for tools.</summary>
    internal void Select(string key) => _screen.Select(key);

    /// <summary>Press a key, for tools: left, right, confirm, back or button1..</summary>
    internal void Press(string key) {
        switch (key) {
            case "left":
                _screen.Adjust(-1);
                break;
            case "right":
                _screen.Adjust(1);
                break;
            case "confirm":
                _screen.Press();
                break;
            case "back":
                _screen.Back();
                break;
            default:
                if (key.StartsWith("button") && int.TryParse(key.Substring(6), out var index) && index >= 0) {
                    _screen.FocusButton(index);
                    if (_screen.OnButtons) _screen.Press();
                }

                break;
        }
    }

    /// <summary>The slots on show with their sizes and texts.</summary>
    internal string MeasureSlots() => _screen.MeasureSlots();

    /// <summary>Close the menu. Going back leads to the multiplayer menu.</summary>
    private void Leave(bool back) {
        _giveUp = null;
        if (IsImport) back = false;
        _screen.Close();
        if (back) _showMenu();
    }

    private static TResult? Attempt<TResult>(Func<TResult> action, ref string error) {
        try {
            return action();
        } catch (Exception e) {
            Logger.Error($"World menu:\n{e}");
            error = T.StoreFailed;
            return default;
        }
    }

    private static void Log(string screen, string action, params (string Key, object? Value)[] extra) {
        var fields = new List<(string Key, object? Value)> { ("screen", screen), ("action", action) };
        fields.AddRange(extra);
        TestEventLog.Log("world_ui", fields.ToArray());
    }
}
