// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Ending;

/// <summary>
/// The way back after an ending: instead of the main menu, a player of a session comes back into the game, in front of
/// the entrance to the boss room, with the state of a loaded save. The respawn point of the save is not changed. That
/// holds for every ending, also those that are not shared (Grand Mother Silk): the host's return to the menu would end
/// the session for everybody.
///
/// The load is the game's own respawn (it revives a dead spectator and leaves nothing over), with two answers replaced
/// for this one load: which scene to respawn in, and where in it.
/// </summary>
internal partial class EndingSync {
    /// <summary>A place to stand in a scene.</summary>
    private readonly record struct Spot(string Scene, Vector2 Position);

    /// <summary>The scene with the dive into the boss room, and the gate that leads towards it.</summary>
    private const string FallbackScene = "Abyss_05";
    private const string FallbackGate = "left1";

    /// <summary>The gate by which the dive brings the player into the boss room.</summary>
    private const string DiveGate = "door_entry";

    private const string SpotMarker = "ssmp_ending_spot";

    /// <summary>The room of Grand Mother Silk.</summary>
    private const string SilkScene = "Cradle_03";

    /// <summary>The cutscene with which a save that enters Act 3 is continued.</summary>
    private const string Act3Opening = "Opening_Sequence_Act3";

    private delegate void RespawnInfoOrig(global::GameManager self, out string scene, out string marker);

    private delegate void RespawnInfoDetour(
        RespawnInfoOrig orig, global::GameManager self, out string scene, out string marker
    );

    /// <summary>Where the player last stood with control outside the boss room.</summary>
    private Spot? _footing;

    /// <summary>Where the player dived into the boss room from, null if they were teleported in.</summary>
    private Spot? _entrance;

    private string _trackedScene = "";

    /// <summary>From where the player went into the room of Grand Mother Silk.</summary>
    private Spot? _silkEntrance;

    /// <summary>The last room that was no cutscene: where an ending was begun.</summary>
    private string _lastRoom = "";

    /// <summary>The leader's entrance: where this run of the sequence brings everybody back.</summary>
    private Spot? _wayBackSpot;

    /// <summary>The first entrance that another participant told, for who has none (teleported or joined in).</summary>
    private Spot? _sharedSpot;

    /// <summary>
    /// The room behind a gate of the Grand Mother Silk room and the gate there: where to come back to if no
    /// participant walked in.
    /// </summary>
    private (string Scene, string Gate)? _silkExit;

    /// <summary>While the way back loads: the scene, the respawn marker name and the position, if it is known.</summary>
    private (string Scene, string Marker, Vector2? Position)? _destination;

    /// <summary>The music that was started in the boss room of the latest visit.</summary>
    private readonly HashSet<MusicCue> _bossRoomCues = [];

    private void OnMusicCue(
        Action<AudioManager, MusicCue, float, float, bool> orig, AudioManager self, MusicCue cue, float delayTime,
        float transitionTime, bool applySnapshot
    ) {
        orig(self, cue, delayTime, transitionTime, applySnapshot);
        if (cue != null && CurrentScene is var scene && (scene == Scene || scene == SilkScene)) {
            _bossRoomCues.Add(cue.ResolveAlternatives());
        }
    }

    /// <summary>Remember from where the player went into the boss room.</summary>
    private void TrackEntrance() {
        var scene = CurrentScene;
        var gameManager = global::GameManager.SilentInstance;
        if (gameManager == null) return;

        if (scene != _trackedScene) {
            _trackedScene = scene;
            if (scene == Scene || scene == SilkScene) _bossRoomCues.Clear();
            if (scene == "Menu_Title") _footing = _entrance = _silkEntrance = null;
            if (RankOf(scene) == 0) _lastRoom = scene;
            if (scene == SilkScene) {
                _silkEntrance = _footing is { } below && below.Scene.StartsWith("Cradle_") ? below : null;
            }

            if (scene == Scene) {
                // Teleports (e.g. /tp) come in by another gate
                _entrance = gameManager.GetEntryGateName() == DiveGate && _footing is { } from &&
                            from.Scene.StartsWith("Abyss_")
                    ? from
                    : null;
                TestEventLog.Log(
                    "ending_entrance", ("recorded", _entrance != null), ("scene", _entrance?.Scene ?? "none"),
                    ("x", _entrance?.Position.x ?? 0f), ("y", _entrance?.Position.y ?? 0f),
                    ("gate", gameManager.GetEntryGateName())
                );
            }
        }

        if (scene == Scene || scene == SilkScene || gameManager.GameState != GameState.PLAYING || gameManager.IsInSceneTransition) return;

        var hero = HeroController.SilentInstance;
        if (hero == null || !hero.acceptingInput || !hero.cState.onGround || hero.cState.transitioning) return;

        _footing = new Spot(scene, hero.transform.position);
    }

    /// <summary>
    /// The gates of the room say which rooms are outside it. Read while it is loaded: it is gone after the cutscenes.
    /// </summary>
    private void TrackSilkExit() {
        if (_silkExit != null) return;

        var gate = TransitionPoint.TransitionPoints
                                  .Where(g => g && g.gameObject.scene.name == SilkScene && !g.isADoor &&
                                              !string.IsNullOrEmpty(g.entryPoint) &&
                                              g.targetScene?.StartsWith("Cradle_") == true &&
                                              !g.targetScene.Contains("Destroyed"))
                                  .OrderBy(g => g.name, StringComparer.Ordinal)
                                  .FirstOrDefault();
        if (gate == null) return;

        _silkExit = (gate.targetScene, gate.entryPoint);
        TestEventLog.Log("ending_room_exit", ("gate", gate.name), ("scene", gate.targetScene), ("entry", gate.entryPoint));
    }

    /// <summary>The own entrance of this fight, as the values of a message; none if the player did not walk in.</summary>
    private string[] SpotValues(string arena) =>
        (arena == SilkScene ? _silkEntrance : _entrance) is { } own
            ? [own.Scene, Number(own.Position.x), Number(own.Position.y)]
            : [];

    private static Spot? ParseSpot(string[] parts, int from) => parts.Length >= from + 3
        ? new Spot(parts[from], new Vector2(Parse(parts[from + 1]), Parse(parts[from + 2])))
        : null;

    /// <summary>
    /// The end of the ending goes to the main menu (by way of the save). With a session that is still up, go back into
    /// the game instead.
    /// </summary>
    private IEnumerator? ReturnInstead(bool willSave, Action<bool>? callback) {
        if (_returning && willSave && RankOf(CurrentScene) != 0) {
            // A second press on the completion screen, while the way back already runs
            TestEventLog.Log("ending_way_back_repeated", ("from", CurrentScene));
            return Nothing();
        }

        if (_returning || !_recorded || !willSave || !_netClient.IsConnected || RankOf(CurrentScene) == 0) {
            return null;
        }

        _returning = true;
        return WayBack(callback);
    }

    private static IEnumerator Nothing() {
        yield break;
    }

    /// <summary>
    /// What the return to the menu does with the save, then the loading of a save, with the hero and cameras that are
    /// still there.
    /// </summary>
    private IEnumerator WayBack(Action<bool>? callback) {
        var gameManager = global::GameManager.instance;
        // Reset() forgets the spot and the ending, e.g. on a disconnect while saving
        var silk = _lastRoom == SilkScene;
        var spot = (silk ? _silkEntrance : _wayBackSpot ?? _entrance) ?? _sharedSpot;
        // The gate towards the boss room, if nobody has an entrance
        (string Scene, string Gate)? outsideGate =
            silk ? _silkExit :
            _endingType == SaveSlotCompletionIcons.CompletionState.Act3Ending ? (FallbackScene, FallbackGate) : null;
        TestEventLog.Log("ending_way_back_started", ("from", CurrentScene));

        bool? saved = null;
        try {
            gameManager.inputHandler.PreventPause();
            PersistentAudioManager.OnLeaveScene();
            VibrationManager.StopAllVibration();
            gameManager.AwardQueuedAchievements();
            gameManager.TimePasses();
            // The silk of Grand Mother Silk's sequence is not saved
            EndingHud.ResetSilk();
            gameManager.SaveGame(didSave => saved = didSave);
        } catch (Exception e) {
            Logger.Error($"Could not save after the ending:\n{e}");
            saved = false;
        }

        var deadline = Time.unscaledTime + 30f;
        while (saved == null && Time.unscaledTime < deadline) yield return null;

        callback?.Invoke(saved == true);
        // A scene that is still loading would swallow the next load
        while (gameManager.IsInSceneTransition && Time.unscaledTime < deadline) yield return null;

        // What the next save says about where to respawn stays as it is now
        var playerData = PlayerData.instance;

        // This ending begins Act 3: go on as loading the save would, not back to where the player came from
        if (playerData.IsAct3IntroQueued) {
            StartActThree(gameManager, saved == true);
            yield break;
        }
        var respawn = (
            playerData.respawnScene, playerData.respawnMarkerName, playerData.respawnType, playerData.mapZone,
            playerData.extraRestZone
        );

        // Without any entrance: by the gate, and only without that the own respawn point as after a load
        var byGate = spot == null ? outsideGate : null;
        var wantedScene = spot?.Scene ?? byGate?.Scene ?? respawn.respawnScene;
        var wantedGate = byGate?.Gate ?? "none";
        _destination = spot is { } recorded
            ? (recorded.Scene, SpotMarker, recorded.Position)
            : byGate is { } gate
                ? (gate.Scene, gate.Gate, null)
                : null;

        // Only for this one load
        Hook[] hooks = _destination == null ? [] : HookDestination();
        var outside = hooks.Length > 0;
        if (!outside) _destination = null;

        var started = false;
        try {
            StartRespawn(gameManager);
            started = true;
        } catch (Exception e) {
            Logger.Error($"Could not go back into the game after the ending:\n{e}");
        }

        deadline = Time.unscaledTime + 60f;
        while (started && Time.unscaledTime < deadline &&
               (gameManager.IsInSceneTransition || gameManager.RespawningHero || !IsPlaying(gameManager))) {
            yield return null;
        }

        foreach (var hook in hooks) hook.Dispose();
        _destination = null;
        (playerData.respawnScene, playerData.respawnMarkerName, playerData.respawnType, playerData.mapZone,
            playerData.extraRestZone) = respawn;

        var arrived = started && !gameManager.IsInSceneTransition && !gameManager.RespawningHero &&
                      IsPlaying(gameManager);
        var hero = HeroController.SilentInstance;
        if (!arrived || hero == null) {
            // The safe way out: the menu, the save is written
            TestEventLog.Log("ending_way_back_failed", ("saved", saved == true), ("scene", CurrentScene));
            Reset();
            yield return gameManager.ReturnToMainMenu(false);
            yield break;
        }

        var position = hero.transform.position;
        try {
            // The respawn heals the dead only, a spectator who lived is healed here
            hero.MaxHealth();
            playerData.SetHazardRespawn(position, hero.cState.facingRight);
            hero.SetSilkRegenBlocked(false);
            if (GameCameras.SilentInstance != null) GameCameras.SilentInstance.HUDIn();
        } catch (Exception e) {
            Logger.Error($"Could not finish the way back after the ending:\n{e}");
        }

        TestEventLog.Log(
            "ending_way_back_finished", ("scene", CurrentScene), ("x", position.x), ("y", position.y),
            ("target", outside && CurrentScene == wantedScene ? "outside" : "own_respawn"),
            ("wantedScene", wantedScene),
            ("wantedGate", wantedGate), ("saved", saved == true)
        );
        gameManager.StartCoroutine(RoomSound.Check([.._bossRoomCues]));
        Reset();
    }

    /// <summary>In the game, with the pause menu open or not.</summary>
    private static bool IsPlaying(global::GameManager gameManager) =>
        gameManager.GameState is GameState.PLAYING or GameState.PAUSED;

    /// <summary>
    /// The same steps as <c>GameManager.LoadGameplay</c> of a save that has the Act 3 intro queued. It is not waited for:
    /// the opening is a long cutscene that leads into the game by itself.
    /// </summary>
    private void StartActThree(global::GameManager gameManager, bool saved) {
        TestEventLog.Log("ending_way_back_act3", ("from", CurrentScene), ("saved", saved));
        try {
            ClearEnding(gameManager);
            typeof(global::GameManager).GetMethod("StartAct3", Members)!.Invoke(gameManager, null);
            var hero = HeroController.instance;
            hero.IgnoreInput();
            gameManager.BeginSceneTransition(
                new global::GameManager.SceneLoadInfo {
                    AlwaysUnloadUnusedAssets = true,
                    IsFirstLevelForPlayer = true,
                    PreventCameraFadeOut = true,
                    WaitForSceneTransitionCameraFade = false,
                    SceneName = Act3Opening,
                    Visualization = global::GameManager.SceneLoadVisualizations.Custom
                }
            );
            Reset();
        } catch (Exception e) {
            // The safe way out: the menu, the save is written
            Logger.Error($"Could not go on into Act 3 after the ending:\n{e}");
            Reset();
            gameManager.StartCoroutine(gameManager.ReturnToMainMenu(false));
        }
    }

    /// <summary>Clear what the sequence and the cutscenes left behind, and load as after loading the save.</summary>
    private static void StartRespawn(global::GameManager gameManager) {
        ClearEnding(gameManager);
        PlayerData.instance.ResetTempRespawn();
        gameManager.ReadyForRespawn(false);
    }

    private static void ClearEnding(global::GameManager gameManager) {
        var hero = HeroController.instance;

        DestroyDummy(hero);
        LetHeroBeHurt(hero);
        hero.AffectedByGravity(true);
        hero.SetSilkRegenBlocked(false);
        InteractManager.BlockingInteractable = null;
        ResetCamera();
        var cameras = GameCameras.instance;
        cameras.OnCinematicEnd();
        cameras.silkSpool.RemoveUsing(SilkSpool.SilkUsingFlags.Normal, 1);
        cameras.silkSpool.RefreshSilk();
        EndingHud.Restore();
        gameManager.inputHandler.SetSkipMode(SkipPromptMode.NOT_SKIPPABLE);
        gameManager.AudioManager.StopAndClearMusic();
        gameManager.AudioManager.StopAndClearAtmos();
        // The cutscenes leave both fades dark, the respawn only lifts the screen fader
        cameras.cameraFadeFSM.SendEventSafe("FADE SCENE IN INSTANT");
        ScreenFaderUtils.Fade(Color.black, Color.black, 0f);

        gameManager.ResetSemiPersistentItems();
        StaticVariableList.Clear();
    }

    /// <summary>
    /// The game makes a new hero after an ending, this way back keeps the one of the sequence: with what keeps her from
    /// losing health still on, hits would go on without any effect until the player went to the menu.
    /// </summary>
    private static void LetHeroBeHurt(HeroController hero) {
        var blocked = typeof(HeroController).GetField("blockDamage", Members)?.GetValue(hero) is true;
        var none = typeof(HeroController).GetField("takeNoDamage", Members)?.GetValue(hero) is true;
        TestEventLog.Log(
            "ending_hero_reset",
            ("blockDamage", blocked), ("takeNoDamage", none), ("tools", ToolItemManager.ActiveState.ToString()),
            ("invincible", PlayerData.instance.isInvincible)
        );
        hero.SetBlockDamage(false);
        hero.EndTakeNoDamage();
        if (ToolItemManager.IsInCutscene) ToolItemManager.SetIsInCutscene(false);
        PlayerData.instance.isInvincible = false;
    }

    /// <returns>Both hooks, or none: then the load goes to the own respawn point.</returns>
    private Hook[] HookDestination() {
        Hook? info = null;
        try {
            info = new Hook(
                typeof(global::GameManager).GetMethod("GetRespawnInfo", Members),
                (RespawnInfoDetour) OnGetRespawnInfo
            );
            var locate = new Hook(
                typeof(HeroController).GetMethod(nameof(HeroController.LocateSpawnPoint), Members),
                (Func<Func<HeroController, Transform>, HeroController, Transform>) OnLocateSpawnPoint
            );
            return [info, locate];
        } catch (Exception e) {
            Logger.Error($"Could not set the way back to the entrance:\n{e}");
            info?.Dispose();
            return [];
        }
    }

    private void OnGetRespawnInfo(
        RespawnInfoOrig orig, global::GameManager self, out string scene, out string marker
    ) {
        if (_destination is not { } destination) {
            orig(self, out scene, out marker);
            return;
        }

        scene = destination.Scene;
        marker = destination.Marker;
    }

    private Transform OnLocateSpawnPoint(Func<HeroController, Transform> orig, HeroController self) {
        if (_destination is not { } destination) return orig(self);

        var position = destination.Position ?? GateSpot(destination.Scene, destination.Marker);
        if (position == null) return orig(self);

        var spot = new GameObject(SpotMarker);
        spot.transform.position = position.Value;
        Object.Destroy(spot, 30f);
        return spot.transform;
    }

    /// <summary>Where to stand just inside a gate, so that it does not take the player out again.</summary>
    private static Vector2? GateSpot(string scene, string gateName) {
        var gates = TransitionPoint.TransitionPoints
            .Where(g => g && g.gameObject.scene.name == scene && (g.respawnMarker || g.isADoor))
            .ToArray();
        var gate = gates.FirstOrDefault(g => g.name == gateName) ?? gates.FirstOrDefault(g => g.targetScene != Scene && g.targetScene != SilkScene);
        if (gate != null) {
            return gate.respawnMarker ? gate.respawnMarker.transform.position : gate.transform.position;
        }

        var marker = RespawnMarker.Markers.FirstOrDefault(m => m);
        return marker != null ? marker.transform.position : null;
    }
}
