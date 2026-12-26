// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Ui.World;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Ui.Hunt;

/// <summary>
/// One calm screen over the whole way out of a match and into it again, which leads through the title menu and the
/// multiplayer menu: neither is to be seen or used then. Lobby and character list take its place when they open.
/// </summary>
internal class RejoinCover {
    /// <summary>Whatever goes wrong with the way, the screen does not stay for longer than this.</summary>
    private const float LimitSeconds = 420f;

    /// <summary>The game's own loading screens have canvases that would hide the texts.</summary>
    private const int AboveLoading = 30000;

    private readonly WorldScreen _screen = new() { Cover = true, GivesWay = true, SortingOrder = AboveLoading };

    private Page _page = new();
    private string _question = "";
    private float _until;

    public bool IsUp { get; private set; }

    /// <summary>Whether the way has ended and only says so, until the player has read it.</summary>
    public bool IsMessage { get; private set; }

    public bool Asking => IsUp && _screen is { IsOpen: true, Asking: true };

    /// <summary>Whether the player has chosen to leave.</summary>
    public bool LeaveAsked { get; private set; }

    public void Show(string title, string line, string question) {
        _question = question;
        _page = new Page { Id = "rejoin", Title = title, Status = line, Back = Ask };
        LeaveAsked = IsMessage = false;
        Open();
    }

    /// <summary>Say something new on the screen that is up.</summary>
    public void Say(string line) {
        if (!IsUp) return;

        _page.Status = line;
        if (_screen is { IsOpen: true, Asking: false }) _screen.Show(_page);
    }

    /// <summary>Why the way ended nowhere. It stays until the player presses the button or goes back.</summary>
    public void Tell(string title, string line, Action done) {
        _page = new Page {
            Id = "rejoin_failed", Title = title, Status = line, Back = done,
            Buttons = [new PageButton { Label = HuntUiTexts.Okay }]
        };
        IsMessage = true;
        Open();
    }

    private void Open() {
        _until = Time.unscaledTime + LimitSeconds;
        if (!IsUp) MonoBehaviourUtil.Instance.OnUpdateEvent += Update;
        IsUp = true;
        _screen.Show(_page);
    }

    public void Close() {
        if (!IsUp) return;

        IsUp = IsMessage = false;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= Update;
        _screen.Close();
    }

    private void Ask() => _screen.Ask(HuntUiTexts.Leave, _question, yes => LeaveAsked |= yes);

    private void Update() {
        if (IsMessage) {
            // Something else was opened meanwhile, as for an invite: the message has had its day
            if (!_screen.IsOpen) Close();
            else _screen.Raise();
            return;
        }

        if (Time.unscaledTime >= _until) {
            TestEventLog.Log("hunt_rejoin", ("step", "cover_timeout"));
            Close();
            return;
        }

        // Another screen had taken over and is gone again while the way goes on
        if (!_screen.IsOpen && !WorldScreen.AnyOpen) _screen.Show(_page);
        _screen.Raise();
    }
}
