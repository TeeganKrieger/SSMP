// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Ui.World;
using T = SSMP.Ui.Hunt.HuntUiTexts;

namespace SSMP.Ui.Hunt;

/// <summary>
/// The lobby of a Manhunt world: runners, undecided and hunters side by side, the rules and settings of the next match
/// and the recap of the last one.
/// </summary>
internal partial class HuntUi {
    private const string LobbyPage = "hunt-lobby";
    private const string PlayerPage = "hunt-player";
    private const string RulesPage = "hunt-rules";
    private const string SettingsPage = "hunt-settings";
    private const string RecapPage = "hunt-recap";
    private const string PresetKey = "preset";

    /// <summary>Seconds that a changed value is shown before the server has to have it.</summary>
    private const float PendingTime = 3f;

    /// <summary>Which of the pages is on show.</summary>
    private string _page = LobbyPage;

    /// <summary>Whose page is open.</summary>
    private ushort _player;

    /// <summary>The match whose recap has been shown once.</summary>
    private int? _recapSeen;

    /// <summary>The player chose to go: no lobby until the session is gone.</summary>
    private bool _leaving;

    private readonly Dictionary<string, (string Value, float Until)> _pending = new();

    private void ResetLobby() {
        _page = LobbyPage;
        _recapSeen = null;
        _recapView = null;
        _leaving = false;
        _pending.Clear();
        _automatedTeam = null;
        _automatedStart = null;
    }

    private void OpenLobby() {
        _hideMenu();
        _page = LobbyPage;
        DrawLobby();
        Log("lobby", "shown");
        FollowRecap();
    }

    /// <summary>The recap of a match opens by itself, once.</summary>
    private void FollowRecap() {
        if (_link?.Recap is not { } recap || _recapSeen == recap.Match || _lobby.Asking) return;

        _recapSeen = recap.Match;
        _page = RecapPage;
        DrawLobby();
        Log("recap", "timeline");
    }

    /// <summary>Draw whatever page is open anew, with what the server says now.</summary>
    private void DrawLobby() {
        if (_link?.Status is not { } status) return;

        foreach (var key in _pending.Where(p => p.Value.Until < UnityEngine.Time.unscaledTime || Arrived(status, p))
                     .Select(p => p.Key).ToList()) {
            _pending.Remove(key);
        }

        _lobby.Show(_page switch {
            PlayerPage when status.Players.FirstOrDefault(p => p.Id == _player) is { } player =>
                Player(status, player),
            RulesPage => Rules(status),
            SettingsPage => Settings(status),
            RecapPage when _link.Recap is { } recap => Recap(recap),
            _ => Lobby(status)
        });
    }

    private void Go(string page) {
        _page = page;
        DrawLobby();
    }

    /// <summary>Whether the own player may put this one into a team.</summary>
    private static bool MayMove(HuntStatus status, HuntPlayer player, ushort ownId) => status.Rules.HuntTeamPick switch {
        0 => status.CanManage || player.Id == ownId,
        1 => status.CanManage,
        _ => false
    };

    private Page Lobby(HuntStatus status) {
        var rules = status.Rules;
        var own = _link!.Own;
        var ordered = rules.HuntOrder == 1 || rules.HuntNextHunters > 0;
        var rows = new List<PageRow>();
        HuntTeam[] teams = [HuntTeam.Runner, HuntTeam.None, HuntTeam.Hunter];
        for (var column = 0; column < teams.Length; column++) {
            var team = teams[column];
            if (own != null && own.Team != team && team != HuntTeam.None && MayMove(status, own, _link.OwnId)) {
                rows.Add(new PageRow {
                    Key = "join:" + (int) team, Title = T.Join, Column = column
                });
            }

            var members = status.Players.Where(p => p.Team == team)
                .OrderBy(p => team == HuntTeam.Hunter && p.Order > 0 ? p.Order : int.MaxValue).ThenBy(p => p.Name);
            foreach (var p in members) {
                var name = p.Id == _link.OwnId ? p.Name + T.You : p.Name;
                rows.Add(new PageRow {
                    Key = "player:" + p.Id,
                    Title = ordered && team == HuntTeam.Hunter && p.Order > 0 ? $"{p.Order}. {name}" : name,
                    Column = column,
                    Color = team == HuntTeam.None ? null : ColorOf(team)
                });
            }
        }

        var line = T.RuleLine(WorldPageRows.PresetName(Gamemode.Manhunt,
            RuleCatalog.PresetOf(Gamemode.Manhunt, rules)), HuntTexts.Goal(rules));
        var page = new Page {
            Id = LobbyPage,
            Title = T.LobbyTitle,
            Kind = PageKind.Columns,
            Columns = teams.Select(team => new PageColumn(HuntTexts.Teams(team), ColorOf(team))).ToList(),
            Rows = rows,
            Select = own == null ? null : "player:" + own.Id,
            Notice = status.StartRefusal ?? (status.CanManage ? "" : T.WaitForHost),
            // Why it cannot start goes first
            Status = rules.HuntTeamPick == 2 && status.StartRefusal == null ? T.RandomTeams : "",
            Help = row => row.Key.StartsWith("player:", StringComparison.Ordinal) &&
                          status.Players.FirstOrDefault(p => "player:" + p.Id == row.Key) is { } p &&
                          MayMove(status, p, _link.OwnId)
                ? $"{line}\n{T.PressToMove}"
                : line,
            Choose = row => {
                var parts = row.Key.Split(':');
                var number = int.Parse(parts[1], CultureInfo.InvariantCulture);
                if (parts[0] == "join") {
                    Send(new HuntAction { Kind = HuntActionKind.SetTeam, Team = (HuntTeam) number });
                    return;
                }

                if (status.Players.FirstOrDefault(p => p.Id == number) is not { } player ||
                    !MayMove(status, player, _link.OwnId)) return;

                _player = player.Id;
                Go(PlayerPage);
            },
            Back = AskLeave
        };

        page.Buttons = [
            new PageButton { Label = T.Leave },
            new PageButton { Label = T.Rules, Press = () => Go(RulesPage) },
            new PageButton { Label = T.Settings, Press = () => Go(SettingsPage) }
        ];
        if (_link.Recap != null) page.Buttons.Add(new PageButton { Label = T.Recap, Press = () => Go(RecapPage) });
        if (status.CanManage) {
            page.Buttons.Add(new PageButton {
                Label = T.Start, Enabled = status.StartRefusal == null, Press = () => AskStart(status)
            });
        }

        return page;
    }

    private void AskStart(HuntStatus status) {
        var random = status.Rules.HuntTeamPick == 2;
        var runners = status.Players.Count(p => p.Team == HuntTeam.Runner);
        var hunters = status.Players.Count(p => p.Team == HuntTeam.Hunter);
        _lobby.Ask(T.StartTitle, T.StartQuestion(random, status.Players.Count, runners, hunters), yes => {
            if (yes) Send(new HuntAction { Kind = HuntActionKind.Start });
        });
    }

    private void AskLeave() {
        var host = _link?.Own?.IsHost == true;
        _lobby.Ask(T.LeaveTitle, host ? T.LeaveHost : T.LeaveGuest, yes => {
            if (!yes) return;

            Log("lobby", "left");
            _leaving = true;
            _lobby.Close();
            var link = _link;
            _leave();
            // The disconnect may have ended the session already
            link?.Clear();
            Reset();
            _showMenu();
        });
    }

    /// <summary>One player: into which team, and their place among the hunters.</summary>
    private Page Player(HuntStatus status, HuntPlayer player) {
        var rows = new List<PageRow>();
        foreach (var team in new[] { HuntTeam.Runner, HuntTeam.Hunter, HuntTeam.None }) {
            rows.Add(new PageRow {
                Key = "team:" + (int) team, Title = HuntTexts.Team(team), Enabled = player.Team != team
            });
        }

        if (status.CanManage && player.Team == HuntTeam.Hunter && status.Rules.HuntOrder == 1) {
            var hunters = status.Players.Count(p => p.Team == HuntTeam.Hunter);
            rows.Add(new PageRow { Key = "earlier", Title = T.Earlier, Enabled = player.Order > 1 });
            rows.Add(new PageRow { Key = "later", Title = T.Later, Enabled = player.Order < hunters });
        }

        return new Page {
            Id = PlayerPage,
            Title = player.Name,
            Kind = PageKind.Entries,
            Rows = rows,
            Choose = row => {
                if (!row.Enabled) return;

                if (row.Key is "earlier" or "later") {
                    Send(new HuntAction {
                        Kind = HuntActionKind.SetOrder, Player = player.Id,
                        Amount = player.Order + (row.Key == "earlier" ? -1 : 1)
                    });
                } else {
                    Send(new HuntAction {
                        Kind = HuntActionKind.SetTeam, Player = player.Id,
                        Team = (HuntTeam) int.Parse(row.Key.Substring(5), CultureInfo.InvariantCulture)
                    });
                }

                Go(LobbyPage);
            },
            Back = () => Go(LobbyPage),
            Buttons = [new PageButton { Label = T.Back }]
        };
    }

    #region Rules and settings

    private static bool Arrived(HuntStatus status, KeyValuePair<string, (string Value, float Until)> pending) {
        if (pending.Key == PresetKey) {
            return RuleCatalog.PresetOf(Gamemode.Manhunt, status.Rules) == pending.Value.Value;
        }

        if (RuleCatalog.Find(pending.Key) is { } rule) return rule.Read(status.Rules) == pending.Value.Value;

        return status.Settings != null && status.Settings.TryGetValue(pending.Key, out var value) &&
               value == pending.Value.Value;
    }

    /// <summary>The rules as they are, with what was just pressed.</summary>
    private WorldRules Shown(HuntStatus status) {
        var rules = status.Rules.Clone();
        if (_pending.TryGetValue(PresetKey, out var preset) &&
            RuleCatalog.Presets(Gamemode.Manhunt).FirstOrDefault(p => p.Id == preset.Value) is { } chosen) {
            rules = chosen.Create();
        }

        foreach (var pair in _pending) RuleCatalog.Find(pair.Key)?.Write(rules, pair.Value.Value);
        return rules;
    }

    private void Change(HuntActionKind kind, string key, string value) {
        if (kind == HuntActionKind.SetPreset) _pending.Clear();
        _pending[key] = (value, UnityEngine.Time.unscaledTime + PendingTime);
        Send(kind == HuntActionKind.SetPreset
            ? new HuntAction { Kind = kind, Id = value }
            : new HuntAction { Kind = kind, Id = key, Value = value });
        DrawLobby();
    }

    private Page Rules(HuntStatus status) {
        var rules = Shown(status);
        var presets = RuleCatalog.Presets(Gamemode.Manhunt);
        var preset = RuleCatalog.PresetOf(Gamemode.Manhunt, rules);
        var rows = new List<PageRow> {
            new() {
                Key = PresetKey, Title = T.Preset, Right = WorldPageRows.PresetName(Gamemode.Manhunt, preset),
                Heading = T.PresetHeading, Arrows = status.CanManage
            }
        };
        rows.AddRange(status.CanManage
            ? WorldPageRows.EditableRules(Gamemode.Manhunt, rules)
            : WorldPageRows.Rules(Gamemode.Manhunt, rules));

        return new Page {
            Id = RulesPage,
            Title = T.RulesTitle,
            Rows = rows,
            Notice = status.CanManage ? "" : T.HostChanges,
            Help = row => row.Key == PresetKey
                ? presets.FirstOrDefault(p => p.Id == preset)?.Help ?? T.CustomRules
                : RuleCatalog.Find(row.Key)?.Help ?? "",
            TwoLineHelp = true,
            Adjust = status.CanManage ? (row, direction) => Step(row.Key, direction) : null,
            Choose = row => {
                if (status.CanManage) Step(row.Key, 1);
            },
            Back = () => Go(LobbyPage),
            Buttons = [new PageButton { Label = T.Back }]
        };

        void Step(string id, int direction) {
            if (id == PresetKey) {
                var at = presets.ToList().FindIndex(p => p.Id == preset);
                var next = at < 0 ? 0 : (at + direction + presets.Count) % presets.Count;
                Change(HuntActionKind.SetPreset, PresetKey, presets[next].Id);
                return;
            }

            if (RuleCatalog.Find(id) is not { } rule) return;

            var changed = rules.Clone();
            WorldPageRows.StepRule(rule, changed, direction);
            if (rule.Read(changed) != rule.Read(rules)) Change(HuntActionKind.SetRule, id, rule.Read(changed));
        }
    }

    private string Value(HuntStatus status, SettingInfo info) =>
        _pending.TryGetValue(info.Id, out var pending) ? pending.Value
        : status.Settings != null && status.Settings.TryGetValue(info.Id, out var value) ? value
        : info.DefaultFor(Gamemode.Manhunt);

    /// <summary>The server settings that a lobby can change; they are locked once the match starts.</summary>
    private Page Settings(HuntStatus status) {
        var rows = SettingCatalog.All
            .Where(info => RuleCatalog.LockOf(Gamemode.Manhunt, info.Id, true) == SettingLock.Open)
            .Where(info => info.Parent == null || SettingCatalog.Find(info.Parent) is not { } parent ||
                           Value(status, parent) != "false")
            .Select(info => new PageRow {
                Key = info.Id, Title = info.Name, Right = WorldPageRows.Display(info, Value(status, info)),
                Heading = info.Group, Arrows = status.CanManage
            }).ToList();

        return new Page {
            Id = SettingsPage,
            Title = T.SettingsTitle,
            Rows = rows,
            Notice = status.CanManage ? "" : T.HostChanges,
            Help = row => SettingCatalog.Find(row.Key)?.HelpFor(Gamemode.Manhunt) ?? "",
            TwoLineHelp = true,
            Adjust = status.CanManage ? (row, direction) => Step(row.Key, direction) : null,
            Choose = row => {
                if (status.CanManage) Step(row.Key, 1);
            },
            Back = () => Go(LobbyPage),
            Buttons = [new PageButton { Label = T.Back }]
        };

        void Step(string id, int direction) {
            if (SettingCatalog.Find(id) is not { } info) return;

            var value = Value(status, info);
            var next = WorldPageRows.Stepped(info, value, direction);
            if (next != value) Change(HuntActionKind.SetRule, id, next);
        }
    }

    #endregion

    /// <summary>The timeline of the recap on show, kept for its selection.</summary>
    private RecapView? _recapView;

    /// <summary>A direction on the page on show, for tools.</summary>
    public void Direct(int x, int y) => (_choice.IsOpen ? _choice : _lobby).Direct(x, y);

    private Page Recap(HuntRecap recap) {
        if (_recapView?.Match != recap.Match) _recapView = new RecapView(recap, Area);

        var rows = new List<PageRow> { new() { Key = "timeline", Block = _recapView } };
        // Two to a line, so that they are seen under the timeline without scrolling
        rows.AddRange(Enumerable.Range(0, (recap.Highlights.Count + 1) / 2).Select(i => new PageRow {
            Key = "highlight:" + i, Title = recap.Highlights[i * 2], Heading = T.Highlights,
            Right = i * 2 + 1 < recap.Highlights.Count ? recap.Highlights[i * 2 + 1] : ""
        }));
        foreach (var team in HuntTexts.Sides) {
            var members = HuntTexts.Members(recap, team);
            if (members.Count == 0) continue;

            rows.Add(new PageRow {
                Key = "table:" + (int) team, Title = HuntTexts.Teams(team), Color = ColorOf(team),
                Cells = HuntTexts.Heads(team), Head = true, Heading = T.Players
            });
            rows.AddRange(members.Select((p, i) => new PageRow {
                Key = $"recap-player:{(int) team}:{i}",
                Title = p.Turned ? p.Name + T.WasTurned : p.Name,
                Cells = HuntTexts.Values(team, p),
                Color = ColorOf(team),
                Heading = T.Players
            }));
        }

        return new Page {
            Id = RecapPage,
            Title = HuntTexts.Title(recap, _link?.Own?.Name),
            Rows = rows,
            // Half of a line each for two highlights side by side
            ValueRoom = 740f,
            TwoLineHelp = true,
            Help = row => row.Block != null ? RecapView.HelpText
                : row.Cells != null ? HuntTexts.Legend
                : row.Right.Length == 0 ? row.Title : $"{row.Title}\n{row.Right}",
            Back = () => Go(LobbyPage),
            Buttons = [new PageButton { Label = T.ToLobby }]
        };
    }
}
