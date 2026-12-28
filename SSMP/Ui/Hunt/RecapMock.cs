// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;

namespace SSMP.Ui.Hunt;

/// <summary>Made-up matches for looking at the recap and for tests. The own player of them is Jax.</summary>
internal static class RecapMock {
    private static readonly string[] Areas = ["MOSS_CAVE", "BONE_FOREST", "DOCKS", "GREYMOOR", "BELLTOWN"];

    /// <summary><c>recap</c> for two players, <c>recap4</c> for four, anything else for a crowded eight.</summary>
    public static HuntRecap Of(string screen) => screen switch {
        "recap" => Make(["Jax"], ["Sam"], 1114, false, 3),
        "recap4" => Make(["Jax", "Ada"], ["Sam", "Bo"], 1421, false, 5),
        _ => Make(
            ["Jax", "Ada", "Smith, John", "WWWWWWWWWWWWWWWWWWWW"], ["Sam", "Bo", "Hornet <b>", "Lace"], 2520, true, 7
        )
    };

    /// <summary>A match of this length in which things happen; the same every time.</summary>
    /// <param name="runners">The names of the runners; the last one leaves in a crowded match.</param>
    /// <param name="hunters">The names of the hunters.</param>
    /// <param name="length">Seconds.</param>
    /// <param name="infection">The second runner is turned halfway.</param>
    /// <param name="seed">What varies the run of it.</param>
    /// <param name="events">About how many events at least, on top of the fixed ones.</param>
    public static HuntRecap Make(string[] runners, string[] hunters, int length, bool infection, int seed,
        int events = 0) {
        var random = new Random(seed);
        var list = new List<HuntEvent> { new() { At = 0, Kind = HuntEventKind.Started } };
        var spans = runners.Concat(hunters).Distinct().ToDictionary(n => n, _ => new List<int>());
        var area = () => Areas[random.Next(Areas.Length)];
        string[] bosses = [
            "defeatedMossMother", "defeatedBellBeast", "defeatedLace1", "defeatedBoneFlyerGiant", "defeatedLastJudge",
            "spinnerDefeated", "defeatedSongGolem"
        ];
        string[] abilities = [
            "hasDash", "hasWalljump", "hasHarpoonDash", "hasNeedolin", "hasDoubleJump", "hasSuperJump", "hasBrolly"
        ];

        foreach (var runner in runners) spans[runner].AddRange([0, -1]);
        for (var i = 0; i < hunters.Length; i++) {
            var at = System.Math.Min(length - 1, 30 + i * 45);
            list.Add(new HuntEvent { At = at, Kind = HuntEventKind.HunterSpawned, Who = hunters[i] });
            spans[hunters[i]].AddRange([at, -1]);
        }

        var turned = infection && runners.Length > 1 ? runners[1] : null;
        var turnedAt = length / 2;
        var wanted = System.Math.Max(events, 4 + length / 90);
        var clock = 90.0;
        var step = System.Math.Max(1.0, (length - 120.0) / wanted);
        for (var i = 0; i < wanted && clock < length - 5; i++, clock += step) {
            var at = (int) clock;
            var runner = runners[random.Next(runners.Length)];
            var hunter = hunters[random.Next(hunters.Length)];
            // Who was turned or has left does nothing as a runner any more
            if (runner == turned && at >= turnedAt - 30 || infection && runner == runners[^1] && at >= length * 3 / 4 - 30) {
                runner = runners[0];
            }
            switch (i % 5) {
                case 0:
                    list.Add(new HuntEvent {
                        At = at, Kind = HuntEventKind.BossBeaten,
                        Who = runners.Length > 1 && !(infection && at >= length * 3 / 4 - 30)
                            ? $"{runners[0]}, {runners[^1]}"
                            : runners[0],
                        What = bosses[i / 5 % bosses.Length], Area = area()
                    });
                    break;
                case 1:
                    list.Add(new HuntEvent {
                        At = at, Kind = HuntEventKind.AbilityGained, Who = runner,
                        What = abilities[i / 5 % abilities.Length], Area = area()
                    });
                    break;
                case 2:
                case 4:
                    // A hunter falls and comes back half a minute later
                    var victim = i % 5 == 2 ? hunter : runner;
                    var by = i % 5 == 2 ? runner : hunter;
                    list.Add(new HuntEvent {
                        At = at, Kind = HuntEventKind.Kill, Who = victim, By = by, Area = area()
                    });
                    Gap(victim, at, at + 30);
                    if (i % 5 == 2 && at + 30 < length) {
                        list.Add(new HuntEvent { At = at + 30, Kind = HuntEventKind.HunterSpawned, Who = victim });
                    }

                    break;
                default:
                    list.Add(new HuntEvent { At = at, Kind = HuntEventKind.Revived, Who = runner, Area = area() });
                    break;
            }
        }

        if (turned != null) {
            list.Add(new HuntEvent { At = turnedAt, Kind = HuntEventKind.Turned, Who = turned });
            list.Add(new HuntEvent { At = turnedAt + 40, Kind = HuntEventKind.HunterSpawned, Who = turned });
            Gap(turned, turnedAt - 20, turnedAt + 40);
        }

        if (infection) {
            var gone = runners[^1];
            var at = length * 3 / 4;
            list.Add(new HuntEvent { At = at, Kind = HuntEventKind.Left, Who = gone });
            Gap(gone, at, length);
            list.Add(new HuntEvent { At = length / 3, Kind = HuntEventKind.Paused });
            list.Add(new HuntEvent { At = length / 3, Kind = HuntEventKind.Resumed });
        }

        list.Add(new HuntEvent {
            At = length, Kind = HuntEventKind.ActReached, Who = runners[0], What = "1"
        });
        list.Add(new HuntEvent { At = length, Kind = HuntEventKind.Ended });

        var recap = new HuntRecap {
            Match = 1, Length = length, End = HuntEnd.GoalReached, Winner = HuntTeam.Runner,
            Events = list.OrderBy(e => e.At).ToList(),
            Highlights = [
                $"First blood: {hunters[0]} killed {runners[0]} after 3:30",
                $"Longest chase: {runners[0]} by {hunters[0]}, 3:12", $"Most kills: {hunters[0]}, 2",
                $"Lasted longest: {runners[0]}, {HuntTexts.Time(length)}"
            ]
        };
        foreach (var name in spans.Keys) {
            var runs = runners.Contains(name);
            recap.Players.Add(new HuntRecapPlayer {
                Name = name, Team = runs ? HuntTeam.Runner : HuntTeam.Hunter, Turned = name == turned,
                Spans = spans[name],
                Stats = new HuntStats {
                    Survived = length, Deaths = list.Count(e => e.Kind == HuntEventKind.Kill && e.Who == name),
                    Kills = list.Count(e => e.Kind == HuntEventKind.Kill && e.By == name),
                    Bosses = runs ? 2 : 0, Rooms = runs ? 40 : 0, Chase = 95, LongestChase = 41
                },
                RunnerStats = name == turned
                    ? new HuntStats { Survived = turnedAt, Deaths = 1, Abilities = 1, Rooms = 21 }
                    : null
            });
        }

        return recap;

        // Out of the game from one moment to another
        void Gap(string name, int from, int to) {
            var pairs = spans[name];
            if (pairs.Count == 0 || pairs[^1] != -1 || pairs[^2] > from) return;

            pairs[^1] = from;
            if (to < length) pairs.AddRange([to, -1]);
        }
    }
}
