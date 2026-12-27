// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using SSMP.Networking.Matchmaking.Protocol;

namespace SSMP.Ui;

/// <summary>
/// What the multiplayer menu shows and does: the real thing (<see cref="ConnectInterface"/>), or a made-up one for
/// looking at the pages.
/// </summary>
internal interface IMultiplayerSource {
    /// <summary>What was typed last. Kept for the next start.</summary>
    string Name { get; set; }
    string Address { get; set; }
    int Port { get; set; }
    /// <summary>How solid the other players are shown in boss fights, in percent.</summary>
    int BossFightOpacity { get; set; }

    /// <summary>Whether the chat tells what the players have done.</summary>
    bool NewsInChat { get; set; }

    bool Steam { get; }
    MatchmakingState Matchmaking { get; }
    /// <summary>An attempt to join is on its way.</summary>
    bool Connecting { get; }
    /// <summary>Null before the first answer.</summary>
    IReadOnlyList<PublicLobbyInfo>? Lobbies { get; }

    /// <summary>Ask the matchmaking server again, unless it already answered.</summary>
    void CheckMatchmaking();
    void HostSteam(LobbyVisibility visibility);
    void HostLobby(LobbyVisibility visibility);
    void HostAddress(int port);
    void OpenSteamFriends();
    void JoinLobby(string code);
    void JoinPublic(PublicLobbyInfo lobby);
    void JoinAddress(string address, int port);
    void FetchLobbies();
    /// <summary>Back to the title menu.</summary>
    void Leave();
}

internal enum MatchmakingState {
    Checking,
    Ready,
    Unavailable,
    /// <summary>This version is too old for the server.</summary>
    Outdated
}

/// <summary>Who can find and join a lobby.</summary>
internal enum LobbyVisibility {
    /// <summary>Anyone, it is in the list of public lobbies.</summary>
    Public,
    /// <summary>Only Steam friends can see and join.</summary>
    FriendsOnly,
    /// <summary>Only with an invite or the code.</summary>
    Private
}
