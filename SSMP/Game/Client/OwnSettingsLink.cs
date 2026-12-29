// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Game.Settings;
using SSMP.Networking.Client;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// The player's own settings while connected. Opacity and news are read where they are used, so a change counts at once.
/// The name is the server's to give: it is asked for, and only counts when the server says so.
/// </summary>
internal class OwnSettingsLink(
    ModSettings settings, NetClient netClient, Func<string?> username, Func<bool> inEnding
) : ISessionSettingsSource {
    /// <summary>How long to wait for the server's answer to a new name.</summary>
    private const float AnswerWait = 5f;

    private string _refusal = "";

    /// <summary>When a name was asked for that has no answer yet.</summary>
    private float? _askedAt;

    public string Name {
        get => netClient.IsConnected && username() is { } name ? name : settings.Username;
        set {
            _refusal = "";
            if (!netClient.IsConnected || value == Name) return;

            // An ending counts its players by name
            if (inEnding()) {
                _refusal = Texts.Get("own_settings.name_during_ending");
                return;
            }

            _askedAt = Time.unscaledTime;
            netClient.UpdateManager.AddPlayerSettingUpdate(name: value);
        }
    }

    public int BossFightOpacity {
        get => settings.BossFightOpacity;
        set {
            settings.BossFightOpacity = value;
            settings.Save();
            TestEventLog.Log("others_opacity_set", ("percent", value));
        }
    }

    public bool NewsInChat {
        get => settings.NewsInChat;
        set {
            settings.NewsInChat = value;
            settings.Save();
            TestEventLog.Log("news_setting_set", ("on", value));
        }
    }

    public string NameStatus =>
        _askedAt is { } asked && Time.unscaledTime - asked > AnswerWait ? Texts.Get("own_settings.no_answer") : _refusal;

    public void ClearNameStatus() {
        _refusal = "";
        _askedAt = null;
    }

    /// <summary>The server answered: with a refusal, or empty if the name counts.</summary>
    public void Answered(string refusal) {
        _askedAt = null;
        _refusal = refusal;
    }
}
