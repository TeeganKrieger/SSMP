// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Util;
using UnityEngine;
using UnityEngine.Audio;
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
/// but the scene host sends it again to a player who enters while the boss lives. That player sees it once, if the
/// fight is young or when they join it through the join offer, and never over a dialogue.
/// Also syncs the music of boss fights (<c>ApplyMusicCue</c> and <c>TransitionToAudioSnapshot</c>), which the FSMs of
/// bosses and boss scenes start and which only run for the scene host. Only FSMs of enemies and fights are sent, never
/// the music of places, which depends on where each player stands. The scene host sends the running fight music again
/// when a player enters the scene (after a death, or as a late joiner). A client that was silenced while a fight's music
/// ran gets its sound back even if the change that restores it never arrives, and a joiner whose scene applies its own music
/// while the entry finishes gets the fight music once more afterwards.
/// </summary>
internal class SceneEffectSync {
    private readonly NetClient _netClient;
    private readonly EntityManager _entityManager;

    /// <summary>
    /// The titles (language keys) that were shown in the current scene visit.
    /// </summary>
    private readonly HashSet<string> _shownInScene = [];

    /// <summary>
    /// How old a fight may be for a player entering it to see its title by itself.
    /// </summary>
    private const float YoungFightSeconds = 20f;

    /// <summary>
    /// How long a late title waits for the player to be in control (scene entry, dialogue).
    /// </summary>
    private const float TitleWaitSeconds = 10f;

    /// <summary>
    /// Scene and key of every title this player saw, so that a late card never repeats one.
    /// </summary>
    private readonly HashSet<string> _seenTitles = [];

    /// <summary>
    /// The latest title card of this scene visit and when it was first shown.
    /// </summary>
    private (SceneEffectData Data, float ShownAt)? _fightTitle;

    /// <summary>
    /// The fight music of this scene visit: the packet per music cue and per audio mixer. Empty once it was ended.
    /// </summary>
    private readonly Dictionary<string, SceneEffectData> _fightMusic = new();

    /// <summary>
    /// Loaded music cues and snapshots by the key they are sent with.
    /// </summary>
    private readonly Dictionary<string, UnityEngine.Object> _audioAssets = new();

    /// <summary>
    /// How long a client stays silenced by the scene host without any further change.
    /// </summary>
    private const float MaxSilentSeconds = 20f;

    /// <summary>
    /// How soon after entering a scene fight music counts as arriving while the entry still runs.
    /// </summary>
    private const float EntrySeconds = 10f;

    /// <summary>
    /// The mixers that the scene host silenced on this client, with the number of that silence.
    /// </summary>
    private readonly Dictionary<AudioMixer, int> _silenced = new();

    private int _silenceCount;

    /// <summary>A boss died in this room while this player lived.</summary>
    private bool _bossFell;
    private int _sceneCount;
    private float _sceneChangedAt;
    private bool _reapplying;

    /// <summary>
    /// The darkness level that an FSM gave the room in this scene visit, or null while it has its own.
    /// </summary>
    private static int? _darkness;

    /// <summary>
    /// The latest level that the scene host gave this room, or null. A room may set its level while a player enters
    /// (Lost Lace), which must not count as newer than what the scene host said.
    /// </summary>
    private static int? _hostDarkness;

    private Hook? _bossTitleHook;
    private Hook? _darknessHook;
    private bool _showingRemote;
    private int _sentCount;
    private int _shownCount;

    /// <summary>The server asks for /door or /flags.</summary>
    public event Action<SceneEffectData>? RoomAdminAsked;

    public SceneEffectSync(NetClient netClient, EntityManager entityManager) {
        _netClient = netClient;
        _entityManager = entityManager;
    }

    public void RegisterHooks() {
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnSceneChanged;
        CustomHooks.ApplyMusicCueFromFsmAction += OnApplyMusicCue;
        CustomHooks.TransitionToAudioSnapshotFromFsmAction += OnTransitionToSnapshot;
        Arena.ArenaSync.BossDying += OnBossDying;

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

        try {
            _darknessHook = new Hook(
                typeof(SetDarknessLevel).GetMethod(
                    nameof(SetDarknessLevel.OnEnter),
                    BindingFlags.Public | BindingFlags.Instance
                ),
                OnSetDarknessLevel
            );
        } catch (Exception e) {
            Logger.Warn($"Could not hook SetDarknessLevel.OnEnter: {e.Message}");
        }
    }

    public void DeregisterHooks() {
        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnSceneChanged;
        CustomHooks.ApplyMusicCueFromFsmAction -= OnApplyMusicCue;
        CustomHooks.TransitionToAudioSnapshotFromFsmAction -= OnTransitionToSnapshot;
        Arena.ArenaSync.BossDying -= OnBossDying;
        _fightMusic.Clear();
        _audioAssets.Clear();
        RestoreSilenced("disconnect");
        _bossTitleHook?.Dispose();
        _bossTitleHook = null;
        _darknessHook?.Dispose();
        _darknessHook = null;
        _darkness = null;
        _shownInScene.Clear();
        _seenTitles.Clear();
        _fightTitle = null;
    }

    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterClientUpdatePacketHandler<SceneEffectData>(ClientUpdatePacketId.SceneEffect, OnSceneEffect);
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.SceneEffect);
    }

    private void OnSceneChanged(Scene oldScene, Scene newScene) {
        _shownInScene.Clear();
        _fightTitle = null;
        _darkness = null;
        _hostDarkness = null;
        _fightMusic.Clear();
        _audioAssets.Clear();
        _sceneCount++;
        _sceneChangedAt = Time.unscaledTime;
        _reapplying = false;

        // The silence after a won fight goes out of the room with the player, as when playing alone
        if (_bossFell && _silenced.Count > 0) {
            TestEventLog.Log("fight_music_kept", ("mixer", "all"), ("reason", "left_after_win"));
            _silenced.Clear();
        }

        _bossFell = false;

        if (_silenced.Count > 0) {
            MonoBehaviourUtil.Instance.StartCoroutine(RestoreAfterLeaving(_sceneCount));
        }
    }

    /// <summary>
    /// The silenced player left the room. A scene with a snapshot of its own restores the sound by itself.
    /// </summary>
    private IEnumerator RestoreAfterLeaving(int scene) {
        yield return WaitForSceneEntry(scene);
        if (scene != _sceneCount) {
            yield break;
        }

        var manager = global::GameManager.instance == null ? null : global::GameManager.instance.sm;
        var sceneSnapshot = manager == null
            ? null
            : typeof(CustomSceneManager)
                .GetField("musicSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(manager) as AudioMixerSnapshot;
        if (sceneSnapshot != null) {
            _silenced.Remove(sceneSnapshot.audioMixer);
        }

        RestoreSilenced("left_scene");
    }

    private IEnumerator WaitForSceneEntry(int scene) {
        var deadline = Time.unscaledTime + 15f;
        while (scene == _sceneCount && Time.unscaledTime < deadline) {
            var gameManager = global::GameManager.instance;
            if (gameManager != null && gameManager.HasFinishedEnteringScene && !gameManager.IsInSceneTransition) {
                break;
            }

            yield return null;
        }

        yield return new WaitForSecondsRealtime(1.5f);
    }

    private void RestoreSilenced(string reason) {
        foreach (var mixer in new List<AudioMixer>(_silenced.Keys)) {
            Restore(mixer, reason);
        }
    }

    private void Restore(AudioMixer mixer, string reason) {
        if (!_silenced.Remove(mixer) || mixer == null) {
            return;
        }

        var normal = mixer.FindSnapshot("Normal");
        if (normal != null) {
            normal.TransitionTo(1f);
        }

        TestEventLog.Log("fight_music_restored", ("mixer", mixer.name), ("reason", reason), ("found", normal != null));
    }

    private IEnumerator RestoreAfterTimeout(AudioMixer mixer, int silence) {
        yield return new WaitForSecondsRealtime(MaxSilentSeconds);
        if (!_silenced.TryGetValue(mixer, out var current) || current != silence) yield break;

        // The silence after a boss's defeat stays at the scene host too, until the room is left
        if (_bossFell || _entityManager.ActiveEntities.Any(IsFallenBoss)) {
            KeepSilence(mixer, "boss_dead");
            yield break;
        }

        // Without a running fight's music there is nothing to bring back: the silence is the scene host's own (a talk
        // before a fight), and undoing it would make the cue of a fight that is over heard again
        if (!_fightMusic.ContainsKey("cue")) {
            KeepSilence(mixer, "no_fight_cue");
            yield break;
        }

        Restore(mixer, "timeout");
    }

    /// <summary>
    /// Leave the mixer silent, also when the room is left. Not for a dead player, who respawns elsewhere.
    /// </summary>
    private void KeepSilence(AudioMixer mixer, string reason) {
        TestEventLog.Log("fight_music_kept", ("mixer", mixer == null ? null : mixer.name), ("reason", reason));
        if (HeroController.SilentInstance is { cState.dead: false }) _silenced.Remove(mixer!);
    }

    /// <summary>A dead player's silence is not the one of the defeat: they respawn elsewhere and must hear again.</summary>
    private void OnBossDying(ushort id) => OnBossFell();

    /// <summary>The own game of the scene host showed a boss's title card.</summary>
    public event System.Action<string>? BossTitleShown;

    /// <summary>A boss of this room is beaten.</summary>
    public void OnBossFell() {
        if (HeroController.SilentInstance is { cState.dead: false }) _bossFell = true;
    }

    private static bool IsFallenBoss(Entity.Entity entity) {
        if (!BossRegistry.IsBoss(entity.Type)) return false;

        // The original stays when the death has taken the copy away, and is marked dead with it
        var original = entity.Object.Host;
        return original != null && original.TryGetComponent<HealthManager>(out var health) &&
               (health.isDead || health.hp <= 0);
    }

    /// <summary>
    /// The joiner's own scene may start its music after the fight music arrived, so apply that again.
    /// </summary>
    private IEnumerator ReapplyAfterEntry(int scene) {
        yield return WaitForSceneEntry(scene);
        for (var i = 0; i < 2 && scene == _sceneCount && !_entityManager.IsSceneHost; i++) {
            foreach (var data in new List<SceneEffectData>(_fightMusic.Values)) {
                ApplyMusic(data);
            }

            yield return new WaitForSecondsRealtime(4f);
        }
    }

    /// <summary>
    /// A player entered this scene: the scene host gives them the music of the running fight.
    /// </summary>
    public void OnPlayerEnterScene() {
        if (!_netClient.IsConnected || !_entityManager.IsSceneHost) {
            return;
        }

        foreach (var data in _fightMusic.Values) {
            _netClient.UpdateManager.AddSceneEffect(data);
            TestEventLog.Log("fight_music_sent", ("scene", data.Scene), ("key", data.Key), ("reason", "player_entered"));
        }

        SendLateTitle();
        SendDarkness();
    }

    private static void OnSetDarknessLevel(Action<SetDarknessLevel> orig, SetDarknessLevel self) {
        orig(self);

        // Not what belongs to a player, like the hero
        if (self.SetLevel is { IsNone: false } level && self.Owner != null && self.Owner.activeInHierarchy &&
            self.Owner.scene == SceneManager.GetActiveScene()) {
            RememberDarkness(level.Value);
        }
    }

    /// <summary>
    /// The room got this darkness level, by an own FSM or the one of the scene host.
    /// </summary>
    public static void RememberDarkness(int level, bool byHost = false) {
        _darkness = level;
        if (byHost) _hostDarkness = level;
    }

    /// <summary>
    /// Whether the room has this level by itself. Only asked once the room is entered: before that the game still
    /// knows the manager of the room that was left.
    /// </summary>
    private static bool IsOwnDarkness(int level) {
        var gameManager = global::GameManager.instance;
        var manager = gameManager == null ? null : gameManager.sm;
        return manager != null && manager.darknessLevel == level;
    }

    private void SendDarkness() {
        if (_darkness is not { } level || IsOwnDarkness(level)) {
            return;
        }

        var data = new SceneEffectData {
            Kind = SceneEffectData.KindDarkness,
            Scene = SceneManager.GetActiveScene().name,
            Key = level.ToString(CultureInfo.InvariantCulture)
        };
        _netClient.UpdateManager.AddSceneEffect(data);
        TestEventLog.Log("room_darkness_sent", ("scene", data.Scene), ("level", level));
    }

    /// <summary>
    /// The room was made lighter or darker before this player came. Their own scene sets its level while they enter.
    /// </summary>
    private IEnumerator ApplyDarkness(int level, int scene) {
        DarknessRegion.SetDarknessLevel(level);
        RememberDarkness(level, true);
        yield return WaitForSceneEntry(scene);
        // Nothing to do if the scene host gave the room its own level back in the meantime
        if (scene != _sceneCount || _hostDarkness is not { } latest || IsOwnDarkness(latest)) {
            yield break;
        }

        level = latest;
        DarknessRegion.SetDarknessLevel(level);
        RememberDarkness(level, true);
        TestEventLog.Log("room_darkness_followed", ("level", level));
    }

    /// <summary>
    /// Give an entrant the title of the fight that still runs; not once the boss is dead.
    /// </summary>
    private void SendLateTitle() {
        if (_fightTitle is not var (title, shownAt) ||
            !_entityManager.ActiveEntities.Any(entity => BossRegistry.IsLivingActiveBoss(entity, true))) {
            return;
        }

        var age = (int) (Time.unscaledTime - shownAt);
        _netClient.UpdateManager.AddSceneEffect(
            new SceneEffectData {
                Kind = SceneEffectData.KindLateBossTitle,
                Scene = title.Scene,
                Key = FormattableString.Invariant($"{title.Key}|{age}"),
                Flag = title.Flag
            }
        );
        TestEventLog.Log("boss_title_sent", ("scene", title.Scene), ("key", title.Key), ("age", age), ("reason", "late"));
    }

    /// <summary>
    /// This player joined the running fight through the join offer: show its title, however old the fight is.
    /// </summary>
    public void OnFightJoined() {
        if (_fightTitle is var (title, _)) {
            MonoBehaviourUtil.Instance.StartCoroutine(ShowLateTitle(title, _sceneCount));
        }
    }

    private void OnLateTitle(SceneEffectData data) {
        var parts = data.Key.Split('|');
        if (parts.Length != 2 || !int.TryParse(parts[1], out var age) || data.Scene != SceneManager.GetActiveScene().name ||
            _entityManager.IsSceneHost) {
            return;
        }

        var title = new SceneEffectData {
            Kind = SceneEffectData.KindBossTitle, Scene = data.Scene, Key = parts[0], Flag = data.Flag
        };
        // Also kept to pass it on after becoming the scene host
        _fightTitle = (title, Time.unscaledTime - age);

        if (age <= YoungFightSeconds) {
            MonoBehaviourUtil.Instance.StartCoroutine(ShowLateTitle(title, _sceneCount));
        }
    }

    private IEnumerator ShowLateTitle(SceneEffectData title, int scene) {
        var seen = $"{title.Scene}|{title.Key}";
        var deadline = Time.unscaledTime + TitleWaitSeconds;
        while (scene == _sceneCount && Time.unscaledTime < deadline && !CanShowTitle()) {
            yield return null;
        }

        if (scene != _sceneCount || !CanShowTitle() || _seenTitles.Contains(seen) || !_shownInScene.Add(title.Key) ||
            !ShowTitle(title.Key, title.Flag)) {
            TestEventLog.Log("boss_title_skipped", ("scene", title.Scene), ("key", title.Key), ("reason", "late"));
            yield break;
        }

        _seenTitles.Add(seen);
        _shownCount++;
        TestEventLog.Log(
            "boss_title_shown",
            ("scene", title.Scene), ("key", title.Key), ("displayRight", title.Flag), ("via", "late"),
            ("seq", _shownCount)
        );
    }

    /// <summary>
    /// Whether the hero is free: not entering the scene, dead or held by a dialogue or cutscene.
    /// </summary>
    private static bool CanShowTitle() {
        var gameManager = global::GameManager.instance;
        var hero = HeroController.instance;
        return gameManager != null && gameManager.HasFinishedEnteringScene && !gameManager.IsInSceneTransition &&
               hero != null && !hero.cState.dead && !hero.controlReqlinquished;
    }

    /// <summary>
    /// Whether the FSM belongs to an enemy or a fight, so its music is the same for everyone in the scene.
    /// </summary>
    private static bool IsFightFsm(HutongGames.PlayMaker.Fsm? fsm) {
        if (fsm?.GameObject == null || fsm.Name is "Inspection" or "Door Control") {
            return false;
        }

        for (var transform = fsm.GameObject.transform; transform != null; transform = transform.parent) {
            var name = transform.name;
            if (name.Contains("Boss") || name.Contains("Battle") || name.Contains("Corpse") ||
                transform.GetComponent<HealthManager>() != null) {
                return true;
            }
        }

        return false;
    }

    private void OnApplyMusicCue(ApplyMusicCue action) {
        if (!_netClient.IsConnected || !_entityManager.IsSceneHost || action.musicCue?.Value is not MusicCue cue ||
            !IsFightFsm(action.Fsm)) {
            return;
        }

        var key = FormattableString.Invariant(
            $"{cue.name}|{action.delayTime?.Value ?? 0f}|{action.transitionTime?.Value ?? 0f}"
        );
        SendMusic(SceneEffectData.KindMusicCue, "cue", key, cue.name == "None");
    }

    private void OnTransitionToSnapshot(TransitionToAudioSnapshot action) {
        // This player's own game changed the sound, so it is no longer up to the scene host to restore it
        if (action.snapshot?.Value is AudioMixerSnapshot local && local.name != "Silent") {
            _silenced.Remove(local.audioMixer);
        }

        if (!_netClient.IsConnected || !_entityManager.IsSceneHost ||
            action.snapshot?.Value is not AudioMixerSnapshot snapshot || !IsFightFsm(action.Fsm)) {
            return;
        }

        var mixer = snapshot.audioMixer.name;
        var key = FormattableString.Invariant($"{mixer}|{snapshot.name}|{action.transitionTime?.Value ?? 0f}");
        SendMusic(SceneEffectData.KindSnapshot, mixer, key, snapshot.name == "Silent");
    }

    /// <summary>
    /// Scene host: send a music change and remember it for players that enter later, unless it ends the music.
    /// </summary>
    private void SendMusic(byte kind, string slot, string key, bool ends) {
        var data = new SceneEffectData { Kind = kind, Scene = SceneManager.GetActiveScene().name, Key = key };
        Remember(data, slot, ends);
        _netClient.UpdateManager.AddSceneEffect(data);
        TestEventLog.Log("fight_music_sent", ("scene", data.Scene), ("key", key), ("reason", "fsm"));
    }

    private void Remember(SceneEffectData data, string slot, bool ends) {
        if (ends) {
            _fightMusic.Remove(slot);
        } else {
            _fightMusic[slot] = data;
        }
    }

    /// <summary>
    /// Apply a music change of the scene host. The game ignores a cue that is already playing.
    /// </summary>
    private void ApplyMusic(SceneEffectData data) {
        var parts = data.Key.Split('|');
        var gameManager = global::GameManager.instance;
        if (parts.Length != 3 || gameManager == null ||
            !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var transition)) {
            return;
        }

        var applied = false;
        if (data.Kind == SceneEffectData.KindMusicCue) {
            var cue = FindAudioAsset<MusicCue>(parts[0], c => c.name);
            if (cue != null) {
                float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var delay);
                gameManager.AudioManager.ApplyMusicCue(cue, delay, transition, false);
                // Kept so that this player can pass it on after becoming the scene host
                Remember(data, "cue", parts[0] == "None");
                applied = true;
            }
        } else {
            var snapshot = FindAudioAsset<AudioMixerSnapshot>(
                $"{parts[0]}|{parts[1]}", s => s.audioMixer == null ? s.name : $"{s.audioMixer.name}|{s.name}"
            );
            if (snapshot != null) {
                snapshot.TransitionTo(transition);
                Remember(data, parts[0], parts[1] == "Silent");
                var mixer = snapshot.audioMixer;
                if (mixer != null && parts[1] == "Silent") {
                    _silenced[mixer] = ++_silenceCount;
                    MonoBehaviourUtil.Instance.StartCoroutine(RestoreAfterTimeout(mixer, _silenceCount));
                } else if (mixer != null) {
                    _silenced.Remove(mixer);
                }
                applied = true;
            }
        }

        TestEventLog.Log("fight_music_applied", ("scene", data.Scene), ("key", data.Key), ("applied", applied));
    }

    /// <summary>
    /// Find a loaded asset by the key it is sent with. The receiver has the same scene loaded, so it has the asset.
    /// </summary>
    private T? FindAudioAsset<T>(string key, Func<T, string> keyOf) where T : UnityEngine.Object {
        var cacheKey = typeof(T).Name + "|" + key;
        if (_audioAssets.TryGetValue(cacheKey, out var cached) && cached != null) {
            return (T) cached;
        }

        foreach (var asset in Resources.FindObjectsOfTypeAll<T>()) {
            if (keyOf(asset) == key) {
                _audioAssets[cacheKey] = asset;
                return asset;
            }
        }

        return null;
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
        _seenTitles.Add($"{scene}|{key}");
        _fightTitle = (
            new SceneEffectData {
                Kind = SceneEffectData.KindBossTitle, Scene = scene, Key = key,
                Flag = self.displayRight?.Value ?? false
            }, Time.unscaledTime
        );
        TestEventLog.Log(
            "boss_title_shown",
            ("scene", scene), ("key", key), ("displayRight", self.displayRight?.Value), ("via", "local"),
            ("source", source), ("fsm", self.Fsm?.Name), ("sceneHost", _entityManager.IsSceneHost),
            ("seq", _shownCount)
        );

        if (!_entityManager.IsSceneHost) {
            return;
        }

        BossTitleShown?.Invoke(key!);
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
        if (string.IsNullOrEmpty(data.Key)) {
            return;
        }

        if (data.Kind == SceneEffectData.KindRoomAdmin) {
            RoomAdminAsked?.Invoke(data);
            return;
        }

        var scene = SceneManager.GetActiveScene().name;
        if (data.Kind is SceneEffectData.KindMusicCue or SceneEffectData.KindSnapshot) {
            if (scene == data.Scene && !_entityManager.IsSceneHost) {
                ApplyMusic(data);
                if (!_reapplying && Time.unscaledTime - _sceneChangedAt < EntrySeconds) {
                    _reapplying = true;
                    MonoBehaviourUtil.Instance.StartCoroutine(ReapplyAfterEntry(_sceneCount));
                }
            }

            return;
        }

        if (data.Kind == SceneEffectData.KindDarkness) {
            // Players who were here before have had it already, and may stand in a darker or lighter part since.
            // Who comes from a room of their own may not know yet that this one has another scene host.
            if (scene == data.Scene &&
                Time.unscaledTime - _sceneChangedAt < EntrySeconds &&
                int.TryParse(data.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level)) {
                MonoBehaviourUtil.Instance.StartCoroutine(ApplyDarkness(level, _sceneCount));
            }

            return;
        }

        if (data.Kind == SceneEffectData.KindLateBossTitle) {
            OnLateTitle(data);
            return;
        }

        if (data.Kind != SceneEffectData.KindBossTitle) {
            return;
        }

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
        _seenTitles.Add($"{scene}|{data.Key}");
        _fightTitle = (data, Time.unscaledTime);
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
