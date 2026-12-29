// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.History;
using SSMP.Game.Client.Hunt;
using SSMP.Game.Client.Save;
using SSMP.Game.Server;
using SSMP.Game.Server.World;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.World;

/// <summary>
/// The client side of the world-bound saves (docs/design/world-bound-saves.md): the host opens a world, every player
/// (the host too) picks a character of it, the character is loaded into the slot of world sessions, every save of the
/// game goes to the server, and the copies of the world are kept.
/// </summary>
internal partial class WorldSession {
    /// <summary>The slot of the folder of world sessions that every character is played from.</summary>
    private const int Slot = 1;

    private const string FolderFailed = "Your worlds cannot be opened. The game's log says why.";
    private const string Unsupported = "Multiplayer worlds do not work on this system.";

    private const string OlderOnServer =
        "The server you are connecting to has an older version of a save file you have. " +
        "Your newer save will be preserved.";

    private const float ListTimeout = 15f;
    private const float AnswerTimeout = 15f;
    private const float SwapTimeout = 10f;
    private const float LeaveTimeout = 5f;

    private readonly NetClient _netClient;
    private readonly SaveManager _saveManager;
    private readonly UiManager _uiManager;
    private readonly ModSettings _modSettings;
    private readonly Action _disconnect;
    private readonly Func<bool> _takesPartInEnding;
    private readonly Action _characterLoaded;

    private IWorldUi? _testUi;

    private enum State {
        None,
        WaitingForList,
        /// <summary>A world with rules: whether it is a match says the state of the server, which may still come.</summary>
        WaitingForRules,
        /// <summary>A Manhunt world, no character picked: the lobby, or a match that has none for this player.</summary>
        InLobby,
        OfferingCopy,
        Picking,
        WaitingForPick,
        OfferingCache,
        Loading,
        Playing
    }

    private State _state = State.None;

    /// <summary>Counts the sessions, so that a wait of an earlier one does nothing.</summary>
    private int _session;

    private bool _isHost;
    private string _username = "";
    private CharacterList? _list;

    /// <summary>World and character of the last pick. Kept after the session ends, for the save on the way out.</summary>
    private string _worldId = "";

    private string _characterId = "";
    private CharacterPickResult? _picked;

    /// <summary>The gamemode of the world of this session, Standard without one.</summary>
    public Gamemode Gamemode => _picked?.Gamemode ?? Gamemode.Standard;

    /// <summary>The rules of the world of this session, null in a Standard world. Those of runners in a match.</summary>
    public WorldRules? Rules => Gamemode == Gamemode.Manhunt ? HuntLink.Current.Rules.ForRunners() : _picked?.Rules;

    /// <summary>The world and the character of the last pick.</summary>
    public string WorldId => _worldId;

    public string CharacterId => _characterId;

    /// <summary>Whether the game holds a character of a world.</summary>
    public bool HoldsCharacter => IsCharacterActive;

    /// <summary>The server has given out a character; it is loaded next.</summary>
    public event Action<CharacterPickResult>? CharacterPicked;

    /// <summary>The data of the character, just before the game loads it (or just after it made a new one).</summary>
    public event Action<PlayerData>? CharacterLoading;

    /// <summary>The character is loaded; what it gets to catch up with the others, or null.</summary>
    public Action<System.Collections.Generic.List<string>?>? CatchUp { get; set; }

    /// <summary>An admin command for the loaded character, with where its answer goes.</summary>
    public Action<PersonalRequest, Action<string>>? Personal { get; set; }

    /// <summary>The player leaves while still connected, before the last save.</summary>
    public event Action? BeforeLeaving;

    /// <summary>An admin changed the difficulty of the own character.</summary>
    public event Action<DifficultyProfile>? DifficultyChanged;

    /// <summary>The version of the character that the server has, as last told.</summary>
    private long _savedAt;

    private int _number;
    private int _offlineNumber;
    private int _storedNumber;
    private bool _final;
    private int _finalNumber;
    private CharacterSummary _summary = new();

    private Hook? _bytesHook;

    /// <summary>Writes, compresses and sends, one thing after the other: an older save never overtakes a newer one.</summary>
    private readonly BlockingCollection<Action> _jobs = new();

    public WorldSession(
        NetClient netClient,
        SaveManager saveManager,
        UiManager uiManager,
        ModSettings modSettings,
        Action disconnect,
        Func<bool> takesPartInEnding,
        Action characterLoaded
    ) {
        _netClient = netClient;
        _saveManager = saveManager;
        _uiManager = uiManager;
        _modSettings = modSettings;
        _disconnect = disconnect;
        _takesPartInEnding = takesPartInEnding;
        _characterLoaded = characterLoaded;
    }

    /// <summary>The folder of the worlds (and of the copies) inside the game's save folder.</summary>
    public static string StoreRoot(string saveFolder) =>
        Path.Combine(
            MultiplayerSaveLocation.SessionFolder(Path.Combine(saveFolder, MultiplayerSaveLocation.FolderName)), "worlds"
        );

    /// <summary>The menus, or the launch options that stand in for them in tests.</summary>
    private IWorldUi Ui => OptionsWorldUi.Applies(_modSettings)
        ? _testUi ??= new OptionsWorldUi(_modSettings)
        : _uiManager.Worlds;

    public void Initialize(ServerManager serverManager) {
        WorldConvert.IsSessionRunning = () => _netClient.IsConnected;
        _uiManager.PickHostWorld = done => PickHostWorld(serverManager, done);
        _uiManager.SessionSavesBeforeLeaving = () => NeedsSaveToLeave;
        _uiManager.SlotImport = this;
        EventHooks.SaveBeforeLeaving = willSave => willSave && NeedsSaveToLeave ? SaveToLeave() : null;
        _saveManager.Saving += OnSaving;
        _netClient.WorldMessageEvent += OnMessage;
        MonoBehaviourUtil.Instance.OnUpdateEvent += UpdateAct3;

        new Thread(() => {
            foreach (var job in _jobs.GetConsumingEnumerable()) {
                try {
                    job();
                } catch (Exception e) {
                    Logger.Error($"Error while keeping a save or a copy of the world:\n{e}");
                    TestEventLog.Log("world_client_error", ("message", e.Message));
                }
            }
        }) { IsBackground = true, Name = "SSMP Character Thread" }.Start();

        try {
            _bytesHook = new Hook(
                typeof(global::GameManager).GetMethod(nameof(global::GameManager.GetBytesForSaveJsonAsync)),
                (Action<Action<global::GameManager, string, Action<byte[]>>, global::GameManager, string,
                    Action<byte[]>>) OnSaveJson
            );
        } catch (Exception e) {
            Logger.Error($"Could not hook the writing of saves, characters would not reach the server:\n{e}");
        }
    }

    private static WorldStore? Store() {
        if (MultiplayerSaveLocation.DefaultSaveDirPath is not { } saves) return null;

        var root = StoreRoot(saves);
        return new WorldStore(root, WorldStore.ComputerId(root));
    }

    private static CharacterCache? Cache() =>
        MultiplayerSaveLocation.WorldCacheDirPath is { } folder
            ? new CharacterCache(Path.Combine(folder, "characters"))
            : null;

    #region Host

    private void PickHostWorld(ServerManager serverManager, Action<bool> done) {
        WorldStore? store;
        try {
            store = Store();
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Logger.Error($"Could not use the folder of the worlds:\n{e}");
            Fail(FolderFailed);
            done(false);
            return;
        }

        if (store == null) {
            Fail(Unsupported);
            done(false);
            return;
        }

        Ui.PickWorld(store, folder => {
            if (folder == null) {
                done(false);
                return;
            }

            try {
                serverManager.Worlds.Open(store, folder);
            } catch (Exception e) {
                Logger.Error($"Could not open the world '{folder}':\n{e}");
                TestEventLog.Log("host_failed", ("stage", "world"), ("port", 0), ("message", e.Message));
                Fail(store.IsHeld(folder)
                    ? "This world is already open in another game or server on this computer."
                    : "This world cannot be opened. The game's log says why.");
                done(false);
                return;
            }

            done(true);
        });
    }

    private void Fail(string message) {
        TestEventLog.Log("world_client_refused", ("message", message));
        _uiManager.ShowMenuError(message);
    }

    #endregion

    /// <summary>The own player has another name from now on.</summary>
    public void Rename(string username) => _username = username;

    #region Picking

    /// <summary>The server accepted the connection (full synchronisation): the character is picked next.</summary>
    public void Begin(bool isHost, string username) {
        _session++;
        _isHost = isHost;
        _username = username;
        _picked = null;
        _state = State.WaitingForList;
        _number = _offlineNumber = _storedNumber = _finalNumber = 0;
        _final = false;
        _characterId = "";
        HistoryPaths.Character = null;
        MultiplayerSaveLocation.RequestWorldCache(false);

        // It may have arrived before the connect event
        if (_list != null) Compare();
        else Wait(ListTimeout, State.WaitingForList, "The server did not send the characters. Try again.");
    }

    /// <summary>The connection is gone. What is loaded stays cached on every save.</summary>
    public void OnDisconnected() {
        _session++;
        _list = null;
        if (_state != State.Playing) _characterId = "";
        _state = State.None;
    }

    /// <summary>Give up after a time without an answer, instead of waiting for ever.</summary>
    private void Wait(float seconds, State state, string message) {
        var session = _session;
        MonoBehaviourUtil.Instance.StartCoroutine(Routine());
        return;

        IEnumerator Routine() {
            yield return new WaitForSecondsRealtime(seconds);
            if (session != _session || _state != state) yield break;

            TestEventLog.Log("world_client_timeout", ("state", state.ToString()));
            GiveUp(message);
        }
    }

    /// <summary>End a session that cannot go on, before anything is loaded.</summary>
    private void GiveUp(string? message) {
        Ui.CloseCharacters();
        _state = State.None;
        _characterId = "";
        _disconnect();
        if (_isHost) _uiManager.RequestServerStop();
        if (message == null) return;

        Fail(message);
        // The list closed by itself: without this neither menu would be there
        _uiManager.OpenMultiplayerMenuForMessage();
    }

    private void OnMessage(WorldMessage message) {
        try {
            switch (message.Kind) {
                case WorldMessageKind.CharacterList:
                    _list = message.Read<CharacterList>();
                    if (_state == State.WaitingForList) Compare();
                    else if (_state is State.Picking or State.WaitingForPick) Ui.UpdateCharacters(_list);
                    break;
                case WorldMessageKind.CopyAnswer:
                    if (_state == State.OfferingCopy) ShowCharacters(message.Read<CopyAnswer>().Taken ? null : OlderOnServer);
                    break;
                case WorldMessageKind.CharacterPickResult:
                    OnPickResult(message.Read<CharacterPickResult>());
                    break;
                case WorldMessageKind.CharacterStored:
                    OnStored(message.Read<CharacterStored>());
                    break;
                case WorldMessageKind.Mirror:
                    OnMirror(message);
                    break;
                case WorldMessageKind.PersonalRequest:
                    OnPersonalRequest(message.Read<PersonalRequest>());
                    break;
                case WorldMessageKind.Difficulty:
                    DifficultyChanged?.Invoke(message.Read<DifficultyProfile>());
                    break;
                default:
                    Logger.Warn($"Unexpected world message {message.Kind}");
                    break;
            }
        } catch (Exception e) {
            Logger.Error($"Error while handling the world message {message.Kind}:\n{e}");
            TestEventLog.Log("world_client_error", ("message", e.Message));
        }
    }

    /// <summary>
    /// If the own copy of the world has something the server's has not, the server is offered it before the list is shown.
    /// Mostly it can go on with both; if not, the own copy stays beside the server's.
    /// </summary>
    private void Compare() {
        _worldId = _list!.World.WorldId;
        try {
            // The host has the world itself
            if (!_isHost && Store() is { } store && store.NewerThan(_list.World) is { } own && !store.IsHeld(own.Folder)) {
                TestEventLog.Log("world_older_on_server", ("world", _worldId), ("counter", _list.World.SaveCounter));
                _state = State.OfferingCopy;
                var session = _session;
                Post(() => {
                    if (store.Load(own.Folder, out _) is { } save) {
                        _netClient.SendWorldMessage(WorldMessage.Of(WorldMessageKind.CopyOffer, save));
                    }
                });
                MonoBehaviourUtil.Instance.StartCoroutine(ShowWithoutAnswer(session));
                return;
            }
        } catch (Exception e) {
            Logger.Warn($"Could not compare with the copy of the world: {e.Message}");
        }

        ShowCharacters(null);
    }

    private IEnumerator ShowWithoutAnswer(int session) {
        yield return new WaitForSecondsRealtime(AnswerTimeout);
        if (session != _session || _state != State.OfferingCopy) yield break;

        TestEventLog.Log("world_client_timeout", ("state", _state.ToString()));
        ShowCharacters(OlderOnServer);
    }

    private void ShowCharacters(string? notice) {
        if (_list == null || Cache() is not { } cache) {
            GiveUp(Unsupported);
            return;
        }

        if (HuntLink.Current.Status != null) {
            EnterLobby();
            return;
        }

        if (_list.Rules != null && _state != State.WaitingForRules) {
            _state = State.WaitingForRules;
            MonoBehaviourUtil.Instance.StartCoroutine(PickWithoutMatch(_session, notice));
            return;
        }

        _state = State.Picking;
        var session = _session;
        Ui.PickCharacter(
            _list, cache.LastUsed(_worldId), _username, _isHost, notice,
            pick => {
                if (session != _session) return;

                if (pick == null) {
                    GiveUp(null);
                    return;
                }

                _state = State.WaitingForPick;
                _netClient.SendWorldMessage(WorldMessage.Of(WorldMessageKind.CharacterPick, pick));
                Wait(AnswerTimeout, State.WaitingForPick, "The server did not answer. Try again.");
            },
            edit => {
                if (session == _session) {
                    _netClient.SendWorldMessage(WorldMessage.Of(WorldMessageKind.CharacterEdit, edit));
                }
            }
        );
    }

    private void OnPickResult(CharacterPickResult result) {
        if (_state != State.WaitingForPick) return;

        if (result.Error != CharacterPickError.None && HuntLink.Current.Status != null) {
            // Tried again with a later state of the match
            TestEventLog.Log("hunt_pick_refused", ("error", result.Error.ToString()));
            _state = State.InLobby;
            _nextHuntPick = Time.unscaledTime + 3f;
            return;
        }

        if (result.Error != CharacterPickError.None) {
            _state = State.Picking;
            Ui.ShowPickError(result.Error);
            return;
        }

        _picked = result;
        _characterId = result.Id;
        _savedAt = result.SaveCounter;
        try {
            Cache()?.SetLastUsed(_worldId, _characterId);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // Only what is selected in the list next time
            Logger.Warn($"Could not remember the character: {e.Message}");
        }

        CharacterPicked?.Invoke(result);

        // A save that never reached the server is offered before anything is loaded
        if (Cache()?.Read(_worldId, _characterId) is { } pending) {
            _state = State.OfferingCache;
            _offlineNumber = ++_number;
            var upload = new CharacterUpload {
                Id = _characterId, Number = _offlineNumber, Save = pending.Save, Summary = pending.Summary,
                BasedOn = pending.SavedAt
            };
            TestEventLog.Log("world_cache_offered", ("character", _characterId), ("basedOn", pending.SavedAt));
            Post(() => _netClient.SendWorldMessage(WorldMessage.Of(WorldMessageKind.CharacterUpload, upload)));
            // Without an answer the server could not write it: loading would end up replacing the cached save
            Wait(
                AnswerTimeout, State.OfferingCache,
                "The server could not save your last progress. It is kept on this computer. Try again later."
            );
            return;
        }

        Load(result.Save);
    }

    private void OnStored(CharacterStored stored) {
        TestEventLog.Log(
            "world_stored", ("number", stored.Number), ("counter", stored.SaveCounter), ("refused", stored.Refused)
        );

        var worldId = _worldId;
        var characterId = _characterId;
        if (characterId.Length == 0 || Cache() is not { } cache) return;

        if (_state == State.OfferingCache) {
            if (stored.Number != _offlineNumber) return;

            _state = State.WaitingForPick;
            _savedAt = stored.SaveCounter;
            if (stored.Refused) {
                cache.SetAside(worldId, characterId);
                UiManager.InternalChatBox.AddMessage(
                    "The server has newer progress for this character than this computer. The server's is loaded."
                );
                Load(_picked!.Save);
            } else {
                var save = cache.Read(worldId, characterId)?.Save;
                cache.Delete(worldId, characterId);
                Load(save ?? _picked!.Save);
            }

            return;
        }

        _storedNumber = System.Math.Max(_storedNumber, stored.Number);
        if (stored.Refused) {
            TestEventLog.Log("world_upload_refused_here", ("character", characterId));
            UiManager.InternalChatBox.AddMessage("The server did not accept your progress. It is kept on this computer.");
            return;
        }

        _savedAt = stored.SaveCounter;
        // After the writes that are still waiting: only the save that was stored may go
        var number = stored.Number;
        Post(() => {
            if (number == _writtenNumber) cache.Delete(worldId, characterId);
        });
    }

    #endregion

    #region Loading

    private void OnPersonalRequest(PersonalRequest request) {
        var session = _session;
        void Answer(string text) {
            if (session != _session) return;

            _netClient.SendWorldMessage(WorldMessage.Of(
                WorldMessageKind.PersonalAnswer, new PersonalAnswer { Number = request.Number, Text = text }
            ));
        }

        if (_state != State.Playing || Personal == null) Answer("Their character is not loaded yet, try again");
        else Personal.Invoke(request, Answer);
    }

    private void Load(string? json) {
        _state = State.Loading;
        var session = _session;
        MonoBehaviourUtil.Instance.StartCoroutine(Routine());
        return;

        IEnumerator Routine() {
            Ui.CloseCharacters();
            MultiplayerSaveLocation.RequestWorldCache(true);
            var deadline = Time.unscaledTime + SwapTimeout;
            while (session == _session && !MultiplayerSaveLocation.IsWorldCacheActive && Time.unscaledTime < deadline) {
                yield return null;
            }

            if (session != _session) yield break;

            // Never load without the own folder: the game's saves would go elsewhere
            if (!MultiplayerSaveLocation.IsWorldCacheActive || !MultiplayerSaveLocation.ClearWorldCacheSlot(Slot)) {
                GiveUp("Your character could not be loaded. Try again.");
                yield break;
            }

            SaveGameData? data = null;
            if (json != null) {
                try {
                    data = SaveDataUtility.DeserializeSaveData<SaveGameData>(json);
                } catch (Exception e) {
                    Logger.Error($"Could not read the character:\n{e}");
                }

                if (data?.playerData == null || data.sceneData == null) {
                    GiveUp("This character cannot be read.");
                    yield break;
                }
            }

            HistoryPaths.Character = $"{CharacterCache.Clean(_worldId)}-{CharacterCache.Clean(_characterId)}";
            var gameManager = global::GameManager.instance;
            _uiManager.LoadWorldCharacter(
                () => {
                    gameManager.profileID = Slot;
                    if (data != null) {
                        data.playerData.profileID = Slot;
                        CharacterLoading?.Invoke(data.playerData);
                        gameManager.LoadGameFromUI(Slot, data);
                    } else if (Gamemode == Gamemode.Manhunt) {
                        StartWithoutOpening(gameManager);
                    } else {
                        // Nothing of the character before: the game keeps the scene data for a new game
                        SceneData.instance = new SceneData();
                        gameManager.sceneData = SceneData.instance;
                        // A Steel Soul world's characters have the game's Steel Soul content from the start
                        gameManager.StartNewGame(Gamemode == Gamemode.SteelSoul);
                        PlayerData.instance.profileID = Slot;
                        CharacterLoading?.Invoke(PlayerData.instance);
                    }
                },
                entered => {
                    if (session != _session) return;

                    if (!entered) {
                        GiveUp(null);
                        return;
                    }

                    _state = State.Playing;
                    TestEventLog.Log(
                        "world_character_loaded", ("character", _characterId), ("new", data == null)
                    );
                    _saveManager.OnJoinSlotLoaded(data == null);
                    _characterLoaded();
                    CatchUp?.Invoke(_picked?.CatchUp);
                }
            );
        }
    }

    #endregion

    #region Saving

    private bool IsCharacterActive => _characterId.Length > 0 && MultiplayerSaveLocation.IsWorldCacheActive;

    private int _writtenNumber;

    private void OnSaving(PlayerData pd) => _summary = SummaryOf(pd);

    /// <summary>What the lists show of a character with this save.</summary>
    public static CharacterSummary SummaryOf(PlayerData pd) => new() {
        Health = pd.maxHealth,
        Silk = pd.silkMax,
        PlayTime = pd.playTime,
        Completion = pd.completionPercentage,
        Area = pd.mapZone.ToString(),
        Rest = pd.extraRestZone == GlobalEnums.ExtraRestZones.None ? null : pd.extraRestZone.ToString(),
        Act3 = pd.blackThreadWorld,
        Crest = pd.CurrentCrestID,
        BrokenSpool = pd.IsSilkSpoolBroken,
        Rosaries = pd.geo,
        Shards = pd.ShellShards
    };

    /// <summary>The game is about to write a save: the same JSON is cached and sent.</summary>
    private void OnSaveJson(
        Action<global::GameManager, string, Action<byte[]>> orig,
        global::GameManager self,
        string json,
        Action<byte[]> callback
    ) {
        try {
            if (IsCharacterActive && Cache() is { } cache) {
                if (_saveManager.HoldsLoadedCharacter) {
                    Keep(cache, json);
                } else {
                    Logger.Error("The game saved data that is not the loaded character: neither kept nor sent");
                    TestEventLog.Log("world_foreign_save", ("character", _characterId), ("length", json.Length));
                }
            }
        } catch (Exception e) {
            Logger.Error($"Could not keep the save of the character:\n{e}");
            TestEventLog.Log("world_client_error", ("message", e.Message));
        }

        orig(self, json, callback);
    }

    private void Keep(CharacterCache cache, string json) {
        var number = ++_number;
        var final = _final;
        if (final) _finalNumber = number;

        var worldId = _worldId;
        var characterId = _characterId;
        var pending = new PendingSave { SavedAt = _savedAt, Save = json, Summary = _summary };
        var send = _netClient.IsConnected && _state == State.Playing;

        Post(() => {
            cache.Write(worldId, characterId, pending);
            _writtenNumber = number;
            if (send && _netClient.IsConnected) {
                _netClient.SendWorldMessage(WorldMessage.Of(WorldMessageKind.CharacterUpload, new CharacterUpload {
                    Id = characterId, Number = number, Save = json, Summary = pending.Summary, Final = final
                }));
            }

            TestEventLog.Log(
                "world_upload", ("number", number), ("length", json.Length), ("sent", send), ("final", final)
            );
        });
    }

    private void Post(Action job) => _jobs.Add(job);

    private bool NeedsSaveToLeave => _state == State.Playing && _netClient.IsConnected && IsCharacterActive;

    /// <summary>
    /// The last save of a session: taken while still connected, and waited for until the server has it (at most
    /// <see cref="LeaveTimeout"/> seconds).
    /// </summary>
    private IEnumerator SaveToLeave() {
        var gameManager = global::GameManager.instance;
        var session = _session;
        var deadline = Time.unscaledTime + LeaveTimeout;
        _final = true;
        _finalNumber = 0;
        BeforeLeaving?.Invoke();

        // As the game does before the save on the way to the menu
        gameManager.TimePasses();
        // In this order: what the server misses, then what ends with the session, then the save
        _saveManager.SendWorldGaps();
        _saveManager.EndSession("menu_return");
        var written = false;
        gameManager.SaveGame(_ => written = true);

        while (session == _session && _netClient.IsConnected && Time.unscaledTime < deadline &&
               !(written && (_finalNumber == 0 || _storedNumber >= _finalNumber))) {
            yield return null;
        }

        _final = false;
        TestEventLog.Log(
            "world_left", ("stored", _finalNumber > 0 && _storedNumber >= _finalNumber), ("number", _finalNumber)
        );
    }

    #endregion

    #region Copies

    private string? _mirrorFolder;
    private int _mirrorSession = -1;

    private void OnMirror(WorldMessage message) {
        // The host's world is the original
        if (_isHost) return;

        var store = Store();
        if (store == null) return;

        var session = _session;
        Post(() => {
            var save = message.Read<WorldSave>();
            // The same folder for the copies of one session
            var folder = store.StoreMirror(save, _mirrorSession == session ? _mirrorFolder : null);
            if (folder == null) {
                TestEventLog.Log("world_mirror_skipped", ("reason", "original_here"));
                return;
            }

            _mirrorFolder = folder;
            _mirrorSession = session;
            TestEventLog.Log("world_mirror_stored", ("folder", folder), ("counter", save.Meta.SaveCounter));
        });
    }

    #endregion
}
