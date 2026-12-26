// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Util;
using CharacterInfo = SSMP.Game.World.CharacterInfo;

namespace SSMP.Ui.World;

/// <summary>
/// Opens the world menus with made-up entries, to look at them from the test harness (reflection only, no command of a
/// player). Reads and writes no file, and what is chosen is only logged.
/// </summary>
internal static class WorldUiDebug {
    /// <summary>Set by the UI manager.</summary>
    internal static WorldUi? Ui;

    /// <summary>Set by the UI manager: whether the multiplayer menu is on show.</summary>
    internal static Func<bool> MenuOpen = () => false;

    /// <param name="screen"><c>worlds</c>, <c>characters</c>, <c>joiner</c>, <c>import</c> or <c>error</c>; for a Steel
    /// Soul world <c>steel</c> and <c>steel-over</c> (the run is over). The pages behind them, as creating a world or a
    /// character, are reached with <see cref="Select"/> and <see cref="Press"/>.</param>
    /// <param name="count">How many entries.</param>
    public static string Show(string screen, int count) {
        if (Ui == null) return "no ui";

        Ui.Dismiss();
        var source = new FakeSource(count);
        switch (screen) {
            case "worlds":
                Ui.PickWorld(source, folder => Log("worlds", folder ?? "back"));
                break;
            case "characters":
            case "joiner":
            case "error":
            case "steel":
            case "steel-over":
                var list = Characters(count);
                if (screen.StartsWith("steel")) MakeSteelSoul(list, screen == "steel-over");
                Ui.PickCharacter(
                    list, list.Characters.Count > 1 ? "c1" : null, "Jax", screen is "characters" or "error",
                    screen == "joiner"
                        ? "The server you are connecting to has an older version of a save file you have. Your newer save will be preserved."
                        : null,
                    pick => {
                        Log("characters", pick == null ? "back" : pick.Id ?? pick.NewName!);
                        if (pick != null) Ui.ShowPickError(CharacterPickError.InUse);
                    },
                    edit => {
                        Log("edit", edit.NewName ?? "delete");
                        if (edit.NewName == null) list.Characters.RemoveAll(c => c.Id == edit.Id);
                        else list.Characters.First(c => c.Id == edit.Id).Name = edit.NewName;
                        Ui.UpdateCharacters(list);
                    }
                );
                if (screen == "error") Ui.ShowPickError(CharacterPickError.InUse);
                break;
            case "import":
                // Slot 3 fails, so that both ends can be looked at
                Ui.PickImport(source, count == 3 ? 3 : 2, choice => {
                    Log("import", choice.CharacterId);
                    return count == 3 ? "The disk is full, nothing was written." : null;
                }, () => Log("import", "done"), MenuOpen());
                break;
            default:
                return "unknown screen";
        }

        return "shown";
    }

    /// <summary>The parts of the game's save slot that the lists are drawn after, with their places. Open a list
    /// first.</summary>
    public static string DescribeSlots() => Ui?.DescribeSlots() ?? "no ui";

    /// <summary>The slots on the open list as they were built: places and sizes on the canvas (1080 high), their
    /// pictures and texts as drawn, and which texts leave their slot.</summary>
    public static string MeasureSlots() => Ui?.MeasureSlots() ?? "no ui";

    /// <summary>The names and sizes of the game's pictures that are loaded right now and have this in their name.</summary>
    public static string LoadedSprites(string part) => string.Join("\n",
        UnityEngine.Resources.FindObjectsOfTypeAll<UnityEngine.Sprite>()
            .Where(s => s.name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0)
            .Select(s => $"{s.name} {s.rect.width:0}x{s.rect.height:0}").Distinct().OrderBy(s => s));

    /// <summary>Everything on the page as text: rows, buttons, help, notice, error and a question.</summary>
    public static string State() => Ui?.Describe() ?? "no ui";

    /// <summary>Select an entry by its key, as <c>new:</c> for the empty slot or <c>c1</c> for a character.</summary>
    public static string Select(string key) {
        Ui?.Select(key);
        return State();
    }

    /// <summary>Press a key: <c>left</c>, <c>right</c>, <c>confirm</c>, <c>back</c>, or <c>button</c> followed by the number
    /// of a button.</summary>
    public static string Press(string key) {
        Ui?.Press(key);
        return State();
    }

    public static string Hide() {
        Ui?.Cancel();
        return "hidden";
    }

    private static void MakeSteelSoul(CharacterList list, bool over) {
        list.World = new WorldMeta {
            WorldId = "w", Name = "Steel", Gamemode = Gamemode.SteelSoul, Preset = "brutal", RunOver = over
        };
        list.Rules = RuleCatalog.Presets(Gamemode.SteelSoul).First(p => p.Id == "brutal").Create();
        for (var i = 0; i < list.Characters.Count; i++) {
            var character = list.Characters[i];
            // Every third has none yet
            character.Difficulty = i % 3 == 2 ? null : new DifficultyProfile();
            character.Life = over || i % 5 == 3 ? LifeState.Fallen : i % 5 == 1 ? LifeState.Bound : LifeState.Alive;
        }
    }

    private static void Log(string screen, string result) =>
        TestEventLog.Log("world_ui_debug", ("screen", screen), ("result", result));

    private static string Name(int i) => (i % 5) switch {
        0 => "Jax",
        1 => "Playthrough with a very long name that goes on and on and on WWWWWWWWWW",
        2 => "Sam",
        3 => "MMMMMMMMMMMMMMMMMMMMMMMMMMMMMMMM",
        _ => "Hornet <b>"
    } + (i < 5 ? "" : $" {i + 1}");

    private static CharacterSummary Summary(int i) => new() {
        Health = 5 + i % 6, PlayTime = i % 7 == 6 ? 0f : 3600f * i + 754f,
        Silk = 9 + i % 9, Completion = i * 9 % 101, Area = i % 2 == 0 ? "MOSS_CAVE" : "CITY_OF_SONG",
        Rest = i % 5 == 4 ? "Bellhome" : null, Act3 = i % 4 == 3, BrokenSpool = i % 8 == 5,
        Crest = (i % 4) switch { 0 => "Hunter", 1 => "Reaper", 2 => "Wanderer", _ => "Witch" },
        // The third was last saved with an older version
        Rosaries = i == 3 ? null : i * 137, Shards = i == 3 ? null : i * 45 % 400
    };

    private static CharacterList Characters(int count) => new() {
        Characters = Enumerable.Range(0, count).Select(i => new CharacterInfo {
            Id = $"c{i}",
            Name = Name(i),
            LastPlayedBy = i % 3 == 0 ? "Jax" : "Somebody with a long name",
            LastPlayed = DateTime.UtcNow.AddHours(-i * 11),
            Difficulty = i % 4 == 3 ? null
                : DifficultyProfile.TryCreateFromPreset(i % 2 == 0 ? "normal" : "assist", out var profile) ? profile
                : null,
            InUse = i % 6 == 2,
            Summary = Summary(i)
        }).ToList()
    };

    private class FakeSource : IWorldSource {
        private readonly List<WorldEntry> _worlds;
        private readonly int _count;

        public FakeSource(int count) {
            _count = count;
            _worlds = Enumerable.Range(0, count).Select(i => new WorldEntry(
                $"w{i}",
                // The first two are copies of one world: an own save and one from another player's server
                new WorldMeta {
                    WorldId = i < 2 ? "w" : $"w{i}", Name = Name(i < 2 ? 0 : i), Act = 1 + i % 3,
                    LastPlayed = DateTime.UtcNow.AddHours(-i * 17), HostName = i == 1 ? "Jax" : "",
                    Gamemode = i % 3 == 2 ? Gamemode.SteelSoul : Gamemode.Standard,
                    Preset = i % 3 == 2 ? i % 2 == 0 ? "forgiving" : RuleCatalog.CustomPreset : null, RunOver = i == 8,
                    SaveCounter = i is 1 or 4 ? 1 : 0
                },
                Enumerable.Range(0, i % 4).Select(j => new WorldCharacter {
                    Name = Name(j), LastPlayedBy = j % 2 == 0 ? "Jax" : "Sam",
                    LastPlayed = DateTime.UtcNow.AddHours(-j), Summary = Summary(i + j)
                }).ToList(),
                i == 2, DateTime.UtcNow.AddHours(-i * 17),
                count < 2 || i > 1 ? CopyAge.Only : i == 0 ? CopyAge.Newest : CopyAge.Older
            )).ToList();
        }

        public List<WorldEntry> List() => _worlds.ToList();

        public bool HostedHere(WorldMeta meta) => meta.SaveCounter == 0;

        public IReadOnlyList<KeyValuePair<string, WorldCharacter>> Characters(string folder) =>
            Enumerable.Range(0, _count).Select(i => new KeyValuePair<string, WorldCharacter>($"c{i}",
                new WorldCharacter {
                    Name = Name(i), LastPlayedBy = "Jax", LastPlayed = DateTime.UtcNow.AddHours(-i),
                    Summary = Summary(i), Save = i % 7 == 6 ? null : new JRaw("{}")
                })).ToList();

        public string Create(NewWorld world) {
            var folder = $"new{_worlds.Count}";
            var meta = WorldSave.Create(world.Name, world.Mode, world.Rules, world.Settings).Meta;
            _worlds.Insert(0, new WorldEntry(folder, meta, [], false, DateTime.UtcNow));
            return folder;
        }

        public bool Rename(string folder, string name) {
            var world = _worlds.FirstOrDefault(w => w.Folder == folder);
            if (world != null) world.Meta.Name = name;
            return world != null;
        }

        public bool Delete(string folder) => _worlds.RemoveAll(w => w.Folder == folder) > 0;
    }
}
