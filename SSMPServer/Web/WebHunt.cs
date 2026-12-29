// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using Newtonsoft.Json.Linq;
using SSMP.Game.World;
using SSMP.Logging;
using SSMP.Ui.Hunt;
using SSMP.Util;

namespace SSMPServer.Web;

/// <summary>
/// What the web page shows of a Manhunt world: phase, teams and the recap of the last match. In the lobby its rules can
/// be changed. During a match nobody's place is shown.
/// </summary>
internal sealed partial class WebApp {
    private const string PresetId = "preset";

    /// <summary>The match of the open world, null in any other. A field, so that a test can stand in.</summary>
    internal Func<HuntStatus?> Hunt;

    /// <summary>See <see cref="IHuntAdmin.AdminHuntAction"/>.</summary>
    internal Func<HuntAction, string, string?> HuntChange;

    /// <summary>The server's side of the match, null where this server has none.</summary>
    private IHuntAdmin? HuntAdmin => (object) _server as IHuntAdmin ?? (object) _server.Worlds as IHuntAdmin;

    private object? HuntOfPage(HuntStatus? status) {
        if (status == null) return null;

        var rules = status.Rules;
        var preset = RuleCatalog.PresetOf(Gamemode.Manhunt, rules);
        var lobby = status.Phase == HuntPhase.Lobby;
        return new {
            phase = status.Phase.ToString().ToLowerInvariant(),
            editable = lobby,
            note = lobby
                ? status.StartRefusal ?? Texts.Get("web.ready_to_start_in_the")
                : status.Phase == HuntPhase.Paused ? status.PauseReason ?? "" : "",
            clock = lobby ? null : HuntTexts.Time(status.Clock),
            limit = lobby || status.TimeLimit is not { } limit ? null : HuntTexts.Time(limit),
            goal = HuntTexts.Goal(rules),
            preset,
            presets = RuleCatalog.Presets(Gamemode.Manhunt).Select(p => new { id = p.Id, name = p.Name }),
            rules = RuleCatalog.Of(Gamemode.Manhunt, rules).Select(rule => RuleOfPage(rule, rules)),
            teams = new[] { HuntTeam.Runner, HuntTeam.None, HuntTeam.Hunter }.Select(team => new {
                team = team.ToString().ToLowerInvariant(),
                name = HuntTexts.Teams(team),
                players = status.Players.Where(p => p.Team == team)
                    .OrderBy(p => p.Order > 0 ? p.Order : int.MaxValue).ThenBy(p => p.Name)
                    .Select(p => new {
                        name = p.Name,
                        order = p.Order,
                        role = lobby || p.Role == HuntRole.None ? "" : p.Role.ToString().ToLowerInvariant()
                    })
            }),
            recap = lobby && status.Recap is { } recap ? RecapOfPage(recap) : null
        };
    }

    /// <summary>A rule with everything that can be chosen, as the page shows it.</summary>
    private static object RuleOfPage(RuleInfo rule, WorldRules rules) {
        var values = new List<string>();
        if (rule.IsSwitch) {
            values.AddRange(["false", "true"]);
        } else {
            // "No limit" stands after the numbers
            var none = rule.Min == WorldRules.NoLimit;
            var step = rule.Choices == null ? System.Math.Max(1, rule.Step) : 1;
            for (var i = none ? 0 : rule.Min; i <= rule.Max; i += step) values.Add(i.ToString());
            if (none) values.Add(WorldRules.NoLimit.ToString());
        }

        var now = rule.Read(rules);
        // A value from a command or a preset, between the steps
        if (!values.Contains(now)) values.Add(now);

        var shown = rules.Clone();
        return new {
            id = rule.Id, group = rule.GroupTitle, name = rule.Name, help = rule.Help, value = now,
            options = values.Select(value => {
                rule.Write(shown, value);
                return new { value, label = rule.Describe(shown) };
            }).ToArray()
        };
    }

    private static object RecapOfPage(HuntRecap recap) => new {
        match = recap.Match,
        winner = HuntTexts.Winner(recap),
        how = HuntTexts.How(recap.End),
        length = HuntTexts.Time(recap.Length),
        highlights = recap.Highlights,
        tables = HuntTexts.Sides.Select(team => new {
            team = team.ToString().ToLowerInvariant(),
            name = HuntTexts.Teams(team),
            columns = HuntTexts.Heads(team),
            players = HuntTexts.Members(recap, team).Select(p => new {
                name = p.Name,
                turned = p.Turned,
                values = HuntTexts.Values(team, p)
            })
        }).Where(t => t.players.Any()),
        legend = HuntTexts.Legend,
        events = recap.Events.Select(e => new { at = HuntTexts.Time(e.At), text = HuntTexts.Sentence(e) })
    };

    /// <summary>A rule or the preset of the next match, in the lobby.</summary>
    private HttpResponse ChangeHuntRule(JObject body) {
        if (Hunt() is not { } status) return Answer(400, Texts.Get("web.this_is_no_manhunt_world"));
        if (status.Phase != HuntPhase.Lobby) return Answer(400, Texts.Get("web.the_rules_are_locked_until"));

        var id = Text(body, "id");
        var value = Text(body, "value");
        HuntAction action;
        if (id == PresetId) {
            if (RuleCatalog.Presets(Gamemode.Manhunt).All(p => p.Id != value)) return Answer(400, Texts.Get("web.no_such_preset"));

            action = new HuntAction { Kind = HuntActionKind.SetPreset, Id = value };
        } else {
            if (RuleCatalog.Find(id) is not { Gamemode: Gamemode.Manhunt } rule) return Answer(400, Texts.Get("web.no_such_rule"));
            if (rule.Write(status.Rules.Clone(), value) is { } error) return Answer(400, error + ".");

            action = new HuntAction { Kind = HuntActionKind.SetRule, Id = rule.Id, Value = value };
        }

        if (HuntChange(action, "web") is { } refusal) return Answer(400, refusal);

        Logger.Info($"Web page: changed '{(id == PresetId ? "preset" : action.Id)}' of the match to: {value}");
        return Answer(200, Texts.Get("web.saved"));
    }
}
