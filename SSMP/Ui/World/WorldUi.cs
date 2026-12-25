using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;
using T = SSMP.Ui.World.WorldUiTexts;

namespace SSMP.Ui.World;

/// <summary>The menus around worlds and characters, see <see cref="IWorldUi"/>.</summary>
internal class WorldUi : IWorldUi {
    private readonly WorldScreen _screen = new();
    private readonly Func<string> _username;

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
    /// <summary>Set while an export is being written.</summary>
    private Action<string?>? _exportResult;

    private const string WorldsPage = "worlds";
    private const string CharactersPage = "characters";

    public WorldUi(Func<string> username, Action hideMenu, Action showMenu) {
        _username = username;
        _hideMenu = hideMenu;
        _showMenu = showMenu;
    }

    public bool IsOpen => _screen.IsOpen;

    /// <inheritdoc />
    public void PickWorld(WorldStore store, Action<string?> onPicked) => PickWorld(new StoreWorldSource(store), onPicked);

    internal void PickWorld(IWorldSource source, Action<string?> onPicked) {
        Open(WorldsPage);
        ShowWorlds(source, onPicked, null, "");
    }

    private void ShowWorlds(IWorldSource source, Action<string?> onPicked, string? select, string error) {
        var worlds = Attempt(source.List, ref error) ?? [];
        var page = new Page {
            Id = WorldsPage,
            Title = T.WorldsTitle,
            Notice = worlds.Any(w => w.FromBackup) ? T.FromBackupNotice : "",
            Empty = T.WorldsEmpty,
            Error = error,
            Rows = worlds.Select(w => WorldRow(source, worlds, w)).ToList(),
            Select = select,
            Choose = row => Pick(row.Key),
            Back = () => Pick(null)
        };
        var any = worlds.Count > 0;
        page.Buttons = [
            new PageButton { Label = T.Back },
            new PageButton { Label = T.NewWorld, Press = New },
            new PageButton { Label = T.OpenWorld, Enabled = any, Press = () => Pick(_screen.Selected?.Key) },
            new PageButton { Label = T.Rename, Enabled = any, Press = Rename },
            new PageButton { Label = T.Delete, Enabled = any, Press = Delete }
        ];
        _screen.Show(page);
        Log("worlds", "shown", ("count", worlds.Count));
        return;

        void Pick(string? folder) {
            Log("worlds", folder == null ? "back" : "picked");
            // Also with a world: the server starts from the multiplayer menu, which shows what goes wrong
            Leave(true);
            onPicked(folder);
        }

        void New() => _screen.AskName(T.NewWorldTitle, ProposeWorld(worlds), name => {
            var failed = "";
            var folder = Attempt(() => source.Create(name), ref failed);
            Log("worlds", "created", ("ok", folder != null));
            if (folder == null) ShowWorlds(source, onPicked, null, failed);
            else Pick(folder);
        });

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

    private static PageRow WorldRow(IWorldSource source, List<WorldEntry> worlds, WorldEntry world) => new() {
        Key = world.Folder,
        Title = world.Meta.Name,
        Right = T.Act(world.Meta.Act),
        Detail = T.WorldDetail(world.Characters, world.Meta.LastPlayed),
        Tag = world.FromBackup ? T.FromBackup : Origin(source, worlds, world)
    };

    /// <summary>Which copy of a world this is: whose server it came from, or which of two own saves.</summary>
    private static string Origin(IWorldSource source, List<WorldEntry> worlds, WorldEntry world) {
        if (!source.HostedHere(world.Meta)) return T.CopyFrom(world.Meta.HostName);

        var others = worlds.Where(w => w.Folder != world.Folder && w.Meta.WorldId == world.Meta.WorldId).ToList();
        if (others.Count == 0) return "";

        var older = others.Any(o => o.Meta.Includes(world.Meta) && !world.Meta.Includes(o.Meta));
        return older ? T.OwnOlder : T.OwnNewer;
    }

    private string ProposeWorld(List<WorldEntry> worlds) {
        var name = _username().Length > 0 ? $"{_username()}'s world" : "New world";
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
        if (_screen.PageId != CharactersPage) {
            Open(CharactersPage);
            _error = "";
        }

        _list = list;
        _lastUsed = lastUsedId;
        _ownName = username;
        _canEdit = canEdit;
        _notice = notice ?? "";
        _onPicked = onPicked;
        _onEdit = onEdit;
        _waiting = false;
        ShowCharacters();
        Log("characters", "shown", ("count", list.Characters.Count), ("canEdit", canEdit));
    }

    /// <inheritdoc />
    public void UpdateCharacters(CharacterList list) {
        if (_screen.PageId != CharactersPage) return;

        _list = list;
        if (_error == T.ErrorInUse && !list.Characters.Any(c => c.InUse)) _error = "";
        ShowCharacters();
        Log("characters", "updated", ("count", list.Characters.Count));
    }

    /// <inheritdoc />
    public void ShowPickError(CharacterPickError error) {
        if (_screen.PageId != CharactersPage) return;

        _error = error switch {
            CharacterPickError.InUse => T.ErrorInUse,
            CharacterPickError.Unknown => T.ErrorUnknown,
            CharacterPickError.BadName => T.ErrorBadName,
            CharacterPickError.NoWorld => T.ErrorNoWorld,
            _ => ""
        };
        _waiting = false;
        ShowCharacters();
        Log("characters", "error", ("error", error.ToString()));
    }

    /// <inheritdoc />
    public void CloseCharacters() {
        if (_screen.PageId != CharactersPage) return;

        Log("characters", "closed");
        _onPicked = null;
        _onEdit = null;
        _screen.Close();
    }

    /// <summary>The session ended while a character was being chosen.</summary>
    public void OnDisconnected() {
        if (_screen.PageId != CharactersPage) return;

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

    /// <summary>The game left the main menu.</summary>
    public void Dismiss() {
        _onPicked = null;
        _onEdit = null;
        _screen.Close();
    }

    private void ShowCharacters() {
        var characters = _list.Characters.OrderByDescending(c => c.LastPlayed).ThenBy(c => c.Name).ToList();
        var first = characters.FirstOrDefault(c => c.Id == _lastUsed && !c.InUse) ??
                    characters.FirstOrDefault(c => !c.InUse);
        var page = new Page {
            Id = CharactersPage,
            Title = T.CharactersTitle,
            Notice = _notice,
            Error = _error,
            Empty = T.CharactersEmpty,
            Busy = _waiting,
            Rows = characters.Select(c => new PageRow {
                Key = c.Id,
                Title = c.Name,
                Right = T.CharacterWhen(c.LastPlayed),
                Detail = T.CharacterDetail(c.Summary, c.LastPlayedBy),
                Tag = c.InUse ? T.InUse : "",
                Enabled = !c.InUse
            }).ToList(),
            Select = first?.Id,
            Choose = row => Choose(row.Key),
            Back = () => {
                var picked = _onPicked;
                _onPicked = null;
                _onEdit = null;
                Log("characters", "back");
                Leave(true);
                picked?.Invoke(null);
            }
        };

        var any = characters.Count > 0;
        page.Buttons = [
            new PageButton { Label = T.Back },
            new PageButton { Label = T.NewCharacter, Press = NewCharacter },
            new PageButton { Label = T.Play, Enabled = any, Press = () => Choose(_screen.Selected?.Key) }
        ];
        // The host of this computer's server, or authorized on a dedicated one
        if (_canEdit || _list.CanEdit) {
            // Not for a character that somebody is playing; the server sends the list anew when it is let go
            Func<PageRow?, bool> free = row => row is { Enabled: true };
            page.Buttons.Add(new PageButton { Label = T.Rename, Enabled = any, For = free, Press = () => Edit(false) });
            page.Buttons.Add(new PageButton { Label = T.Delete, Enabled = any, For = free, Press = () => Edit(true) });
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
        if (character.LastPlayedBy.Length == 0 ||
            string.Equals(character.LastPlayedBy, _ownName, StringComparison.OrdinalIgnoreCase)) {
            Send(new CharacterPick { Id = character.Id });
            return;
        }

        _screen.Ask(T.TakeOverTitle, T.TakeOverQuestion(character.LastPlayedBy), yes => {
            Log("characters", "take_over_question", ("answer", yes));
            if (yes) Send(new CharacterPick { Id = character.Id });
            else ShowCharacters();
        });
    }

    /// <summary>A message is about the action before: it goes with the next one.</summary>
    private void ClearError() {
        if (_error.Length == 0) return;

        _error = "";
        ShowCharacters();
    }

    private void NewCharacter() {
        ClearError();
        var proposal = Unused(_ownName, _list.Characters.Select(c => c.Name));
        _screen.AskName(T.NewCharacterTitle, proposal, name => Send(new CharacterPick { NewName = name }));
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

    /// <inheritdoc />
    public void PickExport(WorldStore store, IReadOnlyList<ExportSlot> slots, Action<ExportChoice?> onPicked) =>
        PickExport(new StoreWorldSource(store), slots, onPicked);

    internal void PickExport(IWorldSource source, IReadOnlyList<ExportSlot> slots, Action<ExportChoice?> onPicked) {
        Open("export-worlds");
        ExportWorlds(source, slots, onPicked, null);
    }

    private void ExportWorlds(
        IWorldSource source, IReadOnlyList<ExportSlot> slots, Action<ExportChoice?> onPicked, string? select
    ) {
        var error = "";
        var worlds = Attempt(source.List, ref error) ?? [];
        Action back = () => {
            Log("export", "back");
            Leave(true);
            onPicked(null);
        };
        _screen.Show(new Page {
            Id = "export-worlds",
            Title = T.ExportWorldTitle,
            Notice = T.ExportNotice,
            Error = error,
            Empty = T.ExportEmpty,
            Rows = worlds.Select(w => WorldRow(source, worlds, w)).ToList(),
            Select = select,
            Choose = row => Characters(row.Key),
            Back = back,
            Buttons = [
                new PageButton { Label = T.Back },
                new PageButton {
                    Label = T.Choose, Enabled = worlds.Count > 0, Press = () => Characters(_screen.Selected?.Key)
                }
            ]
        });
        Log("export", "worlds", ("count", worlds.Count));
        return;

        void Characters(string? folder) {
            if (folder != null) ExportCharacters(source, slots, onPicked, folder, null);
        }
    }

    private void ExportCharacters(
        IWorldSource source, IReadOnlyList<ExportSlot> slots, Action<ExportChoice?> onPicked, string folder,
        string? select
    ) {
        var error = "";
        var characters = (Attempt(() => source.Characters(folder), ref error) ?? [])
            .OrderByDescending(c => c.Value.LastPlayed).ToList();
        _screen.Show(new Page {
            Id = "export-characters",
            Title = T.ExportCharacterTitle,
            Error = error,
            Empty = T.ExportNoCharacters,
            // A character that was never saved has nothing to copy
            Rows = characters.Select(c => new PageRow {
                Key = c.Key,
                Title = c.Value.Name,
                Right = T.CharacterWhen(c.Value.LastPlayed),
                Detail = c.Value.Save == null
                    ? T.NotPlayed
                    : T.CharacterDetail(c.Value.Summary, c.Value.LastPlayedBy),
                Enabled = c.Value.Save != null
            }).ToList(),
            Select = select,
            Choose = row => Slots(row.Key),
            Back = () => ExportWorlds(source, slots, onPicked, folder),
            Buttons = [
                new PageButton { Label = T.Back },
                new PageButton {
                    Label = T.Choose, Enabled = characters.Count > 0, Press = () => Slots(_screen.Selected?.Key)
                }
            ]
        });
        return;

        void Slots(string? id) {
            var character = characters.FirstOrDefault(c => c.Key == id);
            if (character.Value?.Save != null) {
                ExportSlots(source, slots, onPicked, folder, character.Key, character.Value.Name);
            }
        }
    }

    private void ExportSlots(
        IWorldSource source, IReadOnlyList<ExportSlot> slots, Action<ExportChoice?> onPicked, string folder,
        string id, string name
    ) {
        Show("");
        return;

        void Show(string locked) => _screen.Show(new Page {
            Id = "export-slots",
            Title = T.ExportSlotTitle,
            Locked = locked,
            Rows = slots.Select(s => new PageRow {
                Key = s.Slot.ToString(),
                Title = T.Slot(s.Slot),
                Detail = s.IsUsed ? s.Description : T.SlotEmpty
            }).ToList(),
            // Only counts when the page is first shown: an empty slot, so nothing is replaced without going there
            Select = slots.FirstOrDefault(s => !s.IsUsed)?.Slot.ToString(),
            Choose = row => Choose(row.Key),
            Back = () => {
                _exportResult = null;
                ExportCharacters(source, slots, onPicked, folder, id);
            },
            Buttons = [
                new PageButton { Label = T.Back },
                new PageButton { Label = T.Choose, Press = () => Choose(_screen.Selected?.Key) }
            ]
        });

        void Choose(string? key) {
            var slot = slots.FirstOrDefault(s => s.Slot.ToString() == key);
            if (slot == null) return;

            if (!slot.IsUsed) {
                Export(slot);
                return;
            }

            _screen.Ask(T.OverwriteTitle, T.OverwriteQuestion(slot.Slot, slot.Description), yes => {
                Log("export", "overwrite_question", ("answer", yes), ("slot", slot.Slot));
                if (yes) Export(slot);
            });
        }

        void Export(ExportSlot slot) {
            Log("export", "picked", ("slot", slot.Slot), ("used", slot.IsUsed));
            // Before the call: the answer may come from within it
            _exportResult = error => {
                Log("export", "result", ("ok", error == null));
                Show("");
                if (error == null) {
                    _screen.Tell(T.ExportSlotTitle, T.ExportDone(name, slot.Slot), () => Leave(true));
                } else {
                    _screen.Tell(T.ExportFailedTitle, error, () => { });
                }
            };
            Show(T.Exporting);
            try {
                onPicked(new ExportChoice(folder, id, slot.Slot));
            } catch (Exception e) {
                Logger.Error($"Export failed:\n{e}");
                ShowExportResult(T.ExportFailed);
            }
        }
    }

    /// <inheritdoc />
    public void ShowExportResult(string? error) {
        var result = _exportResult;
        _exportResult = null;
        if (_screen.PageId == "export-slots") result?.Invoke(error);
    }

    private void Open(string page) {
        if (_screen.IsOpen) {
            if (_screen.PageId != page) _screen.Close();
            else return;
        }

        _hideMenu();
    }

    /// <summary>Close the menu. Going back leads to the multiplayer menu.</summary>
    private void Leave(bool back) {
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
