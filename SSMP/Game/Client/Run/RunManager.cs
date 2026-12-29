// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Hunt;
using SSMP.Game.Client.Save;
using SSMP.Game.Client.Spectate;
using SSMP.Game.Client.World;
using SSMP.Game.World;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Update;
using SSMP.Ui;
using SSMP.Ui.Component;
using SSMP.Util;
using TeamCherry.Localization;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The client side of a Steel Soul run (docs/design/gamemodes-and-settings.md, 4; gamemodes-build.md). The server owns
/// the state and sends it with every change; this keeps the newest, reports what the player does and lets the own game
/// follow. Nothing of it does anything without a loaded character of a Steel Soul world.
/// </summary>
internal partial class RunManager : IRunMenu {
    private const float TickSeconds = 0.2f;

    /// <summary>The death animation is over before the end of the run is shown.</summary>
    private const float OverSeconds = 4.5f;

    private readonly NetClient _netClient;
    private readonly Dictionary<ushort, ClientPlayerData> _playerData;
    private readonly SaveManager _saveManager;
    private readonly WorldSession _worldSession;
    private readonly BossDeathManager _bossDeath;

    /// <summary>The own character died, in the run of a Steel Soul world or as a runner of a match.</summary>
    public event Action? Died;

    /// <summary>Watching the others, null without it: the screen then stays black.</summary>
    public IWorldSpectator? Spectator;

    private RunStatus? _status;

    /// <summary>The own character: of the newest state, before the first one that of the pick.</summary>
    private RunCharacter? _mine;

    /// <summary>Whether the character is in the game.</summary>
    private bool _loaded;

    private bool _registered;
    private float _nextTick;

    private ComponentGroup? _textGroup;
    private ITextComponent? _title;
    private float _titleUntil;

    public RunManager(
        NetClient netClient,
        Dictionary<ushort, ClientPlayerData> playerData,
        SaveManager saveManager,
        WorldSession worldSession,
        BossDeathManager bossDeath
    ) {
        _netClient = netClient;
        _playerData = playerData;
        _saveManager = saveManager;
        _worldSession = worldSession;
        _bossDeath = bossDeath;

        worldSession.CharacterPicked += OnPicked;
        worldSession.CharacterLoading += OnLoading;
        worldSession.BeforeLeaving += OnLeaving;
        bossDeath.SteelSoulWorld = () => Active;
        bossDeath.SteelGetsUp = () => _worldSession.Rules?.GetUpAfterBoss == true;
        bossDeath.SteelDied = OnDied;
        bossDeath.OutOfTheRun = () => IsOut;
        PlayerTargetRegistry.DeadForGood = id =>
            Active && _status?.Characters.Any(c => c.Player == id && c.Life != LifeState.Alive) == true;
    }

    /// <summary>Whether the world's character plays by Steel Soul: its world is one, or it is a runner of a match.</summary>
    private bool Steel => _worldSession.Gamemode == Gamemode.SteelSoul ||
                          Match && HuntLink.Current.OwnTeam == HuntTeam.Runner &&
                          HuntRules.SteelRunners(HuntLink.Current.Rules);

    private bool Match => _worldSession.Gamemode == Gamemode.Manhunt;

    /// <summary>Whether the game holds such a character.</summary>
    public bool Active => Steel && _worldSession.HoldsCharacter;

    /// <summary>
    /// What the save says of the mode. A match keeps the game's own Steel Soul off: runners and hunters would else see
    /// different things in one world.
    /// </summary>
    private PermadeathModes ModeFor(LifeState? life) =>
        Match ? PermadeathModes.Off : life == LifeState.Fallen ? PermadeathModes.Dead : PermadeathModes.On;

    /// <summary>Whether the own player is dead: nothing of the game is theirs to do.</summary>
    public bool IsOut => Active && (_phase is Phase.Dying or Phase.Watching or Phase.Waking ||
                                    _phase == Phase.Playing && _mine is { Life: not LifeState.Alive });

    private WorldRules Rules => _worldSession.Rules ?? new WorldRules();

    /// <summary>Whether players can be brought back in this world.</summary>
    private bool Revives => Rules.Revivals != 0 || Match && Rules.HuntRevivals != 0;

    public void RegisterHooks() {
        if (_registered) return;

        _registered = true;
        RemoveGuard();
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
        RegisterCostHooks();
        RegisterCocoonHooks();
        RegisterLooks();
    }

    public void DeregisterHooks() {
        if (!_registered) return;

        _registered = false;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
        DeregisterCocoonHooks();
        DeregisterCostHooks();
        DeregisterLooks();
        // The connection can go while the game still runs: no death of the game's own may reach the character
        if (Active) AddGuard();

        StopWatching();
        HidePrompts();
        ShowTitle(null);
        Reset();
        _status = _unheard = _sights = null;
        _mine = null;
        _loaded = false;
    }

    public void RegisterPacketHandlers(PacketManager packetManager) =>
        packetManager.RegisterClientUpdatePacketHandler<RunData>(ClientUpdatePacketId.Run, OnData);

    public void DeregisterPacketHandlers(PacketManager packetManager) =>
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.Run);

    /// <summary>The character has entered the game.</summary>
    public void OnCharacterLoaded() {
        _loaded = true;
        if (!Active) {
            // A hunter sees a body bound with the same art as the runners
            if (Match && Revives) ChapelArt.Prepare(true);
            return;
        }

        // The screen is still dark
        if (Revives) ChapelArt.Prepare(true);

        TestEventLog.Log(
            "run_character", ("character", _mine?.Id), ("life", _mine?.Life.ToString()), ("deaths", _mine?.Deaths),
            ("revivals", _mine?.Revivals), ("lostMasks", _mine?.LostMasks), ("wake", _mine?.Wake != null),
            ("permadeath", PlayerData.instance?.permadeathMode.ToString())
        );
    }

    private void OnPicked(CharacterPickResult result) {
        _loaded = false;
        Reset();
        if (result.Gamemode != Gamemode.SteelSoul && result.Gamemode != Gamemode.Manhunt) return;

        // A state that arrived before the answer is at least as new
        _mine = _status?.Characters.FirstOrDefault(c => c.Id == result.Id) ?? result.Run ??
                new RunCharacter { Id = result.Id, Name = result.Name };
    }

    /// <summary>
    /// The data of the character before the game loads it (or right after it made a new one): Steel Soul is on, the
    /// places of its wish are the world's, and somebody who was revived at a bench while away wakes there.
    /// </summary>
    private void OnLoading(PlayerData pd) {
        if (!Steel) return;

        pd.permadeathMode = ModeFor(_mine?.Life);
        ApplySpots(pd);
        // Who wakes at their body loads at the own bench and goes from there
        if (_mine is { Life: LifeState.Alive, Wake: { AtBody: false } wake }) {
            ApplyWakePlace(pd, wake);
            _wakeLoaded = _mine.Revivals;
            TestEventLog.Log("run_wake", ("step", "load"), ("scene", wake.Scene), ("marker", wake.Marker));
        }
    }

    private void ApplySpots(PlayerData pd) {
        var scenes = RunRules.VassalSpots(_worldSession.WorldId);
        var spots = pd.SteelQuestSpots;
        if (spots is not { Length: SteelSoulQuestSpot.SPOT_COUNT }) {
            spots = new SteelSoulQuestSpot.Spot[SteelSoulQuestSpot.SPOT_COUNT];
        }

        for (var i = 0; i < spots.Length; i++) {
            spots[i] ??= new SteelSoulQuestSpot.Spot();
            spots[i].SceneName = scenes[i];
        }

        pd.SteelQuestSpots = spots;
        TestEventLog.Log("run_spots", ("scenes", scenes));
    }

    private void OnData(RunData data) {
        RunStatus status;
        try {
            status = data.Read<RunStatus>();
        } catch (Exception e) {
            Logger.Error($"Could not read the state of the run:\n{e}");
            return;
        }

        if (status.Onlooking) {
            OnSights(status);
            return;
        }

        if (_status != null && status.Number < _status.Number) return;

        var before = _status;
        _status = status;
        var own = status.Characters.FirstOrDefault(c => c.Id == _worldSession.CharacterId);
        if (own != null) _mine = own;

        TestEventLog.Log(
            "run_status", ("number", status.Number), ("over", status.Over), ("own", own?.Life.ToString()),
            ("characters", status.Characters.Select(c => $"{c.Name}:{c.Life}").ToList()),
            ("cocoons", status.Cocoons.Select(c => $"{c.Name}:{c.Scene}:{c.Silk}/{c.Needed}:{c.Carrier}").ToList()),
            ("waitingFor", status.WaitingFor)
        );

        if (before != null) {
            Hear(before);
            HoldNewCocoons(before, status);
        }

        // Joined after it was over
        if (status.Over && before == null) OnRunOver();
        OnCocoonsChanged();
    }

    /// <summary>The state before the first change that is not announced yet.</summary>
    private RunStatus? _unheard;

    /// <summary>
    /// The news a moment after a change: a death and the end of the run can follow each other in the same instant, and
    /// only the outcome is to be told. The end itself waits until the death was seen.
    /// </summary>
    private void Hear(RunStatus before) {
        if (_unheard != null) return;

        _unheard = before;
        MonoBehaviourUtil.Instance.StartCoroutine(Later());
        return;

        IEnumerator Later() {
            yield return new WaitForSecondsRealtime(0.5f);
            var old = _unheard;
            _unheard = null;
            // A session that ended meanwhile has nothing to tell
            if (old == null || _status is not { } now) yield break;

            Announce(old, now);
            if (!now.Over || old.Over) yield break;

            yield return new WaitForSecondsRealtime(OverSeconds);
            if (_status?.Over == true) OnRunOver();
        }
    }

    private void Announce(RunStatus before, RunStatus now) {
        foreach (var character in now.Characters) {
            var old = before.Characters.FirstOrDefault(c => c.Id == character.Id);
            if (old == null) continue;

            var cocoon = now.Cocoons.FirstOrDefault(c => c.Character == character.Id) ??
                         before.Cocoons.FirstOrDefault(c => c.Character == character.Id);
            var revival = character.Wake is { } wake ? AreaName(((MapZone) wake.MapZone).ToString()) : "";
            var name = NameOf(character.Id, character.Name);
            if (RunRules.News(old, character, name, AreaName(cocoon?.Area), revival) is not { } line) continue;

            // Who was brought back at their body: not before the white of it is over
            if (character is { Life: LifeState.Alive, Wake.AtBody: true }) {
                MonoBehaviourUtil.Instance.StartCoroutine(Told(line, AfterWhiteSeconds));
            } else {
                Tell(line);
            }
        }
    }

    /// <summary>From the word of a revival until the white of binding is gone.</summary>
    private const float AfterWhiteSeconds = BindShow.WhiteAfterSendSeconds + BindShow.WhiteSeconds + 0.8f;

    private static IEnumerator Told(string line, float seconds) {
        yield return new WaitForSecondsRealtime(seconds);
        Tell(line);
    }

    private static void Tell(string line) {
        UiManager.InternalChatBox.AddMessage(line);
        TestEventLog.Log("run_message", ("text", line));
    }

    /// <summary>The name the map shows for a zone, as the game names it.</summary>
    private static string AreaName(string? zone) {
        if (string.IsNullOrEmpty(zone) || zone == nameof(MapZone.NONE)) return "";

        try {
            return Language.Get(zone, "Map Zones").Replace("<br>", " ").Trim();
        } catch (Exception) {
            return zone!;
        }
    }

    private void OnRunOver() {
        TestEventLog.Log("run_over");
        // A match says itself who has won
        if (Match) return;

        UiManager.InternalChatBox.AddMessage(Texts.Get("cocoons.run_over_chat"));
        if (!Active) return;

        ShowTitle(Texts.Get("cocoons.run_over_title"));
        _titleUntil = Time.unscaledTime + 15f;
    }

    private void Send(RunAction action) {
        if (!_netClient.IsConnected) return;

        _netClient.UpdateManager.AddRunAction(action);
    }

    private void OnUpdate() {
        try {
            UpdateCocoonInput();
            UpdateWatchInput();
            // Every frame: what is seen moves and fades smoothly. Also ends what is shown when the run is over
            UpdateLooks();
            if (Time.unscaledTime < _nextTick) return;

            _nextTick = Time.unscaledTime + TickSeconds;
            if (_titleUntil > 0f && Time.unscaledTime > _titleUntil) {
                _titleUntil = 0f;
                ShowTitle(null);
            }

            if (!Active || !_loaded) {
                if (Looking) UpdateVisuals();
                else ClearCocoons();
                return;
            }

            UpdateLife();
            UpdateRest();
            UpdateWound();
            UpdateMasks();
            // The art of binding a body, ahead of time where players can be brought back
            if (Revives) ChapelArt.Prepare();
            UpdateCocoons();
        } catch (Exception e) {
            _nextTick = Time.unscaledTime + 5f;
            Logger.Error($"Update of the run failed:\n{e}");
        }
    }

    /// <summary>The player whose character this is, as others know them.</summary>
    private ushort? OwnPlayer => _mine?.Player;

    private void ShowTitle(string? title) {
        try {
            if (_textGroup == null) {
                if (title == null) return;

                MakeText();
            }

            _title!.SetText(title ?? "");
        } catch (Exception e) {
            Logger.Warn($"Could not show the title of the run: {e.Message}");
        }
    }

    private void MakeText() {
        _textGroup = new ComponentGroup();
        _title = new TextComponent(
            _textGroup, new Vector2(960f, 640f), new Vector2(1500f, 120f), "", UiManager.NormalFontSize * 2
        );
    }

    private static void Reply(string line) => UiManager.InternalChatBox.AddMessage(line);

    #region The guard after the session

    /// <summary>
    /// Without a connection the death modes are gone, but the character is still in the game until the menu is there.
    /// The game's own death would make it a lost Steel Soul save.
    /// </summary>
    private void AddGuard() {
        EventHooks.InterceptsDeath = _guard = (hero, nonLethal, _) => {
            if (nonLethal || !_worldSession.HoldsCharacter) return null;

            PlayerData.instance.health = PlayerData.instance.CurrentMaxHealth;
            TestEventLog.Log("run_death_guarded");
            return Nothing();
        };
    }

    private void RemoveGuard() {
        // Only the own one: the death modes have put theirs in its place by now
        if (_guard != null && EventHooks.InterceptsDeath == _guard) EventHooks.InterceptsDeath = null;
        _guard = null;
    }

    private Func<HeroController, bool, HeroController.DeathTypes, System.Collections.IEnumerator?>? _guard;

    private static System.Collections.IEnumerator Nothing() {
        yield break;
    }

    #endregion
}
