// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Api.Server;
using SSMP.Game.Client.Arena;
using SSMP.Game.Client.Hunt;
using SSMP.Game.Client.Reward;
using SSMP.Game.Client.Spectate;
using SSMP.Game.Client.Teleport;
using SSMP.Game.Settings;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Ui;
using SSMP.Game.World;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// Client side of the boss fight death modes (experiment, see docs/design/boss-death.md).
/// <para>
/// Spectate: <c>GameManager.PlayerDead</c> saves and then preloads the respawn scene; any other load started while
/// that preload is pending hangs the game. The respawn is therefore held back BEFORE the game's method runs at all,
/// and the game's method runs unchanged once the hold is released.
/// </para>
/// <para>
/// RespawnOutside: the death is the game's own; the arena doors stay closed for the locked out player and one who
/// gets in anyway is sent back to the bench.
/// </para>
/// </summary>
internal partial class BossDeathManager {

    /// <summary>Seconds after which a reload that still has to wait is noted.</summary>
    private const float ReloadLateSeconds = 30f;

    /// <summary>Time the kill stays on screen before a spectator respawns.</summary>
    private const float WonDelaySeconds = 3f;

    /// <summary>Release when no living member can be shown for this long.</summary>
    private const float NoTargetSeconds = 5f;

    /// <summary>
    /// The wait given to the game's respawn after a hold (the death animation is over). Must leave the preloader a few
    /// frames to register its load, or the respawn loads the scene a second time and the game hangs.
    /// </summary>
    private const float ReleasedRespawnWait = 1.5f;

    /// <summary>The longest wait for a memory's death effect; it is switched off then.</summary>
    private const float DeathEffectSeconds = 8f;

    private const float DeathCompleteSeconds = 0.7f;

    /// <summary>Seconds a locked out player may be inside before being sent back.</summary>
    private const float BlockedInsideSeconds = 1.5f;

    /// <summary>How long a released spectator waits for the game to be torn down after a return to the menu.</summary>
    private const float AfterMenuReturnSeconds = 5f;

    /// <summary>
    /// The last frame in which a hold ran. A hold that the game destroys (quit to menu) just stops updating it.
    /// </summary>
    private static int _heldFrame = -10;

    /// <summary>
    /// Whether a respawn is held back right now.
    /// </summary>
    public static bool IsHolding => Time.frameCount - _heldFrame <= 2;

    private readonly NetClient _netClient;
    private readonly IServerSettings _settings;
    private readonly Dictionary<ushort, ClientPlayerData> _playerData;
    private readonly ArenaSync _arenaSync;
    private readonly ClientTeleportManager _teleportManager;
    private readonly Action _returnToBench;

    private readonly Dictionary<string, BossDeathData> _fights = new();
    private readonly HashSet<GameObject> _hidden = [];

    /// <summary>How long the death of another player is seen: its particles, then the burst after four seconds.</summary>
    private const float RemoteDeathSeconds = 5f;

    /// <summary>Those seen playing a match in this room, and once they play no more when they are to go.</summary>
    private readonly Dictionary<ushort, float?> _seenPlaying = new();

    private Hook? _playerDeadHook;
    private Hook? _sparedHook;
    private Hook? _specialHook;
    private string _sparedScene = "";
    private float _sparedUntil;
    private float _sparedSaid;
    private bool _nonLethal;
    /// <summary>The held respawn is being handed back to the game.</summary>
    private bool _releasing;
    private string? _releaseRequest;
    /// <summary>The loaded room that the server wants loaded again, by its handle, or null.</summary>
    private int? _reloadRoom;

    /// <summary>When to say that the reload still has to wait.</summary>
    private float _reloadLateAt;
    private float _nextTick;
    private float _insideSince;

    /// <summary>What a spectator sees.</summary>
    private readonly WatchView _watchView = new();

    /// <summary>The display that shows the watched player's masks and silk; set by the client manager.</summary>
    public WatchHud? Display;

    private ushort? _displayOf;

    /// <summary>Whether a player must be seen well: watched while down, or lying down in this fight.</summary>
    internal bool MustBeSeen(ushort id) =>
        IsDown && _displayOf == id || CurrentFight?.Downed.Contains(id) == true || _lyingOut.ContainsKey(id);

    /// <summary>What a spectator hears.</summary>
    private readonly WatchSound _watchSound = new();

    private readonly WatchText _text = new();

    public BossDeathManager(
        NetClient netClient,
        IServerSettings settings,
        Dictionary<ushort, ClientPlayerData> playerData,
        ArenaSync arenaSync,
        ClientTeleportManager teleportManager,
        Action returnToBench
    ) {
        _netClient = netClient;
        _settings = settings;
        _playerData = playerData;
        _arenaSync = arenaSync;
        _teleportManager = teleportManager;
        _returnToBench = returnToBench;

        _arenaSync.LockedOut = () => IsLockedOut || IsHuntShut;
    }

    /// <summary>
    /// Whether a boss fight without doors runs in the current scene: the whole room is the fight.
    /// </summary>
    public Func<bool>? InOpenFightRoom;

    /// <summary>
    /// When a boss killed the local player before its fight was known. The game decides a frame after the blow, the
    /// server's answer takes longer: hold, and let go after the death sequence if no fight came of it.
    /// </summary>
    public float FirstBlowAt = float.NegativeInfinity;

    private const float FirstBlowSeconds = 1f;

    /// <summary>
    /// Whether spectators of the won fight stay in this room, to watch what still happens in it (the ending).
    /// </summary>
    public Func<string, BossDeathData?, bool>? KeepSpectating;

    /// <summary>
    /// The player that spectators must watch, null to let them choose.
    /// </summary>
    public Func<ushort?>? SpectateTarget;

    /// <summary>Whether the name of the watched player has to make room on screen.</summary>
    public Func<bool>? HidesSpectateText;

    private BossDeathMode Mode => (BossDeathMode) _settings.BossDeathMode;

    private BossDeathData? CurrentFight =>
        _fights.TryGetValue(SceneUtil.GetCurrentSceneName(), out var fight) ? fight : null;

    /// <summary>How far the boss fight of this room is, null without one.</summary>
    internal BossFightPhase? PhaseHere => CurrentFight?.Phase;

    /// <summary>Whether a boss fight runs where the own player is.</summary>
    internal bool InBossFight => PhaseHere == BossFightPhase.Running || _teleportManager.IsInBossFight;

    /// <summary>As <see cref="InBossFight"/>, but a boss that sleeps or waits out of sight is no fight.</summary>
    internal bool InRealFight => PhaseHere == BossFightPhase.Running || _arenaSync.IsHeroInRunningArena ||
                                 _arenaSync.IsBossAwakeNear;

    public bool IsLockedOut => Mode == BossDeathMode.RespawnOutside &&
                                CurrentFight is { Phase: BossFightPhase.Running, LockedOut: true };

    public void RegisterHooks() {
        EventHooks.HeroControllerDie += OnDie;
        EventHooks.InterceptsDeath = OnDeathBegins;
        EventHooks.SparesDeath.Add(SparesPinstressDeath);
        Room.DuelLossSync.Running["Peak_07"] = PinstressDuelRuns;
        _watchSound.RegisterHooks();
        RegisterHuntHooks();
        RegisterReviveHooks();
        RegisterEverywhereHooks();
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;

        try {
            var method = typeof(global::GameManager).GetMethod(
                nameof(global::GameManager.PlayerDead), BindingFlags.Instance | BindingFlags.Public
            );
            _playerDeadHook = new Hook(method, OnPlayerDead);
            _sparedHook = new Hook(
                typeof(HeroController).GetMethod(
                    nameof(HeroController.TakeDamage), [
                        typeof(GameObject), typeof(CollisionSide), typeof(int), typeof(HazardType),
                        typeof(DamagePropertyFlags), typeof(bool)
                    ]
                ),
                OnTakeDamage
            );
            _specialHook = new Hook(
                typeof(HeroController).GetMethod("DoSpecialDamage", BindingFlags.Instance | BindingFlags.NonPublic),
                OnSpecialDamage
            );
        } catch (Exception e) {
            Logger.Error($"Could not hook GameManager.PlayerDead for the boss death modes:\n{e}");
        }
    }

    /// <summary>
    /// A running hold notices the disconnect itself and releases.
    /// </summary>
    public void DeregisterHooks() {
        DeregisterReviveHooks();
        DeregisterEverywhereHooks();
        EventHooks.HeroControllerDie -= OnDie;
        EventHooks.InterceptsDeath = null;
        EventHooks.SparesDeath.Remove(SparesPinstressDeath);
        Room.DuelLossSync.Running.Remove("Peak_07");
        _watchSound.DeregisterHooks();
        EndDisplay();
        DeregisterHuntHooks();
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;

        _playerDeadHook?.Dispose();
        _playerDeadHook = null;
        _sparedHook?.Dispose();
        _sparedHook = null;
        _specialHook?.Dispose();
        _specialHook = null;
        _sparedUntil = 0f;
        _risenUntil = 0f;
        _show++;
        Lighten();
        ShowPrompts();

        _fights.Clear();
        _reloadRoom = null;
        UpdateHidden();
    }

    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterClientUpdatePacketHandler<BossDeathData>(ClientUpdatePacketId.BossDeath, OnData);
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.BossDeath);
    }

    /// <summary>
    /// Ask a held respawn to be released (<c>/return</c>). False if nothing is held.
    /// </summary>
    public bool TryRelease(string reason) {
        if (!IsHolding) return false;

        _releaseRequest = reason;
        return true;
    }

    private void OnData(BossDeathData data) {
        if (data.Kind is BossDeathKind.Revive or BossDeathKind.ReviveAnswer) {
            OnReviveData(data);
            return;
        }

        if (data.Kind == BossDeathKind.Everywhere) {
            OnEverywhereData(data);
            return;
        }

        if (data.Kind == BossDeathKind.Refused) {
            if (data.Scene == _downScene) _refused = true;
            return;
        }

        if (data.Kind == BossDeathKind.Reload) {
            if (data.Scene == SceneUtil.GetCurrentSceneName()) {
                _reloadRoom = SceneManager.GetActiveScene().handle;
                _reloadLateAt = Time.unscaledTime + ReloadLateSeconds;
            }

            return;
        }

        if (_fights.TryGetValue(data.Scene, out var known) && known.Sequence > data.Sequence) return;

        if (data.Down && data.Scene == _downScene) _accepted = true;
        foreach (var id in known?.Downed ?? []) {
            if (!data.Downed.Contains(id)) PlayerTargetRegistry.ClearRemotePlayerDead(id);
        }

        _fights[data.Scene] = data;
        // Manhunt: a runner gets a moment after the win
        if (data.Phase == BossFightPhase.Won && known is { Phase: BossFightPhase.Running } &&
            data.Scene == SceneUtil.GetCurrentSceneName()) {
            ProtectRunner("boss_won");
        }
    }

    /// <summary>
    /// The server's fight begins with the first hit; the duel is on from the accepting of it, which its talk record
    /// tells: a player can be beaten before anybody has hit her.
    /// </summary>
    private bool PinstressDuelRuns() =>
        CurrentFight is { Phase: BossFightPhase.Running } || CurrentFight is not { Phase: BossFightPhase.Won } &&
        _arenaSync.IsFightStarted(BossStarterTable.PinstressDuelKey);

    /// <summary>
    /// The duel with Pinstress does not kill in the game. For the scene host her script says where to wake up; this
    /// does the same for everybody else in the room, and keeps a hit of anything else from costing the rosaries.
    /// </summary>
    private bool SparesPinstressDeath() {
        try {
            if (!_netClient.IsConnected || SceneUtil.GetCurrentSceneName() != "Peak_07" ||
                !PinstressDuelRuns() || !PinstressDuel.SetNonLethalRespawn()) {
                return false;
            }

            TestEventLog.Log("pinstress_death_spared");
            Room.DuelLossSync.Lose();
            return true;
        } catch (Exception e) {
            Logger.Warn($"Could not check a death in Pinstress' duel: {e.Message}");
            return false;
        }
    }

    private void OnDie(bool nonLethal, HeroController.DeathTypes deathType) {
        _nonLethal = nonLethal;
        _watchSound.OnDie();
    }

    private void OnUpdate() {
        UpdateHunt();
        UpdateRevivePrompt();
        UpdateGiveUp();
        // Every frame in a match: who has just come into the room is not to flash up
        if (HuntLink.Current.InMatch) UpdateHidden();
        if (Time.unscaledTime < _nextTick) return;

        _nextTick = Time.unscaledTime + 0.2f;
        try {
            UpdateShow();
            UpdateDowned();
            UpdateReviveFsm();
            UpdatePrompts();
            UpdateLateWin();
            UpdateHidden();
            UpdateReload();
            UpdateBlocked();
        } catch (Exception e) {
            _nextTick = Time.unscaledTime + 5f;
            Logger.Error($"Boss death update failed:\n{e}");
        }
    }

    private float _nextWinReport;

    /// <summary>
    /// Tell the server that the boss here is past losing while its flag is still to come (<see cref="LateWins"/>). Only
    /// the scene host's boss runs its script; the server takes it from nobody else.
    /// </summary>
    private void UpdateLateWin() {
        if (!_netClient.IsConnected || Time.unscaledTime < _nextWinReport) return;

        _nextWinReport = Time.unscaledTime + 0.5f;
        var scene = SceneUtil.GetCurrentSceneName();
        var pd = PlayerData.instance;
        if (pd == null || LateWins.FlagOf(scene) is not { } flag || pd.GetBool(flag)) return;

        var shown = UnityEngine.Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None).Any(
            fsm => LateWins.Shows(scene, fsm.FsmName, fsm.gameObject.name, fsm.ActiveStateName) ||
                   LateWins.ShowsSwitches(
                       scene, fsm.FsmName, fsm.gameObject.name,
                       name => fsm.FsmVariables.FindFsmBool(name)?.Value == true
                   )
        );
        if (!shown) return;

        _netClient.UpdateManager.AddBossDeathData(
            new BossDeathData { Kind = BossDeathKind.Decided, Scene = scene }
        );
    }

    /// <summary>Downed players are seen but are no target.</summary>
    private void UpdateDowned() {
        // The hero of a spectator is in no place that could be got up at
        if (!_netClient.IsConnected || WorldSpectator.IsSpectating) return;

        NoteSafeSpot();
        UpdateOutside();
        if (CurrentFight is not { Phase: BossFightPhase.Running } fight) return;

        foreach (var id in fight.Downed) {
            PlayerTargetRegistry.MarkRemotePlayerDead(id);
        }

        if (IsDown) {
            NoteLivingSpots(fight);
            KeepLyingOnGround();
        }

        ReportWave(fight);
    }

    /// <summary>
    /// Spectators are not there for the others: not drawn, not targeted, not hit (all via the inactive container).
    /// Nor is who waits or is dead in a match, with their name tag; a death in this room is seen to its end first.
    /// </summary>
    private void UpdateHidden() {
        var fight = _netClient.IsConnected ? CurrentFight : null;
        var wanted = new HashSet<GameObject>();
        foreach (var (id, player) in _playerData) {
            // Asked for everybody, so that it keeps track of who was seen playing
            var outOfMatch = HidesInMatch(id, player.IsInLocalScene);
            if ((fight?.Spectators.Contains(id) == true || outOfMatch) && player.IsInLocalScene &&
                player.PlayerContainer != null) {
                wanted.Add(player.PlayerContainer);
            }
        }

        foreach (var container in wanted) {
            if (container.activeSelf) {
                container.SetActive(false);
                _hidden.Add(container);
            }
        }

        _hidden.RemoveWhere(container => {
            if (container != null && wanted.Contains(container)) return false;

            // Containers back in the pool stay inactive
            if (container != null && _playerData.Values.Any(p => p.PlayerContainer == container)) {
                container.SetActive(true);
            }

            return true;
        });
    }

    private bool HidesInMatch(ushort id, bool here) {
        var link = HuntLink.Current;
        if (!here || !link.InMatch) {
            _seenPlaying.Remove(id);
            return link.IsHidden(id);
        }

        if (link.IsPlaying(id)) {
            _seenPlaying[id] = null;
            return false;
        }

        if (!link.IsHidden(id)) return false;
        if (!_seenPlaying.TryGetValue(id, out var until)) return true;

        _seenPlaying[id] = until ??= Time.unscaledTime + RemoteDeathSeconds;
        return Time.unscaledTime >= until;
    }

    /// <summary>
    /// Load the room again after a reset. There is no giving up: what is loaded here has a finished fight's arena, so
    /// that the next one would shut the doors of this player without ever starting. A player who sits at a bench is
    /// reloaded once they are up.
    /// </summary>
    private void UpdateReload() {
        // A spectator's rooms are the spectator's business
        if (_reloadRoom is not { } room || WorldSpectator.IsSpectating) return;

        // Any load since then, also of the same room, is a fresh one
        if (SceneManager.GetActiveScene().handle != room) {
            _reloadRoom = null;
        } else if (_teleportManager.TryReloadScene()) {
            _reloadRoom = null;
            UiManager.InternalChatBox.AddMessage(
                _arenaSync.HasGauntlet
                ? Texts.Get("downed.gauntlet_lost")
                : Texts.Get("downed.fight_lost")
            );
            TestEventLog.Log("boss_reset_reload", ("ok", true), ("scene", SceneUtil.GetCurrentSceneName()));
        } else if (_reloadLateAt > 0f && Time.unscaledTime > _reloadLateAt) {
            _reloadLateAt = 0f;
            ClientTeleportManager.CanTeleportNow(out var reason);
            TestEventLog.Log(
                "boss_reset_reload", ("ok", false), ("scene", SceneUtil.GetCurrentSceneName()), ("waiting", reason)
            );
        }
    }

    /// <summary>
    /// The fallback for an arena whose doors do not keep a locked out player away.
    /// </summary>
    private void UpdateBlocked() {
        var hero = HeroController.SilentInstance;
        // Not on a bench: one in the boss's room would send the player to it again and again
        if (!IsLockedOut || hero == null || hero.cState.dead || WorldSpectator.IsSpectating ||
            !(_arenaSync.IsHeroInRunningArena ||
              InOpenFightRoom?.Invoke() == true && PlayerData.instance?.atBench != true)) {
            _insideSince = 0f;
            return;
        }

        if (_insideSince <= 0f) {
            _insideSince = Time.unscaledTime;
        } else if (Time.unscaledTime - _insideSince >= BlockedInsideSeconds) {
            _insideSince = 0f;
            UiManager.InternalChatBox.AddMessage(Texts.Get("downed.cannot_rejoin"));
            TestEventLog.Log(
                "respawn_blocked_door", ("scene", SceneUtil.GetCurrentSceneName()), ("action", "returned")
            );
            _returnToBench();
        }
    }

    #region Spectate

    private IEnumerator OnPlayerDead(
        Func<global::GameManager, float, IEnumerator> orig,
        global::GameManager self,
        float waitTime
    ) {
        return !_releasing && ShouldHold(self) ? Hold(self, waitTime) : orig(self, waitTime);
    }

    private bool ShouldHold(global::GameManager gameManager) {
        try {
            // A hunter of Manhunt dies the game's way and comes back by the match's rules
            if (!_netClient.IsConnected || Mode != BossDeathMode.Spectate || Arena.HuntFights.LocalIsHunter) return false;

            var playerData = PlayerData.instance;
            var fight = CurrentFight;
            string? why = null;
            // Every death in a memory is non-lethal. Red's is one way and is left alone
            var memory = gameManager.IsMemoryScene();
            if (memory ? SceneUtil.GetCurrentSceneName() == "Memory_Red" : _nonLethal) why = "non_lethal";
            else if (playerData == null || playerData.permadeathMode != PermadeathModes.Off) why = "steel_soul";
            // Not in a memory: with no fight known there the death stays the game's own
            else if (!memory && Time.unscaledTime - FirstBlowAt < FirstBlowSeconds) why = null;
            else if (fight is not { Phase: BossFightPhase.Running }) why = "no_boss_fight";
            else if (!fight.Participant) why = "not_member";
            else if (fight.Alive.Count == 0) why = "nobody_alive";

            if (why != null) {
                TestEventLog.Log("spectate_skipped", ("scene", SceneUtil.GetCurrentSceneName()), ("reason", why));
            }

            return why == null;
        } catch (Exception e) {
            Logger.Error($"Could not decide about spectating:\n{e}");
            return false;
        }
    }

    private IEnumerator Hold(global::GameManager gameManager, float waitTime) {
        var scene = SceneUtil.GetCurrentSceneName();
        _releaseRequest = null;

        // As the game does first; the save keeps the death (cocoon, rosaries) even if the game quits during the hold
        gameManager.cameraCtrl.FreezeInPlace(true);
        try {
            gameManager.SaveGame(_ => { });
        } catch (Exception e) {
            Logger.Warn($"Could not save at the start of spectating: {e.Message}");
        }

        // Asked now: a release can find the hero in another scene
        var memory = gameManager.IsMemoryScene();

        yield return new WaitForSeconds(waitTime);

        // A memory's death effect darkens the screen and drops the music only at its own end, after the game's wait.
        // Watching starts once it is over, so that there is nothing left to undo it again.
        if (memory) {
            var since = Time.unscaledTime;
            while (DeathEffect() != null && Time.unscaledTime - since < DeathEffectSeconds) {
                _heldFrame = Time.frameCount;
                yield return null;
            }

            var left = DeathEffect();
            if (left != null) left.SetActive(false);
            TestEventLog.Log(
                "watch_death_effect", ("scene", scene), ("seconds", Time.unscaledTime - since), ("ended", left == null)
            );

            // It tells the game that the death is complete half a second after its end
            var settled = Time.unscaledTime + DeathCompleteSeconds;
            while (Time.unscaledTime < settled) {
                _heldFrame = Time.frameCount;
                yield return null;
            }
        }

        var start = Time.unscaledTime;
        var wonAt = 0f;
        var targetSeen = Time.unscaledTime;
        ushort? target = null;
        var reason = CheckRelease(scene, ref wonAt);
        // The hero is not drawn any more, but its name would float at the place of the death
        var nameTag = HeroController.SilentInstance?.gameObject.FindGameObjectInChildren("Username");
        var hideName = reason == null && nameTag != null && nameTag.activeSelf;
        if (hideName) nameTag!.SetActive(false);

        if (reason == null) {
            TestEventLog.Log("spectate_started", ("scene", scene), ("memory", memory));
            SendSpectate(true);
            // The death sequence left the screen dark and the sound off
            FadeTo(new Color(0f, 0f, 0f, 0f));
            _watchSound.Enter();
            // Without the pause menu a spectator could not quit
            PlayerData.instance.disablePause = false;
        }

        var watched = reason == null;
        while (reason == null) {
            _heldFrame = Time.frameCount;
            try {
                Watch(scene, gameManager, ref target, ref targetSeen);
                reason = CheckRelease(scene, ref wonAt);
                if (reason == null && Time.unscaledTime - targetSeen > NoTargetSeconds) reason = "no_target";
            } catch (Exception e) {
                Logger.Error($"Spectating failed:\n{e}");
                reason = "error";
            }

            if (reason == null) yield return null;
        }

        TestEventLog.Log(
            "spectate_ended", ("scene", scene), ("reason", reason), ("seconds", Time.unscaledTime - start)
        );
        SetText(null);
        EndDisplay();

        // Not over a cutscene that the spectator was taken into (the ending)
        if (!EventHooks.IsReturningToMainMenu && !SceneUtil.IsNonGameplayScene(SceneUtil.GetCurrentSceneName())) {
            FadeTo(Color.black);
            yield return new WaitForSecondsRealtime(0.6f);
        }

        // Under the black screen
        _watchView.Restore();
        if (hideName && nameTag != null) nameTag.SetActive(true);
        SendSpectate(false);

        // No load may be started while quitting, paused or in another transition
        // After a return to the menu its guard ends some frames before the game manager (which runs this) is destroyed. A
        // respawn started in that gap preloads the bench's scene, which nothing takes over any more, and the load of
        // the title menu waits behind it forever. So stay clear of it for a while: only a return that was given up
        // (the save failed) gets past this.
        var clearFrom = 0f;
        while (true) {
            if (EventHooks.IsReturningToMainMenu) {
                clearFrom = Time.unscaledTime + AfterMenuReturnSeconds;
            } else if (Time.unscaledTime >= clearFrom && !gameManager.isPaused && !gameManager.IsInSceneTransition) {
                break;
            }

            yield return null;
        }

        _heldFrame = -10;
        _watchSound.Drop();
        if (SceneUtil.IsNonGameplayScene(SceneUtil.GetCurrentSceneName())) yield break;

        // Something else brought the hero back meanwhile (/return force): a respawn now would only load again
        var hero = HeroController.SilentInstance;
        if (hero == null || !hero.cState.dead) yield break;

        PlayerData.instance.disablePause = true;
        // Not over the sound of another scene that the spectator was taken into
        if (watched && SceneUtil.GetCurrentSceneName() == scene) {
            _watchSound.Leave();
        }

        // Not through the hook's original: a disconnect removes the hook while the respawn is held
        IEnumerator respawn;
        _releasing = true;
        try {
            respawn = gameManager.PlayerDead(ReleasedRespawnWait);
        } finally {
            _releasing = false;
        }

        yield return respawn;
    }

    /// <summary>The object that plays the hero's death, null when it is over.</summary>
    private static GameObject? DeathEffect() {
        foreach (var fsm in PlayMakerFSM.FsmList) {
            if (fsm != null && fsm.FsmName == "Hero Death Anim" && fsm.gameObject.activeInHierarchy) {
                return fsm.gameObject;
            }
        }

        return null;
    }

    private string? CheckRelease(string scene, ref float wonAt) {
        if (_releaseRequest != null) return _releaseRequest;
        if (!_netClient.IsConnected) return "disconnect";
        if (EventHooks.IsReturningToMainMenu) return "menu";
        if (Mode != BossDeathMode.Spectate) return "mode_changed";
        // No limit on how long: with nobody left to watch, "no_target" ends it
        if (SceneUtil.GetCurrentSceneName() != scene) return "scene_changed";

        _fights.TryGetValue(scene, out var fight);
        if (fight?.Phase is not (BossFightPhase.Running or BossFightPhase.Wiped) &&
            KeepSpectating?.Invoke(scene, fight) == true) return null;

        switch (fight?.Phase) {
            case BossFightPhase.Running:
                return fight.Alive.Count == 0 ? "nobody_alive" : null;
            case BossFightPhase.Won:
                if (wonAt <= 0f) wonAt = Time.unscaledTime;
                return Time.unscaledTime - wonAt >= WonDelaySeconds ? "fight_won" : null;
            case BossFightPhase.Wiped:
                return "wipe";
            default:
                return "fight_over";
        }
    }

    /// <summary>
    /// Keep the camera on a living member and switch with left and right.
    /// </summary>
    private void Watch(string scene, global::GameManager gameManager, ref ushort? target, ref float targetSeen) {
        if (gameManager.isPaused) {
            targetSeen = Time.unscaledTime;
            return;
        }

        var forced = SpectateTarget?.Invoke();
        // Outside a fight it is whoever stands in the room
        var outside = IsOutsideDown;
        var candidates = _fights.TryGetValue(scene, out var fight) || forced != null || outside
            ? (forced != null ? [forced.Value] : outside ? UpInRoom() : fight!.Alive)
                .Where(id => PlayerTargetRegistry.GetRemotePlayerObject(id) is { activeInHierarchy: true })
                .OrderBy(id => id)
                .ToList()
            : [];
        if (candidates.Count == 0) return;

        targetSeen = Time.unscaledTime;
        var id = Watching.Next(candidates, target);
        var name = _playerData.TryGetValue(id, out var player) ? player.Username : "?";
        if (target != id) {
            target = id;
            TestEventLog.Log("spectate_target", ("scene", scene), ("target", name), ("choices", candidates.Count));
        }

        SetText(HidesSpectateText?.Invoke() == true ? null : Watching.Label(name, candidates.Count));

        Watching.Aim(
            gameManager.cameraCtrl, _watchView, PlayerTargetRegistry.GetRemotePlayerObject(id)!.transform.position,
            ref _snapCamera
        );
        ShowDisplayOf(id);
    }

    /// <summary>The masks and silk of the watched player, as who watches the world sees them.</summary>
    private void ShowDisplayOf(ushort id) {
        if (Display is not { } display) return;

        if (_displayOf != id) {
            display.Begin(true);
            _displayOf = id;
            SendDisplayTarget();
        }

        display.Update(id);
    }

    /// <summary>The own masks and silk again. To be called before anything puts the living values back.</summary>
    private void EndDisplay() {
        if (_displayOf == null) return;

        _displayOf = null;
        SendDisplayTarget();
        Display?.Restore();
        try {
            var cameras = GameCameras.SilentInstance;
            // It slid out if the watched player's values had not arrived
            if (cameras != null && !cameras.IsHudVisible && PlayerData.instance.bindCutscenePlayed) cameras.HUDIn();
        } catch (Exception e) {
            Logger.Warn($"Could not show the HUD: {e.Message}");
        }
    }

    private void SendDisplayTarget() {
        if (!_netClient.IsConnected) return;

        _netClient.UpdateManager.SetPacketData(
            ServerUpdatePacketId.Spectate,
            new SpectateData { HasTarget = _displayOf != null, Target = _displayOf ?? 0 }
        );
    }

    private static void FadeTo(Color color) => Watching.Fade(color, 0.5f);

    private void SetText(string? text) => _text.Set(text);

    private void SendSpectate(bool spectating) {
        if (!_netClient.IsConnected) return;

        _netClient.UpdateManager.AddBossDeathData(
            new BossDeathData {
                Kind = BossDeathKind.Spectate, Scene = SceneUtil.GetCurrentSceneName(), Spectating = spectating
            }
        );
    }

    #endregion
}
