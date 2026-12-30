// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Networking.Matchmaking.Protocol;
using SSMP.Util;

namespace SSMP.Ui;

/// <summary>
/// Opens each page of the multiplayer menu with example data, to look at it from the harness (reflection only, no
/// command of a player). The menu has to be open. With the example data nothing is saved, hosted or joined.
/// </summary>
internal static class MultiplayerMenuDebug {
    private static MultiplayerMenu? _menu;
    private static IMultiplayerSource? _real;
    private static FakeSource? _fake;

    internal static void Setup(MultiplayerMenu menu, IMultiplayerSource real) {
        _menu = menu;
        _real = real;
    }

    /// <summary>Show a page with example data.</summary>
    /// <param name="page">Main, Host, HostSteam, HostLobby, HostAddress, Join, JoinLobby, JoinPublic, JoinAddress or
    /// Settings.</param>
    /// <param name="count">How many public lobbies there are.</param>
    public static string Show(string page, int count) {
        if (_menu == null) return "no ui";
        if (!_menu.IsOpen) return "open the multiplayer menu first";
        if (!Enum.TryParse<MultiplayerMenu.PageOf>(page, true, out var wanted)) return "unknown page";

        if (_fake == null) {
            _fake = new FakeSource();
            _menu.Use(_fake);
        }

        _fake.Fill(count);
        return _menu.Show(wanted);
    }

    /// <summary>Change the example: <c>state</c> with Checking, Ready, Unavailable or Outdated; <c>steam</c> or
    /// <c>connecting</c> with true or false; <c>name</c>, <c>address</c> or <c>code</c> with any text.</summary>
    public static string Set(string what, string value) {
        if (_menu == null || _fake == null) return "show a page first";

        switch (what) {
            case "state":
                if (!Enum.TryParse<MatchmakingState>(value, true, out var state)) return "unknown state";
                _fake.Matchmaking = state;
                break;
            case "steam":
                _fake.Steam = value == "true";
                break;
            case "connecting":
                _fake.Connecting = value == "true";
                break;
            case "name":
                _fake.Name = value;
                break;
            case "address":
                _fake.Address = value;
                break;
            case "code":
                _menu.SetCode(value);
                break;
            default:
                return "unknown";
        }

        return _menu.State();
    }

    /// <summary>Show a message as the menu does. <c>\n</c> is a new line.</summary>
    public static string Say(string message, bool error) {
        _menu?.Say(message.Replace("\\n", "\n"), error);
        return State();
    }

    /// <summary>Select a row by its key.</summary>
    public static string Select(string key) => _menu?.Select(key) ?? "no ui";

    /// <summary>Press what is selected. Only with example data.</summary>
    public static string Press() => _fake == null ? "show a page first" : _menu?.Choose() ?? "no ui";

    /// <summary>Measure all fixed texts of the pages: which ones had to be drawn smaller.</summary>
    public static string Measure() => _menu?.Measure() ?? "no ui";

    public static string State() => _menu?.State() ?? "no ui";

    /// <summary>Back to the real data, on the first page.</summary>
    public static string Close() {
        if (_menu == null || _real == null) return "no ui";

        if (_fake != null) _menu.Use(_real);
        _fake = null;
        return _menu.State();
    }

    private class FakeSource : IMultiplayerSource {
        public string Name { get; set; } = "Jax";
        public string Address { get; set; } = "example.org";
        public int Port { get; set; } = 26960;
        public int BossFightOpacity { get; set; } = 100;
        public bool NewsInChat { get; set; } = true;
        public bool Steam { get; set; } = true;
        public bool LobbyService => MmsSettings.ServiceAvailable;
        public MatchmakingState Matchmaking { get; set; } = MatchmakingState.Ready;
        public bool Connecting { get; set; }
        public IReadOnlyList<PublicLobbyInfo>? Lobbies { get; private set; }

        public void Fill(int count) => Lobbies = Enumerable.Range(0, count).Select(i => i % 3 == 0
            ? new PublicLobbyInfo($"{i}", "Jax", PublicLobbyType.Steam, "")
            : new PublicLobbyInfo($"{i}", i % 3 == 1 ? "MossyBoneBottomBell" : "WWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWW",
                PublicLobbyType.Matchmaking, $"8X92A{i}")).ToList();

        public void CheckMatchmaking() { }
        public void HostSteam(LobbyVisibility visibility) => Log($"host steam {visibility}");
        public void HostLobby(LobbyVisibility visibility) => Log($"host lobby {visibility}");
        public void HostAddress(int port) => Log($"host {port}");
        public void OpenSteamFriends() => Log("steam friends");
        public void JoinLobby(string code) => Log($"join {code}");
        public void JoinPublic(PublicLobbyInfo lobby) => Log($"join public {lobby.Name}");
        public void JoinAddress(string address, int port) => Log($"join {address}:{port}");
        public void FetchLobbies() => Log("fetch");

        /// <summary>Really back, so that nobody is stuck in the example.</summary>
        public void Leave() {
            Log("leave");
            Close();
            _real?.Leave();
        }

        private static void Log(string action) => TestEventLog.Log("multiplayer_menu_debug", ("action", action));
    }
}
