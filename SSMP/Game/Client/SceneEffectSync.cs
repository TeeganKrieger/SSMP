using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Syncs the boss title card (the <c>DisplayBossTitle</c> FSM action). The action sits in the boss's own FSM, which
/// only runs on the scene host (the client copies run no FSM), and in scene FSMs that are no entity, so one hook on
/// the action itself covers both. The scene host sends the language key and the side to the server, which relays it
/// to the players that are in the scene at that moment; each of them shows the title from their own language.
/// A title is shown at most once per scene visit of a player: a client whose own FSM shows it as well, a new scene
/// host whose boss FSM runs the state again, or a duplicate delivery never show it twice. Not stored on the server,
/// so players that join later never see it.
/// </summary>
internal class SceneEffectSync {
    private readonly NetClient _netClient;
    private readonly EntityManager _entityManager;

    /// <summary>
    /// The titles (language keys) that were shown in the current scene visit.
    /// </summary>
    private readonly HashSet<string> _shownInScene = [];

    private Hook? _bossTitleHook;
    private bool _showingRemote;
    private int _sentCount;
    private int _shownCount;

    public SceneEffectSync(NetClient netClient, EntityManager entityManager) {
        _netClient = netClient;
        _entityManager = entityManager;
    }

    public void RegisterHooks() {
        SceneManager.activeSceneChanged += OnSceneChanged;

        try {
            _bossTitleHook = new Hook(
                typeof(DisplayBossTitle).GetMethod(
                    nameof(DisplayBossTitle.OnEnter),
                    BindingFlags.Public | BindingFlags.Instance
                ),
                OnDisplayBossTitle
            );
        } catch (Exception e) {
            Logger.Warn($"Could not hook DisplayBossTitle.OnEnter: {e.Message}");
        }
    }

    public void DeregisterHooks() {
        SceneManager.activeSceneChanged -= OnSceneChanged;
        _bossTitleHook?.Dispose();
        _bossTitleHook = null;
        _shownInScene.Clear();
    }

    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterClientUpdatePacketHandler<SceneEffectData>(ClientUpdatePacketId.SceneEffect, OnSceneEffect);
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.SceneEffect);
    }

    private void OnSceneChanged(Scene oldScene, Scene newScene) {
        _shownInScene.Clear();
    }

    /// <summary>
    /// Hook on the action: show it (once per scene visit) and, on the scene host, send it.
    /// </summary>
    private void OnDisplayBossTitle(Action<DisplayBossTitle> orig, DisplayBossTitle self) {
        var key = self.bossTitle?.Value;
        if (!_netClient.IsConnected || _showingRemote || string.IsNullOrEmpty(key)) {
            orig(self);
            return;
        }

        var scene = SceneManager.GetActiveScene().name;
        var source = self.Fsm?.GameObject == null ? null : self.Fsm.GameObject.name;

        if (!_shownInScene.Add(key)) {
            // Shown already in this scene visit (by the scene host's message, or before a scene host transfer)
            TestEventLog.Log(
                "boss_title_skipped",
                ("scene", scene), ("key", key), ("reason", "already_shown"), ("source", source)
            );
            self.Finish();
            return;
        }

        orig(self);
        _shownCount++;
        TestEventLog.Log(
            "boss_title_shown",
            ("scene", scene), ("key", key), ("displayRight", self.displayRight?.Value), ("via", "local"),
            ("source", source), ("fsm", self.Fsm?.Name), ("sceneHost", _entityManager.IsSceneHost),
            ("seq", _shownCount)
        );

        if (!_entityManager.IsSceneHost) {
            return;
        }

        _sentCount++;
        _netClient.UpdateManager.AddSceneEffect(
            new SceneEffectData {
                Kind = SceneEffectData.KindBossTitle,
                Scene = scene,
                Key = key,
                Flag = self.displayRight?.Value ?? false
            }
        );
        TestEventLog.Log(
            "boss_title_sent",
            ("scene", scene), ("key", key), ("displayRight", self.displayRight?.Value), ("source", source),
            ("fsm", self.Fsm?.Name), ("seq", _sentCount)
        );
    }

    /// <summary>
    /// A scene effect of the scene host arrived.
    /// </summary>
    private void OnSceneEffect(SceneEffectData data) {
        if (data.Kind != SceneEffectData.KindBossTitle || string.IsNullOrEmpty(data.Key)) {
            return;
        }

        var scene = SceneManager.GetActiveScene().name;
        if (!string.Equals(scene, data.Scene, StringComparison.Ordinal)) {
            TestEventLog.Log(
                "boss_title_skipped",
                ("scene", scene), ("key", data.Key), ("reason", "other_scene"), ("sentScene", data.Scene)
            );
            return;
        }

        if (_entityManager.IsSceneHost) {
            // Only the scene host sends; a stale message after a host change is not shown on the host
            TestEventLog.Log("boss_title_skipped", ("scene", scene), ("key", data.Key), ("reason", "is_scene_host"));
            return;
        }

        if (!_shownInScene.Add(data.Key)) {
            TestEventLog.Log("boss_title_skipped", ("scene", scene), ("key", data.Key), ("reason", "already_shown"));
            return;
        }

        if (!ShowTitle(data.Key, data.Flag)) {
            TestEventLog.Log("boss_title_skipped", ("scene", scene), ("key", data.Key), ("reason", "no_area_title"));
            return;
        }

        _shownCount++;
        TestEventLog.Log(
            "boss_title_shown",
            ("scene", scene), ("key", data.Key), ("displayRight", data.Flag), ("via", "remote"), ("seq", _shownCount)
        );
    }

    /// <summary>
    /// Show the title card, exactly as the action does.
    /// </summary>
    private bool ShowTitle(string key, bool displayRight) {
        try {
            var areaTitle = ManagerSingleton<AreaTitle>.UnsafeInstance;
            if (areaTitle == null) {
                return false;
            }

            var go = areaTitle.gameObject;
            var fsm = ActionHelpers.GetGameObjectFsm(go, "Area Title Control");
            if (fsm == null) {
                return false;
            }

            _showingRemote = true;
            go.SetActive(false);
            fsm.FsmVariables.FindFsmBool("Visited").Value = true;
            fsm.FsmVariables.FindFsmBool("Display Right").Value = displayRight;
            fsm.FsmVariables.FindFsmString("Area Event").Value = key;
            fsm.FsmVariables.FindFsmBool("NPC Title").Value = false;
            go.SetActive(true);
            return true;
        } catch (Exception e) {
            Logger.Warn($"Could not show boss title '{key}': {e.Message}");
            return false;
        } finally {
            _showingRemote = false;
        }
    }
}
