// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Hunt;
using SSMP.Game.World;

namespace SSMP.Ui.Hunt;

/// <summary>
/// Looking at the lobby, the recap and the HUD with made-up matches, and pressing on them, for tools. Nothing is sent
/// anywhere: what would be is in <see cref="Sent"/>.
/// </summary>
internal static class HuntUiDebug {
    internal static HuntUi? Ui;

    private static HuntLink? _fake;
    private static HuntLink? _real;
    private static HuntStatus _status = new();

    public static readonly List<string> Sent = [];

    /// <summary>
    /// Show a made-up match: <c>lobby</c>, <c>guest</c> (not the host), <c>recap</c>, <c>loading</c>, <c>running</c>,
    /// <c>waiting</c>, <c>choice</c> or <c>paused</c>. The lobby and recap need the title screen, the rest a game.
    /// </summary>
    public static string Show(string screen) {
        if (Ui == null) return "no ui";

        Hide();
        _real = Ui.Link;
        _fake = new HuntLink { Send = Answer };
        _status = Make(screen);
        Ui.Attach(_fake);
        _fake.Receive(_status, 1);
        return "shown";
    }

    public static string Hide() {
        if (Ui == null || _fake == null) return "hidden";

        _fake.Clear();
        if (_real != null) Ui.Attach(_real);
        _fake = null;
        Sent.Clear();
        return "hidden";
    }

    /// <summary>The page and the HUD as text.</summary>
    public static string State() => Ui?.Describe() ?? "no ui";

    /// <summary>Select an entry by its key, as <c>player:2</c>, <c>join:1</c> or a rule's name.</summary>
    public static string Select(string key) {
        Ui?.Select(key);
        return State();
    }

    /// <summary>Press <c>left</c>, <c>right</c>, <c>confirm</c>, <c>back</c>, or <c>button</c> with its number.</summary>
    public static string Press(string key) {
        Ui?.Press(key);
        return State();
    }

    /// <summary>A little of what a server would do, so that the lobby can be played with.</summary>
    private static void Answer(HuntAction action) {
        Sent.Add($"{action.Kind} {action.Team} {action.Player} {action.Id} {action.Value} {action.Amount}".Trim());
        var player = _status.Players.FirstOrDefault(p => p.Id == (action.Player ?? 1));
        if (action.Kind == HuntActionKind.SetTeam && player != null) player.Team = action.Team;
        if (action.Kind == HuntActionKind.SetRule && RuleCatalog.Find(action.Id!) is { } rule) {
            rule.Write(_status.Rules, action.Value);
        }

        if (action.Kind == HuntActionKind.SetRule) _status.Settings?.Remove(action.Id!);
        if (action.Kind == HuntActionKind.SetRule && RuleCatalog.Find(action.Id!) == null) {
            (_status.Settings ??= new Dictionary<string, string>())[action.Id!] = action.Value!;
        }

        if (action.Kind == HuntActionKind.SetPreset) {
            _status.Rules = RuleCatalog.Presets(Gamemode.Manhunt).First(p => p.Id == action.Id).Create();
        }

        var order = 1;
        foreach (var p in _status.Players) p.Order = p.Team == HuntTeam.Hunter ? order++ : 0;
        _status.StartRefusal = _status.Players.Any(p => p.Team == HuntTeam.Runner) &&
                               _status.Players.Any(p => p.Team == HuntTeam.Hunter)
            ? null
            : "A match needs a runner and a hunter.";
        _status.Number++;
        _fake?.Receive(_status, 1);
    }

    private static HuntStatus Make(string screen) {
        var lobby = screen is "lobby" or "guest" or "recap";
        var status = new HuntStatus {
            Number = 1,
            Phase = screen switch {
                "loading" => HuntPhase.Loading,
                "paused" => HuntPhase.Paused,
                _ => lobby ? HuntPhase.Lobby : HuntPhase.Running
            },
            Match = 1,
            Rules = RuleCatalog.Presets(Gamemode.Manhunt)[1].Create(),
            CanManage = screen != "guest",
            Clock = 61,
            TimeLimit = screen == "running" ? 7200 : null,
            PauseReason = screen == "paused" ? "The host paused the match." : null,
            Players = [
                new HuntPlayer { Id = 1, Name = "Jax", IsHost = screen != "guest" },
                new HuntPlayer { Id = 2, Name = "WWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWW", Team = HuntTeam.Runner },
                new HuntPlayer { Id = 3, Name = "Sam", Team = HuntTeam.Hunter, Order = 1 },
                new HuntPlayer { Id = 4, Name = "Hornet <b>", Team = HuntTeam.Hunter, Order = 2 }
            ]
        };
        if (lobby) {
            status.Settings = SSMP.Game.World.RuleCatalog.Store(new Game.Settings.ServerSettings());
            if (screen == "recap") status.Recap = Recap();
            return status;
        }

        var own = status.Players[0];
        own.Team = HuntTeam.Hunter;
        own.Order = 3;
        own.Role = screen is "waiting" or "choice" ? HuntRole.Waiting : HuntRole.Playing;
        own.SpawnAt = screen == "choice" ? 30 : 135;
        own.FirstSpawn = screen != "choice";
        if (screen == "choice") {
            status.Stations = [
                new HuntStation { Id = "a", Area = "MOSS_CAVE" },
                new HuntStation { Id = "b", Area = "CITY_OF_SONG" }
            ];
        }

        return status;
    }

    private static HuntRecap Recap() {
        var events = new List<HuntEvent> {
            new() { At = 0, Kind = HuntEventKind.Started },
            new() { At = 90, Kind = HuntEventKind.HunterSpawned, Who = "Sam" },
            new() { At = 200, Kind = HuntEventKind.BossBeaten, Who = "Jax", What = "defeatedBellBeast" },
            new() { At = 300, Kind = HuntEventKind.AbilityGained, Who = "Jax", What = "hasDash" }
        };
        for (var i = 0; i < 20; i++) {
            events.Add(new HuntEvent {
                At = 400 + i * 30, Kind = HuntEventKind.Kill, Who = "Jax", By = "Sam", Area = "MOSS_CAVE"
            });
        }

        return new HuntRecap {
            Match = 1, Length = 1114, End = HuntEnd.RunnersDead, Winner = HuntTeam.Hunter, Events = events,
            Highlights = ["Longest chase: Jax by Sam, 3:12", "First blood: Sam"],
            Players = [
                new HuntRecapPlayer {
                    Name = "Jax", Team = HuntTeam.Runner,
                    Stats = new HuntStats { Survived = 1114, Deaths = 2, Bosses = 1, Abilities = 1, Rooms = 40 }
                },
                new HuntRecapPlayer {
                    Name = "Sam", Team = HuntTeam.Hunter, Stats = new HuntStats { Kills = 2, Deaths = 3 }
                }
            ]
        };
    }
}
