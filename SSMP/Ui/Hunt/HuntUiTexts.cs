// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Game.World;

namespace SSMP.Ui.Hunt;

/// <summary>Every text of the menus and the HUD of Manhunt; what the web page says too is in <see cref="HuntTexts"/>.
/// </summary>
internal static class HuntUiTexts {
    public const string LobbyTitle = "Manhunt";

    public const string BackToLobby = "Back to the lobby...";
    public const string TurnedTitle = "You are a hunter now.";
    public const string TurnedLine = "Preparing your new character...";
    public const string Okay = "OK";
    public const string HostGone = "The host is gone.";
    public const string HostGoneLine = "Could not join the match again. Join once the host is back.";
    public const string JoinFailed = "Could not join the match again.";
    public const string JoinFailedLine = "Join the server once more.";
    public const string NoAnswer = "The host does not answer. Trying again";
    public const string Retrying = "Trying again";
    public const string LeaveJoined = "Leave the session?";
    public const string LeaveHosted = "Leave and close your server?";
    public const string Join = "Join";
    public const string You = " (you)";
    public const string PressToMove = "Press to change the team.";
    public const string WaitForHost = "Waiting for the host to start.";
    public const string RandomTeams = "Teams are drawn at the start.";
    public const string Leave = "Leave";
    public const string Rules = "Rules";
    public const string Settings = "Settings";
    public const string Recap = "Recap";
    public const string Start = "Start";
    public const string Back = "Back";
    public const string ToLobby = "Lobby";

    public const string StartTitle = "Start the match?";
    public const string LeaveTitle = "Leave?";
    public const string LeaveHost = "This closes the lobby for everyone.";
    public const string LeaveGuest = "You can join again.";

    public const string Earlier = "Start earlier";
    public const string Later = "Start later";

    public const string Preset = "Preset";
    public const string PresetHeading = "Rules";
    public const string RulesTitle = "Match Rules";
    public const string SettingsTitle = "Settings";
    public const string HostChanges = "Only the host can change these.";
    public const string CustomRules = "Own rules.";

    public const string Highlights = "Highlights";
    public const string Players = "Players";
    public const string Timeline = "Timeline";
    public const string WasTurned = " (turned)";

    public const string ChoiceTitle = "Where to start?";
    public const string GameStart = "Start of the game";

    public const string LoadingLine = "Loading...";
    public const string WaitingOthers = "Waiting for the other players...";
    public const string RunnerTeam = "RUNNER";
    public const string HunterTeam = "HUNTER";
    public const string HunterGoal = "Stop the runners.";
    public const string Victory = "VICTORY";
    public const string Defeat = "DEFEAT";
    public const string RunnersWin = "THE RUNNERS WIN";
    public const string HuntersWin = "THE HUNTERS WIN";
    public const string Paused = "Paused";
    public const string ResumeHint = "Resume in the pause menu.";
    public const string Out = "You are out.";

    public const string MatchEntry = "Match";
    public const string PauseMatch = "Pause Match";
    public const string ResumeMatch = "Resume Match";
    public const string EndMatch = "End Match";
    public const string EndQuestion = "End the match without a winner?";

    public static string RuleLine(string preset, string goal) => $"{preset}. Goal: {goal}.";

    public static string StartQuestion(bool random, int players, int runners, int hunters) =>
        (random ? $"{players} players, random teams." : $"{Count(runners, "runner")}, {Count(hunters, "hunter")}.") +
        " Everyone starts a new game.";

    /// <summary>Why the match ended, for a goal of the game number <paramref name="goal"/>.</summary>
    public static string Reason(HuntDecision decision, int goal) => decision.End switch {
        HuntEnd.RunnersDead => "The last runner has fallen.",
        HuntEnd.TimeUp => "Time is up.",
        _ => decision.What switch {
            "defeatedLastJudge" => "The Last Judge was beaten.",
            "defeatedPhantom" => "Phantom was beaten.",
            _ => goal == 0 ? "The Citadel was reached." : $"Act {goal + 1} was completed."
        }
    };

    public static string YouStart(string time) => $"You start in {time}";

    public static string GoingOn(int seconds) => $"Going on in {seconds}";

    public static string Lifeline(string key) => $"{key}: find the runners";

    public static string LifelineIn(string time) => $"Lifeline in {time}";

    public static string Lives(int lives) => lives == 1 ? "1 life left" : $"{lives} lives left";

    private static string Count(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
}
