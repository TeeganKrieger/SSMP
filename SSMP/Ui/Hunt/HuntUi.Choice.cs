// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Game.World;
using SSMP.Ui.World;
using SSMP.Util;
using T = SSMP.Ui.Hunt.HuntUiTexts;

namespace SSMP.Ui.Hunt;

/// <summary>
/// Where a hunter starts again, and what the test launch options do by themselves in a lobby.
/// </summary>
internal partial class HuntUi {
    private const string ChoicePage = "hunt-station";
    private const string StartKey = "start";

    /// <summary>The choice opens this long before the time, so that the chosen room can be loaded ahead.</summary>
    private const double ChoiceAhead = 15;

    private string _choiceDrawn = "";
    private int? _automatedTeam;
    private int? _automatedStart;

    private void ResetChoice() {
        if (_link != null) _link.ChosenFor = null;
        _choiceDrawn = "";
    }

    /// <summary>Whether the own hunter has to say where to start.</summary>
    private bool Chooses(HuntStatus status) =>
        status is { Phase: HuntPhase.Running, Stations.Count: > 0 } && InGame &&
        // Not over the game's pause menu, which would get no input behind it
        global::GameManager.SilentInstance.GameState == GlobalEnums.GameState.PLAYING &&
        _link!.Own is { Team: HuntTeam.Hunter, Role: HuntRole.Waiting, FirstSpawn: false } own &&
        _link.Clock >= own.SpawnAt - ChoiceAhead && _link.ChosenFor != own.SpawnAt && !_link.IsDecided;

    private void UpdateChoice(HuntStatus status) {
        if (!Chooses(status)) {
            if (_choice.IsOpen) {
                _choice.Close();
                _choiceDrawn = "";
            }

            return;
        }

        var stations = status.Stations!;
        var now = string.Join("|", stations.Select(s => s.Id));
        if (_choice.IsOpen && now == _choiceDrawn) return;
        // Not over another menu, such as the server settings
        if (!_choice.IsOpen && WorldScreen.AnyOpen) return;

        _choiceDrawn = now;
        _choice.Show(new Page {
            Id = ChoicePage,
            Title = T.ChoiceTitle,
            Kind = PageKind.Entries,
            Rows = [
                .. stations.Select(s => new PageRow { Key = s.Id, Title = Area(s.Area) }),
                new PageRow { Key = StartKey, Title = T.GameStart }
            ],
            Choose = row => {
                if (_link != null) _link.ChosenFor = _link.Own?.SpawnAt;
                _choice.Close();
                _choiceDrawn = "";
                Send(new HuntAction { Kind = HuntActionKind.Spawn, Id = row.Key == StartKey ? null : row.Key });
            }
        });
    }

    /// <summary><c>--ssmp-team</c> and <c>--ssmp-hunt-start</c>: each once per match.</summary>
    private void Automate(HuntStatus status) {
        if (status.Phase != HuntPhase.Lobby) return;

        if (LaunchOptions.Team is { } team && _automatedTeam != status.Match && _link!.Own is { } own &&
            status.Rules.HuntTeamPick != 2 && Enum.TryParse<HuntTeam>(team, true, out var wanted)) {
            if (own.Team == wanted) {
                _automatedTeam = status.Match;
            } else if (MayMove(status, own, _link.OwnId)) {
                _automatedTeam = status.Match;
                Send(new HuntAction { Kind = HuntActionKind.SetTeam, Team = wanted });
            }
        }

        if (LaunchOptions.HuntStart is { } count && _automatedStart != status.Match && status.CanManage &&
            status.StartRefusal == null &&
            status.Players.Count(p => status.Rules.HuntTeamPick == 2 || p.Team != HuntTeam.None) >= count) {
            _automatedStart = status.Match;
            Send(new HuntAction { Kind = HuntActionKind.Start });
        }
    }
}
