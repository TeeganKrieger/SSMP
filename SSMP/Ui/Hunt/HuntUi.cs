// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using GlobalEnums;
using SSMP.Game.Client.Hunt;
using SSMP.Game.World;
using SSMP.Ui.Menu;
using SSMP.Ui.World;
using SSMP.Util;
using TeamCherry.Localization;
using UnityEngine;

namespace SSMP.Ui.Hunt;

/// <summary>
/// What a player sees of a Manhunt world: the lobby and the recap at the main menu, the HUD of a match and the choice
/// of where a hunter starts again. Draws what <see cref="HuntLink"/> says and sends actions through it.
/// </summary>
internal partial class HuntUi {
    private const string TitleScene = "Menu_Title";

    private readonly Keybinds _keybinds;

    /// <summary>Leave the session: disconnect, and stop the own server.</summary>
    private readonly Action _leave;

    private readonly Action _hideMenu;
    private readonly Action _showMenu;

    /// <summary>The lobby and the recap, over the title screen.</summary>
    private readonly WorldScreen _lobby = new();

    /// <summary>The choice of a station, over the game.</summary>
    private readonly WorldScreen _choice = new() { Dim = true };

    private readonly HuntHud _hud = new();
    private readonly HuntShow _show = new();

    private HuntLink? _link;
    private float _statusAt;

    public HuntUi(Keybinds keybinds, Action leave, Action hideMenu, Action showMenu) {
        _keybinds = keybinds;
        _leave = leave;
        _hideMenu = hideMenu;
        _showMenu = showMenu;
        _lobby.TakenOver = () => Log("lobby", "taken_over");
        MonoBehaviourUtil.Instance.OnUpdateEvent += Update;
    }

    public HuntLink? Link => _link;

    /// <summary>Whether neither lobby nor recap may open now, whatever the link says.</summary>
    public Func<bool>? Held;

    /// <summary>Whether the screen of a way back is up, and whether it asks or tells something.</summary>
    public Func<(bool Up, bool Asks)>? Cover;

    /// <summary>Whether the lobby or recap is on show.</summary>
    public bool IsOpen => _lobby.IsOpen;

    /// <summary>Whether the title screen belongs to a Manhunt world now, so that the game's menu must not act.</summary>
    public bool HoldsTitle => _link?.Status != null && AtTitle;

    private static bool AtTitle => SceneUtil.GetCurrentSceneName() == TitleScene &&
                                   global::GameManager.SilentInstance is { GameState: GameState.MAIN_MENU };

    /// <summary>A character is in the game, also between two rooms.</summary>
    private static bool InGame => SceneUtil.GetCurrentSceneName() != TitleScene &&
                                  global::GameManager.SilentInstance is
                                      { GameState: not (GameState.MAIN_MENU or GameState.INACTIVE) };

    /// <summary>Show what this says from now on.</summary>
    public void Attach(HuntLink link) {
        if (_link != null) {
            _link.Changed -= OnChanged;
            _link.Noticed -= OnNoticed;
        }

        _link = link;
        link.Changed += OnChanged;
        link.Noticed += OnNoticed;
        OnChanged();
    }

    private void Send(HuntAction action) {
        Log("send", action.Kind.ToString());
        _link?.Send?.Invoke(action);
    }

    private void OnChanged() {
        var status = _link?.Status;
        if (status == null) {
            Reset();
            return;
        }

        _statusAt = Time.unscaledTime;
        NameColors(status);
        Automate(status);
        if (_lobby.IsOpen) DrawLobby();
    }

    /// <summary>The session is over. A match that joins again finds a clean link, and its lobby with the recap.</summary>
    public void OnDisconnected() {
        _link?.Clear();
        Reset();
        // Left through the menu or lost: the end of the show must not stay over the title
        _show.OnDisconnected(Cover?.Invoke().Up ?? false);
    }

    private void Reset() {
        var wasOpen = _lobby.IsOpen;
        _lobby.Close();
        _choice.Close();
        _hud.Clear();
        ResetLobby();
        ResetChoice();
        PlayerNameTint.Clear();
        if (wasOpen && SceneUtil.GetCurrentSceneName() == TitleScene) _showMenu();
    }

    private void Update() {
        var status = _link?.Status;
        var cover = Cover?.Invoke() ?? (false, false);
        _show.Update(_link, cover.Up, cover.Asks, _lobby.IsOpen);
        if (status == null) return;

        // The lobby stands wherever nobody is in the game: at the title screen
        if (status.Phase == HuntPhase.Lobby && AtTitle) {
            if (!_lobby.IsOpen && !WorldScreen.AnyOpen && !_leaving && Held?.Invoke() != true) OpenLobby();
        } else if (_lobby.IsOpen && (status.Phase != HuntPhase.Loading || _show.IsBlack)) {
            // The start fades to black over the lobby
            _lobby.Close();
            Log("lobby", "closed");
        }

        if (_lobby.IsOpen) FollowRecap();

        UpdateChoice(status);
        _hud.Update(status, _link!, InGame, ResumeIn(status), LifelineKey(), _choice.IsOpen);
        ReadLifeline(status);
    }

    private double? ResumeIn(HuntStatus status) =>
        status.ResumeIn is { } left ? System.Math.Max(0, left - (Time.unscaledTime - _statusAt)) : null;

    private string LifelineKey() => _keybinds.HuntLifeline.Bindings.Count > 0
        ? _keybinds.HuntLifeline.Bindings[0].Name
        : "Lifeline button";

    private void ReadLifeline(HuntStatus status) {
        if (status.Phase != HuntPhase.Running || status.Rules.HuntLifelineEvery <= 0 || !InGame ||
            _link!.Own is not { Team: HuntTeam.Hunter, Role: HuntRole.Playing } ||
            _link.Clock < status.NextLifeline || UiManager.ChatOpen ||
            global::GameManager.SilentInstance.GameState != GameState.PLAYING) return;

        if (_keybinds.HuntLifeline.WasPressed || _keybinds.HuntLifelineButton.WasPressed) {
            Send(new HuntAction { Kind = HuntActionKind.Lifeline });
        }
    }

    private void OnNoticed(HuntNotice notice) {
        if (string.IsNullOrEmpty(notice.Text)) return;

        UiManager.InternalChatBox.AddMessage(notice.Text!);
    }

    /// <summary>A map zone in the player's language.</summary>
    internal static string Area(string zone) {
        if (zone.Length == 0) return "";

        return Language.Has(zone, "Map Zones")
            ? Language.Get(zone, "Map Zones").Replace("<br>", " ").Trim()
            : HuntTexts.PlainArea(zone);
    }

    /// <summary>The names over the heads of the players in the colours of their teams.</summary>
    private static void NameColors(HuntStatus status) {
        if (status.Phase == HuntPhase.Lobby) {
            PlayerNameTint.Clear();
            return;
        }

        PlayerNameTint.Set(status.Players.Where(p => p.Team != HuntTeam.None)
            .Select(p => (p.Name, ColorOf(p.Team))).ToList());
    }

    internal static Color ColorOf(HuntTeam team) {
        var html = team switch {
            HuntTeam.Runner => HuntTexts.RunnerColor,
            HuntTeam.Hunter => HuntTexts.HunterColor,
            _ => "#FFFFFF"
        };
        return ColorUtility.TryParseHtmlString(html, out var color) ? color : Color.white;
    }

    /// <summary>The page on show and the HUD as text, for tools.</summary>
    public string Describe() =>
        $"{(_choice.IsOpen ? _choice : _lobby).Describe()}\nhud={_hud.State}\nshow={_show.State}";

    public void Select(string key) => (_choice.IsOpen ? _choice : _lobby).Select(key);

    public void Press(string key) {
        var screen = _choice.IsOpen ? _choice : _lobby;
        if (key is "left" or "right") screen.Adjust(key == "left" ? -1 : 1);
        else if (key == "confirm") screen.Press();
        else if (key == "back") screen.Back();
        else if (key.StartsWith("button") && int.TryParse(key.Substring(6), out var index)) {
            screen.FocusButton(index);
            screen.Press();
        }
    }

    private static void Log(string what, string result) =>
        TestEventLog.Log("hunt_ui", ("what", what), ("result", result));
}
