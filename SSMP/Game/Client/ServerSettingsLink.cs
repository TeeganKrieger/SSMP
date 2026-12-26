// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// The client's side of the server settings menu: whether this player may change settings, and the changes. Also what
/// the menu shows of the world: gamemode, rules and characters.
/// </summary>
internal class ServerSettingsLink : IServerSettingsSource {
    private readonly NetClient _netClient;

    public ServerSettingsLink(NetClient netClient, ServerSettings settings) {
        _netClient = netClient;
        Settings = settings;
        netClient.WorldMessageEvent += OnWorldMessage;
    }

    /// <summary>The last list of characters of the server, null without a world.</summary>
    private CharacterList? _list;

    public Gamemode Gamemode => _list?.World.Gamemode ?? Gamemode.Standard;
    public WorldRules? Rules => _list?.Rules;
    public IReadOnlyList<CharacterInfo>? Characters => _list?.Characters;

    public void AskCharacters() {
        if (!Connected || _list == null) return;

        _netClient.SendWorldMessage(WorldMessage.Of(WorldMessageKind.ListRequest, new object()));
    }

    public void SetDifficulty(string id, DifficultyProfile difficulty) {
        if (!Connected) return;

        TestEventLog.Log("difficulty_edit", ("character", id), ("profile", difficulty.ToLogObject()));
        _netClient.SendWorldMessage(WorldMessage.Of(
            WorldMessageKind.DifficultyEdit, new DifficultyEdit { Id = id, Difficulty = difficulty }
        ));
    }

    private void OnWorldMessage(WorldMessage message) {
        if (message.Kind != WorldMessageKind.CharacterList) return;

        try {
            _list = message.Read<CharacterList>();
        } catch (Exception e) {
            // The world session reads it too and logs what is wrong
            Logger.Warn($"Could not read the characters for the settings menu: {e.Message}");
        }
    }

    public bool Connected => _netClient.IsConnected;
    public bool Allowed { get; private set; }
    public ServerSettings Settings { get; }
    public string Refusal { get; private set; } = "";
    public int Refusals { get; private set; }

    /// <summary>Ask the server whether this player may; only once the answer can be received.</summary>
    public void Ask() => _netClient.UpdateManager.AddSettingChange("", "");

    public void Change(string id, string value) {
        if (!Connected) return;

        TestEventLog.Log("server_settings_change", ("id", id), ("value", value));
        _netClient.UpdateManager.AddSettingChange(id, value);
    }

    public void OnAccess(SettingsAccessData data) {
        if (data.Allowed != Allowed) {
            TestEventLog.Log("server_settings_access", ("allowed", data.Allowed));
            Logger.Info($"Server settings menu {(data.Allowed ? "allowed" : "no longer allowed")}");
        }

        Allowed = data.Allowed;
        if (data.Refusal.Length == 0) return;

        Refusal = data.Refusal;
        Refusals++;
        TestEventLog.Log("server_settings_refused", ("message", data.Refusal));
    }

    public void OnDisconnect() {
        Allowed = false;
        _list = null;
    }
}
