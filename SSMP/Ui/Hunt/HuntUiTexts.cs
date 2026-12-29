// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-29: The texts are in texts.json

using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Ui.Hunt;

/// <summary>Every text of the menus and the HUD of Manhunt; what the web page says too is in <see cref="HuntTexts"/>.
/// </summary>
internal static class HuntUiTexts {
    public static string LobbyTitle => Texts.Get("manhunt.lobby.lobby_title");

    public static string BackToLobby => Texts.Get("manhunt.joining.back_to_lobby");
    public static string TurnedTitle => Texts.Get("manhunt.joining.turned_title");
    public static string TurnedLine => Texts.Get("manhunt.joining.turned_line");
    public static string Okay => Texts.Get("manhunt.joining.okay");
    public static string HostGone => Texts.Get("manhunt.joining.host_gone");
    public static string HostGoneLine => Texts.Get("manhunt.joining.host_gone_line");
    public static string JoinFailed => Texts.Get("manhunt.joining.join_failed");
    public static string JoinFailedLine => Texts.Get("manhunt.joining.join_failed_line");
    public static string NoAnswer => Texts.Get("manhunt.joining.no_answer");
    public static string Retrying => Texts.Get("manhunt.joining.retrying");
    public static string LeaveJoined => Texts.Get("manhunt.joining.leave_joined");
    public static string LeaveHosted => Texts.Get("manhunt.joining.leave_hosted");
    public static string Join => Texts.Get("manhunt.lobby.join");
    public static string You => Texts.Get("manhunt.lobby.you");
    public static string PressToMove => Texts.Get("manhunt.lobby.press_to_move");
    public static string WaitForHost => Texts.Get("manhunt.lobby.wait_for_host");
    public static string RandomTeams => Texts.Get("manhunt.lobby.random_teams");
    public static string Leave => Texts.Get("manhunt.lobby.leave");
    public static string Rules => Texts.Get("manhunt.lobby.rules");
    public static string Settings => Texts.Get("manhunt.lobby.settings");
    public static string Recap => Texts.Get("manhunt.lobby.recap");
    public static string Start => Texts.Get("manhunt.lobby.start");
    public static string Back => Texts.Get("manhunt.lobby.back");
    public static string ToLobby => Texts.Get("manhunt.lobby.to_lobby");

    public static string StartTitle => Texts.Get("manhunt.lobby.start_title");
    public static string LeaveTitle => Texts.Get("manhunt.lobby.leave_title");
    public static string LeaveHost => Texts.Get("manhunt.lobby.leave_host");
    public static string LeaveGuest => Texts.Get("manhunt.lobby.leave_guest");

    public static string Earlier => Texts.Get("manhunt.lobby.earlier");
    public static string Later => Texts.Get("manhunt.lobby.later");

    public static string Preset => Texts.Get("manhunt.lobby.preset");
    public static string PresetHeading => Texts.Get("manhunt.lobby.preset_heading");
    public static string RulesTitle => Texts.Get("manhunt.lobby.rules_title");
    public static string SettingsTitle => Texts.Get("manhunt.lobby.settings_title");
    public static string HostChanges => Texts.Get("manhunt.lobby.host_changes");
    public static string CustomRules => Texts.Get("manhunt.lobby.custom_rules");

    public static string Highlights => Texts.Get("manhunt.recap.highlights");
    public static string Players => Texts.Get("manhunt.recap.players");
    public static string Timeline => Texts.Get("manhunt.recap.timeline");
    public static string WasTurned => Texts.Get("manhunt.recap.was_turned");

    public static string ChoiceTitle => Texts.Get("manhunt.match.choice_title");
    public static string GameStart => Texts.Get("manhunt.match.game_start");

    public static string LoadingLine => Texts.Get("manhunt.match.loading_line");
    public static string WaitingOthers => Texts.Get("manhunt.match.waiting_others");
    public static string RunnerTeam => Texts.Get("manhunt.match.runner_team");
    public static string HunterTeam => Texts.Get("manhunt.match.hunter_team");
    public static string HunterGoal => Texts.Get("manhunt.match.hunter_goal");
    public static string Victory => Texts.Get("manhunt.match.victory");
    public static string Defeat => Texts.Get("manhunt.match.defeat");
    public static string RunnersWin => Texts.Get("manhunt.match.runners_win");
    public static string HuntersWin => Texts.Get("manhunt.match.hunters_win");
    public static string Paused => Texts.Get("manhunt.match.paused");
    public static string ResumeHint => Texts.Get("manhunt.match.resume_hint");
    public static string Out => Texts.Get("manhunt.match.out");

    public static string MatchEntry => Texts.Get("manhunt.match.match_entry");
    public static string PauseMatch => Texts.Get("manhunt.match.pause_match");
    public static string ResumeMatch => Texts.Get("manhunt.match.resume_match");
    public static string EndMatch => Texts.Get("manhunt.match.end_match");
    public static string EndQuestion => Texts.Get("manhunt.match.end_question");

    public static string RuleLine(string preset, string goal) =>
        Texts.Get("manhunt.lobby.rule_line", ("preset", preset), ("goal", goal));

    public static string StartQuestion(bool random, int players, int runners, int hunters) => random
        ? Texts.Get("manhunt.lobby.start_random", ("players", players))
        : Texts.Get("manhunt.lobby.start_teams",
            ("runners", runners == 1
                ? Texts.Get("manhunt.lobby.one_runner")
                : Texts.Get("manhunt.lobby.runners", ("count", runners))),
            ("hunters", hunters == 1
                ? Texts.Get("manhunt.lobby.one_hunter")
                : Texts.Get("manhunt.lobby.hunters", ("count", hunters))));

    /// <summary>Why the match ended, for a goal of the game number <paramref name="goal"/>.</summary>
    public static string Reason(HuntDecision decision, int goal) => decision.End switch {
        HuntEnd.RunnersDead => Texts.Get("manhunt.match.reason_runners_dead"),
        HuntEnd.TimeUp => Texts.Get("manhunt.match.reason_time_up"),
        _ => decision.What switch {
            "defeatedLastJudge" => Texts.Get("manhunt.match.reason_last_judge"),
            "defeatedPhantom" => Texts.Get("manhunt.match.reason_phantom"),
            _ => goal == 0
                ? Texts.Get("manhunt.match.reason_citadel")
                : Texts.Get("manhunt.match.reason_act", ("act", goal + 1))
        }
    };

    public static string YouStart(string time) => Texts.Get("manhunt.match.you_start", ("time", time));

    public static string GoingOn(int seconds) => Texts.Get("manhunt.match.going_on", ("seconds", seconds));

    public static string Lifeline(string key) => Texts.Get("manhunt.match.lifeline", ("key", key));

    public static string LifelineIn(string time) => Texts.Get("manhunt.match.lifeline_in", ("time", time));

    public static string Lives(int lives) => lives == 1
        ? Texts.Get("manhunt.match.one_life")
        : Texts.Get("manhunt.match.lives", ("lives", lives));
}
