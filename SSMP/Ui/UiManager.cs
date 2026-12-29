// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-18 to 2026-12-19: Sessions use a separate multiplayer save folder and hide the menu once started
// 2026-12-19: Joining players can pick their own save slot; event system is kept single and active
// 2026-12-19 to 2026-12-21: Safer return to menu that leaves the session, stops the server and handles loss
// 2026-12-21: Refuses hosting on a busy port and cleans up after failed or cancelled hosting
// 2026-12-24: Added world and character menus, server settings pages and on-screen session notices
// 2026-12-24: Reworked title menu fades and input ownership; removed two unused size constants
// 2026-12-25: Added import into empty save slots and flea festival setup; chat closed or cleared per session
// 2026-12-25: A port error is shown once; the lost-session check leaves single-player games alone
// 2026-12-25: The world menus get the host's settings and the own difficulty, for new worlds and characters
// 2026-12-25: The return to the menu waits for a room that loads for spectating
// 2026-12-25: Added the Manhunt lobby and HUD; the pause menu has a "Run" entry
// 2026-12-25: The title menu is hidden for as long as a menu of the mod lies over it
// 2026-12-26: A cover stands over the menus while the player joins a match again, the multiplayer menu stays closed
// 2026-12-26: the animation window's search field counts as typing
// 2026-12-26: the animation window moved to the test harness, its check is gone
// 2026-12-27: Menus of the mod fade on the title screen; the title and the save screen wait for them
// 2026-12-27: Text of the pause menu entry for the own settings
// 2026-12-27: Manhunt: the show of a match knows of the cover of a way back
// 2026-12-29: The texts that players read come from texts.json

using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using GlobalEnums;
using SSMP.Api.Client;
using SSMP.Game.Client.Save;
using SSMP.Game.Settings;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Transport.Common;
using SSMP.Game.Client.Hunt;
using SSMP.Ui.Chat;
using SSMP.Ui.Hunt;
using SSMP.Ui.World;
using SSMP.Game.World;
using SSMP.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Ui;

/// <inheritdoc />
internal class UiManager : IUiManager {
    #region Constants
    
    /// <summary>
    /// The font size for normal text elements (24 pixels).
    /// Used for general UI labels and buttons.
    /// </summary>
    public const int NormalFontSize = 24;

    /// <summary>
    /// The font size for chat messages (22 pixels).
    /// Slightly smaller for better chat readability.
    /// </summary>
    public const int ChatFontSize = 22;

    /// <summary>
    /// The localhost IP address used for self-connecting.
    /// When hosting, the host automatically connects to their own server using this address.
    /// </summary>
    private const string LocalhostAddress = "127.0.0.1";
    
    /// <summary>
    /// Button name for the multiplayer menu button in the main menu.
    /// </summary>
    private const string MultiplayerButtonName = "StartMultiplayerButton";
    
    /// <summary>
    /// Localization key for the multiplayer button text.
    /// </summary>
    private const string MultiplayerButtonKey = "StartMultiplayerBtn";
    
    /// <summary>
    /// Localization sheet name for main menu text.
    /// </summary>
    private const string MainMenuSheet = "MainMenu";
    
    /// <summary>
    /// Name of the back button in save profile menu.
    /// </summary>
    private const string BackButtonName = "BackButton";

    /// <summary>
    /// Name of the main menu scene.
    /// </summary>
    private const string MenuTitleSceneName = "Menu_Title";

    /// <summary>
    /// Maximum time in seconds to wait for a pending swap to the multiplayer save folder.
    /// </summary>
    private const float SaveSwapTimeoutSeconds = 15f;

    /// <summary>
    /// Number of connect/host actions that are waiting for the multiplayer save folder.
    /// </summary>
    private int _pendingSaveSwapActions;

    /// <summary>
    /// Whether the transition to the multiplayer menu is running (the menu is not visible yet).
    /// </summary>
    private bool _isGoingToMultiplayerMenu;

    #endregion

    #region Singleton Accessors

    /// <summary>
    /// Shorthand accessor for the GameManager singleton instance.
    /// </summary>
    // ReSharper disable once InconsistentNaming
    private static GameManager GM => GameManager.instance;

    /// <summary>
    /// Shorthand accessor for the UIManager singleton instance.
    /// Hollow Knight's built-in UI manager for menu navigation.
    /// </summary>
    // ReSharper disable once InconsistentNaming
    private static UIManager UM => UIManager.instance;

    /// <summary>
    /// Shorthand accessor for the InputHandler singleton instance.
    /// Handles keyboard/controller input for Hollow Knight.
    /// </summary>
    // ReSharper disable once InconsistentNaming
    private static InputHandler IH => InputHandler.Instance;

    #endregion

    #region Static Fields

    /// <summary>
    /// Root GameObject containing all multiplayer UI elements.
    /// Persists across scene changes (DontDestroyOnLoad).
    /// </summary>
    internal static GameObject? UiGameObject;

    /// <summary>
    /// The chat box component for in-game text communication.
    /// Visible during gameplay for sending and receiving messages.
    /// </summary>
    internal static ChatBox InternalChatBox = null!;

    /// <summary>Whether somebody is typing in the chat.</summary>
    internal static bool ChatOpen => InternalChatBox is { IsOpen: true };

    /// <summary>
    /// Event raised when text is submitted in the chat box.
    /// Subscribers process the message for network transmission.
    /// </summary>
    internal static event Action<string>? ChatInputEvent;

    #endregion

    #region Events

    /// <summary>
    /// Event raised when the user requests to start hosting a server from the UI.
    /// Parameters: address, port, username, transport type, fallback address.
    /// </summary>
    public event Action<string, int, string, TransportType, string?>? RequestServerStartHostEvent;

    /// <summary>
    /// Event raised when the user requests to stop hosting the current server.
    /// </summary>
    public event Action? RequestServerStopHostEvent;

    /// <summary>
    /// Event raised when the user requests to connect to a server from the UI.
    /// Parameters: address, port, username, transport type, is auto-connect (localhost), fallback address.
    /// </summary>
    public event Action<string, int, string, TransportType, bool, string?>? RequestClientConnectEvent;

    /// <summary>
    /// Event raised when the user requests to disconnect from the current server.
    /// </summary>
    public event Action? RequestClientDisconnectEvent;

    /// <inheritdoc />
    public event Action? MultiplayerButtonPressed;

    /// <summary>Set by whoever reads and writes saves: the import on the game's own save selection.</summary>
    public ISlotImport? SlotImport { set => _saveScreenImport.Importer = value; }

    #endregion

    #region Fields

    /// <summary>
    /// Mod settings instance containing user preferences.
    /// Used to load saved connection details and display settings.
    /// </summary>
    private readonly ModSettings _modSettings;

    /// <summary>
    /// Network client instance for checking connection state.
    /// Used to determine if UI should show connected/disconnected state.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The connection interface UI component.
    /// Provides host/join controls and connection status display.
    /// </summary>
    private ConnectInterface _connectInterface = null!;

    /// <summary>The menus around worlds and characters.</summary>
    private WorldUi _worldUi = null!;

    /// <summary>The lobby and the HUD of Manhunt.</summary>
    private HuntUi _huntUi = null!;

    /// <summary>The longest wait for a fade of the title menu, so that nothing hangs on one that never ends.</summary>
    private const float TitleWait = 8f;

    /// <summary>Frames that the title has to be whole: its fades end a frame or two later than it looks.</summary>
    private const int SteadyFrames = 4;

    /// <summary>For how many frames the entries of the title, and its logo, have been fully there.</summary>
    private int _titleSteady;
    private int _logoSteady;

    /// <summary>The game is fading its title in.</summary>
    private bool _titleComing;
    /// <summary>It has been whole since the title scene was loaded.</summary>
    private bool _titleSeen;
    private float _titleComingUntil;

    /// <summary>How many of our fades of the title are running.</summary>
    private int _titleFades;
    private bool _isLeavingMultiplayerMenu;
    private SpriteRenderer? _titleRepaired;

    /// <summary>A world menu was left and the multiplayer menu is about to show.</summary>
    private bool _returningFromWorldUi;

    /// <summary>The world menus were opened from the multiplayer menu, which is where they lead back to.</summary>
    private bool _worldUiFromMultiplayerMenu;

    private TitleMenuGuard _titleGuard = null!;

    private readonly TitleCover _titleCover = new();

    /// <summary>Stands over everything while the player is taken through the menu into a match again.</summary>
    internal RejoinCover RejoinCover { get; } = new();

    /// <summary>Whether a screen of the mod has taken over from <see cref="RejoinCover"/>.</summary>
    internal bool HasRejoinArrived => _huntUi.IsOpen || _worldUi.IsOpen;

    /// <summary>Back to the title menu from wherever a rejoin that was given up has got to.</summary>
    internal void ShowTitleAfterRejoin() {
        CloseMenus();
        MonoBehaviourUtil.Instance.StartCoroutine(ShowTitle());
    }

    /// <summary>
    /// The title fades away and the multiplayer save folder is asked for, as on the way into the multiplayer menu,
    /// which itself does not appear.
    /// </summary>
    internal IEnumerator PrepareRejoin() => GoToMultiplayerMenu(false);

    internal bool IsEnteringWorld => _isSlotSelectionActive || _isEnteringGame;

    internal bool IsGoingToMultiplayerMenu => _isGoingToMultiplayerMenu;

    private SaveScreenImport _saveScreenImport = null!;

    /// <summary>The game's save selection is fading out under a menu of ours.</summary>
    private bool _hidingSaveScreen;

    /// <summary>The server settings pages of the pause menu.</summary>
    internal ServerSettingsMenu ServerSettingsMenu { get; } = new();

    private readonly TitleNotice _notice = new();

    /// <summary>
    /// Unity EventSystem for handling UI input and navigation.
    /// Required for button clicks and keyboard navigation.
    /// </summary>
    private EventSystem _eventSystem = null!;
    
    /// <summary>
    /// Component group controlling visibility of connection UI elements.
    /// Shown in main menu, hidden during gameplay.
    /// </summary>
    private ComponentGroup _connectGroup = null!;

    /// <summary>
    /// Component group for in-game UI elements (chat, ping).
    /// Shown during gameplay, hidden in menus and non-gameplay scenes.
    /// </summary>
    private ComponentGroup? _inGameGroup;
    
    /// <summary>
    /// The ping display interface showing network latency.
    /// Only visible when connected to a server.
    /// </summary>
    private PingInterface _pingInterface = null!;

    /// <summary>
    /// Original event triggers for the save selection screen's back button.
    /// Stored when overridden to return to multiplayer menu instead of main menu.
    /// Restored when exiting save selection.
    /// </summary>
    private List<EventTrigger.Entry> _originalBackTriggers = null!;

    /// <summary>
    /// Callback action executed when save slot selection finishes.
    /// Boolean parameter: true if save was selected, false if back button was pressed.
    /// </summary>
    private Action<bool>? _saveSlotSelectedAction;

    /// <summary>
    /// Whether the save slot selection menu is currently active/opening.
    /// Prevents re-entrancy and duplicate hook registration.
    /// </summary>
    private bool _isSlotSelectionActive;

    /// <summary>A save slot was chosen for a session and the game has not reached gameplay yet.</summary>
    private bool _isEnteringGame;

    /// <summary>Whether this run of the game (since the menu) was in a session.</summary>
    private bool _playedSession;

    private float? _offlineSince;
    private string? _returnMessage;
    private float? _enteringIdleSince;

    /// <summary>Until this time the game is quitting to the menu by itself.</summary>
    private float _quitUntil;

    private const float OfflineSecondsBeforeLeaving = 3f;

    /// <summary>
    /// The head of the multiplayer menu hook chain.
    /// Starts as the bare transition; each registered hook wraps it.
    /// </summary>
    private Action _multiplayerMenuChain;

    #endregion

    #region Properties

    /// <summary>The menus around worlds and characters.</summary>
    public IWorldUi Worlds => _worldUi;

    /// <summary>
    /// Public accessor for the connect interface.
    /// Used by server manager to access MmsClient for HolePunch lobby cleanup.
    /// </summary>
    public ConnectInterface ConnectInterface => _connectInterface;

    /// <summary>
    /// Gets the chat box interface for sending and receiving messages.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if UiManager not initialized yet</exception>
    public IChatBox ChatBox {
        get {
            if (InternalChatBox == null) {
                throw new InvalidOperationException("UiManager is not initialized yet, cannot obtain chat box");
            }

            return InternalChatBox;
        }
    }

    #endregion

    #region Constructor

    /// <summary>
    /// Initializes a new instance of the <see cref="UiManager"/> class.
    /// </summary>
    /// <param name="modSettings">Mod settings for loading user preferences</param>
    /// <param name="netClient">Network client for checking connection state</param>
    public UiManager(ModSettings modSettings, NetClient netClient) {
        _modSettings = modSettings;
        _netClient = netClient;
        _multiplayerMenuChain = () => UM.StartCoroutine(GoToMultiplayerMenu());
    }

    /// <inheritdoc />
    public void RegisterMultiplayerMenuHook(Action<Action> hook) {
        var previous = _multiplayerMenuChain;
        _multiplayerMenuChain = () => hook(previous);
    }

    #endregion

    #region Initialization

    /// <summary>
    /// Initializes the UI manager by creating all UI components and registering event hooks.
    /// Should be called once during mod startup.
    /// </summary>
    /// <remarks>
    /// Initialization process:
    /// 1. Registers hooks for UI state changes (paused, scene changes)
    /// 2. Registers language hooks for multiplayer button text
    /// 3. Sets up event hooks for menu navigation
    /// 4. Creates all UI components (connection menu, chat, ping)
    /// 5. Registers input checking for hotkeys
    /// </remarks>
    public void Initialize() {
        RegisterEventHooks();
        SetupUi();

        MultiplayerSaveLocation.Initialize(_modSettings);
        FleaFestival.Initialize();
        MultiplayerSaveLocation.MultiplayerFlowActive = IsInMultiplayerFlow;
        
        _titleGuard = new TitleMenuGuard(
            () => ServerSettingsMenu.Blocking || SceneUtil.GetCurrentSceneName() == MenuTitleSceneName &&
                (_connectGroup.IsActive() || _worldUi.IsOpen || _huntUi.IsOpen || _huntUi.HoldsTitle ||
                 _returningFromWorldUi || RejoinCover.IsUp || _isGoingToMultiplayerMenu ||
                 _isLeavingMultiplayerMenu || _saveScreenImport.Blocking),
            IsInMultiplayerFlow,
            () => UM.mainMenuButtons?.gameObject.FindGameObjectInChildren(MultiplayerButtonName),
            module => _saveScreenImport.TakeMove(module)
        );
        _titleGuard.Initialize();
        ServerSettingsMenu.Initialize();
        ServerSettingsUiDebug.Menu = ServerSettingsMenu;

        MonoBehaviourUtil.Instance.OnUpdateEvent += CheckKeyBinds;
        
        // Hook to make sure that after game completion cutscenes we do not head to the main menu, but stay hosting/
        // connected to the server. Otherwise, if the host would go to the main menu, every other player would be
        // disconnected
        // On.CutsceneHelper.DoSceneLoad += (orig, self) => {
        //     if (!_netClient.IsConnected) {
        //         orig(self);
        //         return;
        //     }
        //
        //     var sceneName = self.gameObject.scene.name;
        //     
        //     Logger.Debug($"DoSceneLoad of CutsceneHelper for next scene type: {self.nextSceneType}, scene name: {sceneName}");
        //
        //     var toMainMenu = self.nextSceneType.Equals(CutsceneHelper.NextScene.MainMenu) 
        //                      || self.nextSceneType.Equals(CutsceneHelper.NextScene.MainMenuNoSave);
        //     if (self.nextSceneType.Equals(CutsceneHelper.NextScene.PermaDeathUnlock)) {
        //         toMainMenu |= GM.GetStatusRecordInt("RecPermadeathMode") != 0;
        //     }
        //
        //     if (toMainMenu) {
        //         if (PlayerData.instance.GetInt("permadeathMode") != 0) {
        //             // We are running Steel Soul mode, so we disconnect and go to main menu instead of reloading to
        //             // the last save point
        //             Logger.Debug("  NextSceneType is main menu, disconnecting because of Steel Soul");
        //             
        //             RequestClientDisconnectEvent?.Invoke();
        //             RequestServerStopHostEvent?.Invoke();
        //             
        //             orig(self);
        //             return;
        //         }
        //         
        //         Logger.Debug("  NextSceneType is main menu, transitioning to last save point instead");
        //         
        //         GameManager.instance.ContinueGame();
        //         return;
        //     }
        //
        //     orig(self);
        // };
        
    }

    /// <summary>
    /// Registers all event hooks for UI state management and menu integration.
    /// </summary>
    private void RegisterEventHooks() {
        RegisterUiStateHooks();
        RegisterLanguageHooks();
        RegisterMenuHooks();
    }

    /// <summary>
    /// Registers hooks for UI state changes (pause, scene changes).
    /// </summary>
    private void RegisterUiStateHooks() {
        EventHooks.UIManagerSetState += OnUiStateChanged;
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnSceneChanged;
    }

    /// <summary>
    /// Registers language system hooks for multiplayer button text.
    /// </summary>
    private void RegisterLanguageHooks() {
        EventHooks.LanguageHas += OnLanguageHas;
        EventHooks.LanguageGet += OnLanguageGet;
    }

    /// <summary>
    /// Registers menu navigation hooks.
    /// </summary>
    private void RegisterMenuHooks() {
        EventHooks.UIManagerUIGoToMainMenu += TryAddMultiplayerScreen;
        EventHooks.UIManagerUIGoToMainMenu += OnTitleRequested;
        EventHooks.UIManagerReturnToMainMenu += OnReturnToMainMenu;
        EventHooks.GameManagerReturnToMainMenu += OnGameManagerReturnToMainMenu;
    }

    #endregion

    #region Event Handlers

    /// <summary>
    /// Handles UI state changes to show/hide in-game UI elements.
    /// </summary>
    private void OnUiStateChanged(object _, UIState state) {
        var shouldShow = state != UIState.PAUSED && !SceneUtil.IsNonGameplayScene(SceneUtil.GetCurrentSceneName());
        _inGameGroup?.SetActive(shouldShow);
    }

    /// <summary>
    /// Handles scene changes to manage UI visibility and event system state.
    /// </summary>
    private void OnSceneChanged(UnityEngine.SceneManagement.Scene oldScene, UnityEngine.SceneManagement.Scene newScene) {
        var isNonGameplayScene = SceneUtil.IsNonGameplayScene(newScene.name);

        // The multiplayer menu only belongs in the main menu scene
        if (newScene.name != MenuTitleSceneName) {
            HideMultiplayerUi("left_main_menu");
            _connectInterface?.ResetMenu();
            _worldUi?.Dismiss();
        }

        // What was fading is gone, and its coroutines with it
        _isGoingToMultiplayerMenu = false;
        _titleFades = 0;
        _titleSteady = _logoSteady = 0;
        _titleComing = _titleSeen = false;

        if (_eventSystem != null) {
            _eventSystem.enabled = !isNonGameplayScene;
        }

        _inGameGroup?.SetActive(!isNonGameplayScene);
    }

    /// <summary>
    /// Handles language system queries for custom text keys.
    /// </summary>
    private bool? OnLanguageHas(string key, string sheet) =>
        IsMultiplayerButtonKey(key, sheet) || IsSettingsEntryKey(key, sheet) || IsMatchEntryKey(key, sheet) ||
        IsRunEntryKey(key, sheet) || IsOwnEntryKey(key, sheet) ? true : null;

    /// <summary>
    /// Provides localized text for custom UI elements.
    /// </summary>
    private string? OnLanguageGet(string key, string sheet) =>
        IsMultiplayerButtonKey(key, sheet) ? Texts.Get("main_menu.title_button")
        : IsSettingsEntryKey(key, sheet) ? PauseMenuEntry.Text
        : IsMatchEntryKey(key, sheet) ? PauseMenuEntry.MatchText
        : IsRunEntryKey(key, sheet) ? PauseMenuEntry.RunText
        : IsOwnEntryKey(key, sheet) ? PauseMenuEntry.OwnText
        : null;

    private static bool IsSettingsEntryKey(string key, string sheet) =>
        key == PauseMenuEntry.TextKey && sheet == PauseMenuEntry.TextSheet;

    private static bool IsMatchEntryKey(string key, string sheet) =>
        key == PauseMenuEntry.MatchTextKey && sheet == PauseMenuEntry.TextSheet;

    private static bool IsRunEntryKey(string key, string sheet) =>
        key == PauseMenuEntry.RunTextKey && sheet == PauseMenuEntry.TextSheet;

    private static bool IsOwnEntryKey(string key, string sheet) =>
        key == PauseMenuEntry.OwnTextKey && sheet == PauseMenuEntry.TextSheet;

    /// <summary>
    /// Checks if the provided key and sheet match the multiplayer button localization.
    /// </summary>
    private static bool IsMultiplayerButtonKey(string key, string sheet) =>
        key == MultiplayerButtonKey && sheet == MainMenuSheet;

    /// <summary>
    /// Whether the player is in the multiplayer flow, which requires the multiplayer save folder while at the main
    /// menu: the multiplayer menu or SSMP's slot selection is open, the client is connecting or connected, or a
    /// connect/host is waiting for the swap. Evaluated every frame by <see cref="MultiplayerSaveLocation"/>.
    /// A hosted server without a connected local client does not count.
    /// </summary>
    private bool IsInMultiplayerFlow() {
        return _connectGroup.IsActive() || RejoinCover.IsUp ||
               // Not for an import: the save selection behind it shows the single-player saves
               _worldUi.IsOpen && !_worldUi.IsImport ||
               _returningFromWorldUi ||
               _isGoingToMultiplayerMenu ||
               _isSlotSelectionActive ||
               // A multiplayer save is loading: the folder stays, also if the connection is gone meanwhile
               _isEnteringGame ||
               _pendingSaveSwapActions > 0 ||
               _netClient.ConnectionStatus != ClientConnectionStatus.NotConnected;
    }

    /// <summary>
    /// Hides the multiplayer menu if it is visible. Called
    /// whenever a session starts or the game leaves the main menu, regardless of how that happened.
    /// </summary>
    /// <param name="reason">The reason, for logging.</param>
    private void HideMultiplayerUi(string reason) {
        if (!_connectGroup.IsActive()) {
            return;
        }

        Logger.Info($"Hiding multiplayer menu ({reason})");
        HideMultiplayerMenu();
    }

    /// <summary>
    /// Request the locally hosted server to be stopped, the same way as when returning to the main menu.
    /// </summary>
    public void RequestServerStop() {
        RequestServerStopHostEvent?.Invoke();
    }

    /// <summary>
    /// Every way back to the menu passes here. "Save &amp; Quit" has left the session already
    /// (<see cref="OnReturnToMainMenu"/>), but the endings, credits and demo ends call the game manager directly: the
    /// player stayed connected at the main menu, and a host kept the server and its players in a session without host.
    /// </summary>
    private void OnGameManagerReturnToMainMenu() {
        LogMenuReturn("gm_return_hook");
        _quitUntil = Time.realtimeSinceStartup + ReturningToMenuSeconds;
        if (!_netClient.IsConnected) {
            return;
        }

        LogMenuReturn("leave_session");
        RequestClientDisconnectEvent?.Invoke();
        RequestServerStopHostEvent?.Invoke();
    }

    /// <summary>
    /// Handles return to main menu by disconnecting from server.
    /// </summary>
    private void OnReturnToMainMenu() {
        LogMenuReturn("ui_return_hook");
        // The connection is needed for the last save; the game manager's return leaves after it
        if (SessionSavesBeforeLeaving?.Invoke() == true) return;

        RequestClientDisconnectEvent?.Invoke();
        RequestServerStopHostEvent?.Invoke();
    }

    #endregion

    #region UI Setup

    /// <summary>
    /// Sets up all UI components including canvas, event system, and multiplayer interfaces.
    /// Creates the UI hierarchy and initializes all interface components.
    /// </summary>
    private void SetupUi() {
        Resources.FontManager.LoadFonts();
        
        CreateRootCanvas();
        CreateEventSystem();
        CreateUiComponents();
        RegisterInterfaceCallbacks();
        
        TryAddMultiplayerScreen();
    }

    /// <summary>
    /// Creates the root canvas for all multiplayer UI.
    /// </summary>
    private void CreateRootCanvas() {
        UiGameObject = new GameObject("SSMP_UI");

        var canvas = UiGameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;

        var canvasScaler = UiGameObject.AddComponent<CanvasScaler>();
        canvasScaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        canvasScaler.referenceResolution = new Vector2(1920f, 1080f);
        canvasScaler.matchWidthOrHeight = 1f;
        canvasScaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        
        UiGameObject.AddComponent<GraphicRaycaster>();
        Object.DontDestroyOnLoad(UiGameObject);
    }

    /// <summary>
    /// Creates the Unity EventSystem for handling UI input.
    /// </summary>
    private void CreateEventSystem() {
        var eventSystemObj = new GameObject("SSMP_EventSystem");

        _eventSystem = eventSystemObj.AddComponent<EventSystem>();
        _eventSystem.sendNavigationEvents = true;
        _eventSystem.pixelDragThreshold = 10;

        eventSystemObj.AddComponent<StandaloneInputModule>();
        Object.DontDestroyOnLoad(eventSystemObj);
    }

    /// <summary>
    /// Keep exactly one active EventSystem: the game creates its own when the menu scene loads, so SSMP's one is only
    /// active while no other is. Called whenever the menu is (re)built or the multiplayer menu opens.
    /// </summary>
    private void RefreshEventSystem() {
        if (_eventSystem == null) {
            CreateEventSystem();
            return;
        }

        var otherActive = false;
        foreach (var other in Object.FindObjectsByType<EventSystem>(FindObjectsSortMode.None)) {
            if (other != _eventSystem && other.isActiveAndEnabled) {
                otherActive = true;
                break;
            }
        }

        if (_eventSystem.gameObject.activeSelf == otherActive) {
            _eventSystem.gameObject.SetActive(!otherActive);
        }
    }

    /// <summary>
    /// Creates all UI component groups and interfaces.
    /// </summary>
    private void CreateUiComponents() {
        var uiGroup = new ComponentGroup();

        CreateConnectionInterface(uiGroup);
        CreateInGameInterface(uiGroup);
    }

    /// <summary>
    /// Creates the connection interface for the multiplayer menu.
    /// </summary>
    private void CreateConnectionInterface(ComponentGroup parent) {
        _connectGroup = new ComponentGroup(false, parent);
        _connectInterface = new ConnectInterface(_modSettings, _notice);
        _worldUi = new WorldUi(
            () => _modSettings.Username, () => _modSettings.ServerSettings ?? new ServerSettings(),
            () => _modSettings.Difficulty, HideForWorldUi, ReturnFromWorldUi
        );
        WorldUiDebug.Ui = _worldUi;
        _huntUi = new HuntUi(_modSettings.Keybinds, LeaveSession, HideForWorldUi, ReturnFromHuntUi);
        HuntUiDebug.Ui = _huntUi;
        _huntUi.Held = () => RejoinCover.IsUp && (!_netClient.IsConnected || RejoinCover.LeaveAsked);
        _huntUi.Cover = () => (RejoinCover.IsUp, RejoinCover.Asking || RejoinCover.IsMessage);
        _huntUi.Attach(HuntLink.Current);
        ServerSettingsMenu.Hunt = HuntLink.Current;
        WorldUiDebug.MenuOpen = _connectGroup.IsActive;
        _saveScreenImport = new SaveScreenImport(_worldUi, IsInMultiplayerFlow);
    }

    /// <summary>
    /// Creates the in-game interface (chat and ping display).
    /// </summary>
    private void CreateInGameInterface(ComponentGroup parent) {
        _inGameGroup = new ComponentGroup(parent: parent);

        var infoBoxGroup = new ComponentGroup();
        InternalChatBox = new ChatBox(infoBoxGroup, _modSettings);
        InternalChatBox.ChatInputEvent += input => ChatInputEvent?.Invoke(input);

        var pingGroup = new ComponentGroup(parent: _inGameGroup);
        _pingInterface = new PingInterface(pingGroup, _modSettings, _netClient);
    }

    /// <summary>
    /// Registers callbacks for interface button events.
    /// </summary>
    private void RegisterInterfaceCallbacks() {
        _connectInterface.StartHostButtonPressed += OnStartHostRequested;
        _connectInterface.ConnectButtonPressed += OnConnectRequested;
        _connectInterface.LeaveRequested += HandlePauseKey;
    }

    /// <summary>
    /// Hide the multiplayer menu for a world menu.
    /// </summary>
    private void HideForWorldUi() {
        if (_connectGroup.IsActive()) _worldUiFromMultiplayerMenu = true;
        HideMultiplayerMenu();
    }

    private void LeaveSession() {
        RequestClientDisconnectEvent?.Invoke();
        RequestServerStopHostEvent?.Invoke();
    }

    private void ReturnFromHuntUi() {
        // The lobby came up when the connection stood, which hid the multiplayer menu already
        _worldUiFromMultiplayerMenu = true;
        ReturnFromWorldUi();
    }

    /// <summary>
    /// Show the multiplayer menu again after a world menu was left with Back. The key that went back may also be the
    /// game's pause key, which leaves the multiplayer menu while it is held: wait until it is up.
    /// </summary>
    private void ReturnFromWorldUi() {
        if (_returningFromWorldUi) return;

        _returningFromWorldUi = true;
        MonoBehaviourUtil.Instance.StartCoroutine(Routine());
        return;

        IEnumerator Routine() {
            yield return null;
            while (InputHandler.Instance.inputActions.Pause.IsPressed) yield return null;

            _returningFromWorldUi = false;
            if (_worldUi.IsOpen || SceneUtil.GetCurrentSceneName() != MenuTitleSceneName) yield break;
            // Opened from the game's own main menu (only the pictures of the harness do): that one is still there.
            // The title can also have faded in late under a menu of ours, which still leads back to the multiplayer one
            var mainMenu = UM.mainMenuScreen;
            if (!_worldUiFromMultiplayerMenu && mainMenu != null && mainMenu.gameObject.activeInHierarchy &&
                mainMenu.alpha > 0.5f) {
                yield break;
            }

            _worldUiFromMultiplayerMenu = false;

            ShowMultiplayerMenu();
        }
    }

    /// <summary>
    /// Lets the host choose the world and opens it on the server; calls back with false for Back or a failure.
    /// </summary>
    public Action<Action<bool>>? PickHostWorld;

    /// <summary>Whether the session takes care of leaving on the way to the menu, after its last save.</summary>
    public Func<bool>? SessionSavesBeforeLeaving;

    /// <summary>
    /// Go from the multiplayer menu into the game by loading a character that the server handed out, the same way as
    /// through the slot screen.
    /// </summary>
    /// <param name="load">Loads the save or starts a new game.</param>
    /// <param name="callback">Whether the game was entered; false if the session ended first.</param>
    public void LoadWorldCharacter(Action load, Action<bool> callback) {
        if (_isSlotSelectionActive) {
            Logger.Info("Already entering the game, ignoring request");
            callback(false);
            return;
        }

        _isSlotSelectionActive = true;
        _saveSlotSelectedAction = CreateSaveSlotCallback(callback);
        UnregisterSaveSlotHooks();
        RegisterSaveSlotHooks();
        UM.StartCoroutine(Routine());
        return;

        IEnumerator Routine() {
            IH.StopUIInput();
            HideMultiplayerMenu();
            yield return UM.HideCurrentMenu();
            PlayMenuTransitionAudio();

            // The session ended while the menu faded
            if (!_isSlotSelectionActive) {
                UM.StartCoroutine(GoToMultiplayerMenu());
                yield break;
            }

            load();
        }
    }

    /// <summary>
    /// Handles host button press by opening world or save selection.
    /// </summary>
    private void OnStartHostRequested(
        string address,
        int port,
        string username,
        TransportType transportType,
        string? fallbackAddress
    ) {
        RunWithMultiplayerSaves("host", transportType, () => {
            // Nothing is loaded yet: a port that cannot be opened leaves the player in the menu
            if (transportType == TransportType.Udp && GetPortProblem(port) is { } problem) {
                TestEventLog.Log("host_failed", ("stage", "port_check"), ("port", port), ("message", problem));
                AbortHosting(transportType);
                // Once is enough: the menu says it in its own place, the chat line only when that is not on show
                if (!IsMultiplayerMenuOpen) ShowSessionMessage(problem);
                _connectInterface.OnConnectRefused(problem);
                return;
            }

            // With full synchronisation the host opens a world; the character is chosen after connecting, like a guest
            var choose = _modSettings.FullSynchronisation && PickHostWorld != null
                ? PickHostWorld
                : OpenSaveSlotSelection;
            choose(saveSelected => {
                if (!saveSelected) {
                    AbortHosting(transportType);
                    return;
                }

                try {
                    RequestServerStartHostEvent?.Invoke(address, port, username, transportType, fallbackAddress);
                    RequestClientConnectEvent?.Invoke(LocalhostAddress, port, username, transportType, true, null);
                } catch (Exception e) {
                    Logger.Error($"Could not start hosting:\n{e}");
                    TestEventLog.Log("host_failed", ("stage", "start"), ("port", port), ("message", e.Message));
                    FailHosting(Texts.Get("errors.hosting.failed", ("reason", e.Message)));
                }
            });
        });
    }

    /// <summary>
    /// Why a server cannot listen on the port, or null if it can.
    /// </summary>
    private string? GetPortProblem(int port) {
        var problem = ProbePort(port);
        if (problem == null) return null;

        // It may be this game's own server of a session that was not stopped yet
        RequestServerStop();
        return ProbePort(port);
    }

    private static string? ProbePort(int port) {
        if (port is < 1 or > IPEndPoint.MaxPort) return Texts.Get("errors.hosting.bad_port", ("port", port));

        try {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(IPAddress.Any, port));
            return null;
        } catch (SocketException e) {
            return e.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied
                ? Texts.Get("errors.hosting.port_in_use", ("port", port))
                : Texts.Get("errors.hosting.port_failed", ("port", port), ("reason", e.Message));
        }
    }

    /// <summary>
    /// Give up what was prepared for a server that will not run: lobbies and the matchmaking socket.
    /// </summary>
    private void AbortHosting(TransportType transportType) {
        try {
            // Not one of somebody else that was joined meanwhile
            if (transportType == TransportType.Steam && SSMP.Game.SteamManager.IsHostingLobby) {
                SSMP.Game.SteamManager.LeaveLobby();
            }

            if (transportType != TransportType.Udp) {
                _connectInterface.AbortHostedLobby();
            }
        } catch (Exception e) {
            Logger.Warn($"Could not clean up after hosting was given up: {e.Message}");
        }
    }

    /// <summary>
    /// The server or the host's own connection failed while the save was already loading.
    /// </summary>
    public void FailHosting(string message) {
        try {
            RequestServerStop();
        } catch (Exception e) {
            Logger.Error($"Could not stop the failed server:\n{e}");
        }

        // While the save is still loading this writes nothing, see LeaveAfterLoading
        ReturnToMainMenuFromGame(true, message);
    }

    /// <summary>
    /// Show a message wherever the player is.
    /// </summary>
    public void ShowSessionMessage(string message) => InternalChatBox?.AddMessage(message.Replace('\n', ' '));

    /// <summary>Show prominently why the player is back at the menu, or could not join.</summary>
    public void ShowTitleNotice(string message) => _notice.Show(message);

    /// <summary>A failure that the player should see in the multiplayer menu.</summary>
    public void ShowMenuError(string message) {
        ShowSessionMessage(message);
        _connectInterface.OnConnectRefused(message);
    }

    /// <summary>
    /// Bring up the multiplayer menu from the title screen, where its line of feedback can be read.
    /// </summary>
    public void OpenMultiplayerMenuForMessage() {
        // An open list stays and leads back to the menu, which then has the message
        if (IsMultiplayerMenuOpen || _worldUi.IsOpen || _huntUi.IsOpen || _isGoingToMultiplayerMenu) return;
        if (global::GameManager.SilentInstance is not { GameState: GameState.MAIN_MENU } || _isEnteringGame) return;

        UM.StartCoroutine(GoToMultiplayerMenu());
    }

    /// <summary>
    /// Whether the multiplayer menu is visible, which has its own place for messages.
    /// </summary>
    public bool IsMultiplayerMenuOpen => _connectGroup.IsActive();

    /// <summary>
    /// Handles connect button press.
    /// </summary>
    private void OnConnectRequested(
        string address,
        int port,
        string username,
        TransportType transportType,
        string? fallbackAddress
    ) =>
        RunWithMultiplayerSaves(
            "connect",
            transportType,
            () => RequestClientConnectEvent?.Invoke(address, port, username, transportType, false, fallbackAddress)
        );

    /// <summary>
    /// Run a connect or host action only once the multiplayer save folder is active, so that a session can never
    /// use the single-player saves (this covers every path, including Steam invites and rich presence joins, which
    /// do not go through the multiplayer menu). If separate multiplayer saves do not apply, the action runs
    /// immediately. If the game is not at the main menu (e.g. in a single-player game), the swap can not be applied
    /// safely and the action is refused. Otherwise the action waits until the pending swap is applied.
    /// </summary>
    /// <param name="action">The kind of action ("connect" or "host"), for messages and logging.</param>
    /// <param name="transportType">The transport type, to leave a joined Steam lobby on refusal.</param>
    /// <param name="proceed">The action to run.</param>
    private void RunWithMultiplayerSaves(string action, TransportType transportType, Action proceed) {
        if (!MultiplayerSaveLocation.IsRequired) {
            proceed();
            return;
        }

        if (!MultiplayerSaveLocation.IsMultiplayerActive && !MultiplayerSaveLocation.IsAtMainMenu) {
            RefuseWithoutMultiplayerSaves(
                action,
                transportType,
                action == "host"
                ? Texts.Get("errors.menu.host_from_main_menu")
                : Texts.Get("errors.menu.join_from_main_menu"),
                "not_at_main_menu"
            );
            return;
        }

        MultiplayerSaveLocation.RequestMultiplayer($"{action}_request");

        if (MultiplayerSaveLocation.IsMultiplayerActive) {
            TestEventLog.Log("save_swap_required", ("action", action), ("ok", true), ("waited", false));
            proceed();
            return;
        }

        Logger.Info($"Waiting for the multiplayer save folder before {action}");
        _pendingSaveSwapActions++;
        UM.StartCoroutine(WaitForMultiplayerSaves(action, transportType, proceed));
    }

    /// <summary>
    /// Wait until the multiplayer save folder is active and then run the action, or refuse it after a timeout or if
    /// the game left the main menu in the meantime.
    /// </summary>
    private IEnumerator WaitForMultiplayerSaves(string action, TransportType transportType, Action proceed) {
        var deadline = Time.unscaledTime + SaveSwapTimeoutSeconds;
        while (!MultiplayerSaveLocation.IsMultiplayerActive &&
               MultiplayerSaveLocation.IsAtMainMenu &&
               Time.unscaledTime < deadline) {
            yield return null;
        }

        _pendingSaveSwapActions--;

        if (!MultiplayerSaveLocation.IsMultiplayerActive) {
            RefuseWithoutMultiplayerSaves(
                action,
                transportType,
                Texts.Get("errors.menu.save_folder"),
                MultiplayerSaveLocation.IsAtMainMenu ? "timeout" : "not_at_main_menu"
            );
            yield break;
        }

        TestEventLog.Log("save_swap_required", ("action", action), ("ok", true), ("waited", true));
        proceed();
    }

    /// <summary>
    /// Refuse a connect or host action because the multiplayer save folder is not active.
    /// </summary>
    private void RefuseWithoutMultiplayerSaves(
        string action,
        TransportType transportType,
        string message,
        string reason
    ) {
        Logger.Warn($"Refusing {action}: multiplayer save folder not active ({reason})");
        TestEventLog.Log("save_swap_required", ("action", action), ("ok", false), ("reason", reason));

        // Do not leave a pending swap behind, it would apply the next time the main menu is reached
        MultiplayerSaveLocation.RequestDefault($"{action}_refused");

        // A Steam invite or rich presence join has already joined the lobby, so leave it again
        if (transportType == TransportType.Steam && SSMP.Game.SteamManager.IsInitialized) {
            SSMP.Game.SteamManager.LeaveLobby();
        }

        InternalChatBox?.AddMessage(message);
        _connectInterface.OnConnectRefused(message);
    }

    #endregion

    #region Public Methods

    /// <summary>
    /// Enters the game from the multiplayer menu with current PlayerData.
    /// Assumes PlayerData is already populated with save file data.
    /// </summary>
    /// <param name="newGame">True to start a new game, false to continue existing save</param>
    public void EnterGameFromMultiplayerMenu(bool newGame) {
        IH.StopUIInput();
        HideMultiplayerMenu();
        PlayMenuTransitionAudio();

        Logger.Debug($"Entering game from MP menu for {(newGame ? "new" : "continued")} game");
        
        if (newGame) {
            GM.StartCoroutine(GM.RunStartNewGame());
        } else {
            GM.ContinueGame();
        }
    }

    /// <summary>
    /// Plays audio for menu transition to game.
    /// </summary>
    private void PlayMenuTransitionAudio() {
        UM.uiAudioPlayer.PlayStartGame();
        MenuStyles.Instance?.StopAudio();
    }

    /// <summary>
    /// Returns to the main menu from in-game.
    /// Used when player disconnects from the current server.
    /// </summary>
    /// <param name="save">Whether to save the game before returning to menu</param>
    public void ReturnToMainMenuFromGame(bool save = true, string? message = null) {
        if (message != null) {
            ShowSessionMessage(message);
            _notice.Show(message);
            _returnMessage = message;
        }

        // Still in the menu with no save loading (e.g. kicked while choosing a slot): there is nothing to leave
        var gameManager = global::GameManager.SilentInstance;
        if (!_isEnteringGame && gameManager != null && gameManager.GameState == GameState.MAIN_MENU) {
            LogMenuReturn("skipped_at_menu");
            _returnMessage = null;
            return;
        }

        // A second concurrent GameManager.ReturnToMainMenu (e.g. host left and a timeout following) would leave the
        // menu black and the game manager hung, so only one return runs at a time
        if (Time.realtimeSinceStartup < _returningToMenuUntil) {
            LogMenuReturn("skipped_already_returning");
            return;
        }

        _returningToMenuUntil = Time.realtimeSinceStartup + ReturningToMenuSeconds;
        if (_isEnteringGame) {
            // Not on the game manager: the load may stop its coroutines
            MonoBehaviourUtil.Instance.StartCoroutine(LeaveAfterLoading());
            return;
        }

        _isSlotSelectionActive = false;
        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnReturnSceneChanged;
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnReturnSceneChanged;
        GM.StartCoroutine(ReturnToMainMenuRoutine(save));
    }

    /// <summary>
    /// Value of <see cref="Time.realtimeSinceStartup"/> until which a return to the main menu started by
    /// <see cref="ReturnToMainMenuFromGame"/> blocks further ones. The routine runs on the game manager, which is
    /// destroyed on the way to the menu, so it never gets to its end: the title menu ends the block, or the time.
    /// </summary>
    private float _returningToMenuUntil;

    /// <summary>
    /// Seconds after which a return to the menu no longer blocks another one.
    /// </summary>
    private const float ReturningToMenuSeconds = 30f;

    private void OnReturnSceneChanged(
        UnityEngine.SceneManagement.Scene from,
        UnityEngine.SceneManagement.Scene to
    ) {
        if (to.name != "Menu_Title") {
            return;
        }

        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnReturnSceneChanged;
        _returningToMenuUntil = 0f;
        LogMenuReturn("title_reached");
    }

    /// <summary>
    /// Log a <c>menu_return</c> stage with the state of the game manager, UI manager, save folder and connection.
    /// </summary>
    private void LogMenuReturn(string stage, params (string Key, object? Value)[] extra) {
        var gm = global::GameManager.SilentInstance;
        var fields = new List<(string Key, object? Value)> {
            ("stage", stage),
            ("gameState", gm != null ? gm.GameState.ToString() : null),
            ("uiState", UIManager.instance != null ? UIManager.instance.uiState.ToString() : null),
            ("isLoading", gm != null && gm.isLoading),
            ("inSceneTransition", gm != null && gm.IsInSceneTransition),
            ("saveQueued", gm != null && (gm.isSaveGameQueued || gm.isAutoSaveQueued)),
            ("saveTaskRunning", SaveDataUtility._runningSaveTask is { IsCompleted: false }),
            ("saveTaskQueue", SaveDataUtility._saveTaskQueue?.Count ?? 0),
            ("saveFolder", MultiplayerSaveLocation.IsMultiplayerActive ? "multiplayer" : "default"),
            ("connection", _netClient.ConnectionStatus.ToString()),
            ("timeScale", Time.timeScale),
            ("preloadPending", ScenePreloader.HasPendingOperations)
        };
        fields.AddRange(extra);
        TestEventLog.Log("menu_return", fields.ToArray());
    }

    private IEnumerator ReturnToMainMenuRoutine(bool save) {
        LogMenuReturn("start", ("save", save));
        // A spectator's room that is still loading: leaving in the middle of it would hang
        var roomDeadline = Time.unscaledTime + 15f;
        while (Game.Client.Spectate.WorldSpectator.IsLoadingRoom && Time.unscaledTime < roomDeadline) {
            yield return null;
        }

        yield return GM.ReturnToMainMenu(save);
        LogMenuReturn("game_manager_returned");

        var deadline = Time.unscaledTime + 30f;
        while (GM.GameState != GlobalEnums.GameState.MAIN_MENU && Time.unscaledTime < deadline) {
            yield return null;
        }

        LogMenuReturn(GM.GameState == GlobalEnums.GameState.MAIN_MENU ? "main_menu_reached" : "main_menu_timeout");
        _returningToMenuUntil = 0f;

        // Again: the first one may have faded during the return
        if (_returnMessage != null) {
            ShowSessionMessage(_returnMessage);
            _returnMessage = null;
        }
    }

    /// <summary>
    /// Leaving in the middle of loading would hang: let it finish, and write nothing of what was loaded.
    /// </summary>
    private IEnumerator LeaveAfterLoading() {
        LogMenuReturn("wait_for_load");
        var deadline = Time.unscaledTime + 30f;
        while (_isEnteringGame && Time.unscaledTime < deadline) {
            yield return null;
        }

        _isEnteringGame = false;
        _returningToMenuUntil = 0f;
        ReturnToMainMenuFromGame(false);
    }

    /// <summary>
    /// Nobody plays on in a session that is gone without noticing: whatever way the connection was lost, a game
    /// without it goes back to the menu after a moment.
    /// </summary>
    private void CheckSessionLost() {
        var gameManager = global::GameManager.SilentInstance;
        if (gameManager == null) return;

        var state = gameManager.GameState;
        if (state == GameState.MAIN_MENU) {
            _playedSession = false;
            _offlineSince = null;
            _quitUntil = 0f;

            // A load that never got anywhere must not hold on to the multiplayer folder
            if (!_isEnteringGame || _netClient.ConnectionStatus != ClientConnectionStatus.NotConnected ||
                Time.realtimeSinceStartup < _returningToMenuUntil) {
                _enteringIdleSince = null;
            } else if (Time.unscaledTime - (_enteringIdleSince ??= Time.unscaledTime) > 60f) {
                _isEnteringGame = false;
            }

            return;
        }

        if (state is not (GameState.PLAYING or GameState.CUTSCENE or GameState.PAUSED)) return;

        _isEnteringGame = false;
        if (state != GameState.PLAYING) return;

        if (_netClient.ConnectionStatus != ClientConnectionStatus.NotConnected) {
            _playedSession = true;
            _offlineSince = null;
            return;
        }

        // Single-player: neither the multiplayer save folder nor a session before
        if (!_playedSession && !MultiplayerSaveLocation.IsMultiplayerActive) return;

        _offlineSince ??= Time.unscaledTime;
        // Not while the game is on its way to the menu anyway (e.g. Save & Quit, which disconnects first)
        if (Time.unscaledTime - _offlineSince < OfflineSecondsBeforeLeaving ||
            Time.realtimeSinceStartup < _returningToMenuUntil || Time.realtimeSinceStartup < _quitUntil) return;

        _offlineSince = null;
        Logger.Warn("Playing without a connection, returning to the main menu");
        TestEventLog.Log("session_lost", ("action", "return_to_menu"));
        ReturnToMainMenuFromGame(true, Texts.Get("errors.menu.connection_lost"));
    }

    /// <summary>
    /// Callback invoked when client successfully connects to a server.
    /// Updates UI to show connected state and enables ping display.
    /// </summary>
    public void OnSuccessfulConnect() {
        _notice.Clear();
        InternalChatBox.Clear();
        _connectInterface.OnSuccessfulConnect();
        _pingInterface.SetEnabled(true);

        // A session started (by any path: button, Steam invite, API), so the multiplayer menu must not stay visible.
        // Flows that still need a menu (save slot selection) open it themselves.
        HideMultiplayerUi("session_started");
    }

    /// <summary>
    /// Callback invoked when client fails to connect to a server.
    /// Updates UI to show error message based on failure reason.
    /// </summary>
    /// <param name="result">The reason for connection failure</param>
    /// <param name="fallbackAddress">Optional fallback address (IP:Port) to attempt on failure.</param>
    public void OnFailedConnect(ConnectionFailedResult result, string? fallbackAddress = null) =>
        _connectInterface.OnFailedConnect(result, fallbackAddress);

    /// <summary>
    /// Callback invoked when client disconnects from the server.
    /// Updates UI to show disconnected state and disables ping display.
    /// </summary>
    public void OnClientDisconnect() {
        // Left open, it would keep the pause and the hero's controls off in the next game
        InternalChatBox.Close();
        _connectInterface.OnClientDisconnect();
        _worldUi.OnDisconnected();
        _huntUi.OnDisconnected();
        _pingInterface.SetEnabled(false);

        // Gone while the player still chooses a save: a slot picked now would be played offline
        var chooses = _isSlotSelectionActive && !_isEnteringGame;
        _isSlotSelectionActive = false;
        if (chooses && global::GameManager.SilentInstance is { GameState: GameState.MAIN_MENU }) {
            UnregisterSaveSlotHooks();
            TestEventLog.Log("slot_selection_cancelled", ("reason", "disconnected"));
            UM.StartCoroutine(GoToMultiplayerMenu());
            RestoreSaveMenuBackButton();
        }
    }

    #endregion

    #region Save Slot Selection

    /// <summary>
    /// Opens the save slot selection screen from the multiplayer menu.
    /// Used when hosting to select which save file to load.
    /// </summary>
    /// <param name="callback">
    /// Action executed when save selection finishes.
    /// Boolean parameter: true if save selected, false if back pressed.
    /// </param>
    public void OpenSaveSlotSelection(Action<bool>? callback = null) {
        if (_isSlotSelectionActive) {
            Logger.Info("Save slot selection already active, ignoring request");
            return;
        }

        _isSlotSelectionActive = true;
        _saveSlotSelectedAction = CreateSaveSlotCallback(callback);
        
        // Ensure we don't have duplicate hooks
        UnregisterSaveSlotHooks();
        RegisterSaveSlotHooks();
        
        UM.StartCoroutine(GoToSaveMenu());
    }

    /// <summary>
    /// Creates a wrapped callback that cleans up event hooks.
    /// </summary>
    private Action<bool> CreateSaveSlotCallback(Action<bool>? callback) {
        _isEnteringGame = false;
        return saveSelected => {
            // Before the callback, which may already give up again
            _isEnteringGame = saveSelected;
            UnregisterSaveSlotHooks();
            callback?.Invoke(saveSelected);
            // Note: _isSlotSelectionActive is NOT reset here because if save is selected, 
            // the game loads and we don't want to allow reopening the menu.
            // It will be reset if Back is pressed.
            if (!saveSelected) {
                _isSlotSelectionActive = false;
            }
        };
    }

    /// <summary>
    /// Registers event hooks for save slot selection.
    /// </summary>
    private void RegisterSaveSlotHooks() {
        EventHooks.GameManagerStartNewGame += OnSaveSlotNewGame;
        EventHooks.GameManagerContinueGame += OnSaveSlotContinue;
    }

    /// <summary>
    /// Removes save slot event hooks.
    /// </summary>
    private void UnregisterSaveSlotHooks() {
        EventHooks.GameManagerStartNewGame -= OnSaveSlotNewGame;
        EventHooks.GameManagerContinueGame -= OnSaveSlotContinue;
    }

    /// <summary>
    /// Whether the last selected save slot was a new game (as opposed to a continued one).
    /// </summary>
    private bool _lastSlotWasNewGame;

    private void OnSaveSlotNewGame() {
        _lastSlotWasNewGame = true;
        OnSaveSlotSelected();
    }

    private void OnSaveSlotContinue() {
        _lastSlotWasNewGame = false;
        OnSaveSlotSelected();
    }

    /// <summary>
    /// Let a joining client choose its own save slot, with the game's own slot screen, or without any UI if the
    /// launch option <c>--ssmp-join-slot</c> is set. Logs <c>join_slot_selected</c> when a slot was chosen.
    /// </summary>
    /// <param name="callback">Called with whether a slot was selected (false: back was pressed or the override failed,
    /// the caller should disconnect), the slot, whether it is a new game and how it was chosen ("ui"/"argument"/"setting").
    /// </param>
    public void OpenJoinSaveSlot(Action<bool, int, bool, string> callback) {
        var (overrideSlot, source) = _modSettings.EffectiveJoinSlot;

        void OnResult(bool selected) {
            if (!selected) {
                callback(false, 0, false, source);
                return;
            }

            var slot = GM.profileID;
            TestEventLog.Log(
                "join_slot_selected",
                ("slot", slot),
                ("newGame", _lastSlotWasNewGame),
                ("source", source)
            );
            callback(true, slot, _lastSlotWasNewGame, source);
        }

        if (overrideSlot == null) {
            OpenSaveSlotSelection(OnResult);
            return;
        }

        if (_isSlotSelectionActive) {
            Logger.Info("Save slot selection already active, ignoring request");
            return;
        }

        _isSlotSelectionActive = true;
        _saveSlotSelectedAction = CreateSaveSlotCallback(OnResult);
        UnregisterSaveSlotHooks();
        RegisterSaveSlotHooks();
        UM.StartCoroutine(JoinWithSlotOverride(overrideSlot.Value));
    }

    /// <summary>
    /// Load the given save slot (or start a new game in it if the slot is empty) like the game's slot screen does.
    /// </summary>
    private IEnumerator JoinWithSlotOverride(int slot) {
        bool? exists = null;
        GM.HasSaveFile(slot, hasSave => exists = hasSave);

        var deadline = Time.unscaledTime + 5f;
        while (exists == null && Time.unscaledTime < deadline) {
            yield return null;
        }

        if (exists == null) {
            Logger.Warn($"Could not determine whether save slot {slot} exists, aborting join");
            UnregisterSaveSlotHooks();
            _isSlotSelectionActive = false;
            _saveSlotSelectedAction?.Invoke(false);
            yield break;
        }

        // The session ended while waiting
        if (!_isSlotSelectionActive) yield break;

        IH.StopUIInput();
        HideMultiplayerMenu();
        yield return UM.HideCurrentMenu();
        PlayMenuTransitionAudio();

        if (!_isSlotSelectionActive) {
            UM.StartCoroutine(GoToMultiplayerMenu());
            yield break;
        }

        Logger.Info($"Join slot override: {(exists.Value ? "continuing" : "starting a new game in")} slot {slot}");

        if (exists.Value) {
            UM.UIContinueGame(slot);
        } else {
            GM.profileID = slot;
            UM.StartNewGame();
        }
    }

    /// <summary>
    /// Callback for when a save slot is selected (new game or continue).
    /// </summary>
    private void OnSaveSlotSelected() => _saveSlotSelectedAction?.Invoke(true);

    #endregion

    #region Multiplayer Button

    /// <summary>
    /// Attempts to add the "Start Multiplayer" button to the main menu.
    /// Does nothing if button already exists.
    /// </summary>
    private void TryAddMultiplayerScreen() {
        RefreshEventSystem();
        if (!ValidateMainMenuExists()) return;

        var existingButton = FindMultiplayerButton();
        if (existingButton != null) {
            FixMultiplayerButtonNavigation(existingButton);
            return;
        }

        CreateMultiplayerButton();
    }

    /// <summary>
    /// Validates that the main menu exists and is accessible.
    /// </summary>
    private bool ValidateMainMenuExists() {
        if (UM.mainMenuButtons?.gameObject != null) return true;
        
        Logger.Info("Main menu not available yet");
        return false;
    }

    /// <summary>
    /// Finds the existing multiplayer button if it exists.
    /// </summary>
    private GameObject? FindMultiplayerButton() {
        var button = UM.mainMenuButtons.gameObject.FindGameObjectInChildren(MultiplayerButtonName);
        if (button != null) {
            Logger.Info("Multiplayer button already exists");
        }
        return button;
    }

    /// <summary>
    /// Creates the multiplayer button by cloning the start game button.
    /// </summary>
    private void CreateMultiplayerButton() {
        var startGameBtn = UM.mainMenuButtons.startButton?.gameObject;
        if (startGameBtn == null) {
            Logger.Info("Start game button not found");
            return;
        }

        var multiplayerBtn = Object.Instantiate(startGameBtn, startGameBtn.transform.parent);
        ConfigureMultiplayerButton(multiplayerBtn);
        FixMultiplayerButtonNavigation(multiplayerBtn);
        
        UM.StartCoroutine(FixNavigationAfterInput(multiplayerBtn));
    }

    /// <summary>
    /// Configures the multiplayer button properties.
    /// </summary>
    private void ConfigureMultiplayerButton(GameObject button) {
        button.name = MultiplayerButtonName;
        button.transform.SetSiblingIndex(1);

        ConfigureButtonLocalization(button);
        ConfigureButtonTriggers(button);
    }

    /// <summary>
    /// Configures button text via localization system.
    /// </summary>
    private void ConfigureButtonLocalization(GameObject button) {
        var autoLocalize = button.GetComponent<AutoLocalizeTextUI>();
        if (autoLocalize == null) return;

        autoLocalize.textKey = MultiplayerButtonKey;
        autoLocalize.sheetTitle = MainMenuSheet;
        autoLocalize.OnValidate();
        autoLocalize.RefreshTextFromLocalization();
    }

    /// <summary>
    /// Configures button click event triggers.
    /// </summary>
    private void ConfigureButtonTriggers(GameObject button) {
        var eventTrigger = button.GetComponent<EventTrigger>();
        if (eventTrigger == null) return;

        eventTrigger.triggers.Clear();
        AddButtonTriggers(eventTrigger, OnMultiplayerMenuRequested);
    }

    /// <summary>
    /// Fixes navigation after input system is ready.
    /// </summary>
    private IEnumerator FixNavigationAfterInput(GameObject button) {
        yield return new WaitUntil(() => IH.acceptingInput);
        FixMultiplayerButtonNavigation(button);
    }

    /// <summary>
    /// Fixes keyboard/controller navigation for the multiplayer button.
    /// Ensures proper up/down navigation between menu buttons.
    /// </summary>
    private void FixMultiplayerButtonNavigation(GameObject buttonObject) {
        var multiplayerBtn = buttonObject.GetComponent<MenuButton>();
        if (multiplayerBtn == null) return;

        var startBtn = UM.mainMenuButtons.startButton;
        var optionsBtn = UM.mainMenuButtons.optionsButton;

        SetNavigation(startBtn, selectOnDown: multiplayerBtn);
        SetNavigation(optionsBtn, selectOnUp: multiplayerBtn);
        SetNavigation(multiplayerBtn, selectOnUp: startBtn);
    }

    /// <summary>
    /// Helper method to set navigation for a button.
    /// </summary>
    private void SetNavigation(MenuButton button, MenuButton? selectOnUp = null, MenuButton? selectOnDown = null) {
        if (button == null) return;

        var nav = button.navigation;
        if (selectOnUp != null) nav.selectOnUp = selectOnUp;
        if (selectOnDown != null) nav.selectOnDown = selectOnDown;
        button.navigation = nav;
    }

    /// <summary>
    /// Handles the multiplayer menu request by firing the notification event, then invoking the hook chain.
    /// </summary>
    private void OnMultiplayerMenuRequested() {
        MultiplayerButtonPressed?.Invoke();
        // Whatever was left open before
        _worldUi.GiveUp();
        _connectInterface.ResetMenu();
        _multiplayerMenuChain.Invoke();
    }

    #endregion

    #region Menu Navigation

    /// <summary>
    /// Coroutine to transition from main menu to multiplayer connection menu.
    /// </summary>
    /// <param name="show">Whether the menu appears, or only what joining from it needs is done.</param>
    private IEnumerator GoToMultiplayerMenu(bool show = true) {
        _isGoingToMultiplayerMenu = true;
        try {
            var limit = Time.unscaledTime + TitleWait;
            while ((_isLeavingMultiplayerMenu || _titleComing) && Time.unscaledTime < limit) yield return null;

            IH.StopUIInput();
            yield return FadeOutCurrentMenu();
            IH.StartUIInput();
            // A list that opened meanwhile, as after a Steam invite, stays and leads back to the menu
            if (_worldUi.IsOpen) _worldUiFromMultiplayerMenu = true;
            else if (show) ShowMultiplayerMenu();
            else UseMultiplayerSaves("rejoin");
        } finally {
            _isGoingToMultiplayerMenu = false;
        }
    }

    /// <summary>
    /// Fades out the current menu based on state.
    /// </summary>
    private IEnumerator FadeOutCurrentMenu() => CountFade(FadeOutTitle());

    private IEnumerator CountFade(IEnumerator fade) {
        _titleFades++;
        try {
            yield return fade;
        } finally {
            _titleFades = System.Math.Max(0, _titleFades - 1);
        }
    }

    private IEnumerator FadeOutTitle() {
        switch (UM.menuState) {
            case MainMenuState.MAIN_MENU:
                // The menu objects are recreated when the menu scene reloads (after returning from a game), so every
                // reference is read from the current UIManager and checked
                var logo = UM.gameTitle != null ? UM.StartCoroutine(UM.FadeOutSprite(UM.gameTitle)) : null;

                if (UM.subtitleFSM != null) {
                    UM.subtitleFSM.SendEvent("FADE OUT");
                } else {
                    Logger.Warn("Subtitle FSM not found, skipping its fade out");
                }

                if (UM.mainMenuScreen != null) {
                    yield return UM.StartCoroutine(UM.FadeOutCanvasGroup(UM.mainMenuScreen));
                }

                // It ends a little later. A fade in that starts before would cancel it out for good
                if (logo != null) yield return logo;
                break;
            
            case MainMenuState.SAVE_PROFILES:
                yield return UM.StartCoroutine(UM.HideSaveProfileMenu(false));
                break;
        }
    }

    /// <summary>
    /// Shows the multiplayer connection interface.
    /// </summary>
    private void ShowMultiplayerMenu() {
        // It is a screen like the cover and would take its place
        if (RejoinCover.IsUp) return;

        UseMultiplayerSaves("multiplayer_menu");

        _connectGroup.SetActive(true);
        _connectInterface.SetMenuActive(true);
    }

    /// <summary>What a join needs, with or without the menu on show.</summary>
    private void UseMultiplayerSaves(string reason) {
        RefreshEventSystem();

        // Switch to the multiplayer save folder before any save slot selection or preview can happen
        MultiplayerSaveLocation.RequestMultiplayer(reason);
    }

    /// <summary>
    /// Hides the multiplayer connection interface.
    /// </summary>
    private void HideMultiplayerMenu() {
        _connectGroup.SetActive(false);
        _connectInterface.SetMenuActive(false);
    }

    /// <summary>
    /// Coroutine to transition from multiplayer menu to save selection screen.
    /// </summary>
    private IEnumerator GoToSaveMenu() {
        HideMultiplayerMenu();
        yield return UM.HideCurrentMenu();
        while (MenuFade.Leaving) yield return null;

        // The slots must be read from the multiplayer save folder. If the swap is still pending, wait without showing
        // anything selectable, and give up if it does not happen.
        if (MultiplayerSaveLocation.IsRequired) {
            MultiplayerSaveLocation.RequestMultiplayer("save_slot_selection");

            var deadline = Time.unscaledTime + SaveSwapTimeoutSeconds;
            while (!MultiplayerSaveLocation.IsMultiplayerActive && Time.unscaledTime < deadline) {
                yield return null;
            }

            if (!MultiplayerSaveLocation.IsMultiplayerActive) {
                Logger.Warn("Multiplayer save folder not active, aborting save slot selection");
                TestEventLog.Log("save_swap_required", ("action", "save_slot_selection"), ("ok", false),
                    ("reason", "timeout"));

                UnregisterSaveSlotHooks();
                _isSlotSelectionActive = false;
                _saveSlotSelectedAction?.Invoke(false);
                UM.StartCoroutine(GoToMultiplayerMenu());
                yield break;
            }
        }
        
        // Safety check before verifying game UI state
        if (UM != null) {
             yield return UM.GoToProfileMenu();
             OverrideSaveMenuBackButton();
        } else {
             Logger.Error("UIManager instance is null, cannot go to profile menu");
             _isSlotSelectionActive = false;
        }
    }

    /// <summary>
    /// Overrides the save menu back button to return to multiplayer menu.
    /// </summary>
    private void OverrideSaveMenuBackButton() {
        var backButton = FindSaveMenuBackButton();
        if (backButton == null) return;

        var eventTrigger = backButton.GetComponent<EventTrigger>();
        if (eventTrigger == null) return;

        _originalBackTriggers = eventTrigger.triggers;
        eventTrigger.triggers = [];
        
        AddButtonTriggers(eventTrigger, OnSaveMenuBackPressed);
    }

    /// <summary>
    /// Finds the back button in the save profile menu.
    /// </summary>
    private GameObject? FindSaveMenuBackButton() {
        var backButton = UM.saveProfileControls?.gameObject.FindGameObjectInChildren(BackButtonName);
        if (backButton == null) {
            Logger.Info("Save profiles back button not found");
        }
        return backButton;
    }

    /// <summary>
    /// Handles back button press in save menu.
    /// </summary>
    private void OnSaveMenuBackPressed() {
        UnregisterSaveSlotHooks();
        _isSlotSelectionActive = false;
        _saveSlotSelectedAction?.Invoke(false);
        
        UM.StartCoroutine(GoToMultiplayerMenu());
        RestoreSaveMenuBackButton();
    }

    /// <summary>
    /// Restores original back button behavior for save menu.
    /// </summary>
    private void RestoreSaveMenuBackButton() {
        var backButton = FindSaveMenuBackButton();
        var eventTrigger = backButton?.GetComponent<EventTrigger>();
        if (eventTrigger != null && _originalBackTriggers != null) {
            eventTrigger.triggers = _originalBackTriggers;
        }
    }

    #endregion

    #region Helper Methods

    /// <summary>
    /// Adds click and submit triggers to a button.
    /// </summary>
    private void AddButtonTriggers(EventTrigger eventTrigger, Action action) {
        AddTrigger(eventTrigger, EventTriggerType.Submit, action);
        AddTrigger(eventTrigger, EventTriggerType.PointerClick, action);
    }

    /// <summary>
    /// Adds a single trigger to an EventTrigger component.
    /// </summary>
    private void AddTrigger(EventTrigger eventTrigger, EventTriggerType triggerType, Action action) {
        var entry = new EventTrigger.Entry { eventID = triggerType };
        entry.callback.AddListener(_ => action.Invoke());
        eventTrigger.triggers.Add(entry);
    }

    /// <summary>
    /// Checks for hotkey presses to exit multiplayer menu.
    /// Called every frame by Unity's update system.
    /// </summary>
    private void CheckKeyBinds() {
        CheckSessionLost();
        var atTitle = SceneUtil.GetCurrentSceneName() == MenuTitleSceneName;
        if (!atTitle) _worldUiFromMultiplayerMenu = _hidingSaveScreen = false;
        _titleGuard.Update(atTitle);
        _titleCover.Update(atTitle && (_connectGroup.IsActive() || _worldUi.IsOpen || _huntUi.IsOpen ||
                                       _huntUi.HoldsTitle || _returningFromWorldUi || RejoinCover.IsUp));
        _saveScreenImport.Update(atTitle);
        WatchTitle(atTitle);
        FadeOutLateTitle(atTitle);
        _notice.Update(global::GameManager.SilentInstance is { GameState: GameState.MAIN_MENU } &&
                       !_connectGroup.IsActive() && !_worldUi.IsOpen && !_huntUi.IsOpen);

        // Safety net: never draw the multiplayer menu outside the main menu scene (e.g. if a session was started
        // without going through the menu's own buttons)
        if (_connectGroup.IsActive() && SceneUtil.GetCurrentSceneName() != MenuTitleSceneName) {
            HideMultiplayerUi("not_in_main_menu");
        }

        // Never two of them, whatever brought the second one up: the list is on top
        if (_connectGroup.IsActive() && (_worldUi.IsOpen || _huntUi.IsOpen)) HideForWorldUi();
    }

    /// <summary>
    /// A menu of ours can be opened (after a kick, by a quick click, or for a Steam invite) before the game has finished showing its
    /// title menu, which then appears underneath with "Start Game" selected: take it away again.
    /// </summary>
    private void FadeOutLateTitle(bool atTitle) {
        // Under the cover nothing of the title can be seen or used: the way back waits for it to stand
        if (!atTitle || _isGoingToMultiplayerMenu || RejoinCover.IsUp ||
            !_connectGroup.IsActive() && !_worldUi.IsOpen && !_huntUi.IsOpen || _worldUi.IsImport) return;

        var um = UM;
        // An invite that was accepted on the save selection
        if (um != null && um.menuState == MainMenuState.SAVE_PROFILES && !_hidingSaveScreen &&
            um.saveProfileScreen != null && um.saveProfileScreen.alpha >= 1f) {
            um.StartCoroutine(HideSaveScreen());
        }

        if (um == null || um.menuState != MainMenuState.MAIN_MENU) return;

        // The logo has a fade of its own
        if (_logoSteady < SteadyFrames) return;

        if (_titleSteady >= SteadyFrames) {
            TestEventLog.Log("title_under_multiplayer_menu");
            um.StartCoroutine(FadeOutCurrentMenu());
        } else if (um.gameTitle != null) {
            um.StartCoroutine(CountFade(um.FadeOutSprite(um.gameTitle)));
        }

        _titleSteady = _logoSteady = 0;
    }

    private IEnumerator HideSaveScreen() {
        _hidingSaveScreen = true;
        try {
            yield return FadeOutCurrentMenu();
        } finally {
            _hidingSaveScreen = false;
        }
    }

    /// <summary>
    /// Follow the game's title menu fading in. Its fades are as fast as ours: two that run against each other never
    /// end, and a fade out that ends late switches off the menu that has just come back. So neither starts before the
    /// other is over.
    /// </summary>
    private void WatchTitle(bool atTitle) {
        var um = atTitle ? UM : null;
        if (um == null) {
            _titleSteady = _logoSteady = 0;
            return;
        }

        RepairTitle(um);
        var logo = um.gameTitle;
        _logoSteady = logo == null || logo.gameObject.activeInHierarchy && logo.color.a >= 1f ? _logoSteady + 1 : 0;
        var title = um.mainMenuScreen;
        _titleSteady = um.menuState == MainMenuState.MAIN_MENU && title != null && title.gameObject.activeInHierarchy &&
                       title.interactable && title.alpha >= 1f
            ? _titleSteady + 1
            : 0;
        if (IsTitleComplete) _titleSeen = true;
        if (_titleComing && (IsTitleComplete || Time.unscaledTime >= _titleComingUntil)) _titleComing = false;
    }

    private bool IsTitleComplete => _titleSteady >= SteadyFrames && _logoSteady >= SteadyFrames;

    /// <summary>Whether the game's title menu is there for good: faded in and listening.</summary>
    public bool IsTitleStanding => IsTitleComplete && SceneUtil.GetCurrentSceneName() == MenuTitleSceneName;

    /// <summary>
    /// The title scene was loaded again under a UI manager that stayed: the game finds its new logo but not the
    /// subtitle, and showing the title then stops before its entries.
    /// </summary>
    private void RepairTitle(UIManager um) {
        if (um.subtitleFSM != null || um.gameTitle == null || _titleRepaired == um.gameTitle) return;

        _titleRepaired = um.gameTitle;
        var scene = um.gameTitle.gameObject.scene;
        PlayMakerFSM? fsm = null;
        foreach (var found in Object.FindObjectsByType<PlayMakerFSM>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None)) {
            if (found.gameObject.scene != scene || !Array.Exists(found.FsmEvents, e => e.Name == "FADE IN") ||
                !Array.Exists(found.FsmEvents, e => e.Name == "FADE OUT")) continue;

            var named = found.name.IndexOf("subtitle", StringComparison.OrdinalIgnoreCase) >= 0;
            if (fsm == null || named) fsm = found;
            if (named) break;
        }

        um.subtitleFSM = fsm;
        // Without one, an empty one that ignores the events
        if (um.subtitleFSM == null) um.subtitleFSM = um.gameTitle.gameObject.AddComponent<PlayMakerFSM>();
        TestEventLog.Log("title_repaired", ("subtitle", fsm != null ? fsm.name : ""));
    }

    private void OnTitleRequested() {
        // Something else goes to the title over our heads: nothing of ours stays open above it. Only while the title is
        // first set up, as after a kick or an invite, a menu of ours may be there before it and stays
        if (_titleSeen && (_connectGroup.IsActive() || _worldUi.IsOpen || _huntUi.IsOpen)) {
            TestEventLog.Log("menu_closed_for_title");
            CloseMenus();
        }

        _titleComing = true;
        _titleComingUntil = Time.unscaledTime + TitleWait;
    }

    /// <summary>
    /// Leave the multiplayer menu for the main menu: pause key or the back button.
    /// </summary>
    private void HandlePauseKey() {
        // Once is enough, whoever asks
        // The multiplayer menu may be open behind the cover, which has its own way of leaving
        if (_isLeavingMultiplayerMenu || RejoinCover.IsUp ||
            !_connectGroup.IsActive() && !_worldUi.IsOpen && !_huntUi.IsOpen && (_titleComing || IsTitleComplete)) return;

        CloseMenus();
        MonoBehaviourUtil.Instance.StartCoroutine(ShowTitle());
    }

    /// <summary>Close every menu of ours at the title, with all that it was doing.</summary>
    private void CloseMenus() {
        _worldUi.GiveUp();
        HideMultiplayerMenu();
        _connectInterface.ResetMenu();
        _worldUiFromMultiplayerMenu = false;

        _isEnteringGame = false;
        MultiplayerSaveLocation.RequestDefault("left_multiplayer_menu");
    }

    /// <summary>Bring back the game's title menu, after whatever still fades there.</summary>
    private IEnumerator ShowTitle() {
        _isLeavingMultiplayerMenu = true;
        try {
            var limit = Time.unscaledTime + TitleWait;
            // Ours fades out first, as between the game's own menus
            while ((_titleFades > 0 || _titleComing || MenuFade.Leaving) && Time.unscaledTime < limit) yield return null;

            if (IsTitleComplete || _connectGroup.IsActive() || _worldUi.IsOpen || _huntUi.IsOpen ||
                SceneUtil.GetCurrentSceneName() != MenuTitleSceneName) yield break;

            // Hides what else is open by itself
            UM.UIGoToMainMenu();
        } finally {
            _isLeavingMultiplayerMenu = false;
        }
    }

    #endregion
}
