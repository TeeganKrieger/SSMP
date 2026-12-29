// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-12-27: the toll of a bell shrine is passed on to everybody
// 2026-12-29: /give and /worlddata on a player's own values, carried out by that player's game
// 2026-08-01: Scene host epochs and returning host, healing from non-hosts ignored
// 2026-11-15 to 2026-11-19: Save data sync enabled with value validation; player lookup helper
// 2026-12-18 to 2026-12-19: Difficulty, /tp, /worlddata, net stats, host handover fixes, duplicate name handling
// 2026-12-19: World state sync: any player's progress counts, join snapshot, personal values refused, boss flags
// 2026-12-20 to 2026-12-21: Version check, bench resets, rewards, arenas, death modes, fight join, room relay
// 2026-12-22 to 2026-12-23: Netsim, late-joiner map icons, history, host's rolls, late-packet fixes
// 2026-12-24: Worlds, characters, downed state, late boss wins, shared quests, settings menu, clearer messages
// 2026-12-24 to 2026-12-25: Web page data, taking a joiner's newer world copy, wish story steps
// 2026-12-25: Spectators of the whole world are sent what happens in the room they watch
// 2026-12-25: Gamemodes: locked settings, the dead of a Steel Soul run, no more old Steel Soul wipe
// 2026-12-25: Manhunt: teams, who is told where players are, closed boss rooms, hunters change nothing of the world
// 2026-12-25: Manhunt: hunters in fights, boss rooms and enemy targeting; who counts for health scaling
// 2026-12-27: Rescued fleas in the history
// 2026-12-27: Chat news
// 2026-12-27: Manhunt: the run is told the room a hunter looks at
// 2026-12-27: /door and /flags for admins
// 2026-12-27: A connected player can ask for another name, which the server checks and tells everybody
// 2026-12-27: Manhunt: a boss kill reaches the goal, a waiting hunter is in no boss area
// 2026-12-29: A rung bell shrine goes into the history
// 2026-12-29: A disconnect is told to the downed outside boss fights
// 2026-12-29: The texts that players read come from texts.json

using System;
using Newtonsoft.Json;
using System.IO;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net;
using SSMP.Game.Server.Arena;
using SSMP.Game.Server.BossDeath;
using SSMP.Game.Server.BossJoin;
using SSMP.Animation;
using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Api.Eventing.ServerEvents;
using SSMP.Api.Server;
using SSMP.Eventing;
using SSMP.Eventing.ServerEvents;
using SSMP.Game.Client.Entity.Component;
using SSMP.Game.Command.Server;
using SSMP.Game.Server.Difficulty;
using SSMP.Game.Server.Run;
using SSMP.Game.Server.Quest;
using SSMP.Game.Server.Reward;
using SSMP.Game.Server.Teleport;
using SSMP.Game.Server.Auth;
using SSMP.Game.Settings;
using SSMP.Logging;
using SSMP.Math;
using SSMP.Networking;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Server;
using SSMP.Networking.Transport.Common;
using SSMP.Game.History;
using SSMP.Game.Server.History;
using SSMP.Game.Server.Save;
using SSMP.Game.Server.World;
using SSMP.Game.World;
using SSMP.Game.Client.Save;
using SSMP.Util;

// ReSharper disable InconsistentlySynchronizedField

namespace SSMP.Game.Server;

/// <summary>
/// Class that manages the server state (similar to ClientManager). For example the current scene of
/// each player, to prevent sending redundant traffic.
/// </summary>
internal abstract partial class ServerManager : IServerManager {
    #region Internal server manager variables and properties

    /// <summary>
    /// The name of the authorized file.
    /// </summary>
    private const string AuthorizedFileName = "authorized.json";

    /// <summary>
    /// The maximum length of a username, for validation purposes in multiple places.
    /// </summary>
    public const int MaxUsernameLength = 20;

    /// <summary>
    /// The net server instance.
    /// </summary>
    protected readonly NetServer NetServer;

    /// <summary>
    /// The packet manager instance for register and deregistering packet handlers.
    /// </summary>
    private readonly PacketManager _packetManager;

    /// <summary>
    /// Dictionary mapping player IDs to their server player data instances.
    /// </summary>
    private readonly ConcurrentDictionary<ushort, ServerPlayerData> _playerData;

    /// <summary>
    /// Hornet's face for the web page, from the game of a player.
    /// </summary>
    internal PictureCollector Picture { get; }

    /// <summary>
    /// Dictionary mapping entity keys to their server entity data instances.
    /// </summary>
    private readonly ConcurrentDictionary<ServerEntityKey, ServerEntityData> _entityData;

    /// <summary>
    /// Periodic logger of the server-side <c>net_stats</c> test event.
    /// </summary>
    private readonly ServerNetStatsReporter _netStatsReporter;

    /// <summary>
    /// Dictionary mapping scene names to their current scene host epochs.
    /// </summary>
    private readonly ConcurrentDictionary<string, uint> _sceneHostEpochs;

    /// <summary>
    /// The white-list for managing player logins.
    /// </summary>
    private readonly WhiteList _whiteList;

    /// <summary>
    /// Authorized list for managing player permission.
    /// </summary>
    private readonly AuthKeyList _authorizedList;

    /// <summary>
    /// The list of banned users.
    /// </summary>
    private readonly BanList _banList;

    /// <summary>
    /// The server settings.
    /// </summary>
    public readonly ServerSettings InternalServerSettings;

    /// <summary>
    /// The settings that are kept on disk as the server's own, if they are another object than the running ones. A world
    /// sets the running ones while it is open; these only follow them while there is none.
    /// </summary>
    protected ServerSettings? DefaultSettings { get; set; }

    /// <summary>
    /// Lock to synchronize Start/Stop operations, ensuring cleanup completes before restart.
    /// </summary>
    private readonly object _serverStateLock = new();

    /// <summary>
    /// The server command manager instance.
    /// </summary>
    protected readonly ServerCommandManager CommandManager;

    /// <summary>
    /// The addon manager instance.
    /// </summary>
    protected readonly ServerAddonManager AddonManager;

    /// <summary>
    /// Whether full synchronisation is enabled for the server.
    /// </summary>
    protected bool FullSynchronisation;

    /// <summary>
    /// The save data for the server. The instance will be created in the constructor and is passed around to other
    /// objects. Therefore, it should not change instances.
    /// </summary>
    protected readonly ServerSaveData ServerSaveData;

    /// <summary>
    /// The world this server plays and its characters; does nothing until a world is opened.
    /// </summary>
    public ServerWorldManager Worlds { get; }

    #endregion

    #region Internal server manager commands

    /// <summary>
    /// The help command.
    /// </summary>
    private readonly IServerCommand _helpCommand;

    /// <summary>
    /// The list command.
    /// </summary>
    private readonly IServerCommand _listCommand;

    /// <summary>
    /// The whitelist command.
    /// </summary>
    private readonly IServerCommand _whiteListCommand;

    /// <summary>
    /// The authorize command.
    /// </summary>
    private readonly IServerCommand _authorizeCommand;

    /// <summary>
    /// The announce command.
    /// </summary>
    private readonly IServerCommand _announceCommand;

    /// <summary>
    /// The ban command.
    /// </summary>
    private readonly IServerCommand _banCommand;

    /// <summary>
    /// The kick command.
    /// </summary>
    private readonly IServerCommand _kickCommand;

    /// <summary>
    /// The team command.
    /// </summary>
    private readonly IServerCommand _teamCommand;

    /// <summary>
    /// The skin command.
    /// </summary>
    private readonly IServerCommand _skinCommand;

    /// <summary>
    /// The difficulty (assist) profile command.
    /// </summary>
    private readonly IServerCommand _difficultyCommand;

    /// <summary>
    /// The server-side manager of per-player difficulty profiles.
    /// </summary>
    private readonly ServerDifficultyManager _difficultyManager;

    /// <summary>
    /// The teleport command.
    /// </summary>
    private readonly IServerCommand _teleportCommand;

    /// <summary>
    /// The world data command (test tool for server world state).
    /// </summary>
    private readonly IServerCommand _worldDataCommand;

    /// <summary>
    /// The command that gives a player something for their character.
    /// </summary>
    private readonly IServerCommand _giveCommand;

    /// <summary>
    /// The command for simulating a bad connection.
    /// </summary>
    private readonly IServerCommand _netSimCommand;

    private readonly IServerCommand _doorCommand, _flagsCommand;

    /// <summary>
    /// The server-side manager for teleporting players.
    /// </summary>
    private readonly ServerTeleportManager _teleportManager;

    /// <summary>
    /// Stores and relays shared boss rewards.
    /// </summary>
    private readonly ServerBossRewardManager _bossRewardManager;

    /// <summary>
    /// The shared quests of the world.
    /// </summary>
    private readonly ServerQuestManager _questManager;

    /// <summary>
    /// The shared part of the History page.
    /// </summary>
    protected readonly ServerHistory History;

    /// <summary>The news of the chat.</summary>
    private readonly ServerNews _chatNews;

    /// <summary>Passes on the toll of a bell shrine.</summary>
    private readonly ServerBells _bells;

    /// <summary>
    /// Arena states and membership per scene.
    /// </summary>
    internal ServerArenaManager ArenaManager { get; }

    /// <summary>
    /// Relay of room devices and moving objects.
    /// </summary>
    private readonly Room.ServerRoomRelay _roomRelay;

    /// <summary>
    /// The boss fight death modes.
    /// </summary>
    private readonly ServerBossDeathManager _bossDeathManager;

    /// <summary>
    /// Which boss fights run.
    /// </summary>
    private readonly ServerFightTracker _fightTracker;

    /// <summary>
    /// Joining a running boss fight.
    /// </summary>
    private readonly ServerBossJoinManager _bossJoinManager;

    #endregion

    #region IServerManager properties

    /// <inheritdoc />
    public IReadOnlyCollection<IServerPlayer> Players => new List<IServerPlayer>(_playerData.Values);

    /// <inheritdoc />
    public IServerSettings ServerSettings => InternalServerSettings;

    /// <inheritdoc />
    public event Action<IServerPlayer>? PlayerConnectEvent;

    /// <inheritdoc />
    public event Action<IServerPlayer>? PlayerDisconnectEvent;

    /// <inheritdoc />
    public event Action<IServerPlayer>? PlayerEnterSceneEvent;

    /// <inheritdoc />
    public event Action<IServerPlayer>? PlayerLeaveSceneEvent;

    /// <inheritdoc />
    public event Action<IServerPlayer, Team>? PlayerTeamChangedEvent;

    /// <inheritdoc />
    public event Action<IPlayerChatEvent>? PlayerChatEvent;

    /// <inheritdoc />
    public event Action? ServerShutdownEvent;

    #endregion

    /// <summary>
    /// Constructs the server manager.
    /// </summary>
    /// <param name="netServer">The net server instance.</param>
    /// <param name="packetManager">The packet manager instance.</param>
    /// <param name="serverSettings">The server settings.</param>
    protected ServerManager(
        NetServer netServer,
        PacketManager packetManager,
        ServerSettings serverSettings
    ) {
        NetServer = netServer;
        _packetManager = packetManager;
        InternalServerSettings = serverSettings;
        _playerData = new ConcurrentDictionary<ushort, ServerPlayerData>();
        Picture = new PictureCollector((id, offset) =>
            NetServer.GetUpdateManagerForClient(id)?.SetPictureRequest(offset)
        );
        _entityData = new ConcurrentDictionary<ServerEntityKey, ServerEntityData>();
        _netStatsReporter = new ServerNetStatsReporter(
            () => _playerData.Values,
            id => NetServer.GetUpdateManagerForClient(id),
            scene => _entityData.Keys.Count(key => key.Scene == scene)
        );
        _sceneHostEpochs = new ConcurrentDictionary<string, uint>();

        CommandManager = new ServerCommandManager();
        var eventAggregator = new EventAggregator();

        var serverApi = new ServerApi(this, CommandManager, NetServer, eventAggregator);
        AddonManager = new ServerAddonManager(serverApi);

        ServerSaveData = new ServerSaveData();
        Worlds = CreateWorldManager();

        // Load the lists
        _whiteList = WhiteList.LoadFromFile();
        _authorizedList = AuthKeyList.LoadFromFile(AuthorizedFileName);
        _authorizedList.Changed += OnAuthorizationChanged;
        _banList = BanList.LoadFromFile();

        _listCommand = new ListCommand(this);
        _whiteListCommand = new WhiteListCommand(_whiteList, this);
        _authorizeCommand = new AuthorizeCommand(_authorizedList, this);
        _announceCommand = new AnnounceCommand(_playerData, NetServer);
        _banCommand = new BanCommand(_banList, this);
        _kickCommand = new KickCommand(this);
        _teamCommand = new TeamCommand(this);
        _skinCommand = new SkinCommand(this);
        _helpCommand = new HelpCommand(this);

        _difficultyManager = new ServerDifficultyManager(this);
        _difficultyCommand = new DifficultyCommand(this, _difficultyManager);

        _teleportManager = new ServerTeleportManager(this, NetServer, InternalServerSettings);
        _questManager = new ServerQuestManager(
            this, NetServer, InternalServerSettings, ServerSaveData, id => Worlds?.CharacterOf(id)
        );
        _bossRewardManager = new ServerBossRewardManager(this, NetServer, InternalServerSettings, ServerSaveData);
        History = new ServerHistory(NetServer, () => _playerData.Values);
        _bossRewardManager.DefeatAnnounced += History.OnBossDefeated;
        _chatNews = new ServerNews(
            () => _playerData.Values, (id, data) => NetServer.GetUpdateManagerForClient(id)?.AddNews(data)
        ) {
            // Told once per world, in a match once per match
            Claim = key => History.Claim(Worlds.InMatch ? $"match{Worlds.HuntMatch}:{key}" : key),
            IsShared = IsSharedReward,
            IsWanted = kind => NewsTables.IsWanted(kind, InternalServerSettings)
        };
        History.Noted += _chatNews.OnNoted;
        _questManager.Completed += (quest, by, names) => {
            if (!Game.World.ActThreeSetup.EndsWish(quest, IsActThree())) _chatNews.OnWish(quest, by, names);
        };
        PlayerEnterSceneEvent += player => _chatNews.OnEnterScene(player.Id);
        PlayerDisconnectEvent += player => _chatNews.OnLeave(player.Id);
        PlayerConnectEvent += player => History.OnJoin((ServerPlayerData) player);
        PlayerDisconnectEvent += player => History.OnLeave((ServerPlayerData) player);
        PlayerEnterSceneEvent += player => History.OnEnterScene(player.Id);
        ArenaManager = new ServerArenaManager(
            this, NetServer, id => _playerData.TryGetValue(id, out var p) ? p : null, () => _playerData.Values
        );
        _roomRelay = new Room.ServerRoomRelay(
            NetServer, id => _playerData.TryGetValue(id, out var p) ? p : null, () => _playerData.Values
        );
        // The dead of a Steel Soul run are no fighters
        _fightTracker = new ServerFightTracker(ArenaManager, LivingPlayers, _teleportManager.IsInBossFight) {
            Outsider = IsHunter
        };
        ArenaManager.Hunt.IsHunter = IsHunter;
        ArenaManager.Hunt.FollowDelay = () => Worlds.Rules?.HuntFollowDelay ?? 5;
        ArenaManager.Hunt.Changed += Worlds.OnHuntArenas;
        ArenaManager.Hunt.PresenceChanged += Worlds.OnHuntPresence;
        ArenaManager.Hunt.IsAbsent = id => Worlds.HuntTeamOf(id) == HuntTeam.Hunter && Worlds.IsDead(id);
        Worlds.Arenas = ArenaManager.Hunt;
        // Before the death modes, which ask the tracker
        _teleportManager.BossStatusChanged += _fightTracker.OnBossStatus;
        ServerShutdownEvent += _fightTracker.Reset;
        _fightTracker.BossWon += _bossRewardManager.AnnounceWin;
        _bossDeathManager = new ServerBossDeathManager(
            NetServer, InternalServerSettings, _fightTracker, () => _playerData.Values, ResetSceneEntities,
            Worlds.IsDead
        );
        _bossDeathManager.FightOver += Worlds.OnFightOver;
        _bossDeathManager.WentDown += id =>
            Worlds.OnPlayerDown(id, _playerData.TryGetValue(id, out var p) ? p.CurrentScene : "");
        _bossDeathManager.GotUp += Worlds.OnPlayerUp;
        _fightTracker.FirstBlowDeath += _bossDeathManager.OnFirstBlowDeath;
        _bossDeathManager.WentDown += OnPlayerDown;
        _bossDeathManager.GotUp += OnPlayerGotUp;
        _lateWins = new ServerLateWins(FightingPlayers, IsDefeatStored, StoreLateWin);
        _bossDeathManager.WentDown += id => _lateWins.SetDown(id, true);
        _bossDeathManager.GotUp += id => _lateWins.SetDown(id, false);
        _bossDeathManager.Decided += OnBossDecided;
        PlayerDisconnectEvent += player => _bossDeathManager.OnPlayerGone(player.Id);
        PlayerDisconnectEvent += player => _lateWins.SetDown(player.Id, false);
        ServerShutdownEvent += _lateWins.Reset;
        _bossJoinManager = new ServerBossJoinManager(
            NetServer, InternalServerSettings, _fightTracker, FightingPlayers,
            _bossDeathManager.IsLockedOut, _bossDeathManager.IsOut
        ) { IsCarrying = Worlds.IsCarrying };
        _bells = new ServerBells(
            () => _playerData.Values, (id, data) => NetServer.GetUpdateManagerForClient(id)?.AddNews(data)
        ) {
            Claim = key => History.Claim(Worlds.InMatch ? $"match{Worlds.HuntMatch}:{key}" : key),
            IsOutsider = IsHuntOutsider,
            IsRung = IsStoredTrue,
            // Far off it gives a runner's progress away: to hunters only as far as the match tells of that
            MayHear = (player, scene) => player.CurrentScene == scene || Worlds.MatchRules is not { } rules ||
                                         rules.HuntNoticeProgress || Worlds.HuntTeamOf(player.Id) != HuntTeam.Hunter
        };
        _chatNews.Rung = _bells.OnRing;
        _teleportManager.BossStatusChanged += _bossDeathManager.OnBossStatus;
        _teleportManager.IsLockedOut = _bossDeathManager.IsLockedOut;
        ServerShutdownEvent += _bossDeathManager.Reset;
        _bossJoinManager.IsOff = () => Worlds.InMatch;
        History.IsQuiet = () => Worlds.InMatch;
        _chatNews.IsOutsider = IsHuntOutsider;
        History.IsOutsider = IsHuntOutsider;
        // No notice of a match tells of a bell shrine: its line reaches hunters only where they are told of progress
        _chatNews.HasNotice = (id, kind, subject) =>
            IsHuntOutsider(id) && Worlds.MatchRules is { } rules &&
            (kind == NewsKind.World && NewsTables.BellPlaces.ContainsKey(subject)
                ? !rules.HuntNoticeProgress
                : HuntNotices.Cover(rules, kind, subject));
        _chatNews.Match = () => Worlds.InMatch ? Worlds.HuntMatch : 0;
        _questManager.IsOutsider = IsHuntOutsider;
        _bossRewardManager.IsOutsider = IsHuntOutsider;
        _teleportCommand = new TeleportCommand(this, _teleportManager);
        _worldDataCommand = new WorldDataCommand(this);
        _giveCommand = new GiveCommand(this);
        _netSimCommand = new NetSimCommand();
        var roomAdmin = new RoomAdminLink(
            RoomOfAdmin,
            (id, effect) => NetServer.GetUpdateManagerForClient(id)?.AddSceneEffect(effect),
            (id, line) => NetServer.GetUpdateManagerForClient(id)?.AddChatMessage(line)
        );
        _doorCommand = new DoorCommand(roomAdmin);
        _flagsCommand = new FlagsCommand(roomAdmin);
        NetworkSimulator.Changed += message => {
            foreach (var playerData in _playerData.Values) {
                NetServer.GetUpdateManagerForClient(playerData.Id)?.AddChatMessage(message);
            }
        };
    }

    /// <summary>The room of a player for /door and /flags, null while they are in none.</summary>
    private (string Name, string Scene, IReadOnlyList<ushort> Players)? RoomOfAdmin(ushort id) {
        if (!FullSynchronisation || !_playerData.TryGetValue(id, out var player) ||
            string.IsNullOrEmpty(player.CurrentScene)) return null;

        return (
            player.Username, player.CurrentScene,
            _playerData.Values.Where(p => p.CurrentScene == player.CurrentScene).Select(p => p.Id).ToList()
        );
    }

    /// <summary>
    /// Gets the next scene host epoch for the given scene name, incrementing it if it already exists.
    /// </summary>
    /// <param name="sceneName">The name of the scene.</param>
    /// <returns>The next scene host epoch.</returns>
    private uint GetNextSceneHostEpoch(string sceneName) {
        return _sceneHostEpochs.AddOrUpdate(sceneName, 1, (_, current) => current + 1);
    }

    /// <summary>
    /// Forget the stored entity state of a scene that is reset while players are in it.
    /// </summary>
    private void ResetSceneEntities(string scene) {
        foreach (var key in _entityData.Keys) {
            if (key.Scene == scene) {
                _entityData.TryRemove(key, out _);
            }
        }
    }

    /// <summary>
    /// Transfer the scene host role in the given scene to one of the given remaining players. The player with the
    /// lowest ID is chosen so the choice is deterministic when several players remain. The new host receives a
    /// promote transfer and every other given player receives a demote transfer. The previous host is not sent
    /// anything here.
    /// </summary>
    /// <param name="sceneName">The name of the scene.</param>
    /// <param name="scenePlayers">The players remaining in the scene that are candidates for the host role.</param>
    /// <param name="previousHostId">The ID of the previous scene host.</param>
    /// <param name="reason">The reason for the transfer, used for logging.</param>
    /// <param name="epoch">The new scene host epoch.</param>
    /// <returns>The ID of the new scene host, null if everybody there is dead.</returns>
    private ushort? TransferSceneHost(
        string sceneName,
        List<KeyValuePair<ushort, ServerPlayerData>> scenePlayers,
        ushort previousHostId,
        string reason,
        out uint epoch
    ) {
        var living = scenePlayers.Where(pair => !Worlds.IsDead(pair.Key)).ToList();
        if (living.Count == 0) {
            // Without a host until somebody who lives comes in
            epoch = 0;
            foreach (var pair in scenePlayers) pair.Value.IsSceneHost = false;
            return null;
        }

        epoch = GetNextSceneHostEpoch(sceneName);
        // A player who is dead in a boss fight only if nobody else is there
        // In a match the runners come first: what a hunter does to a boss is not to count
        var newHostPair = living.OrderBy(pair => _bossDeathManager.IsOut(pair.Key))
                                .ThenBy(pair => Worlds.HuntTeamOf(pair.Key) == HuntTeam.Hunter)
                                .ThenBy(pair => pair.Key).First();

        foreach (var pair in scenePlayers) {
            var isNewHost = pair.Key == newHostPair.Key;
            pair.Value.IsSceneHost = isNewHost;

            NetServer.GetUpdateManagerForClient(pair.Key)?.SetSceneHostTransfer(sceneName, epoch, demote: !isNewHost);
        }

        LogServerSceneHostTransfer(sceneName, newHostPair.Key, newHostPair.Value.Username, previousHostId, epoch, reason);

        return newHostPair.Key;
    }

    /// <summary>
    /// Log the server-side test event <c>scene_host_transfer</c>.
    /// </summary>
    /// <param name="sceneName">The name of the scene.</param>
    /// <param name="newHostId">The ID of the new scene host.</param>
    /// <param name="newHostName">The username of the new scene host.</param>
    /// <param name="previousHostId">The ID of the previous scene host, or null if there was none.</param>
    /// <param name="epoch">The scene host epoch after the transfer.</param>
    /// <param name="reason">The reason for the transfer.</param>
    private void LogServerSceneHostTransfer(
        string sceneName,
        ushort newHostId,
        string newHostName,
        ushort? previousHostId,
        uint epoch,
        string reason
    ) {
        TestEventLog.Log(
            "scene_host_transfer",
            ("side", "server"),
            ("scene", sceneName),
            ("newHostId", newHostId),
            ("newHostName", newHostName),
            ("previousHostId", previousHostId),
            ("epoch", epoch),
            ("reason", reason),
            ("scenePlayers", _playerData.Values.Count(p => p.CurrentScene == sceneName))
        );
    }

    #region Internal server manager methods

    /// <summary>
    /// Try to get the data of the player with the given ID, logging a warning if the player is not in the mapping.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="context">Description of the received data, used in the warning message.</param>
    /// <param name="playerData">The player data if found, otherwise null.</param>
    /// <returns>True if the player was found, false otherwise.</returns>
    private bool TryGetPlayerData(ushort id, string context, [NotNullWhen(true)] out ServerPlayerData? playerData) {
        if (_playerData.TryGetValue(id, out playerData)) {
            return true;
        }

        Logger.Warn($"Received {context}, but player with ID {id} is not in mapping");
        return false;
    }

    /// <summary>
    /// Initializes the server manager.
    /// </summary>
    public virtual void Initialize() {
        // Register a timeout handler
        NetServer.ClientTimeoutEvent += OnClientTimeout;

        // Register server shutdown handler
        NetServer.ShutdownEvent += OnServerShutdown;

        // Register a handler for when a client wants to connect
        NetServer.ConnectionRequestEvent += OnConnectionRequest;
    }

    /// <summary>
    /// Register the default server commands.
    /// </summary>
    protected virtual void RegisterCommands() {
        CommandManager.RegisterCommand(_listCommand);
        CommandManager.RegisterCommand(_whiteListCommand);
        CommandManager.RegisterCommand(_authorizeCommand);
        CommandManager.RegisterCommand(_announceCommand);
        CommandManager.RegisterCommand(_banCommand);
        CommandManager.RegisterCommand(_kickCommand);
        CommandManager.RegisterCommand(_teamCommand);
        CommandManager.RegisterCommand(_skinCommand);
        CommandManager.RegisterCommand(_helpCommand);
        CommandManager.RegisterCommand(_difficultyCommand);
        CommandManager.RegisterCommand(_teleportCommand);
        CommandManager.RegisterCommand(_worldDataCommand);
        CommandManager.RegisterCommand(_giveCommand);
        CommandManager.RegisterCommand(_netSimCommand);
        CommandManager.RegisterCommand(_doorCommand);
        CommandManager.RegisterCommand(_flagsCommand);
    }

    /// <summary>
    /// Deregister the default server commands.
    /// </summary>
    protected virtual void DeregisterCommands() {
        CommandManager.DeregisterCommand(_listCommand);
        CommandManager.DeregisterCommand(_whiteListCommand);
        CommandManager.DeregisterCommand(_authorizeCommand);
        CommandManager.DeregisterCommand(_announceCommand);
        CommandManager.DeregisterCommand(_banCommand);
        CommandManager.DeregisterCommand(_kickCommand);
        CommandManager.DeregisterCommand(_teamCommand);
        CommandManager.DeregisterCommand(_skinCommand);
        CommandManager.DeregisterCommand(_helpCommand);
        CommandManager.DeregisterCommand(_difficultyCommand);
        CommandManager.DeregisterCommand(_teleportCommand);
        CommandManager.DeregisterCommand(_worldDataCommand);
        CommandManager.DeregisterCommand(_giveCommand);
        CommandManager.DeregisterCommand(_netSimCommand);
        CommandManager.DeregisterCommand(_doorCommand);
        CommandManager.DeregisterCommand(_flagsCommand);
    }

    /// <summary>
    /// Register the packet handlers for handling incoming packet data.
    /// </summary>
    private void RegisterPacketHandlers() {
        Logger.Debug("Registering packet handlers");

        _packetManager.RegisterServerUpdatePacketHandler<ServerPlayerEnterScene>(
            ServerUpdatePacketId.PlayerEnterScene,
            OnClientEnterScene
        );
        _packetManager.RegisterServerUpdatePacketHandler<ServerPlayerLeaveScene>(
            ServerUpdatePacketId.PlayerLeaveScene,
            OnClientLeaveScene
        );
        _packetManager.RegisterServerUpdatePacketHandler<SpectateData>(ServerUpdatePacketId.Spectate, OnSpectate);
        _packetManager.RegisterServerUpdatePacketHandler<SpectateHudData>(
            ServerUpdatePacketId.SpectateHud, OnSpectateHud
        );
        _packetManager.RegisterServerUpdatePacketHandler<PlayerUpdate>(
            ServerUpdatePacketId.PlayerUpdate,
            OnPlayerUpdate
        );
        _packetManager.RegisterServerUpdatePacketHandler<PlayerMapUpdate>(
            ServerUpdatePacketId.PlayerMapUpdate,
            OnPlayerMapUpdate
        );
        _packetManager.RegisterServerUpdatePacketHandler<PicturePart>(
            ServerUpdatePacketId.PicturePart,
            OnPicturePart
        );
        _packetManager.RegisterServerUpdatePacketHandler<WhereaboutsUpdate>(
            ServerUpdatePacketId.Whereabouts,
            OnWhereabouts
        );
        _packetManager.RegisterServerUpdatePacketHandler(
            ServerUpdatePacketId.PlayerDisconnect,
            OnPlayerDisconnect
        );
        _packetManager.RegisterServerUpdatePacketHandler(
            ServerUpdatePacketId.PlayerDeath,
            OnPlayerDeath
        );
        _packetManager.RegisterServerUpdatePacketHandler<ChatMessage>(
            ServerUpdatePacketId.ChatMessage,
            OnChatMessage
        );
        _packetManager.RegisterServerUpdatePacketHandler<ServerSettingsUpdate>(
            ServerUpdatePacketId.ServerSettings,
            OnServerSettingsUpdate
        );
        _packetManager.RegisterServerUpdatePacketHandler<SettingChangeData>(
            ServerUpdatePacketId.SettingChange,
            OnSettingChange
        );
        _packetManager.RegisterServerUpdatePacketHandler<ServerPlayerSettingUpdate>(
            ServerUpdatePacketId.PlayerSetting,
            OnPlayerSettingUpdate
        );
        _teleportManager.RegisterPacketHandlers(_packetManager);
        _bossRewardManager.RegisterPacketHandlers(_packetManager);
        _questManager.RegisterPacketHandlers(_packetManager);
        ArenaManager.RegisterPacketHandlers(_packetManager);
        _roomRelay.RegisterPacketHandlers(_packetManager);
        _bossDeathManager.RegisterPacketHandlers(_packetManager);
        _bossJoinManager.RegisterPacketHandlers(_packetManager);
        _difficultyManager.RegisterPacketHandlers(_packetManager);
        _packetManager.RegisterServerUpdatePacketHandler<NewsData>(ServerUpdatePacketId.News, _chatNews.OnReport);
        _packetManager.RegisterServerUpdatePacketHandler<RunData>(ServerUpdatePacketId.Run, OnRunData);
        _packetManager.RegisterServerUpdatePacketHandler<RunData>(ServerUpdatePacketId.Hunt, OnHuntData);

        if (FullSynchronisation) {
            _packetManager.RegisterServerUpdatePacketHandler<SceneEffectData>(
                ServerUpdatePacketId.SceneEffect,
                OnSceneEffect
            );
            _packetManager.RegisterServerUpdatePacketHandler<EntitySpawn>(
                ServerUpdatePacketId.EntitySpawn,
                OnEntitySpawn
            );
            _packetManager.RegisterServerUpdatePacketHandler<EntityUpdate>(
                ServerUpdatePacketId.EntityUpdate,
                OnEntityUpdate
            );
            _packetManager.RegisterServerUpdatePacketHandler<ReliableEntityUpdate>(
                ServerUpdatePacketId.ReliableEntityUpdate,
                OnReliableEntityUpdate
            );
            _packetManager.RegisterServerUpdatePacketHandler<SaveUpdate>(
                ServerUpdatePacketId.SaveUpdate,
                OnSaveUpdate
            );
            _packetManager.RegisterServerUpdatePacketHandler<SemiResetData>(
                ServerUpdatePacketId.SemiReset,
                OnSemiReset
            );
        }
    }

    /// <summary>
    /// Deregister the packet handlers for handling incoming packet data.
    /// </summary>
    private void DeregisterPacketHandlers() {
        Logger.Debug("Deregistering packet handlers");

        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.PlayerEnterScene);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.PlayerLeaveScene);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.PlayerUpdate);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.PlayerMapUpdate);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.Whereabouts);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.PicturePart);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.PlayerDisconnect);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.PlayerDeath);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.ChatMessage);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.ServerSettings);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.SettingChange);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.PlayerSetting);
        _teleportManager.DeregisterPacketHandlers(_packetManager);
        _bossRewardManager.DeregisterPacketHandlers(_packetManager);
        _questManager.DeregisterPacketHandlers(_packetManager);
        ArenaManager.DeregisterPacketHandlers(_packetManager);
        _roomRelay.DeregisterPacketHandlers(_packetManager);
        _bossDeathManager.DeregisterPacketHandlers(_packetManager);
        _bossJoinManager.DeregisterPacketHandlers(_packetManager);
        _difficultyManager.DeregisterPacketHandlers(_packetManager);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.Run);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.News);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.Spectate);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.SpectateHud);
        _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.Hunt);

        if (FullSynchronisation) {
            _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.SceneEffect);
            _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.EntitySpawn);
            _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.EntityUpdate);
            _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.ReliableEntityUpdate);
            _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.SaveUpdate);
            _packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.SemiReset);
        }
    }

    /// <summary>
    /// Starts a server with the given port.
    /// </summary>
    /// <param name="port">The port the server should run on.</param>
    /// <param name="fullSynchronisation">Whether full synchronisation should be enabled.</param>
    /// <param name="transportServer">The transport server to use.</param>
    public virtual void Start(int port, bool fullSynchronisation, IEncryptedTransportServer transportServer) {
        lock (_serverStateLock) {
            // Stop existing server (including deregistering commands)
            if (NetServer.IsStarted) {
                Logger.Info("Server was running, shutting it down before starting");
                StopInternal();
            }

            FullSynchronisation = fullSynchronisation;

            SaveDataMapping.Instance.LogClassTable("server");

            History.Open(GetHistoryPath());
            _chatNews.Reset();
            _bells.Reset();
            RegisterCommands();
            RegisterPacketHandlers();

            // Start server again with given port
            try {
                NetServer.Start(port, transportServer);
            } catch {
                // E.g. the port is taken: leave nothing of the half started server behind
                try {
                    NetServer.Stop();
                } catch (Exception e) {
                    Logger.Warn($"Could not clean up after the failed server start: {e.Message}");
                }

                DeregisterCommands();
                DeregisterPacketHandlers();
                throw;
            }

            _netStatsReporter.Start();
        }
    }

    /// <summary>
    /// The file that keeps the shared history over a restart, null to keep it in memory only.
    /// </summary>
    protected virtual string? GetHistoryPath() => null;

    /// <summary>
    /// Stops the currently running server.
    /// </summary>
    public void Stop() {
        lock (_serverStateLock) {
            StopInternal();
        }
    }

    /// <summary>
    /// Internal stop logic without locking (called from Start and Stop).
    /// </summary>
    private void StopInternal() {
        if (!NetServer.IsStarted) return;

        // Before the world is saved for the last time: a win whose flag the game has not written yet
        _lateWins.StoreAll();

        // While the players are still there: save and send them the last copy of the world
        Worlds.OnStopping(_playerData.Values.ToDictionary(p => p.Id, LeavingState));
        Worlds.EndSession();

        _hostPresence = null;
        _rollOwner.Clear();
        _netStatsReporter.Stop();
        History.Close();

        // Before shutting down, send TCP packets to all clients indicating
        // that the server is shutting down
        NetServer.SetDataForAllClients(updateManager => { updateManager.SetDisconnect(DisconnectReason.Shutdown); });

        NetServer.Stop();

        DeregisterCommands();
        DeregisterPacketHandlers();

        Worlds.Close();

        _playerData.Clear();
        _entityData.Clear();
        _bossRewardManager.Reset();
        _questManager.Reset();
    }

    /// <summary>
    /// Authorizes a given authentication key.
    /// </summary>
    /// <param name="authKey">The authentication key to authorize.</param>
    public void AuthorizeKey(string authKey) {
        _authorizedList.Add(authKey);
    }

    /// <summary>
    /// Called when the server settings are updated, and need to be broadcast.
    /// </summary>
    public virtual void OnUpdateServerSettings() {
        // Every way of changing them ends here: the world keeps its locked ones and stores the rest
        Worlds.StoreSettings();
        // Without a world they are the server's own, which the next new world starts with
        if (!Worlds.IsOpen) DefaultSettings?.SetAllProperties(InternalServerSettings);
        _bossDeathManager.OnSettingsChanged();
        _questManager.OnSettingsChanged();

        if (!NetServer.IsStarted) {
            return;
        }

        NetServer.SetDataForAllClients(updateManager => { updateManager.UpdateServerSettings(InternalServerSettings); }
        );
    }

    /// <summary>
    /// Callback method for when a player enters a scene.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="playerEnterScene">The ServerPlayerEnterScene packet data.</param>
    private void OnClientEnterScene(ushort id, ServerPlayerEnterScene playerEnterScene) {
        if (!_playerData.TryGetValue(id, out var playerData)) {
            Logger.Warn($"Received EnterScene data from {id}, but player is not in mapping");
            return;
        }

        var newSceneName = playerEnterScene.NewSceneName;

        Logger.Info($"Received EnterScene data from ({id}, {playerData.Username}), new scene: {newSceneName}");

        // A late one from before the watching
        if (playerData.IsSpectating) return;

        // The leave of the last room can arrive after this: that room needs its new scene host now
        var previousScene = playerData.CurrentScene;
        if (FullSynchronisation && previousScene != newSceneName) {
            if (playerData.IsSceneHost && previousScene.Length > 0) {
                var others = GetOtherScenePlayers(id, previousScene);
                if (others.Count > 0) {
                    TransferSceneHost(previousScene, others, id, "leave_scene", out _);
                }
            }

            playerData.IsSceneHost = false;
        }

        // Store it in their PlayerData object
        playerData.CurrentScene = newSceneName;
        playerData.EnterRoom(newSceneName);
        playerData.SceneVisit++;
        playerData.Position = playerEnterScene.Position;
        playerData.Scale = playerEnterScene.Scale;
        playerData.AnimationId = playerEnterScene.AnimationClipId;

        OnClientEnterScene(playerData);
        TellSpectators(id);
        Worlds.OnPlayerMoved(id);

        try {
            PlayerEnterSceneEvent?.Invoke(playerData);
        } catch (Exception e) {
            Logger.Error($"Exception thrown while invoking PlayerEnterScene event:\n{e}");
        }
    }

    /// <summary>
    /// Method that handles a player entering a scene.
    /// </summary>
    /// <param name="playerData">The ServerPlayerData corresponding to the player.</param>
    private void OnClientEnterScene(ServerPlayerData playerData) {
        _roomRelay.OnEnterScene(playerData.Id, playerData.CurrentScene);

        var enterSceneList = new List<ClientPlayerEnterScene>();
        var alreadyPlayersInScene = false;
        var hostAlreadyInScene = false;

        foreach (var (key, otherPlayerData) in _playerData) {
            // Skip source player
            if (key == playerData.Id) {
                continue;
            }

            // Send the packet to all clients on the new scene
            // to indicate that this client has entered their scene
            if (otherPlayerData.CurrentScene.Equals(playerData.CurrentScene)) {
                Logger.Debug($"Sending EnterScene data to {key}");

                NetServer.GetUpdateManagerForClient(key)?.AddPlayerEnterSceneData(
                    playerData.Id,
                    playerData.Position ?? Vector2.Zero,
                    playerData.Scale,
                    playerData.AnimationId
                );

                Logger.Debug($"Sending that {key} is already in scene to {playerData.Id}");

                alreadyPlayersInScene = true;
                hostAlreadyInScene |= otherPlayerData.IsSceneHost;

                // Also send a packet to the client that switched scenes,
                // notifying that these players are already in this new scene.
                enterSceneList.Add(
                    new ClientPlayerEnterScene {
                        Id = key,
                        Position = otherPlayerData.Position ?? Vector2.Zero,
                        Scale = otherPlayerData.Scale,
                        AnimationClipId = otherPlayerData.AnimationId
                    }
                );
            }
        }

        var entitySpawnList = new List<EntitySpawn>();
        var entityUpdateList = new List<EntityUpdate>();
        var reliableEntityUpdateList = new List<ReliableEntityUpdate>();
        var makeEnteringPlayerHost = false;
        var sceneHostEpoch = 0u;

        if (FullSynchronisation) {
            CollectSceneEntities(
                playerData.CurrentScene, playerData.Id, entitySpawnList, entityUpdateList, reliableEntityUpdateList
            );

            // The dead never host
            var dead = Worlds.IsDead(playerData.Id);
            // A runner takes a room over from the hunters, whose fights and changes do not count
            var isRunner = Worlds.HuntTeamOf(playerData.Id) == HuntTeam.Runner;
            var overHunter = !dead && isRunner && _playerData.Values.Any(
                p => p.Id != playerData.Id && p.IsSceneHost && p.CurrentScene == playerData.CurrentScene &&
                     Worlds.HuntTeamOf(p.Id) == HuntTeam.Hunter
            );
            var isReturningPreviousHost = overHunter || !dead && playerData.LastHostedScene == playerData.CurrentScene &&
                (isRunner || !_playerData.Values.Any(
                    p => p.IsSceneHost && p.CurrentScene == playerData.CurrentScene &&
                         Worlds.HuntTeamOf(p.Id) == HuntTeam.Runner
                ));
            var shouldDemoteCurrentHost = alreadyPlayersInScene && isReturningPreviousHost;
            makeEnteringPlayerHost = !dead && (!alreadyPlayersInScene || isReturningPreviousHost);

            // Safety net: if the scene has players but none of them is scene host (e.g. the host left while the
            // others were still loading), the entering player takes over instead of leaving the scene without host
            var claimOrphanedScene =
                !dead && alreadyPlayersInScene && !hostAlreadyInScene && !isReturningPreviousHost;
            if (claimOrphanedScene) {
                makeEnteringPlayerHost = true;
                Logger.Warn(
                    $"Scene {playerData.CurrentScene} has players but no scene host, making {playerData.Id} host"
                );
            }

            if (shouldDemoteCurrentHost) {
                var epoch = GetNextSceneHostEpoch(playerData.CurrentScene);
                LogServerSceneHostTransfer(
                    playerData.CurrentScene,
                    playerData.Id,
                    playerData.Username,
                    _playerData.Values.FirstOrDefault(p =>
                        p.Id != playerData.Id && p.CurrentScene == playerData.CurrentScene && p.IsSceneHost
                    )?.Id,
                    epoch,
                    "previous_host_returned"
                );
                foreach (var (key, otherPlayerData) in _playerData) {
                    if (key == playerData.Id) continue;
                    if (otherPlayerData.CurrentScene != playerData.CurrentScene) continue;

                    if (otherPlayerData.IsSceneHost) {
                        otherPlayerData.IsSceneHost = false;

                        NetServer
                            .GetUpdateManagerForClient(key)
                            ?.SetSceneHostTransfer(playerData.CurrentScene, epoch, demote: true);

                        Logger.Info(
                            $"Demoted player {key} ({otherPlayerData.Username}) in scene {playerData.CurrentScene} since the previous host {playerData.Id} ({playerData.Username}) re-entered (epoch {epoch})"
                        );
                    } else {
                        NetServer
                            .GetUpdateManagerForClient(key)
                            ?.SetSceneHostTransfer(playerData.CurrentScene, epoch, demote: true);
                    }
                }
            }

            if (makeEnteringPlayerHost) {
                Logger.Debug($"Making {playerData.Id} the scene host");
                playerData.IsSceneHost = true;

                if (!alreadyPlayersInScene || claimOrphanedScene) {
                    LogServerSceneHostTransfer(
                        playerData.CurrentScene,
                        playerData.Id,
                        playerData.Username,
                        null,
                        _sceneHostEpochs.GetOrAdd(playerData.CurrentScene, 0u),
                        claimOrphanedScene ? "no_host_in_scene" : "first_in_scene"
                    );
                }
            }

            playerData.LastHostedScene = null;
            sceneHostEpoch = _sceneHostEpochs.GetOrAdd(playerData.CurrentScene, 0u);
        }

        SendEnterToSpectators(playerData);

        NetServer.GetUpdateManagerForClient(playerData.Id)?.AddPlayerAlreadyInSceneData(
            enterSceneList,
            entitySpawnList,
            entityUpdateList,
            reliableEntityUpdateList,
            FullSynchronisation && makeEnteringPlayerHost,
            sceneHostEpoch,
            playerData.CurrentScene
        );

        if (FullSynchronisation) {
            ArenaManager.OnPlayerEnterScene(playerData);
            _fightTracker.OnPlayerEnterScene(playerData);
            _bossDeathManager.OnPlayerEnterScene(playerData);
            _bossJoinManager.OnPlayerEnterScene(playerData);
        }
    }

    /// <summary>
    /// What a player who comes to a room is told about its entities.
    /// </summary>
    private void CollectSceneEntities(
        string scene,
        ushort receiverId,
        List<EntitySpawn> entitySpawnList,
        List<EntityUpdate> entityUpdateList,
        List<ReliableEntityUpdate> reliableEntityUpdateList
    ) {
        foreach (var (entityKey, entityData) in _entityData) {
            // Check which entities are actually in the scene that the player is entering
            if (!entityKey.Scene.Equals(scene)) {
                continue;
            }

            if (entityData.Spawned) {
                Logger.Info(
                    $"Sending that entity '{entityKey.EntityId}' has spawned in the scene to '{receiverId}'"
                );

                if (entityData.SpawnData != null) {
                    entitySpawnList.Add(entityData.SpawnData.Clone());
                }
            }

            Logger.Info($"Sending that entity '{entityKey.EntityId}' is already in scene to '{receiverId}'");

            var entityUpdate = new EntityUpdate {
                Id = entityKey.EntityId
            };

            if (entityData.Position != null) {
                entityUpdate.UpdateTypes.Add(EntityUpdateType.Position);
                entityUpdate.Position = entityData.Position;
            }

            if (!entityData.Scale.IsEmpty) {
                entityUpdate.UpdateTypes.Add(EntityUpdateType.Scale);
                entityUpdate.Scale = entityData.Scale;
            }

            if (entityData.AnimationId.HasValue) {
                entityUpdate.UpdateTypes.Add(EntityUpdateType.Animation);

                entityUpdate.AnimationId = entityData.AnimationId.Value;
                entityUpdate.AnimationWrapMode = entityData.AnimationWrapMode;
            }

            var reliableEntityUpdate = new ReliableEntityUpdate {
                Id = entityKey.EntityId
            };

            if (entityData.IsActive.HasValue) {
                reliableEntityUpdate.UpdateTypes.Add(EntityUpdateType.Active);
                reliableEntityUpdate.IsActive = entityData.IsActive.Value;
            }

            if (entityData.GenericData.Count > 0) {
                reliableEntityUpdate.UpdateTypes.Add(EntityUpdateType.Data);

                foreach (var genericData in entityData.GenericData) {
                    reliableEntityUpdate.GenericData.Add(genericData.Clone());
                }
            }

            if (entityData.HostFsmData.Count > 0) {
                reliableEntityUpdate.UpdateTypes.Add(EntityUpdateType.HostFsm);

                foreach (var pair in entityData.HostFsmData) {
                    reliableEntityUpdate.HostFsmData[pair.Key] = pair.Value;
                }
            }

            entityUpdateList.Add(entityUpdate);
            reliableEntityUpdateList.Add(reliableEntityUpdate);
        }
    }

    /// <summary>
    /// Callback method for when a player leaves a scene.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="playerLeaveScene">The leave scene data for the player.</param>
    private void OnClientLeaveScene(ushort id, ServerPlayerLeaveScene playerLeaveScene) {
        if (!_playerData.TryGetValue(id, out var playerData)) {
            Logger.Warn($"Received LeaveScene data from {id}, but player is not in mapping");
            return;
        }

        HandlePlayerLeaveScene(id, false, false, playerLeaveScene.SceneName);

        try {
            PlayerLeaveSceneEvent?.Invoke(playerData);
        } catch (Exception e) {
            Logger.Error($"Exception thrown while invoking PlayerLeaveScene event:\n{e}");
        }
    }

    /// <summary>
    /// Callback method for when a player update is received.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="playerUpdate">The PlayerUpdate packet data.</param>
    private void OnPlayerUpdate(ushort id, PlayerUpdate playerUpdate) {
        if (!TryGetPlayerData(id, "PlayerUpdate data", out var playerData)) {
            return;
        }

        // A spectator is nowhere for the others; only a map icon can be taken away
        if (playerData.IsSpectating) {
            playerUpdate.UpdateTypes.Remove(PlayerUpdateType.Position);
            playerUpdate.UpdateTypes.Remove(PlayerUpdateType.Scale);
            playerUpdate.UpdateTypes.Remove(PlayerUpdateType.Animation);
        }

        if (playerUpdate.UpdateTypes.Contains(PlayerUpdateType.Position)) {
            playerData.Position = playerUpdate.Position;

            foreach (var (otherId, otherPd) in _playerData) {
                if (otherId == id) {
                    continue;
                }

                if (!string.Equals(otherPd.ViewedScene, playerData.CurrentScene)) {
                    continue;
                }

                NetServer.GetUpdateManagerForClient(otherId)?.UpdatePlayerPosition(id, playerUpdate.Position);
            }
        }

        if (playerUpdate.UpdateTypes.Contains(PlayerUpdateType.Scale)) {
            playerData.Scale = playerUpdate.Scale;

            foreach (var (otherId, otherPd) in _playerData) {
                if (otherId == id) {
                    continue;
                }

                if (!string.Equals(otherPd.ViewedScene, playerData.CurrentScene)) {
                    continue;
                }

                NetServer.GetUpdateManagerForClient(otherId)?.UpdatePlayerScale(id, playerUpdate.Scale);
            }
        }

        if (playerUpdate.UpdateTypes.Contains(PlayerUpdateType.MapPosition)) {
            playerData.MapPosition = playerUpdate.MapPosition;
            playerData.MapZone = playerUpdate.MapZone;

            // If the player does not have an active map icon, we do not send the map position update
            if (!playerData.HasMapIcon) {
                return;
            }

            // If the map icons need to be broadcast, we add the data to the next packet
            if (InternalServerSettings.AlwaysShowMapIcons || InternalServerSettings.OnlyBroadcastMapIconWithCompass) {
                foreach (var idPlayerDataPair in _playerData) {
                    if (idPlayerDataPair.Key == id || !SeesOnMap(idPlayerDataPair.Key, id)) {
                        continue;
                    }

                    NetServer.GetUpdateManagerForClient(idPlayerDataPair.Key)?
                        .UpdatePlayerMapPosition(id, playerUpdate.MapPosition, playerUpdate.MapZone);
                }
            }
        }

        // A hunter in a boss room that is closed to them attacks nobody there
        if (playerUpdate.UpdateTypes.Contains(PlayerUpdateType.Animation) && !Worlds.IsRefused(id)) {
            var animationInfos = playerUpdate.AnimationInfos;

            // Check whether there is any animation info to be stored
            if (animationInfos.Count != 0) {
                // Find the last animation clip that is not a custom clip to set as the players animation ID
                // Since that is the last clip that the player updated
                for (var i = animationInfos.Count - 1; i >= 0; i--) {
                    var clipId = (ushort) (animationInfos[i].ClipId & ~Animation.AnimationManager.BeastRageClipFlag);
                    if (clipId < (ushort) AnimationClip.DashEnd) {
                        playerData.AnimationId = clipId;
                        break;
                    }
                }

                // Set the animation data for each player in the same scene
                foreach (var (otherId, otherPd) in _playerData) {
                    if (otherId == id) {
                        continue;
                    }

                    if (!string.Equals(otherPd.ViewedScene, playerData.CurrentScene)) {
                        continue;
                    }

                    var updateManager = NetServer.GetUpdateManagerForClient(otherId);
                    if (updateManager != null) {
                        foreach (var animationInfo in animationInfos) {
                            updateManager.UpdatePlayerAnimation(
                                id,
                                animationInfo.ClipId,
                                animationInfo.Frame,
                                animationInfo.EffectInfo
                            );
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Callback method for when a player map update is received from a player.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="playerMapUpdate">The PlayerMapUpdate packet data.</param>
    private void OnPlayerMapUpdate(ushort id, PlayerMapUpdate playerMapUpdate) {
        if (!TryGetPlayerData(id, "PlayerMapUpdate data", out var playerData)) {
            return;
        }

        playerData.HasMapIcon = playerMapUpdate.HasIcon;

        foreach (var idPlayerDataPair in _playerData) {
            if (idPlayerDataPair.Key == id) {
                continue;
            }

            var sees = SeesOnMap(idPlayerDataPair.Key, id);
            NetServer.GetUpdateManagerForClient(idPlayerDataPair.Key)?
                .UpdatePlayerMapIcon(id, playerData.HasMapIcon && sees);

            if (playerData.HasMapIcon && sees && playerData.MapPosition != null) {
                // If the player now has a map icon, we also send the map position
                NetServer.GetUpdateManagerForClient(idPlayerDataPair.Key)?
                    .UpdatePlayerMapPosition(id, playerData.MapPosition, playerData.MapZone);
            }
        }
    }

    /// <summary>
    /// Callback method for when a player sends a part of the picture for the web page.
    /// </summary>
    private void OnPicturePart(ushort id, PicturePart part) {
        if (TryGetPlayerData(id, "PicturePart data", out var playerData)) Picture.Receive(playerData, part);
    }

    /// <summary>
    /// Callback method for when a player tells where on the map they are. It stays here: other players see each other on
    /// the map only as the settings allow.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="update">The WhereaboutsUpdate packet data.</param>
    private void OnWhereabouts(ushort id, WhereaboutsUpdate update) {
        if (!TryGetPlayerData(id, "Whereabouts data", out var playerData)) {
            return;
        }

        var newRoom = playerData.Whereabouts?.Scene != update.Scene;
        playerData.SetWhereabouts(update);
        if (newRoom) {
            TestEventLog.Log(
                "map_whereabouts",
                ("player", id),
                ("scene", update.Scene),
                ("mapRoom", update.MapRoom),
                ("zone", update.Zone),
                ("mapZone", update.MapZone),
                ("x", update.HasPlace ? update.Place.X : null),
                ("y", update.HasPlace ? update.Place.Y : null)
            );
        }
    }

    /// <summary>
    /// Callback method for when a one-time scene effect (boss title card) is received from the scene host. It is
    /// relayed to the other players that are in the scene right now and not stored.
    /// </summary>
    private void OnSceneEffect(ushort id, SceneEffectData effect) {
        if (!FullSynchronisation || !_playerData.TryGetValue(id, out var playerData) || !playerData.IsSceneHost) {
            return;
        }

        effect.Scene = playerData.CurrentScene;
        Logger.Info($"Relaying scene effect {effect.Kind} '{effect.Key}' of {id} in scene {effect.Scene}");

        SendDataInSameScene(
            id,
            playerData.CurrentScene,
            otherId => NetServer.GetUpdateManagerForClient(otherId)?.AddSceneEffect(effect)
        );
    }

    /// <summary>
    /// Callback method for when an entity spawn is received from a player.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="entitySpawn">The EntitySpawn packet data.</param>
    private void OnEntitySpawn(ushort id, EntitySpawn entitySpawn) {
        if (!FullSynchronisation) {
            return;
        }

        if (!_playerData.TryGetValue(id, out var playerData)) {
            Logger.Info($"Received EntitySpawn data, but player with ID {id} is not in mapping");
            return;
        }

        // If the player is not the scene host, ignore this data
        if (!playerData.IsSceneHost) {
            return;
        }

        // Create the key for the entity data
        var serverEntityKey = new ServerEntityKey(
            playerData.CurrentScene,
            entitySpawn.Id
        );

        // Check with the created key whether we have an existing entry
        if (!_entityData.TryGetValue(serverEntityKey, out var entityData)) {
            // If the entry for this entity did not yet exist, we insert a new one
            entityData = new ServerEntityData();
            _entityData[serverEntityKey] = entityData;
        }

        Logger.Info(
            $"Received EntitySpawn from {id}, with entity {entitySpawn.Id}, {entitySpawn.SpawningType}, {entitySpawn.SpawnedType}"
        );

        entityData.Spawned = true;
        entityData.SpawnData = entitySpawn.Clone();

        SendDataInSameScene(
            id,
            playerData.CurrentScene,
            otherId => {
                NetServer.GetUpdateManagerForClient(otherId)?.SetEntitySpawn(entitySpawn);
            }
        );
    }

    /// <summary>
    /// Callback method for when an entity update is received from a player.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="entityUpdate">The EntityUpdate packet data.</param>
    private void OnEntityUpdate(ushort id, EntityUpdate entityUpdate) {
        if (!FullSynchronisation) {
            return;
        }

        if (!TryGetPlayerData(id, "EntityUpdate data", out var playerData)) {
            return;
        }

        // Create the key for the entity data
        var serverEntityKey = new ServerEntityKey(
            playerData.CurrentScene,
            entityUpdate.Id
        );

        // Check with the created key whether we have an existing entry
        if (!_entityData.TryGetValue(serverEntityKey, out var entityData)) {
            // If the entry for this entity did not yet exist, we insert a new one
            entityData = new ServerEntityData();
            _entityData[serverEntityKey] = entityData;
        }

        if (entityUpdate.UpdateTypes.Contains(EntityUpdateType.Position)) {
            SendDataInSameScene(
                id,
                playerData.CurrentScene,
                otherId => {
                    NetServer.GetUpdateManagerForClient(otherId)?.UpdateEntityPosition(
                        entityUpdate.Id,
                        entityUpdate.Position
                    );
                }
            );

            entityData.Position = entityUpdate.Position;
        }

        if (entityUpdate.UpdateTypes.Contains(EntityUpdateType.Scale)) {
            SendDataInSameScene(
                id,
                playerData.CurrentScene,
                otherId => {
                    NetServer.GetUpdateManagerForClient(otherId)?.UpdateEntityScale(
                        entityUpdate.Id,
                        entityUpdate.Scale
                    );
                }
            );

            entityData.Scale.Merge(entityUpdate.Scale);
        }

        if (entityUpdate.UpdateTypes.Contains(EntityUpdateType.Animation)) {
            SendDataInSameScene(
                id,
                playerData.CurrentScene,
                otherId => {
                    NetServer.GetUpdateManagerForClient(otherId)?.UpdateEntityAnimation(
                        entityUpdate.Id,
                        entityUpdate.AnimationId,
                        entityUpdate.AnimationWrapMode
                    );
                }
            );

            entityData.AnimationId = entityUpdate.AnimationId;
            entityData.AnimationWrapMode = entityUpdate.AnimationWrapMode;
        }
    }

    /// <summary>
    /// Callback method for when a reliable entity update is received from a player.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="entityUpdate">The ReliableEntityUpdate packet data.</param>
    private void OnReliableEntityUpdate(ushort id, ReliableEntityUpdate entityUpdate) {
        if (!FullSynchronisation) {
            return;
        }

        if (!TryGetPlayerData(id, "ReliableEntityUpdate data", out var playerData)) {
            return;
        }

        // Create the key for the entity data
        var serverEntityKey = new ServerEntityKey(
            playerData.CurrentScene,
            entityUpdate.Id
        );

        // Check with the created key whether we have an existing entry
        if (!_entityData.TryGetValue(serverEntityKey, out var entityData)) {
            // If the entry for this entity did not yet exist, we insert a new one
            entityData = new ServerEntityData();
            _entityData[serverEntityKey] = entityData;
        }

        if (entityUpdate.UpdateTypes.Contains(EntityUpdateType.Active)) {
            SendDataInSameScene(
                id,
                playerData.CurrentScene,
                otherId => {
                    NetServer.GetUpdateManagerForClient(otherId)?.UpdateEntityIsActive(
                        entityUpdate.Id,
                        entityUpdate.IsActive
                    );
                }
            );

            entityData.IsActive = entityUpdate.IsActive;
        }

        if (entityUpdate.UpdateTypes.Contains(EntityUpdateType.Data)) {
            var filteredGenericData = new List<EntityNetworkData>(entityUpdate.GenericData.Count);

            // A hunter cannot hurt a boss
            var guarded = IsHunter(id) && IsBossFought(playerData.CurrentScene);
            foreach (var updateData in entityUpdate.GenericData) {
                updateData.SenderId = id;
                if (guarded && updateData.Type is EntityComponentType.Health or EntityComponentType.Death) continue;

                if (updateData.Type == EntityComponentType.Health &&
                    !playerData.IsSceneHost &&
                    IsHealingHealthUpdate(updateData)) {
                    Logger.Info(
                        $"Ignoring non-host health increase for entity {entityUpdate.Id} from player {id} in scene '{playerData.CurrentScene}'"
                    );
                    continue;
                }

                filteredGenericData.Add(updateData);
            }

            if (filteredGenericData.Count > 0) {
                SendDataInSameScene(
                    id,
                    playerData.CurrentScene,
                    otherId => {
                        NetServer.GetUpdateManagerForClient(otherId)?.AddEntityData(
                            entityUpdate.Id,
                            filteredGenericData
                        );
                    }
                );
            }

            void ReplaceExistingDataWithSameType(EntityNetworkData updateData) {
                var existingData = entityData.GenericData.Find(d => d.Type == updateData.Type
                );
                if (existingData == null) {
                    entityData.GenericData.Add(updateData.Clone());
                } else {
                    existingData.Packet = new Packet(updateData.Packet.ToArray());
                    existingData.SenderId = updateData.SenderId;
                }
            }

            if (filteredGenericData.Count > 0) {
                foreach (var updateData in filteredGenericData) {
                    if (updateData.Type > EntityComponentType.Death) {
                        ReplaceExistingDataWithSameType(updateData);
                    }
                }
            }

            // Helper to inspect an entity health packet and check if it represents a health increase.
            // Returns: True if the update heals the entity; otherwise false.
            static bool IsHealingHealthUpdate(EntityNetworkData updateData) {
                var packet = new Packet(updateData.Packet.ToArray());
                var previousHp = packet.ReadInt();
                var newHp = packet.ReadInt();
                return newHp > previousHp;
            }
        }

        if (entityUpdate.UpdateTypes.Contains(EntityUpdateType.HostFsm)) {
            foreach (var (fsmIndex, data) in entityUpdate.HostFsmData) {
                if (!entityData.HostFsmData.TryGetValue(fsmIndex, out var existingData)) {
                    existingData = new EntityHostFsmData();
                    entityData.HostFsmData[fsmIndex] = existingData;
                }

                existingData.MergeData(data);

                SendDataInSameScene(
                    id,
                    playerData.CurrentScene,
                    otherId => {
                        NetServer.GetUpdateManagerForClient(otherId)?.AddEntityHostFsmData(
                            entityUpdate.Id,
                            fsmIndex,
                            data
                        );
                    }
                );
            }
        }
    }

    /// <summary>
    /// Callback method for when a player disconnect is received.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    private void OnPlayerDisconnect(ushort id) {
        if (!TryGetPlayerData(id, "PlayerDisconnect data", out var playerData)) {
            return;
        }

        Logger.Info($"Received PlayerDisconnect data from ({id}, {playerData.Username})");

        ProcessPlayerDisconnect(id);
    }

    /// <summary>
    /// Internal method for disconnecting a player with the given ID for the given reason.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="reason">The reason for the disconnect.</param>
    public void InternalDisconnectPlayer(ushort id, DisconnectReason reason) {
        NetServer.GetUpdateManagerForClient(id)?.SetDisconnect(reason);

        ProcessPlayerDisconnect(id, reason: $"server:{reason}");
    }

    /// <summary>
    /// Handle a player leaving a scene by transition, disconnect or timeout.
    /// </summary>
    /// <param name="id">The ID of the player that left the scene.</param>
    /// <param name="disconnected">Whether the player disconnected from the server.</param>
    /// <param name="timeout">Whether the disconnect was due to connection timeout.</param>
    /// <param name="sceneName">The name of the scene that the player left (if known from a received packet), or null
    /// if no such name is known.</param>
    /// <returns>The ID of the player that became scene host because of this, or null if the host did not change.
    /// </returns>
    private ushort? HandlePlayerLeaveScene(
        ushort id,
        bool disconnected,
        bool timeout = false,
        string? sceneName = null
    ) {
        if (!_playerData.TryGetValue(id, out var playerData)) {
            Logger.Warn($"Handling player leave scene (dc: {disconnected}) for ID {id}, but player is not in mapping");
            return null;
        }

        sceneName ??= playerData.CurrentScene;

        if (!disconnected && sceneName.Length == 0) {
            Logger.Warn($"Handling player leave scene for ID {id}, but there was no last scene registered");
            return null;
        }

        ushort? newHostId = null;

        Logger.Info($"Handling player leave scene (dc: {disconnected}) for ID {id}, left scene: {sceneName}");

        // If the current scene of the player is the one being left, we can set it to an empty string
        // It can happen that enter scene data arrives earlier than the leave scene packet, in which case this will
        // not be true, and we don't want to set the current scene (which is now already something else) to empty
        if (playerData.CurrentScene == sceneName) {
            playerData.CurrentScene = "";
        }

        // In another room already: the host status belongs to that one
        var moved = !disconnected && playerData.CurrentScene.Length > 0;

        var username = playerData.Username;

        // Keep track of whether the scene that the player has left is now empty
        var scenePlayers = GetOtherScenePlayers(id, sceneName);
        var isSceneNowEmpty = scenePlayers.Count == 0;

        if (FullSynchronisation && !moved && playerData.IsSceneHost && scenePlayers.Count > 0) {
            // The departing player is not sent a demote: it has left the scene (or the server)
            playerData.IsSceneHost = false;
            newHostId = TransferSceneHost(
                sceneName,
                scenePlayers,
                id,
                disconnected ? timeout ? "timeout" : "disconnect" : "leave_scene",
                out var epoch
            );

            Logger.Info(
                $"Player {id} left scene. Host transferred to {newHostId} in scene {sceneName} (epoch {epoch})"
            );
        }

        foreach (var pair in scenePlayers.Concat(GetSpectatorsOf(id, sceneName))) {
            Logger.Info($"Sending leave scene packet to {pair.Key}");
            var updateManager = NetServer.GetUpdateManagerForClient(pair.Key);
            if (disconnected) {
                updateManager?.AddPlayerDisconnectData(id, username, timeout);
            } else {
                updateManager?.AddPlayerLeaveSceneData(id, sceneName);
            }
        }

        if (FullSynchronisation) {
            // In case there were no other players to make scene host, we still need to reset the leaving
            // player's status of scene host
            if (!moved) {
                playerData.IsSceneHost = false;
            }

            // If the scene is now empty, we can remove all data from stored entities in that scene
            if (isSceneNowEmpty) {
                foreach (var keyDataPair in _entityData) {
                    if (keyDataPair.Key.Scene == sceneName) {
                        _entityData.TryRemove(keyDataPair.Key, out _);
                    }
                }
            }
        }

        ArenaManager.OnPlayerLeaveScene(id, sceneName, isSceneNowEmpty);
        if (isSceneNowEmpty) _roomRelay.OnSceneEmpty(sceneName);
        _fightTracker.OnPlayerLeaveScene(id, sceneName, isSceneNowEmpty);
        _bossDeathManager.OnPlayerLeaveScene(id, sceneName);

        if (disconnected) {
            _roomRelay.OnDisconnect(id);

            // Now remove the client from the player data mapping
            _playerData.TryRemove(id, out _);

            if (_rollOwner.Leave(id) is { } next) {
                NetServer.GetUpdateManagerForClient(next)?.SetSaveUpdate(SaveUpdate.RollOwnerIndex, [1]);
                TestEventLog.Log("world_rolls_handed_on", ("to", next));
            }

            // They may have been the last who watched somebody
            UpdateHudWanted();
        }

        TellSpectators(id);

        // After the fight has ended and the player is gone from the room
        _lateWins.Check();

        return newHostId;
    }

    /// <summary>
    /// Process a disconnect for the player with the given ID.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="timeout">Whether this player timed out or disconnected normally.</param>
    /// <param name="reason">The reason for the disconnect used for logging, or null to derive it from the timeout
    /// flag.</param>
    private void ProcessPlayerDisconnect(ushort id, bool timeout = false, string? reason = null) {
        if (!timeout) {
            // If this isn't a timeout, then we need to propagate this packet to the NetServer
            NetServer.OnClientDisconnect(id);
        }

        if (!_playerData.TryGetValue(id, out var playerData)) {
            return;
        }

        var username = playerData.Username;

        foreach (var idPlayerDataPair in _playerData) {
            if (idPlayerDataPair.Key == id) {
                continue;
            }

            NetServer.GetUpdateManagerForClient(idPlayerDataPair.Key)?.AddPlayerDisconnectData(
                id,
                username,
                timeout
            );
        }

        var scene = playerData.CurrentScene;
        var wasSceneHost = playerData.IsSceneHost;

        // Before the fights and the room forget them
        Worlds.OnLeaving(id, LeavingState(playerData));

        var newHostId = HandlePlayerLeaveScene(id, true, timeout);

        // Now remove the client from the player data mapping
        _playerData.TryRemove(id, out _);

        TestEventLog.Log(
            "player_disconnect",
            ("id", id),
            ("name", username),
            ("reason", reason ?? (timeout ? "timeout" : "disconnect")),
            ("scene", scene),
            ("wasSceneHost", wasSceneHost),
            ("newHostId", newHostId),
            ("remainingPlayers", _playerData.Count)
        );

        try {
            PlayerDisconnectEvent?.Invoke(playerData);
        } catch (Exception e) {
            Logger.Error($"Exception thrown while invoking PlayerDisconnect event:\n{e}");
        }
    }

    /// <summary>
    /// Callback method for when a player dies. 
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    private void OnPlayerDeath(ushort id) {
        if (!TryGetPlayerData(id, "PlayerDeath data", out var playerData)) {
            return;
        }

        Logger.Info($"Received PlayerDeath data from ({id}, {playerData.Username})");

        // A hunter respawns instead of going down in a fight
        if (!IsHunter(id)) _bossDeathManager.OnPlayerDeath(id, playerData.CurrentScene);
        // After the death modes: the end of a fight without doors must find the death counted there
        _fightTracker.OnPlayerDeath(id, playerData.CurrentScene);

        HandOverHostOfFallen(id, playerData);

        SendDataInSameScene(
            id,
            playerData.CurrentScene,
            otherId => { NetServer.GetUpdateManagerForClient(otherId)?.AddPlayerDeathData(id); }
        );
    }

    /// <summary>The players who take part in fights: not the dead of a Steel Soul run.</summary>
    private IEnumerable<ServerPlayerData> LivingPlayers() => _playerData.Values.Where(p => !Worlds.IsDead(p.Id));

    /// <summary>Where a player is, as far as the server knows.</summary>
    private RunPlace? LocatePlayer(ushort id) => _playerData.TryGetValue(id, out var p) ? PlaceOf(p) : null;

    private static RunPlace? PlaceOf(ServerPlayerData player) {
        if (string.IsNullOrEmpty(player.CurrentScene)) return null;

        var area = player.Whereabouts is { } at && at.Scene == player.CurrentScene ? at.Zone : "";
        return new RunPlace(player.CurrentScene, player.Position?.X ?? 0, player.Position?.Y ?? 0, area);
    }

    private RunLeaving LeavingState(ServerPlayerData player) {
        var (fighting, beaten) = _bossDeathManager.FightOf(player.Id);
        return new RunLeaving(PlaceOf(player), fighting && !beaten, beaten);
    }

    private void OnRunData(ushort id, RunData data) {
        try {
            Worlds.OnRunAction(id, data.Read<RunAction>());
        } catch (Exception e) when (e is JsonException or InvalidDataException) {
            Logger.Warn($"Could not read the run action of player {id}: {e.Message}");
        }
    }

    private void OnHuntData(ushort id, RunData data) {
        try {
            Worlds.OnHuntAction(id, data.Read<HuntAction>());
        } catch (Exception e) when (e is JsonException or InvalidDataException) {
            Logger.Warn($"Could not read the match action of player {id}: {e.Message}");
        }
    }

    /// <summary>Whether a boss fight runs in this room, or could: its boss is not beaten.</summary>
    private bool IsBossFought(string scene) {
        if (_fightTracker.IsFightRunning(scene)) return true;
        if (HuntBossRooms.Find(scene) is not { Flag: { } flag } room) return false;

        var world = (Hunt.IHuntWorld) Worlds;
        if (room.Act3Flag != null && world.IsSet("blackThreadWorld")) flag = room.Act3Flag;
        return !world.IsSet(flag);
    }

    /// <summary>Whether the hunters of a match have a notice of a beaten boss (see Worlds.OnHuntBoss).</summary>
    private bool HuntersNoticedBoss() => Worlds.MatchRules is { HuntNoticeBosses: true };

    /// <summary>Whether what this player's game reports of the world is not to be taken (Manhunt).</summary>
    /// <summary>Whether the world has this PlayerData flag set.</summary>
    private bool IsStoredTrue(string pdName) =>
        SaveDataMapping.Instance.PlayerDataIndices.TryGetValue(pdName, out var index) &&
        ServerSaveData.GlobalSaveData.TryGetValue(index, out var value) &&
        EncodeUtil.DecodeSaveDataValue(pdName, value) is true;

    private bool IsHuntOutsider(ushort id) =>
        Worlds.Gamemode == Gamemode.Manhunt && Worlds.HuntTeamOf(id) != HuntTeam.Runner;

    /// <summary>Whether this player is told where the other is on the map: in a match only one of the same team.</summary>
    private bool SeesOnMap(ushort receiver, ushort subject) =>
        !Worlds.InMatch ||
        Worlds.HuntTeamOf(receiver) is var team && team != HuntTeam.None && team == Worlds.HuntTeamOf(subject);

    /// <summary>The sides changed, or the match started or ended: give everybody the map icons they may see.</summary>
    private void OnHuntSidesChanged() {
        CheckWatched();
        foreach (var (receiver, _) in _playerData) {
            var manager = NetServer.GetUpdateManagerForClient(receiver);
            foreach (var (subject, data) in _playerData) {
                if (subject == receiver) continue;

                var sees = data.HasMapIcon && SeesOnMap(receiver, subject);
                manager?.UpdatePlayerMapIcon(subject, sees);
                if (sees && data.MapPosition != null) {
                    manager?.UpdatePlayerMapPosition(subject, data.MapPosition, data.MapZone);
                }
            }
        }
    }

    /// <summary>The world was emptied for a new match: forget what the server holds of the old one.</summary>
    private void OnNewGameStarted() {
        _entityData.Clear();
        _fightTracker.Reset();
        _bossDeathManager.Reset();
        _lateWins.Reset();
        _bossRewardManager.Reset();
        _questManager.Reset();
        ArenaManager.Reset();
        _hostPresence = null;
    }

    /// <summary>The character of this player died in a Steel Soul run.</summary>
    private void OnRunDeath(ushort id) {
        if (!_playerData.TryGetValue(id, out var playerData)) return;

        if (!IsHunter(id)) _bossDeathManager.OnPlayerDeath(id, playerData.CurrentScene);
        _fightTracker.OnPlayerDeath(id, playerData.CurrentScene);
        HandOverHostOfFallen(id, playerData);
    }

    /// <summary>A revived player plays again: a room that only had the dead in it needs a host.</summary>
    private void OnRunWake(ushort id) {
        if (!FullSynchronisation || !_playerData.TryGetValue(id, out var playerData)) return;

        var scene = playerData.CurrentScene;
        if (string.IsNullOrEmpty(scene) ||
            _playerData.Values.Any(p => p.CurrentScene == scene && p.IsSceneHost)) return;

        var players = _playerData.Where(p => p.Value.CurrentScene == scene).ToList();
        TransferSceneHost(scene, players, id, "revived", out _);
    }

    /// <summary>A player who is down counts as dead for hosting and for the fight.</summary>
    private void OnPlayerDown(ushort id) {
        if (!TryGetPlayerData(id, "Downed", out var playerData)) return;

        _fightTracker.OnPlayerDeath(id, playerData.CurrentScene);
        HandOverHostOfFallen(id, playerData);
    }

    private void OnPlayerGotUp(ushort id) {
        if (!TryGetPlayerData(id, "Got up", out var playerData)) return;

        _fightTracker.OnPlayerRevived(id, playerData.CurrentScene);
    }

    private void HandOverHostOfFallen(ushort id, ServerPlayerData playerData) {
        if (!FullSynchronisation || !playerData.IsSceneHost) return;

        var sceneName = playerData.CurrentScene;
        var scenePlayers = GetOtherScenePlayers(id, sceneName);
        if (scenePlayers.Count == 0) {
            // The dead host nothing: who comes in next takes over
            if (!Worlds.IsDead(id)) return;

            playerData.IsSceneHost = false;
            NetServer.GetUpdateManagerForClient(id)
                     ?.SetSceneHostTransfer(sceneName, GetNextSceneHostEpoch(sceneName), demote: true);
            return;
        }

        playerData.IsSceneHost = false;
        playerData.LastHostedScene = sceneName;

        var newHostId = TransferSceneHost(sceneName, scenePlayers, id, "death", out var epoch);
        if (newHostId == null) epoch = GetNextSceneHostEpoch(sceneName);

        Logger.Info(
            $"Player {id} ({playerData.Username}) died. Host transferred to {newHostId} in scene {sceneName} (epoch {epoch})"
        );

        // The dead player is still in the scene until the game respawns them elsewhere, so it must stop
        // simulating the scene's entities as well, otherwise two clients act as scene host
        NetServer.GetUpdateManagerForClient(id)?.SetSceneHostTransfer(sceneName, epoch, demote: true);
    }

    /// <summary>Whether a player may be called this: up to <see cref="MaxUsernameLength"/> letters and digits.</summary>
    private static bool IsValidUsername(string name) =>
        name.Length <= MaxUsernameLength && name.All(char.IsLetterOrDigit);

    /// <summary>
    /// A player asks for another name while connected. The answer goes to them, a new name to everybody.
    /// </summary>
    private void ChangePlayerName(ushort id, string name) {
        if (!TryGetPlayerData(id, "name change", out var player)) return;

        var old = player.Username;
        var refusal = "";
        if (name != old) {
            if (name.Length == 0 || !IsValidUsername(name)) {
                refusal = Texts.Get("commands.name.rule");
            } else if (_playerData.Values.Any(other =>
                           other.Id != id && other.Username.Equals(name, StringComparison.OrdinalIgnoreCase))) {
                refusal = Texts.Get("commands.name.taken");
            } else if (Worlds.InMatch) {
                // A match counts its players by name
                refusal = Texts.Get("commands.name.during_match");
            }
        }

        var update = NetServer.GetUpdateManagerForClient(id);
        if (refusal.Length > 0 || name == old) {
            update?.AddPlayerSettingUpdateData(name: old, nameRefusal: refusal);
            if (refusal.Length > 0) {
                TestEventLog.Log("rename_refused", ("player", old), ("name", name), ("reason", refusal));
            }

            return;
        }

        player.Username = name;
        Worlds.OnPlayerRenamed(id, name);
        Logger.Info($"Player {id} changed their name from '{old}' to '{name}'");
        TestEventLog.Log("player_renamed", ("id", id), ("from", old), ("to", name));

        update?.AddPlayerSettingUpdateData(name: name);
        foreach (var other in _playerData.Keys) {
            if (other != id) {
                NetServer.GetUpdateManagerForClient(other)?.AddOtherPlayerSettingUpdateData(id, name: name);
            }
        }

        BroadcastMessage(Texts.Get("chat_news.renamed", ("old", old), ("name", name)));
    }

    /// <summary>
    /// Try to update the team for the player with the given ID.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="team">The team to change the player to.</param>
    /// <param name="reason">The reason if the team could not be updated, otherwise null.</param>
    /// <returns>True if the player's team was updated, false otherwise.</returns>
    public bool TryUpdatePlayerTeam(ushort id, Team team, [MaybeNullWhen(true)] out string reason) {
        if (!TryGetPlayerData(id, "PlayerTeamUpdate data", out var playerData)) {
            reason = Texts.Get("commands.team.no_player");
            return false;
        }

        Logger.Info($"Received PlayerTeamUpdate data from ({id}, {playerData.Username}) for team: {team}");

        if (!ServerSettings.TeamsEnabled) {
            Logger.Info("  Teams are not enabled, won't update team");

            reason = Texts.Get("commands.team.off");
            return false;
        }

        if (playerData.Team == team) {
            Logger.Info("  Team is the same as current, won't update team");

            reason = Texts.Get("commands.team.already");
            return false;
        }

        // Update the team in the player data
        playerData.Team = team;

        // Broadcast the packet to all players except the player we received the update from
        foreach (var playerId in _playerData.Keys) {
            if (id == playerId) {
                NetServer.GetUpdateManagerForClient(playerId)?.AddPlayerSettingUpdateData(team: team);
                continue;
            }

            NetServer.GetUpdateManagerForClient(playerId)?.AddOtherPlayerSettingUpdateData(
                id,
                team: team
            );
        }

        PlayerTeamChangedEvent?.Invoke(playerData, team);

        reason = null;
        return true;
    }

    /// <summary>
    /// Try to update the skin for the player with the given ID.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="skinId">The ID of the skin to change the player to.</param>
    /// <param name="reason">The reason if the skin could not be updated, otherwise null.</param>
    /// <returns>True if the player's team was updated, false otherwise.</returns>
    public bool TryUpdatePlayerSkin(ushort id, byte skinId, [MaybeNullWhen(true)] out string reason) {
        if (!TryGetPlayerData(id, "PlayerSkinUpdate data", out var playerData)) {
            reason = Texts.Get("commands.skin.no_player");
            return false;
        }

        Logger.Info($"Received PlayerSkinUpdate data from ({id}, {playerData.Username}) for skin ID: {skinId}");

        if (!ServerSettings.AllowSkins) {
            Logger.Info("  Skins are not allowed, won't update skin");

            reason = Texts.Get("commands.skin.off");
            return false;
        }

        if (playerData.SkinId == skinId) {
            Logger.Info("  Skins is the same as current, won't update skin");

            reason = Texts.Get("commands.skin.already");
            return false;
        }

        // Update the skin ID in the player data
        playerData.SkinId = skinId;

        foreach (var idPlayerDataPair in _playerData) {
            var otherId = idPlayerDataPair.Key;

            if (otherId == id) {
                NetServer.GetUpdateManagerForClient(id)?.AddPlayerSettingUpdateData(skinId: skinId);
                continue;
            }

            var otherPd = idPlayerDataPair.Value;

            // Skip sending skin to players not in the same scene
            if (!string.Equals(otherPd.ViewedScene, playerData.CurrentScene)) {
                continue;
            }

            NetServer.GetUpdateManagerForClient(otherId)?.AddOtherPlayerSettingUpdateData(id, skinId: skinId);
        }

        reason = null;
        return true;
    }

    /// <summary>
    /// Callback method for when the server is shut down.
    /// </summary>
    private void OnServerShutdown() {
        // Clear all existing player data
        _playerData.Clear();
        _rollOwner.Clear();

        try {
            ServerShutdownEvent?.Invoke();
        } catch (Exception e) {
            Logger.Error($"Exception thrown while invoking ServerShutdown event:\n{e}");
        }
    }

    /// <summary>
    /// Handle a login request for a client that has invalid addons.
    /// </summary>
    /// <param name="serverInfo">The server info instance to send to the client containing the invalid addons
    /// result.</param>
    private void HandleInvalidLoginAddons(ServerInfo serverInfo) {
        serverInfo.ConnectionResult = ServerConnectionResult.InvalidAddons;
        serverInfo.AddonData.AddRange(AddonManager.GetNetworkedAddonData());
    }

    /// <summary>
    /// Method for handling a login request for a new client.
    /// </summary>
    /// <param name="netServerClient">The net server client that tries to connect.</param>
    /// <param name="clientInfo">The information from the client.</param>
    /// <param name="serverInfo">The server info instance to modify based on whether the client should be accepted
    /// or not.</param>
    private void OnConnectionRequest(NetServerClient netServerClient, ClientInfo clientInfo, ServerInfo serverInfo) {
        var clientDisplayString = netServerClient.TransportClient.ToDisplayString();
        Logger.Info($"Received connection request from {clientDisplayString}, username: {clientInfo.Username}");

        // Get the unique identifier (IP address for UDP, Steam ID for Steam clients)
        var uniqueIdentifier = netServerClient.TransportClient.GetUniqueIdentifier();

        // Check if the unique identifier is banned (supports both IPEndPoint and SteamID)
        if (_banList.IsIpBanned(uniqueIdentifier)) {
            var displayType = IPAddress.TryParse(uniqueIdentifier, out _) ? "IP" : "Steam ID";
            Logger.Debug($"  Client is banned from the server ({displayType}), rejected connection");

            serverInfo.ConnectionResult = ServerConnectionResult.RejectedOther;
            serverInfo.ConnectionRejectedMessage = Texts.Get("errors.server.banned");
            return;
        }

        if (_banList.Contains(clientInfo.AuthKey)) {
            Logger.Debug("  Client is banned from the server (AuthKey), rejected connection");

            serverInfo.ConnectionResult = ServerConnectionResult.RejectedOther;
            serverInfo.ConnectionRejectedMessage = Texts.Get("errors.server.banned");
            return;
        }

        if (_whiteList.IsEnabled) {
            if (!_whiteList.Contains(clientInfo.AuthKey)) {
                if (!_whiteList.IsPreListed(clientInfo.Username)) {
                    Logger.Debug("  Client is not whitelisted on the server, rejected connection");

                    serverInfo.ConnectionResult = ServerConnectionResult.RejectedOther;
                    serverInfo.ConnectionRejectedMessage = Texts.Get("errors.server.not_allowed");
                    return;
                }

                Logger.Info("  Username was pre-listed, auth key has been added to whitelist");

                _whiteList.Add(clientInfo.AuthKey);
                _whiteList.RemovePreList(clientInfo.Username);
            }
        }

        // Check that the client runs the exact same SSMP version (assembly version plus git commit)
        if (InternalServerSettings.EnforceVersion) {
            var serverVersion = VersionInfo.Current;
            if (clientInfo.SsmpVersion != serverVersion) {
                var clientVersion = clientInfo.SsmpVersion ?? Texts.Get("errors.server.no_version");
                Logger.Warn(
                    $"  Client {clientInfo.Username} runs SSMP {clientVersion}, server runs {serverVersion}, rejected connection"
                );

                serverInfo.ConnectionResult = ServerConnectionResult.InvalidVersion;
                serverInfo.ConnectionRejectedMessage =
                    Texts.Get("errors.server.version_mismatch", ("server", serverVersion), ("client", clientVersion));
                serverInfo.ServerVersion = serverVersion;
                TestEventLog.Log(
                    "login_version_mismatch",
                    ("side", "server"),
                    ("name", clientInfo.Username),
                    ("serverVersion", serverVersion),
                    ("clientVersion", clientInfo.SsmpVersion)
                );
                return;
            }
        }

        // Check whether the username is valid
        if (!IsValidUsername(clientInfo.Username)) {
            Logger.Debug("  Client has a username that is too long or has invalid characters, rejected connection");

            serverInfo.ConnectionResult = ServerConnectionResult.RejectedOther;
            serverInfo.ConnectionRejectedMessage = Texts.Get("errors.server.bad_username");
            return;
        }

        // If this is the same player reconnecting, clear the old session before we evaluate username collisions
        ReplaceExistingSessionIfPresent(netServerClient, clientInfo, uniqueIdentifier);

        // Check whether the username is not already in use
        foreach (var existingPlayerData in _playerData.Values) {
            if (existingPlayerData.Username.ToLower().Equals(clientInfo.Username.ToLower())) {
                Logger.Debug("  Client username is already in use, rejected connection");

                serverInfo.ConnectionResult = ServerConnectionResult.UsernameTaken;
                serverInfo.ConnectionRejectedMessage = Texts.Get("errors.server.username_in_use");
                TestEventLog.Log(
                    "connect_rejected",
                    ("reason", "username_taken"),
                    ("name", clientInfo.Username),
                    ("side", "server")
                );
                return;
            }
        }

        var addonData = clientInfo.AddonData;
        if (addonData == null) {
            Logger.Warn("  Addon data was null for client");

            serverInfo.ConnectionResult = ServerConnectionResult.RejectedOther;
            serverInfo.ConnectionRejectedMessage = Texts.Get("errors.server.problem");
            return;
        }

        // Construct a string that contains all addons and respective versions by mapping the items in the addon data
        var addonStringList = string.Join(", ", addonData.Select(addon => $"{addon.Identifier} v{addon.Version}"));
        Logger.Info($"  Client tries to connect with following addons: {addonStringList}");

        // If there is a mismatch between the number of networked addons of the client and the server,
        // we can immediately invalidate the request
        if (addonData.Count != AddonManager.GetNetworkedAddonData().Count) {
            Logger.Debug("  Client addons are invalid, rejected connection");

            HandleInvalidLoginAddons(serverInfo);
            return;
        }

        // Create a byte list denoting the order of the addons on the server
        var addonOrder = new List<byte>();

        foreach (var addon in addonData) {
            // Check and retrieve the server addon with the same name and version
            if (!AddonManager.TryGetNetworkedAddon(
                    addon.Identifier,
                    addon.Version,
                    out var correspondingServerAddon
                )) {
                Logger.Debug("  Client addons are invalid, rejected connection");

                // There was no corresponding server addon, so we send a login response with an invalid status
                // and the addon data that is present on the server, so the client knows what is invalid
                HandleInvalidLoginAddons(serverInfo);
                return;
            }

            if (!correspondingServerAddon.Id.HasValue) {
                continue;
            }

            // If the addon is also present on the server, we append the addon order with the correct index
            addonOrder.Add(correspondingServerAddon.Id.Value);
        }

        Logger.Debug("  Accepting client connection, preparing server info");

        // Finally after all the checks, the client is accepted, and we note that in the server info
        serverInfo.ConnectionResult = ServerConnectionResult.Accepted;
        serverInfo.AddonOrder = addonOrder.ToArray();

        serverInfo.ServerSettingsUpdate = new ServerSettingsUpdate {
            ServerSettings = InternalServerSettings
        };

        serverInfo.FullSynchronisation = FullSynchronisation;

        // Construct the player info to send to the new client in the server info
        var playerInfo = new List<ServerInfo.PlayerInfo>();

        foreach (var idPlayerDataPair in _playerData) {
            var otherId = idPlayerDataPair.Key;
            if (otherId == netServerClient.Id) {
                continue;
            }

            var otherPd = idPlayerDataPair.Value;

            playerInfo.Add(
                new ServerInfo.PlayerInfo {
                    Id = otherId,
                    Username = otherPd.Username,
                    Team = otherPd.Team,
                    SkinId = otherPd.SkinId,
                    CrestType = otherPd.CrestType
                }
            );

            // Send to the other players that this client has just connected
            NetServer.GetUpdateManagerForClient(otherId)?.AddPlayerConnectData(
                netServerClient.Id,
                clientInfo.Username
            );
        }

        serverInfo.PlayerInfos = playerInfo;

        if (FullSynchronisation) {
            // Obtain the save data for the connecting client and add it to the server info
            // A world from before may lack what a shared wish stands for
            _questManager.ApplyStorySteps();
            serverInfo.CurrentSave = ServerSaveData.GetCurrentSaveData(out var personalExcluded);
            if (_hostPresence != null) serverInfo.CurrentSave.SaveData[SaveUpdate.HostPresenceIndex] = _hostPresence;
            serverInfo.CurrentSave.SaveData[SaveUpdate.WorldIdIndex] = WorldId;
            if (!HasHostPlayer && _rollOwner.Join(netServerClient.Id)) {
                serverInfo.CurrentSave.SaveData[SaveUpdate.RollOwnerIndex] = [1];
            }

            TestEventLog.Log(
                "world_snapshot_sent",
                ("player", clientInfo.Username),
                ("count", serverInfo.CurrentSave.SaveData.Count),
                ("personalExcluded", personalExcluded)
            );
        }

        // Create new player data and store it
        var playerData = new ServerPlayerData(
            netServerClient.Id,
            uniqueIdentifier,
            clientInfo.Username,
            clientInfo.AuthKey,
            _authorizedList
        );
        _playerData[netServerClient.Id] = playerData;
        _roomRelay.OnPlayerConnect(netServerClient.UpdateManager);

        // Only changes of the map icons are passed on, so the new player is told what there is. Their own client
        // holds it until its handlers are registered
        foreach (var (otherId, otherPd) in _playerData) {
            // In a match the sides are not known yet: the icons follow once they are (OnHuntSidesChanged)
            if (otherId == netServerClient.Id || !otherPd.HasMapIcon || Worlds.InMatch) continue;

            netServerClient.UpdateManager.SetPlayerMapState(otherId, otherPd.MapPosition, otherPd.MapZone);
            TestEventLog.Log("map_state_sent", ("player", clientInfo.Username), ("of", otherPd.Username));
        }

        try {
            PlayerConnectEvent?.Invoke(playerData);
        } catch (Exception e) {
            Logger.Error($"Exception thrown while invoking PlayerConnect event:\n{e}");
        }
    }

    /// <summary>
    /// If the connecting client matches an active player identity, disconnect the old session so the new
    /// transport can take over cleanly.
    /// </summary>
    /// <param name="netServerClient">The connecting net server client.</param>
    /// <param name="clientInfo">The connection info for the new session.</param>
    /// <param name="uniqueIdentifier">The transport-level unique identifier for the new session.</param>
    private void ReplaceExistingSessionIfPresent(
        NetServerClient netServerClient,
        ClientInfo clientInfo,
        string uniqueIdentifier
    ) {
        var existingPlayer = _playerData.Values.FirstOrDefault(playerData =>
            playerData.Id != netServerClient.Id
            // Only the same auth key is the same player. Matching on the transport identifier alone would kick a
            // different player that shares an IP address (same machine or NAT) instead of rejecting a duplicate name.
            && string.Equals(playerData.AuthKey, clientInfo.AuthKey, StringComparison.OrdinalIgnoreCase)
        );

        if (existingPlayer is null)
            return;

        Logger.Warn(
            $"Replacing existing session for player '{existingPlayer.Username}' " +
            $"(ID {existingPlayer.Id}) with new connection from {uniqueIdentifier}"
        );

        ProcessPlayerDisconnect(existingPlayer.Id, reason: "replaced_session");
    }

    /// <summary>
    /// Callback method for when a client times out.
    /// </summary>
    /// <param name="id">The ID of the client.</param>
    private void OnClientTimeout(ushort id) {
        if (!_playerData.TryGetValue(id, out _)) {
            Logger.Debug($"Received timeout from unknown player with ID: {id}");
            return;
        }

        // Since the client has timed out, we can formally disconnect them
        ProcessPlayerDisconnect(id, true);
    }

    /// <summary>
    /// Execute a given action by passing the ID of each player that is in the same scene as the given
    /// scene name except for the source ID.
    /// </summary>
    /// <param name="sourceId">The ID of the source player.</param>
    /// <param name="sceneName">The name of the scene to send to.</param>
    /// <param name="dataAction">The action to execute with each ID.</param>
    private void SendDataInSameScene(ushort sourceId, string sceneName, Action<ushort> dataAction) {
        foreach (var idPlayerDataPair in _playerData) {
            // Skip sending to same ID
            if (idPlayerDataPair.Key == sourceId) {
                continue;
            }

            var otherPd = idPlayerDataPair.Value;

            // Skip sending to players who neither are in the scene nor watch it
            if (!string.Equals(otherPd.ViewedScene, sceneName)) {
                continue;
            }

            dataAction(idPlayerDataPair.Key);
        }
    }

    /// <summary>
    /// Get the ID and data pairs of all players in the given scene except for the given player.
    /// </summary>
    /// <param name="id">The ID of the player to exclude.</param>
    /// <param name="sceneName">The name of the scene.</param>
    /// <returns>A list of the other players in the scene.</returns>
    private List<KeyValuePair<ushort, ServerPlayerData>> GetOtherScenePlayers(ushort id, string sceneName) {
        var scenePlayers = new List<KeyValuePair<ushort, ServerPlayerData>>();
        foreach (var pair in _playerData) {
            if (pair.Key != id && pair.Value.CurrentScene == sceneName) {
                scenePlayers.Add(pair);
            }
        }

        return scenePlayers;
    }

    /// <summary>
    /// Try and process a given message by a given command sender as a command.
    /// </summary>
    /// <param name="commandSender">The command sender that sent the message.</param>
    /// <param name="message">The message that was sent.</param>
    /// <returns>true if the message was processed as a command, false otherwise.</returns>
    public bool TryProcessCommand(ICommandSender commandSender, string message) {
        return CommandManager.ProcessCommand(commandSender, message);
    }

    /// <summary>
    /// Callback method for when a chat message is received from a player.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="chatMessage">The ChatMessage packet data.</param>
    private void OnChatMessage(ushort id, ChatMessage chatMessage) {
        if (!_playerData.TryGetValue(id, out var playerData)) {
            Logger.Debug($"Could not process chat message from unknown player ID: {id}");
            return;
        }

        Logger.Info($"Chat from ({id}, {playerData.Username}): \"{chatMessage.Message}\"");

        if (TryProcessCommand(
                new PlayerCommandSender(
                    _authorizedList.Contains(playerData.AuthKey),
                    id,
                    NetServer.GetUpdateManagerForClient(id)
                ),
                chatMessage.Message
            )) {
            Logger.Debug("Chat message was processed as command");
            return;
        }

        var playerChatEvent = new PlayerChatEvent(playerData, chatMessage.Message);

        try {
            PlayerChatEvent?.Invoke(playerChatEvent);
        } catch (Exception e) {
            Logger.Error($"Exception thrown while invoking PlayerChat event:\n{e}");
        }

        // If the event has been cancelled, we don't proceed with sending the chat message to other players
        if (playerChatEvent.Cancelled) {
            return;
        }

        var messages = playerChatEvent.Message.Split('\n');
        foreach (var message in messages) {
            var formattedMsg = $"[{playerData.Username}]: {message}";

            foreach (var idPlayerDataPair in _playerData) {
                NetServer.GetUpdateManagerForClient(idPlayerDataPair.Key)?.AddChatMessage(formattedMsg);
            }
        }
    }

    /// <summary>
    /// Callback method for when a server settings update is received from a player.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="serverSettingsUpdate">The <see cref="ServerSettingsUpdate"/> packet data.</param>
    private void OnServerSettingsUpdate(ushort id, ServerSettingsUpdate serverSettingsUpdate) {
        if (!_playerData.TryGetValue(id, out var playerData)) {
            Logger.Debug($"Could not process server settings update from unknown player ID: {id}");
            return;
        }

        Logger.Info($"Received server settings update from ({id}, {playerData.Username})");

        if (!playerData.IsAuthorized) {
            Logger.Info("  Player is not authorized");

            SendMessage(id, Texts.Get("server_settings.answers.not_allowed"));
            NetServer.GetUpdateManagerForClient(id)?.UpdateServerSettings(InternalServerSettings);

            return;
        }

        var wanted = serverSettingsUpdate.ServerSettings.GetCopy();
        if (KeepLocked(wanted) is { } refusal) SendMessage(id, refusal);
        InternalServerSettings.SetAllProperties(wanted);
        OnUpdateServerSettings();
    }

    /// <summary>Give what the world has locked its present value again.</summary>
    /// <returns>Null if nothing of the wanted settings was locked, or why something stays.</returns>
    private string? KeepLocked(ServerSettings wanted) {
        string? refusal = null;
        foreach (var info in SettingCatalog.All) {
            var present = info.Read(InternalServerSettings);
            if (info.Read(wanted) == present || Worlds.SettingRefusal(info.Id) is not { } locked) continue;

            info.Write(wanted, present);
            refusal = locked;
        }

        return refusal;
    }

    /// <summary>
    /// A change of one setting from the settings menu. It goes through /set, so that it is checked, applied and saved
    /// in the same way, and two admins never overwrite each other's other settings.
    /// </summary>
    private void OnSettingChange(ushort id, SettingChangeData change) {
        if (!_playerData.TryGetValue(id, out var playerData)) {
            Logger.Debug($"Could not process setting change from unknown player ID: {id}");
            return;
        }

        if (change.Id.Length == 0) {
            SendSettingsAccess(id, playerData, "");
            return;
        }

        var info = SettingCatalog.Find(change.Id);
        var checkedSettings = InternalServerSettings.GetCopy();
        var refusal = !playerData.IsAuthorized ? Texts.Get("server_settings.answers.not_admin")
            : info == null ? Texts.Get("server_settings.answers.unknown")
            : Worlds.SettingRefusal(info.Id) ?? info.Write(checkedSettings, change.Value);

        if (refusal == null && !TryProcessCommand(
                new SettingsMenuSender(id), $"/set {info!.Id} {info.Read(checkedSettings)}"
            )) {
            refusal = Texts.Get("server_settings.answers.cannot_change");
        }

        TestEventLog.Log("server_setting_change", ("by", playerData.Username), ("id", change.Id),
            ("value", change.Value), ("ok", refusal == null), ("message", refusal ?? ""));
        if (refusal != null) SendSettingsAccess(id, playerData, refusal);
    }

    private void SendSettingsAccess(ushort id, ServerPlayerData playerData, string refusal) {
        NetServer.GetUpdateManagerForClient(id)?.SetSettingsAccess(playerData.IsAuthorized, refusal);
    }

    /// <summary>Somebody became an admin or stopped being one: their settings menu follows.</summary>
    private void OnAuthorizationChanged() {
        if (!NetServer.IsStarted) return;

        foreach (var pair in _playerData) SendSettingsAccess(pair.Key, pair.Value, "");
    }

    /// <summary>The sender of a /set from the menu: the player hears nothing in the chat.</summary>
    private class SettingsMenuSender(ushort id) : IPlayerCommandSender {
        public bool IsAuthorized => true;
        public CommandSenderType Type => CommandSenderType.Player;
        public ushort Id { get; } = id;

        public void SendMessage(string message) {
        }
    }

    /// <summary>
    /// Callback method for when a player setting update is received from a player. This can include changes to their
    /// team, skin, etc.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="playerSettingUpdate">The <see cref="ServerPlayerSettingUpdate"/> packet data.</param>
    private void OnPlayerSettingUpdate(ushort id, ServerPlayerSettingUpdate playerSettingUpdate) {
        if (playerSettingUpdate.UpdateTypes.Contains(PlayerSettingUpdateType.Name)) {
            ChangePlayerName(id, playerSettingUpdate.Name);
        }

        if (playerSettingUpdate.UpdateTypes.Contains(PlayerSettingUpdateType.Team)) {
            if (TryUpdatePlayerTeam(id, playerSettingUpdate.Team, out var reason)) {
                SendMessage(id, $"Team changed to '{playerSettingUpdate.Team}'");
            } else {
                SendMessage(id, reason);
            }
        }

        if (playerSettingUpdate.UpdateTypes.Contains(PlayerSettingUpdateType.Skin)) {
            if (TryUpdatePlayerSkin(id, playerSettingUpdate.SkinId, out var reason)) {
                SendMessage(id, $"Skin ID changed to '{playerSettingUpdate.SkinId}'");
            } else {
                SendMessage(id, reason);
            }
        }

        if (playerSettingUpdate.UpdateTypes.Contains(PlayerSettingUpdateType.Crest)) {
            if (!TryGetPlayerData(id, "crest update", out var playerData)) {
                return;
            }

            var crestType = playerSettingUpdate.CrestType;

            Logger.Info(
                $"Received crest update for player: ({id}, {playerData.Username}), from '{playerData.CrestType}' to '{crestType}'"
            );

            playerData.CrestType = crestType;

            foreach (var otherId in _playerData.Keys) {
                if (otherId == id) {
                    continue;
                }

                NetServer.GetUpdateManagerForClient(otherId)
                          ?.AddOtherPlayerSettingUpdateData(id, crestType: crestType);
            }
        }
    }

    /// <summary>Whether every player gets this reward from a boss, so that its message tells of it.</summary>
    private bool IsSharedReward(string rewardId) {
        lock (ServerSaveData.BossRewards) {
            return ServerSaveData.BossRewards.Any(
                kv => kv.Value.Contains(rewardId) &&
                      (InternalServerSettings.ShareBossRewards || StoryItems.IsStory(kv.Key))
            );
        }
    }

    /// <summary>
    /// Callback method for when a save update is received from a player.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="packet">The SaveUpdate packet data.</param>
    protected virtual void OnSaveUpdate(ushort id, SaveUpdate packet) {
        if (!FullSynchronisation) {
            return;
        }

        if (!_playerData.TryGetValue(id, out var playerData)) {
            Logger.Debug($"Could not process save update from unknown player ID: {id}");
            return;
        }

        if (packet.SaveDataIndex == SaveUpdate.HostPresenceIndex) {
            OnHostPresence(id, playerData, packet.Value);
            return;
        }

        // Hunters change nothing of the world, and in the lobby of a Manhunt world nobody plays in it
        if (IsHuntOutsider(id)) return;

        Logger.Debug($"Save update from ({id}, {playerData.Username}), index: {packet.SaveDataIndex}");

        // Find the properties for syncing this save update, based on whether it is a geo rock, player data or 
        // persistent bool/int item
        SaveDataMapping.VarProperties varProps;
        string? pdVarName = null;
        if (SaveDataMapping.Instance.GeoRockIndices.TryGetValue(packet.SaveDataIndex, out var persistentItemData)) {
            Logger.Debug($"  Found GeoRockData: {persistentItemData.Id}, {persistentItemData.SceneName}");

            if (!SaveDataMapping.Instance.GeoRockBools.TryGetValue(persistentItemData, out _)) {
                return;
            }

            varProps = new SaveDataMapping.VarProperties {
                Sync = true,
                SyncType = SaveDataMapping.SyncType.Server,
                IgnoreSceneHost = false,
                Class = SaveDataMapping.SaveClass.Personal
            };
        } else if (SaveDataMapping.Instance.PlayerDataIndices.TryGetValue(packet.SaveDataIndex, out pdVarName)) {
            Logger.Debug($"  Found PlayerData: {pdVarName}");

            if (!SaveDataMapping.Instance.PlayerDataVarProperties.TryGetValue(pdVarName, out varProps)) {
                return;
            }
        } else if (SaveDataMapping.Instance.PersistentBoolIndices.TryGetValue(
                       packet.SaveDataIndex,
                       out persistentItemData
                   )
                  ) {
            Logger.Debug($"  Found PersistentBoolData: {persistentItemData.Id}, {persistentItemData.SceneName}");

            if (!SaveDataMapping.Instance.PersistentBoolVarProperties.TryGetValue(persistentItemData, out varProps)) {
                return;
            }
        } else if (SaveDataMapping.Instance.PersistentIntIndices.TryGetValue(
                       packet.SaveDataIndex,
                       out persistentItemData
                   )
                  ) {
            Logger.Debug($"  Found PersistentIntData: {persistentItemData.Id}, {persistentItemData.SceneName}");

            if (!SaveDataMapping.Instance.PersistentIntVarProperties.TryGetValue(persistentItemData, out varProps)) {
                return;
            }
        } else {
            Logger.Debug("  Could not find sync props for save update");
            return;
        }

        // Personal values live in the player's own save and are never stored or relayed
        if (varProps.Class == SaveDataMapping.SaveClass.Personal) {
            Logger.Debug("  Value is personal, not storing or broadcasting");
            LogSaveUpdateRelayed(id, packet, pdVarName, persistentItemData, varProps, "rejected_personal", 0);
            return;
        }

        // Everybody's game rolls for itself, only the hosting player's roll counts
        // Without a hosting player one of the others takes that part, see RollOwner
        var sharedRoll = pdVarName != null && SaveDataMapping.SharedRolls.Contains(pdVarName);
        if (sharedRoll && !IsHostPlayer(playerData) && (HasHostPlayer || !_rollOwner.Is(id))) {
            LogSaveUpdateRelayed(id, packet, pdVarName, persistentItemData, varProps, "rejected_roll", 0);
            return;
        }

        // Validate and normalize the packet value by decoding and re-encoding it
        var normalizedValue = ValidateAndNormalizeSaveData(packet.SaveDataIndex, packet.Value, pdVarName);
        if (normalizedValue == null) {
            Logger.Warn($"Save update value validation failed for index {packet.SaveDataIndex}, rejecting update");
            return;
        }

        packet.Value = normalizedValue;

        // Only the hosting player takes world progress back: from anyone else a lower value is one that came late
        if (pdVarName != null && !sharedRoll && !IsHostPlayer(playerData) &&
            IsLowerThanStored(packet, pdVarName, varProps)) {
            Logger.Debug("  Value is lower than the stored progress, not storing or broadcasting");
            LogSaveUpdateRelayed(id, packet, pdVarName, persistentItemData, varProps, "rejected_lower", 0);
            return;
        }

        // Check whether this save update requires the player to be scene host and do the check for it. Players that
        // are not scene host may still make progress in the world (pull a lever, break a wall, pick up an item): such
        // changes are accepted from a player in the item's scene if they are new for the server.
        if (!varProps.IgnoreSceneHost && !playerData.IsSceneHost) {
            var isProgress = IsProgressUpdate(packet, pdVarName, persistentItemData, playerData, varProps);
            if (!isProgress) {
                Logger.Debug("  Player is not scene host, but should be for update, not broadcasting");
                LogSaveUpdateRelayed(
                    id, packet, pdVarName, persistentItemData, varProps, "rejected_not_scene_host", 0
                );
                return;
            }

            Logger.Debug("  Player is not scene host, but the update is progress, accepting");
        }

        if (varProps.SyncType == SaveDataMapping.SyncType.Server) {
            if (varProps.Additive) {
                if (pdVarName == null) {
                    Logger.Debug("  Cannot decode value, name for variable is null");
                    return;
                }

                object? decodedCurrentValue = null;
                var decodedDeltaValue = EncodeUtil.DecodeSaveDataValue(pdVarName, packet.Value);

                if (!ServerSaveData.GlobalSaveData.TryGetValue(packet.SaveDataIndex, out var currentValue)) {
                    Logger.Debug($"No current value is stored in the global save data for: {pdVarName}");

                    if (varProps.InitialValue != null) {
                        Logger.Debug($"  Taking initial value: {varProps.InitialValue}");
                        decodedCurrentValue = varProps.InitialValue;
                    } else {
                        Logger.Debug("  No initial value defined, using delta as absolute");
                        packet.Value = EncodeUtil.EncodeSaveDataValue(decodedDeltaValue, pdVarName);
                    }
                } else {
                    decodedCurrentValue = EncodeUtil.DecodeSaveDataValue(pdVarName, currentValue);
                }

                if (decodedCurrentValue != null) {
                    object? decodedNewValue;

                    if (decodedCurrentValue is int decodedCurrentInt && decodedDeltaValue is int decodedDeltaInt) {
                        decodedNewValue = decodedCurrentInt + decodedDeltaInt;
                    } else if (decodedCurrentValue is List<string> decodedCurrentStringList &&
                               decodedDeltaValue is IEnumerable<string> decodedDeltaStringEnum) {
                        // Loop over the delta list and add only non-duplicates
                        foreach (var str in decodedDeltaStringEnum) {
                            if (!decodedCurrentStringList.Contains(str)) {
                                decodedCurrentStringList.Add(str);
                            }
                        }

                        decodedNewValue = decodedCurrentStringList;
                    } else if (decodedCurrentValue is HashSet<string> decodedCurrentSet &&
                               decodedDeltaValue is IEnumerable<string> decodedDeltaEnum) {
                        // Loop over the delta list and add to the HashSet
                        foreach (var str in decodedDeltaEnum) {
                            decodedCurrentSet.Add(str);
                        }

                        decodedNewValue = decodedCurrentSet;
                    } else {
                        Logger.Debug($"  Type of decoded values did not match: {decodedCurrentValue.GetType()}");
                        return;
                    }

                    packet.Value = EncodeUtil.EncodeSaveDataValue(decodedNewValue, pdVarName);
                }
            }

            // Fast travel discoveries only grow: union with what the server has (the server cannot decode the type,
            // so this works on the JSON)
            if (pdVarName == "DiscoveredLocations" &&
                ServerSaveData.GlobalSaveData.TryGetValue(packet.SaveDataIndex, out var storedLocations)) {
                packet.Value = FastTravelJson.Union(storedLocations, packet.Value);
            }

            Logger.Debug("  SyncType is Server, broadcasting save update");

            // A defeat flag counts as a new kill only when the server did not have it as defeated yet
            var wasDefeated = pdVarName != null &&
                              ServerSaveData.GlobalSaveData.TryGetValue(packet.SaveDataIndex, out var previousValue) &&
                              SaveDataMapping.IsSharedDefeatValue(pdVarName, previousValue);

            var rescues = pdVarName != null && WorldEvents.Fleas.ContainsKey(pdVarName) &&
                          !(ServerSaveData.GlobalSaveData.TryGetValue(packet.SaveDataIndex, out var caught) &&
                            EncodeUtil.DecodeSaveDataValue(pdVarName, caught) is true) &&
                          EncodeUtil.DecodeSaveDataValue(pdVarName, packet.Value) is true;

            var opens = pdVarName != null && WorldEvents.Opened.ContainsKey(pdVarName) &&
                        !(ServerSaveData.GlobalSaveData.TryGetValue(packet.SaveDataIndex, out var shut) &&
                          EncodeUtil.DecodeSaveDataValue(pdVarName, shut) is true) &&
                        EncodeUtil.DecodeSaveDataValue(pdVarName, packet.Value) is true;

            var rings = pdVarName != null && NewsTables.BellShrines.Values.Contains(pdVarName) &&
                        !IsStoredTrue(pdVarName) && EncodeUtil.DecodeSaveDataValue(pdVarName, packet.Value) is true;
            if (rings) _bells.NoteSet(pdVarName!);

            lock (ServerSaveData.Lock) {
                ServerSaveData.GlobalSaveData[packet.SaveDataIndex] = packet.Value;
                ServerSaveData.Touch();
            }

            if (rescues) History.OnFleaRescued(pdVarName!, id);
            if (rings) History.OnBellRung(pdVarName!, id);

            if (opens) {
                History.OnWorldOpened(pdVarName!, id);
                Worlds.OnHuntOpened(id, WorldEvents.Opened[pdVarName!]);
            }

            // A semi-persistent scene item stays in the shared world until a player rests at a bench
            var isSemi = packet.IsSemiPersistent && pdVarName == null && persistentItemData != null;
            if (isSemi) {
                lock (ServerSaveData.Lock) {
                    ServerSaveData.SemiPersistentIndices.Add(packet.SaveDataIndex);
                    ServerSaveData.Touch();
                }
            } else if (pdVarName == null && ServerSaveData.SemiPersistentIndices.Contains(packet.SaveDataIndex)) {
                isSemi = true;
            }

            var recipients = 0;
            var recipientIds = new List<ushort>();
            foreach (var idPlayerDataPair in _playerData) {
                var otherId = idPlayerDataPair.Key;
                // For additive properties, it might happen (due to race conditions) that the resulting value needs to
                // be sent to the sender of this packet as well
                if (id == otherId && !varProps.Additive) {
                    continue;
                }

                NetServer.GetUpdateManagerForClient(otherId)?.SetSaveUpdate(packet.SaveDataIndex, packet.Value, isSemi);
                recipients++;
                recipientIds.Add(otherId);
            }

            // Boss defeat flags are world state now: everyone gets them (kept as the old test event)
            if (!wasDefeated && SaveDataMapping.IsSharedDefeatValue(pdVarName, packet.Value)) {
                // Who is in the room is taken now: they may leave, also the sender, before the message goes out
                var room = _playerData.Values
                                      .Where(p => p.Id == id || (!string.IsNullOrEmpty(playerData.CurrentScene) &&
                                                                 p.CurrentScene == playerData.CurrentScene))
                                      .Select(p => (p.Id, p.Username))
                                      .ToList();
                _chatNews.NoteBoss(playerData.CurrentScene ?? "");
                _bossDeathManager.OnBossDefeated(playerData.CurrentScene ?? "", pdVarName!);
                _fightTracker.NoteDefeated(playerData.CurrentScene ?? "", pdVarName!);
                var record = _fightTracker.RecordOf(playerData.CurrentScene ?? "");
                var fighters = _fightTracker.Winners(playerData.CurrentScene ?? "", id, pdVarName!);
                var winners = room.Concat(fighters).Select(p => p.Item1).Distinct().ToList();
                Worlds.OnBossWin(winners);
                Worlds.OnHuntBoss(pdVarName!, winners);
                if (Worlds.InMatch) {
                    // Rewards and names are for the runners only
                    room = room.Where(p => Worlds.HuntTeamOf(p.Id) == HuntTeam.Runner).ToList();
                    fighters = fighters.Where(p => Worlds.HuntTeamOf(p.Item1) == HuntTeam.Runner).ToList();
                }

                QueueBossDefeatShared(pdVarName!, id, playerData.CurrentScene, recipientIds, room, record, fighters);
            }

            LogSaveUpdateRelayed(id, packet, pdVarName, persistentItemData, varProps, "broadcast", recipients);
        }
    }

    /// <summary>
    /// Callback for when a player rested at a bench: the semi-persistent scene items (respawning enemies, cages,
    /// breakables) are removed from the stored world and reset for every other player, in any scene. Logs the
    /// test event <c>semi_reset_server</c>.
    /// </summary>
    /// <param name="id">The ID of the player that rested.</param>
    /// <param name="packet">The packet data.</param>
    protected virtual void OnSemiReset(ushort id, SemiResetData packet) {
        if (!FullSynchronisation) {
            return;
        }

        if (!_playerData.TryGetValue(id, out var playerData)) {
            Logger.Debug($"Could not process semi reset from unknown player ID: {id}");
            return;
        }

        // A hunter who rests brings nothing back for the others
        if (IsHuntOutsider(id)) return;

        var removed = ServerSaveData.RemoveSemiPersistent();
        var recipients = 0;
        foreach (var otherId in _playerData.Keys) {
            if (otherId == id) {
                continue;
            }

            NetServer.GetUpdateManagerForClient(otherId)?.SetSemiReset((ushort) System.Math.Min(removed, ushort.MaxValue));
            recipients++;
        }

        Logger.Info($"Player {playerData.Username} rested at a bench, reset {removed} semi-persistent item(s) for {recipients} player(s)");
        TestEventLog.Log(
            "semi_reset_server",
            ("player", playerData.Username),
            ("scene", playerData.CurrentScene),
            ("removed", removed),
            ("recipients", recipients)
        );

        foreach (var newer in packet.Newer) {
            OnSaveUpdate(id, newer);
        }
    }

    #region Boss defeat events

    private readonly ServerLateWins _lateWins;

    private void OnBossDecided(ushort id, string scene) {
        if (LateWins.FlagOf(scene) is { } flag) {
            _fightTracker.NoteDefeated(scene, flag);
            Worlds.OnHuntBossFelled(flag, _playerData.Values.Where(p => p.CurrentScene == scene).Select(p => p.Id).ToList());
        }

        if (!FullSynchronisation || LateWins.NeedsSharedRewards(scene) && !InternalServerSettings.ShareBossRewards) {
            return;
        }

        if (_lateWins.Report(id, scene, _fightTracker.RecordOf(scene))) {
            _fightTracker.NoteFinish(scene);
        }
    }

    private bool IsDefeatStored(string flag) {
        if (!TryResolvePlayerData(flag, null, out var index, out _, out _)) return true;

        lock (ServerSaveData.Lock) {
            return ServerSaveData.GlobalSaveData.TryGetValue(index, out var stored) &&
                   SaveDataMapping.IsSharedDefeatValue(flag, stored);
        }
    }

    /// <summary>
    /// Do for a flag that no game will write what a game's report of it does: store it, send it, name those who won.
    /// The rewards follow the flag, each game takes what it does not have yet.
    /// </summary>
    private void StoreLateWin(ServerLateWins.Win win) {
        if (!TrySetPlayerDataWorldData(win.Flag, "true", null, "late win", out var message)) {
            Logger.Warn($"Could not store the win of {win.Scene}: {message}");
            return;
        }

        var fighters = _fightTracker.Winners(win.Scene, win.Reporter, win.Flag);
        var winners = win.Room.Keys.Concat(fighters.Select(p => p.Id)).Distinct().ToList();
        Worlds.OnBossWin(winners);
        Worlds.OnHuntBoss(win.Flag, winners);
        _bossRewardManager.AnnounceDefeat(
            win.Flag, win.Room.Select(p => (p.Key, p.Value)).ToList(), win.Record, fighters, HuntersNoticedBoss()
        );
    }

    /// <summary>
    /// How long a defeat flag is held back to see whether it is part of a bulk update.
    /// </summary>
    private const int BossDefeatBurstWindowMs = 400;

    /// <summary>
    /// The most defeat flags from one player inside the window that still count as real kills. A save restore or
    /// reset (e.g. by the test harness) flips dozens of flags at once; those are not boss deaths.
    /// </summary>
    private const int BossDefeatBurstLimit = 3;

    private bool IsActThree() =>
        SaveDataMapping.Instance.PlayerDataIndices.TryGetValue("blackThreadWorld", out var index) &&
        ServerSaveData.GlobalSaveData.TryGetValue(index, out var value) && value is [1];

    /// <summary>
    /// Pending <c>boss_defeat_shared</c> events per sending player.
    /// </summary>
    private readonly Dictionary<ushort, List<(string Flag, string Scene, List<ushort> To,
        List<(ushort, string)> Room, string Record, List<(ushort, string)> Fighters)>> _pendingBossDefeats = new();

    /// <summary>
    /// Queue the <c>boss_defeat_shared</c> test event for a defeat flag that went from not defeated to defeated. The
    /// event is held back briefly: when more than <see cref="BossDefeatBurstLimit"/> flags of one player arrive
    /// inside the window it was a bulk update (save restore/reset), and none of them is logged.
    /// </summary>
    private void QueueBossDefeatShared(
        string flag, ushort from, string scene, List<ushort> to, List<(ushort, string)> room,
        string record, List<(ushort, string)> fighters
    ) {
        lock (_pendingBossDefeats) {
            if (!_pendingBossDefeats.TryGetValue(from, out var list)) {
                list = [];
                _pendingBossDefeats[from] = list;

                System.Threading.Tasks.Task.Delay(BossDefeatBurstWindowMs).ContinueWith(_ => {
                    List<(string Flag, string Scene, List<ushort> To, List<(ushort, string)> Room, string Record,
                        List<(ushort, string)> Fighters)> batch;
                    lock (_pendingBossDefeats) {
                        batch = _pendingBossDefeats[from];
                        _pendingBossDefeats.Remove(from);
                    }

                    if (batch.Count > BossDefeatBurstLimit) {
                        Logger.Debug($"Ignoring bulk update of {batch.Count} boss defeat flags from {from}");
                        return;
                    }

                    foreach (var (batchFlag, batchScene, batchTo, batchRoom, batchRecord, batchFighters) in batch) {
                        // Asked only now: the word of the act may come after that of the flag
                        if (Game.World.ActThreeSetup.Is(batchFlag, batchScene, IsActThree())) {
                            TestEventLog.Log("boss_defeat_act_setup", ("from", from), ("flag", batchFlag));
                            continue;
                        }

                        _bossRewardManager.AnnounceDefeat(
                            batchFlag, batchRoom, batchRecord, batchFighters, HuntersNoticedBoss()
                        );
                        TestEventLog.Log(
                            "boss_defeat_shared",
                            ("flag", batchFlag),
                            ("from", from),
                            ("scene", batchScene),
                            ("to", batchTo),
                            ("world", true)
                        );
                    }
                });
            }

            list.Add((flag, scene, to, room, record, fighters));
        }
    }

    #endregion

    #region World data (test command)

    /// <summary>
    /// Whether a PlayerData variable is a player's own, so that only that player's game holds it. One the mapping does
    /// not know counts as such when a player is named.
    /// </summary>
    internal static bool IsPersonalValue(string name, bool playerNamed) =>
        SaveDataMapping.Instance.PlayerDataVarProperties.TryGetValue(name, out var properties)
            ? properties.Class == SaveDataMapping.SaveClass.Personal
            : playerNamed;

    /// <summary>
    /// Read (<paramref name="value"/> null) or set a personal PlayerData variable in the game of a player. The server
    /// stores nothing; <paramref name="reply"/> gets what that game answers.
    /// </summary>
    internal void AskPersonalValue(string name, string? value, ServerPlayerData? player, string by, Action<string> reply) {
        var op = value == null ? "get" : "set";
        if (player == null) {
            var message = $"PlayerData '{name}' is personal: name the player, /wd {op} pd {name}" +
                          (value == null ? " <player>" : " <value> <player>");
            LogWorldData(op, "playerData", null, name, value, null, null, by, false, message);
            reply(message);
            return;
        }

        var request = new PersonalRequest { By = by };
        if (value == null) {
            request.Get = name;
        } else {
            request.Set = name;
            request.Value = value;
        }

        Worlds.Ask(player.Id, request, text => {
            var message = $"{player.Username}: {text}";
            LogWorldData(op, "playerData", null, name, value, null, "Personal", by, true, message, player.Id);
            reply(message);
        });
    }

    /// <summary>
    /// Remove the entity state (hp, last known status) the server stores for a scene. The server normally keeps it
    /// while anyone is in the scene, so a fight that is restarted in the same scene would start with the old state
    /// (e.g. a dead boss). Players in the scene keep their live objects, only the stored state is dropped.
    /// </summary>
    /// <param name="scene">The scene name, or "all" for every scene.</param>
    /// <param name="by">Who requested the reset, for logging.</param>
    /// <param name="message">A description of the result.</param>
    /// <returns>True if the command was valid.</returns>
    internal bool TryResetEntityData(string scene, string by, out string message) {
        var removed = 0;
        foreach (var key in _entityData.Keys) {
            if ((scene == "all" || key.Scene == scene) && _entityData.TryRemove(key, out _)) {
                removed++;
            }
        }

        message = $"Cleared stored entity state of {removed} entit{(removed == 1 ? "y" : "ies")} in {scene}";
        LogWorldData("reset", "entities", scene, scene, removed, null, null, by, true, message);
        return true;
    }

    /// <summary>
    /// Get the value the server stores for a persistent item (persistent bool/int or geo rock).
    /// </summary>
    /// <param name="scene">The base scene name of the item.</param>
    /// <param name="id">The ID (game object name) of the item.</param>
    /// <param name="message">A description of the result.</param>
    /// <returns>True if the item is known.</returns>
    internal bool TryGetPersistentWorldData(string scene, string id, out string message) {
        if (!TryResolvePersistentItem(scene, id, out var index, out var kind, out var syncType, out message)) {
            LogWorldData("get", "persistent", scene, id, null, null, null, null, false, message);
            return false;
        }

        object? value = null;
        if (syncType == SaveDataMapping.SyncType.Server) {
            if (ServerSaveData.GlobalSaveData.TryGetValue(index, out var stored)) {
                value = DecodePersistent(kind, stored);
            }

            message = $"{kind} {scene}/{id} (Server) = {FormatWorldValue(value)}";
        } else {
            var values = _playerData.Values
                                    .Select(p => ServerSaveData.PlayerSaveData.TryGetValue(p.AuthKey, out var save) &&
                                                 save.TryGetValue(index, out var stored)
                                        ? $"{p.Username}={FormatWorldValue(DecodePersistent(kind, stored))}"
                                        : $"{p.Username}=unset");
            message = $"{kind} {scene}/{id} (Player): {string.Join(", ", values)}";
        }

        LogWorldData("get", "persistent", scene, id, value, null, syncType.ToString(), null, true, message);
        return true;
    }

    /// <summary>
    /// Set the value the server stores for a persistent item and send it to the clients (all players for a Server
    /// item, every online player for a Player item).
    /// </summary>
    /// <param name="scene">The base scene name of the item.</param>
    /// <param name="id">The ID (game object name) of the item.</param>
    /// <param name="valueText">The value: true/false for bools, an integer for ints and geo rocks.</param>
    /// <param name="by">Who requested the change, for logging.</param>
    /// <param name="message">A description of the result.</param>
    /// <returns>True if the value was set.</returns>
    internal bool TrySetPersistentWorldData(string scene, string id, string valueText, string by, out string message) {
        if (!TryResolvePersistentItem(scene, id, out var index, out var kind, out var syncType, out message)) {
            LogWorldData("set", "persistent", scene, id, valueText, null, null, by, false, message);
            return false;
        }

        byte encoded;
        if (kind == "bool") {
            if (!TryParseBool(valueText, out var boolValue)) {
                message = $"'{valueText}' is not a bool (true/false)";
                LogWorldData("set", "persistent", scene, id, valueText, null, syncType.ToString(), by, false, message);
                return false;
            }

            encoded = (byte) (boolValue ? 1 : 0);
        } else {
            var min = kind == "int" ? -1 : 0;
            var max = kind == "int" ? 254 : 255;
            if (!int.TryParse(valueText, out var intValue) || intValue < min || intValue > max) {
                message = $"'{valueText}' is not an integer from {min} to {max}";
                LogWorldData("set", "persistent", scene, id, valueText, null, syncType.ToString(), by, false, message);
                return false;
            }

            encoded = intValue == -1 ? (byte) 255 : (byte) intValue;
        }

        byte[] value = [encoded];
        object? previous = null;

        if (syncType == SaveDataMapping.SyncType.Server) {
            if (ServerSaveData.GlobalSaveData.TryGetValue(index, out var stored)) {
                previous = DecodePersistent(kind, stored);
            }

            lock (ServerSaveData.Lock) {
                ServerSaveData.GlobalSaveData[index] = value;
                ServerSaveData.Touch();
            }

            foreach (var playerId in _playerData.Keys) {
                NetServer.GetUpdateManagerForClient(playerId)?.SetSaveUpdate(index, value);
            }
        } else {
            foreach (var player in _playerData.Values) {
                SetPlayerSaveValue(player, index, value);
            }
        }

        var decoded = DecodePersistent(kind, value);
        message = $"Set {kind} {scene}/{id} ({syncType}) to {FormatWorldValue(decoded)}";
        LogWorldData("set", "persistent", scene, id, decoded, previous, syncType.ToString(), by, true, message);
        return true;
    }

    /// <summary>
    /// Get the value the server stores for a PlayerData variable (globally, or for the given player for Player
    /// variables).
    /// </summary>
    /// <param name="name">The PlayerData variable name.</param>
    /// <param name="player">The player for Player variables, or null.</param>
    /// <param name="message">A description of the result.</param>
    /// <returns>True if the variable is known.</returns>
    internal bool TryGetPlayerDataWorldData(string name, ServerPlayerData? player, out string message) {
        if (!TryResolvePlayerData(name, player, out var index, out var varProps, out message)) {
            LogWorldData("get", "playerData", null, name, null, null, null, null, false, message);
            return false;
        }

        var stored = GetStoredPlayerDataValue(index, varProps, player);
        var value = stored != null ? EncodeUtil.DecodeSaveDataValue(name, stored) : null;
        var owner = varProps.SyncType == SaveDataMapping.SyncType.Player ? $" for {player!.Username}" : "";
        message = $"PlayerData {name} ({varProps.SyncType}){owner} = {FormatWorldValue(value)}";

        LogWorldData(
            "get", "playerData", null, name, FormatWorldValue(value), null, varProps.SyncType.ToString(), null, true,
            message, player?.Id
        );
        return true;
    }

    /// <summary>
    /// Set the value the server stores for a PlayerData variable and send it to the affected clients. Supports bool,
    /// int, float and string variables.
    /// </summary>
    /// <param name="name">The PlayerData variable name.</param>
    /// <param name="valueText">The value.</param>
    /// <param name="player">The player for Player variables, or null.</param>
    /// <param name="by">Who requested the change, for logging.</param>
    /// <param name="message">A description of the result.</param>
    /// <returns>True if the value was set.</returns>
    internal bool TrySetPlayerDataWorldData(
        string name,
        string valueText,
        ServerPlayerData? player,
        string by,
        out string message
    ) {
        if (!TryResolvePlayerData(name, player, out var index, out var varProps, out message)) {
            LogWorldData("set", "playerData", null, name, valueText, null, null, by, false, message);
            return false;
        }

        object? value = null;
        switch (varProps.VarType) {
            case "System.Boolean" when TryParseBool(valueText, out var boolValue):
                value = boolValue;
                break;
            case "System.Int32" when int.TryParse(valueText, out var intValue):
                value = intValue;
                break;
            case "System.Single" when float.TryParse(
                valueText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
                out var floatValue
            ):
                value = floatValue;
                break;
            case "System.String":
                value = valueText;
                break;
        }

        if (value == null) {
            message = $"Cannot set {name} ({varProps.VarType}) to '{valueText}'";
            LogWorldData(
                "set", "playerData", null, name, valueText, null, varProps.SyncType.ToString(), by, false, message
            );
            return false;
        }

        var stored = GetStoredPlayerDataValue(index, varProps, player);
        var previous = stored != null ? FormatWorldValue(EncodeUtil.DecodeSaveDataValue(name, stored)) : null;
        var encoded = EncodeUtil.EncodeSaveDataValue(value, name);

        if (varProps.SyncType == SaveDataMapping.SyncType.Server) {
            lock (ServerSaveData.Lock) {
                ServerSaveData.GlobalSaveData[index] = encoded;
                ServerSaveData.Touch();
            }

            foreach (var playerId in _playerData.Keys) {
                NetServer.GetUpdateManagerForClient(playerId)?.SetSaveUpdate(index, encoded);
            }
        } else {
            SetPlayerSaveValue(player!, index, encoded);
        }

        var owner = varProps.SyncType == SaveDataMapping.SyncType.Player ? $" for {player!.Username}" : "";
        message = $"Set PlayerData {name} ({varProps.SyncType}){owner} to {FormatWorldValue(value)}";
        LogWorldData(
            "set", "playerData", null, name, FormatWorldValue(value), previous, varProps.SyncType.ToString(), by,
            true, message, player?.Id
        );
        return true;
    }

    /// <summary>
    /// Find the save data index and kind of a persistent item.
    /// </summary>
    private bool TryResolvePersistentItem(
        string scene,
        string id,
        out ushort index,
        out string kind,
        out SaveDataMapping.SyncType syncType,
        out string message
    ) {
        // "Id|int" names the int of an object that has a bool with the same ID as well
        const string intSuffix = "|int";
        var onlyInt = id.EndsWith(intSuffix);
        if (onlyInt) id = id.Substring(0, id.Length - intSuffix.Length);

        var mapping = SaveDataMapping.Instance;
        var key = new PersistentItemKey { Id = id, SceneName = scene };
        message = "";
        syncType = SaveDataMapping.SyncType.Server;
        index = 0;

        if (!onlyInt && mapping.PersistentBoolIndices.TryGetValue(key, out index)) {
            kind = "bool";
            if (mapping.PersistentBoolVarProperties.TryGetValue(key, out var props)) {
                syncType = props.SyncType;
            }

            return true;
        }

        if (mapping.PersistentIntIndices.TryGetValue(key, out index)) {
            kind = "int";
            if (mapping.PersistentIntVarProperties.TryGetValue(key, out var props)) {
                syncType = props.SyncType;
            }

            return true;
        }

        if (mapping.GeoRockIndices.TryGetValue(key, out index)) {
            kind = "geoRock";
            return true;
        }

        kind = "";
        message = $"No synced persistent item '{id}' in scene '{scene}'";
        return false;
    }

    /// <summary>
    /// Find the save data index and properties of a PlayerData variable; Player variables need a player.
    /// </summary>
    private bool TryResolvePlayerData(
        string name,
        ServerPlayerData? player,
        out ushort index,
        out SaveDataMapping.VarProperties varProps,
        out string message
    ) {
        var mapping = SaveDataMapping.Instance;
        message = "";
        index = 0;

        if (!mapping.PlayerDataVarProperties.TryGetValue(name, out varProps!) ||
            !mapping.PlayerDataIndices.TryGetValue(name, out index)) {
            message = $"No synced PlayerData variable '{name}'";
            return false;
        }

        if (varProps.Class == SaveDataMapping.SaveClass.Personal) {
            message = $"PlayerData '{name}' is personal ({varProps.Class}): it is not synced or stored by the server";
            return false;
        }

        if (varProps.SyncType == SaveDataMapping.SyncType.Player && player == null) {
            message = $"PlayerData '{name}' is per player, give a player name";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Get the stored encoded value of a PlayerData variable, or null if the server has none.
    /// </summary>
    private byte[]? GetStoredPlayerDataValue(
        ushort index,
        SaveDataMapping.VarProperties varProps,
        ServerPlayerData? player
    ) {
        if (varProps.SyncType == SaveDataMapping.SyncType.Server) {
            return ServerSaveData.GlobalSaveData.TryGetValue(index, out var stored) ? stored : null;
        }

        return player != null &&
               ServerSaveData.PlayerSaveData.TryGetValue(player.AuthKey, out var save) &&
               save.TryGetValue(index, out var playerStored)
            ? playerStored
            : null;
    }

    /// <summary>
    /// Store a player specific value and send it to that player.
    /// </summary>
    private void SetPlayerSaveValue(ServerPlayerData player, ushort index, byte[] value) {
        if (!ServerSaveData.PlayerSaveData.TryGetValue(player.AuthKey, out var save)) {
            save = new Dictionary<ushort, byte[]>();
            ServerSaveData.PlayerSaveData[player.AuthKey] = save;
        }

        save[index] = value;
        NetServer.GetUpdateManagerForClient(player.Id)?.SetSaveUpdate(index, value);
    }

    /// <summary>
    /// Decode an encoded persistent item value.
    /// </summary>
    private static object? DecodePersistent(string kind, byte[] value) {
        if (value.Length == 0) {
            return null;
        }

        return kind switch {
            "bool" => value[0] == 1,
            "int" => value[0] == 255 ? -1 : value[0],
            _ => (int) value[0]
        };
    }

    /// <summary>
    /// Format a value for command replies and events.
    /// </summary>
    private static object? FormatWorldValue(object? value) {
        return value == null ? "unset" : SaveUpdateEventLog.FormatValue(value);
    }

    /// <summary>
    /// Parse a bool from true/false, 1/0, on/off or yes/no.
    /// </summary>
    private static bool TryParseBool(string text, out bool value) {
        switch (text.ToLowerInvariant()) {
            case "true" or "1" or "on" or "yes":
                value = true;
                return true;
            case "false" or "0" or "off" or "no":
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }

    /// <summary>
    /// Log the test event <c>world_data</c>.
    /// </summary>
    private static void LogWorldData(
        string action,
        string kind,
        string? scene,
        string id,
        object? value,
        object? previous,
        string? syncType,
        string? by,
        bool ok,
        string message,
        ushort? player = null
    ) {
        TestEventLog.Log(
            "world_data",
            ("action", action),
            ("kind", kind),
            ("scene", scene),
            ("id", id),
            ("value", value),
            ("previous", previous),
            ("syncType", syncType),
            ("player", player),
            ("by", by),
            ("ok", ok),
            ("message", message)
        );
    }

    #endregion

    /// <summary>The save host's personal values that decide whether a boss is there, see BossPresence.</summary>
    private byte[]? _hostPresence;

    /// <summary>
    /// See <see cref="SaveUpdate.WorldIdIndex"/>. A new one for every run unless the server knows its world: a
    /// dedicated server keeps the world no longer than it runs.
    /// </summary>
    protected byte[] WorldId = Guid.NewGuid().ToByteArray();

    /// <summary>Connect the world manager to the players and the network.</summary>
    private ServerWorldManager CreateWorldManager() {
        var worlds = new ServerWorldManager(
            ServerSaveData, NetServer.SendWorldMessage, SendMessage,
            (id, status) => NetServer.GetUpdateManagerForClient(id)?.AddRunStatus(status)
        ) {
            Settings = InternalServerSettings, Locate = LocatePlayer,
            Viewed = id => _playerData.TryGetValue(id, out var viewer) ? viewer.ViewedScene : null, InBossFight = IsInFight, InRealFight = IsInRealFight,
            Zones = id => _playerData.TryGetValue(id, out var p) && p.Whereabouts is { } at && at.Scene == p.CurrentScene
                ? (at.Zone, at.MapZone)
                : ("", ""),
            SendHunt = (id, message) => NetServer.GetUpdateManagerForClient(id)?.AddHuntMessage(message)
        };
        worlds.SettingsChanged += OnUpdateServerSettings;
        worlds.NewGameStarted += OnNewGameStarted;
        worlds.HuntSidesChanged += OnHuntSidesChanged;
        worlds.DifficultyChosen += (id, profile) => _difficultyManager.Set(id, profile);
        worlds.RunDeath += OnRunDeath;
        worlds.RunWake += OnRunWake;
        worlds.Opened += id => {
            WorldId = id;
            OnUpdateServerSettings();
        };
        worlds.StopRequired += Stop;
        worlds.WorldTaken += OnWorldTaken;
        PlayerConnectEvent += player => {
            var data = (ServerPlayerData) player;
            worlds.OnPlayerConnect(
                data.Id, data.Username, data.AuthKey, IsHostPlayer(data), () => data.IsAuthorized
            );
        };
        PlayerDisconnectEvent += player => worlds.OnPlayerLeave(player.Id);
        NetServer.ClientRegisteredEvent += worlds.OnPlayerReady;
        NetServer.WorldMessageEvent += worlds.OnMessage;
        return worlds;
    }

    /// <summary>Whether the player is in a boss fight right now.</summary>
    private bool IsInFight(ushort id) =>
        _playerData.TryGetValue(id, out var p) && p.CurrentScene.Length > 0 &&
        (_teleportManager.IsInBossFight(p) || _bossDeathManager.FightOf(id).Fighting ||
         _fightTracker.IsFightRunning(p.CurrentScene) && !_fightTracker.IsFallen(p.CurrentScene, id));

    /// <summary>
    /// As <see cref="IsInFight"/> without the games' word that a boss lives in the room, which a sleeping one gives too:
    /// for binding a body. The game of who binds looks for an awake boss itself.
    /// </summary>
    private bool IsInRealFight(ushort id) =>
        _playerData.TryGetValue(id, out var p) && p.CurrentScene.Length > 0 &&
        (_bossDeathManager.FightOf(id).Fighting ||
         _fightTracker.IsFightRunning(p.CurrentScene) && !_fightTracker.IsFallen(p.CurrentScene, id));

    /// <summary>The world went on with the copy of a joining player: tell everybody, the joining one too.</summary>
    private void OnWorldTaken(IReadOnlyCollection<KeyValuePair<ushort, byte[]>> values) {
        foreach (var id in _playerData.Keys) {
            var manager = NetServer.GetUpdateManagerForClient(id);
            foreach (var value in values) manager?.SetSaveUpdate(value.Key, value.Value);
        }

        _bossRewardManager.SendAgain();
        _questManager.SendAgain();
        // Its settings too
        OnUpdateServerSettings();
    }

    /// <summary>Keep the values of the save host and pass them on. Nothing of it is part of the world.</summary>
    private void OnHostPresence(ushort id, ServerPlayerData sender, byte[] value) {
        if (!IsHostPlayer(sender)) return;

        _hostPresence = value;
        var recipients = 0;
        foreach (var otherId in _playerData.Keys) {
            if (otherId == id) continue;

            NetServer.GetUpdateManagerForClient(otherId)?.SetSaveUpdate(SaveUpdate.HostPresenceIndex, value);
            recipients++;
        }

        TestEventLog.Log("boss_presence_relayed", ("recipients", recipients));
    }

    /// <summary>Whether this player runs the server. A dedicated server has no such player.</summary>
    protected virtual bool IsHostPlayer(ServerPlayerData playerData) => false;

    /// <summary>Whether the server is run by one of its players.</summary>
    protected virtual bool HasHostPlayer => false;

    /// <summary>Who rolls for everybody on a server without a hosting player.</summary>
    private readonly RollOwner _rollOwner = new();

    /// <summary>
    /// Whether a world PlayerData value takes back stored progress: a bool that became false, a counter that only
    /// grows and went down, a set once value that was cleared.
    /// </summary>
    private bool IsLowerThanStored(SaveUpdate packet, string pdVarName, SaveDataMapping.VarProperties varProps) {
        if (varProps.Additive ||
            !ServerSaveData.GlobalSaveData.TryGetValue(packet.SaveDataIndex, out var stored)) {
            return false;
        }

        try {
            return (EncodeUtil.DecodeSaveDataValue(pdVarName, packet.Value),
                    EncodeUtil.DecodeSaveDataValue(pdVarName, stored)) switch {
                (false, true) => true,
                (int value, int known) => varProps.Merge == "max" && value < known,
                (float value, float known) => varProps.Merge == "setonce" && value == 0f && known != 0f ||
                                              varProps.Merge == "max" && value < known,
                _ => false
            };
        } catch (Exception) {
            return false;
        }
    }

    /// <summary>
    /// Whether a save update from a player that is not scene host is progress that should be accepted: a persistent
    /// bool that becomes true, a persistent int that increases, a geo rock with fewer hits left, or a PlayerData bool
    /// that becomes true, compared to the value the server has. Persistent items are only accepted from a player in
    /// the item's scene.
    /// </summary>
    /// <param name="packet">The save update with the normalized value.</param>
    /// <param name="pdVarName">The PlayerData variable name, or null for persistent items.</param>
    /// <param name="persistentItemData">The persistent item key, or null for PlayerData.</param>
    /// <param name="playerData">The sending player.</param>
    /// <param name="varProps">The sync properties.</param>
    /// <returns>True if the update is progress.</returns>
    private bool IsProgressUpdate(
        SaveUpdate packet,
        string? pdVarName,
        PersistentItemKey? persistentItemData,
        ServerPlayerData playerData,
        SaveDataMapping.VarProperties varProps
    ) {
        var index = packet.SaveDataIndex;
        var value = packet.Value;
        if (value.Length == 0) {
            return false;
        }

        byte[]? stored = null;
        if (varProps.SyncType == SaveDataMapping.SyncType.Server) {
            ServerSaveData.GlobalSaveData.TryGetValue(index, out stored);
        } else if (ServerSaveData.PlayerSaveData.TryGetValue(playerData.AuthKey, out var playerSave)) {
            playerSave.TryGetValue(index, out stored);
        }

        if (pdVarName != null) {
            object? decoded;
            object? storedDecoded = null;
            try {
                decoded = EncodeUtil.DecodeSaveDataValue(pdVarName, value);
                if (stored != null) {
                    storedDecoded = EncodeUtil.DecodeSaveDataValue(pdVarName, stored);
                }
            } catch (Exception) {
                return false;
            }

            return decoded is true && storedDecoded is not true;
        }

        // The item's scene is the base scene name; the player's scene may have a sub scene suffix
        var playerScene = playerData.CurrentScene;
        if (persistentItemData is null ||
            (playerScene != persistentItemData.SceneName &&
             !playerScene.StartsWith(persistentItemData.SceneName + "_", StringComparison.OrdinalIgnoreCase))) {
            return false;
        }

        if (SaveDataMapping.Instance.PersistentBoolIndices.ContainsSecond(index)) {
            return value[0] == 1 && (stored == null || stored.Length == 0 || stored[0] != 1);
        }

        // Persistent ints use 255 for -1
        static int ToInt(byte b) => b == 255 ? -1 : b;

        if (SaveDataMapping.Instance.GeoRockIndices.ContainsSecond(index)) {
            return stored == null || stored.Length == 0 || value[0] < stored[0];
        }

        if (SaveDataMapping.Instance.PersistentIntIndices.ContainsSecond(index)) {
            return stored == null || stored.Length == 0 || ToInt(value[0]) > ToInt(stored[0]);
        }

        return false;
    }

    /// <summary>
    /// Log the rate limited test event <c>save_update_relayed</c> for a processed save update.
    /// </summary>
    /// <param name="id">The ID of the player that sent the update.</param>
    /// <param name="packet">The save update packet (with the normalized value if it was accepted).</param>
    /// <param name="pdVarName">The PlayerData variable name, or null for persistent items.</param>
    /// <param name="persistentItemData">The persistent item key, or null for PlayerData.</param>
    /// <param name="varProps">The sync properties of the value.</param>
    /// <param name="outcome">What the server did with the update.</param>
    /// <param name="recipients">The number of clients the update was sent to.</param>
    private void LogSaveUpdateRelayed(
        ushort id,
        SaveUpdate packet,
        string? pdVarName,
        PersistentItemKey? persistentItemData,
        SaveDataMapping.VarProperties varProps,
        string outcome,
        int recipients
    ) {
        object? value;
        if (pdVarName != null) {
            try {
                value = packet.Value.Length <= 32
                    ? SaveUpdateEventLog.FormatValue(EncodeUtil.DecodeSaveDataValue(pdVarName, packet.Value))
                    : $"byte[{packet.Value.Length}]";
            } catch (Exception) {
                value = $"byte[{packet.Value.Length}]";
            }
        } else {
            value = packet.Value.Length > 0 ? packet.Value[0] : null;
        }

        SaveUpdateEventLog.Relayed.Log(
            ("index", packet.SaveDataIndex),
            ("key", pdVarName ?? persistentItemData?.Id),
            ("scene", persistentItemData?.SceneName),
            ("value", value),
            ("from", id),
            ("syncType", varProps.SyncType.ToString()),
            ("outcome", outcome),
            ("recipients", recipients)
        );
    }

    /// <summary>
    /// Validates and normalizes the incoming save data packet value by decoding and re-encoding it.
    /// </summary>
    /// <remarks>
    /// This sanitization step prevents server and client-side corruption by:
    /// <list type="bullet">
    /// <item>
    /// <description><b>Sanitization:</b> Decoding the byte payload against the expected schema/serializer type to ensure the data is well-formed.</description>
    /// </item>
    /// <item>
    /// <description><b>Normalization:</b> Re-encoding the parsed object to ensure a standardized binary layout before persisting or broadcasting.</description>
    /// </item>
    /// <item>
    /// <description><b>Fail-Safe Protection:</b> Catching serialization errors early so malformed inputs are discarded instead of corrupting save state files.</description>
    /// </item>
    /// </list>
    /// </remarks>
    /// <param name="index">The mapped save data index corresponding to the variable or persistent item.</param>
    /// <param name="value">The raw encoded byte array value received from the player.</param>
    /// <param name="pdVarName">The PlayerData variable name, or null if the index represents a persistent item.</param>
    /// <returns>A normalized byte array representing the validated value if successful; otherwise, <c>null</c>.</returns>
    private byte[]? ValidateAndNormalizeSaveData(ushort index, byte[] value, string? pdVarName) {
        try {
            if (pdVarName != null) {
                // PlayerData variable
                var decoded = EncodeUtil.DecodeSaveDataValue(pdVarName, value);
                return EncodeUtil.EncodeSaveDataValue(decoded, pdVarName);
            }

            // Persistent items (GeoRock, PersistentBool, PersistentInt)
            if (SaveDataMapping.Instance.GeoRockIndices.ContainsSecond(index)) {
                if (value.Length < 1) return null;
                return [value[0]];
            }

            if (SaveDataMapping.Instance.PersistentBoolIndices.ContainsSecond(index)) {
                if (value.Length < 1) return null;
                return [(byte) (value[0] == 1 ? 1 : 0)];
            }

            if (SaveDataMapping.Instance.PersistentIntIndices.ContainsSecond(index)) {
                if (value.Length < 1) return null;
                return [value[0]];
            }
        } catch (Exception e) {
            Logger.Warn($"Failed to validate and normalize save data for index {index}: {e}");
        }

        return null;
    }

    #endregion

    #region IServerManager methods

    /// <inheritdoc />
    public IServerPlayer? GetPlayer(ushort id) {
        return TryGetPlayer(id, out var player) ? player : null;
    }

    /// <inheritdoc />
    public bool TryGetPlayer(ushort id, [MaybeNullWhen(false)] out IServerPlayer player) {
        var found = _playerData.TryGetValue(id, out var playerData);
        player = playerData;

        return found;
    }

    /// <summary>
    /// Check whether a given string message is valid for sending over the network.
    /// </summary>
    /// <param name="message">The string message to check.</param>
    /// <exception cref="ArgumentException">Thrown if the message is null, exceeds the max length or contains
    /// invalid characters.</exception>
    private void CheckValidMessage(string message) {
        if (message == null) {
            throw new ArgumentException("Message cannot be null");
        }

        if (message.Length > ChatMessage.MaxMessageLength) {
            throw new ArgumentException($"Message length exceeds max length of {ChatMessage.MaxMessageLength}");
        }
    }

    /// <inheritdoc />
    public void SendMessage(ushort id, string message) {
        CheckValidMessage(message);

        var updateManager = NetServer.GetUpdateManagerForClient(id);

        // Break message up in parts denoted by newline
        var messages = message.Split('\n');
        foreach (var line in messages) {
            updateManager?.AddChatMessage(line);
        }
    }

    /// <inheritdoc />
    public void SendMessage(IServerPlayer player, string message) {
        if (player == null) {
            throw new ArgumentException("Player cannot be null");
        }

        SendMessage(player.Id, message);
    }

    /// <inheritdoc />
    public void BroadcastMessage(string message) {
        CheckValidMessage(message);

        foreach (var player in _playerData.Values) {
            SendMessage(player.Id, message);
        }
    }

    /// <inheritdoc />
    public void DisconnectPlayer(ushort id, DisconnectReason reason) {
        if (!_playerData.TryGetValue(id, out _)) {
            throw new ArgumentException("There is no player connected with the given ID");
        }

        InternalDisconnectPlayer(id, reason);
    }

    /// <inheritdoc />
    public void ApplyServerSettings(ServerSettings serverSettings) {
        if (serverSettings == null) {
            throw new ArgumentException("Cannot apply null ServerSettings", nameof(serverSettings));
        }

        // If these ServerSettings instances are equal in value, we can immediately return
        if (InternalServerSettings.Equals(serverSettings)) {
            return;
        }

        // Set all properties of the given instance and then call the OnUpdate method to network the changes
        var wanted = serverSettings.GetCopy();
        if (KeepLocked(wanted) is { } refusal) Logger.Warn($"Not all server settings were applied: {refusal}");
        InternalServerSettings.SetAllProperties(wanted);
        OnUpdateServerSettings();
    }

    /// <summary>
    /// Expose the set of registered server commands (aliases collapsed) for helpers like HelpCommand.
    /// </summary>
    public IEnumerable<IServerCommand> GetRegisteredCommands() {
        return CommandManager.GetRegisteredCommands();
    }

    #endregion
}
