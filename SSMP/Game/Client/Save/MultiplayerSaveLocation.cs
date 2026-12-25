using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GlobalEnums;
using SSMP.Game.Settings;
using SSMP.Util;
using UnityEngine.UI;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Redirects the game's save slots to a separate folder while the player is in SSMP's multiplayer flow, so that
/// multiplayer play never touches single-player saves.
/// <para>
/// The game (desktop) reads and writes save slots relative to <see cref="DesktopPlatform.saveDirPath"/>, and
/// restore points/version backups through <see cref="DesktopPlatform.desktopSaveRestoreHandler"/>, whose folder
/// (<see cref="DesktopSaveRestoreHandler.DATA_PATH"/>) is fixed at construction. Swapping to multiplayer replaces both:
/// the save dir becomes <c>&lt;saveDirPath&gt;/ssmp</c> and a second restore handler for that folder is installed.
/// The game's roaming shared data (<c>shared.dat</c>: achievement flags, unlocked menu styles, map pin setting,
/// Steel Soul/Boss Rush unlock records) is written on every save and is fixed to the original folder at construction,
/// so it is swapped to <c>&lt;saveDirPath&gt;/ssmp/shared.dat</c> as well (seeded from the default one on first use).
/// Swapping back restores the original values. After each swap the cached save slot previews of the main menu are
/// cleared, so the slot UI reloads from the active folder.
/// </para>
/// <para>
/// Swaps are requested with <see cref="RequestMultiplayer"/> and <see cref="RequestDefault"/>, but only applied
/// while it is safe: in the main menu, with no scene load, no queued save and no running asynchronous save task.
/// Otherwise the request stays pending and is retried every frame.
/// </para>
/// </summary>
internal static class MultiplayerSaveLocation {
    /// <summary>
    /// The name of the multiplayer save folder inside the game's save directory. This is also SSMP's config folder
    /// (see <see cref="FileUtil.GetConfigPath"/>); the game's slot files do not collide with SSMP's files.
    /// </summary>
    public const string FolderName = "ssmp";

    /// <summary>
    /// The folder inside the multiplayer folder that holds the save slot of a world session and what belongs to it:
    /// only a cache of what the server has.
    /// </summary>
    public const string WorldCacheFolderName = "worlds-cache";

    /// <summary>Whether a world session asks for its own folder, and whether that one is active.</summary>
    private static bool _wantWorldCache;

    private static bool _activeWorldCache;

    /// <summary>Whether the folder of world sessions is the active save folder.</summary>
    public static bool IsWorldCacheActive => IsMultiplayerActive && _activeWorldCache;

    /// <summary>The folder of world sessions, or null if the platform is not supported.</summary>
    public static string? WorldCacheDirPath =>
        MultiplayerSaveDirPath is { } dir ? Path.Combine(SessionFolder(dir), WorldCacheFolderName) : null;

    /// <summary>
    /// The folder of worlds and their cache inside the multiplayer folder. Tests with several games on one computer give
    /// each one its own (<see cref="ModSettings.DevWorldsFolder"/>).
    /// </summary>
    public static string SessionFolder(string multiplayerDir) {
        var name = new string((_modSettings?.DevWorldsFolder ?? "").Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
        return name.Length == 0 ? multiplayerDir : Path.Combine(multiplayerDir, "instances", name);
    }

    /// <summary>The single-player save folder, or null if the platform is not supported.</summary>
    public static string? DefaultSaveDirPath =>
        Platform.Current is DesktopPlatform platform ? GetUnswappedSaveDirPath(platform) : null;

    /// <summary>
    /// Ask for the folder of world sessions (when a session is about to load a character) or give it up. Applied like
    /// the other swaps, see <see cref="IsWorldCacheActive"/>.
    /// </summary>
    public static void RequestWorldCache(bool wanted) {
        _wantWorldCache = wanted;
        if (wanted) Request(true, "world_session");
        else TryApply();
    }

    /// <summary>The file of a single-player slot, whichever folder is active, or null if not supported.</summary>
    public static string? DefaultSlotPath(int slot) =>
        Platform.Current is DesktopPlatform platform
            ? GetSlotPath(platform, GetUnswappedSaveDirPath(platform), slot, Platform.SaveSlotFileNameUsage.Primary)
            : null;

    /// <summary>
    /// Remove what the character of an earlier session left in the slot of world sessions. Does nothing but with that
    /// folder active.
    /// </summary>
    /// <returns>False if the folder is not active or a file could not be removed.</returns>
    public static bool ClearWorldCacheSlot(int slot) {
        if (!IsWorldCacheActive || Platform.Current is not DesktopPlatform platform ||
            WorldCacheDirPath is not { } cache ||
            !string.Equals(platform.saveDirPath, cache, StringComparison.Ordinal)) {
            return false;
        }

        try {
            foreach (var (other, usage, _) in GetSlotFiles(platform)) {
                if (other != slot) continue;

                var path = GetSlotPath(platform, cache, slot, usage);
                if (File.Exists(path)) File.Delete(path);
            }

            if (platform.desktopSaveRestoreHandler is { } handler) {
                var restore = handler.GetDirectoryPath(slot);
                // Only what lies inside the cache folder
                if (restore.StartsWith(cache + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                    Directory.Exists(restore)) {
                    Directory.Delete(restore, true);
                }
            }

            return true;
        } catch (Exception e) {
            Logger.Warn($"Could not clear the slot of world sessions: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// The file name of the game's roaming shared data (see <see cref="DesktopPlatform"/>).
    /// </summary>
    private const string SharedDataFileName = "shared.dat";

    /// <summary>
    /// The mod settings with the <see cref="ModSettings.SeparateMultiplayerSaves"/> option.
    /// </summary>
    private static ModSettings? _modSettings;

    /// <summary>
    /// The original save directory of the platform, captured when swapping to multiplayer.
    /// </summary>
    private static string? _defaultSaveDirPath;

    /// <summary>
    /// The original restore handler of the platform, captured when swapping to multiplayer.
    /// </summary>
    private static DesktopSaveRestoreHandler? _defaultRestoreHandler;

    /// <summary>
    /// The original roaming shared data (<c>shared.dat</c>) of the platform, captured when swapping to multiplayer.
    /// </summary>
    private static Platform.ISharedData? _defaultSharedData;

    /// <summary>
    /// The roaming shared data for the multiplayer folder, created on first use.
    /// </summary>
    private static JsonSharedData? _multiplayerSharedData;

    /// <summary>
    /// The multiplayer folder for which <see cref="_multiplayerSharedData"/> was created.
    /// </summary>
    private static string? _multiplayerSharedDataFor;

    /// <summary>
    /// The restore handler for the multiplayer folder, created on first use.
    /// </summary>
    private static DesktopSaveRestoreHandler? _multiplayerRestoreHandler;

    /// <summary>
    /// The save directory for which <see cref="_multiplayerRestoreHandler"/> was created.
    /// </summary>
    private static string? _multiplayerRestoreHandlerFor;

    /// <summary>
    /// Whether the multiplayer location is requested (true) or the default location (false).
    /// </summary>
    private static bool _wantMultiplayer;

    /// <summary>
    /// The reason of the last request, for logging.
    /// </summary>
    private static string _requestReason = "";

    /// <summary>
    /// The reason why the last pending swap could not be applied yet, to avoid logging it every frame.
    /// </summary>
    private static string? _lastBlockReason;

    /// <summary>
    /// Whether the warning about an unsupported platform was logged.
    /// </summary>
    private static bool _loggedUnsupported;

    /// <summary>
    /// Predicate that tells whether the player is currently in the multiplayer flow (multiplayer menu or SSMP's slot
    /// selection open, connecting or connected, or a connect/host waiting for the swap). Re-evaluated every frame
    /// while at the main menu, so that the requested folder follows any state change (e.g. a disconnect while
    /// sitting in the main menu). Not evaluated outside the main menu, where the folder never changes.
    /// </summary>
    public static Func<bool>? MultiplayerFlowActive { get; set; }

    /// <summary>
    /// Whether the multiplayer save folder is currently active.
    /// </summary>
    public static bool IsMultiplayerActive { get; private set; }

    /// <summary>
    /// Whether separate multiplayer saves apply: the option is enabled and the platform supports it. If false, the
    /// multiplayer flow never needs to wait for a swap.
    /// </summary>
    public static bool IsRequired =>
        (_wantWorldCache || _modSettings is not { SeparateMultiplayerSaves: false }) &&
        Platform.Current is DesktopPlatform;

    /// <summary>
    /// Whether the game is at the main menu (or no game manager exists yet), which is the only state in which the
    /// save folder can be swapped.
    /// </summary>
    public static bool IsAtMainMenu {
        get {
            var gameManager = global::GameManager.SilentInstance;
            return gameManager == null || gameManager.GameState == GameState.MAIN_MENU;
        }
    }

    /// <summary>
    /// Initialize with the mod settings and start processing pending swap requests.
    /// </summary>
    /// <param name="modSettings">The mod settings.</param>
    public static void Initialize(ModSettings modSettings) {
        _modSettings = modSettings;
        SaveOriginGuard.Initialize();
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
    }

    /// <summary>
    /// Get the platform's save directory as it would be without the multiplayer swap, or null if the platform is
    /// not a desktop platform. Used for SSMP's own config folder so that it does not move while swapped.
    /// </summary>
    /// <param name="platform">The desktop platform.</param>
    /// <returns>The unswapped save directory.</returns>
    public static string GetUnswappedSaveDirPath(DesktopPlatform platform) {
        return IsMultiplayerActive && _defaultSaveDirPath != null ? _defaultSaveDirPath : platform.saveDirPath;
    }

    /// <summary>
    /// Get the path of the folder that is currently used for save slots, or null if it can not be determined.
    /// </summary>
    public static string? ActiveSaveDirPath => (Platform.Current as DesktopPlatform)?.saveDirPath;

    /// <summary>
    /// Get the path of the multiplayer save folder, or null if the platform is not supported.
    /// </summary>
    public static string? MultiplayerSaveDirPath {
        get {
            var platform = Platform.Current as DesktopPlatform;
            return platform == null ? null : Path.Combine(GetUnswappedSaveDirPath(platform), FolderName);
        }
    }

    /// <summary>
    /// Request the multiplayer save folder. Does nothing if <see cref="ModSettings.SeparateMultiplayerSaves"/> is
    /// disabled (in which case the default folder is requested instead).
    /// </summary>
    /// <param name="reason">The reason, for logging.</param>
    public static void RequestMultiplayer(string reason) {
        if (!_wantWorldCache && _modSettings is { SeparateMultiplayerSaves: false }) {
            RequestDefault(reason + " (separate multiplayer saves disabled)");
            return;
        }

        Request(true, reason);
    }

    /// <summary>
    /// Request the default (single-player) save folder.
    /// </summary>
    /// <param name="reason">The reason, for logging.</param>
    public static void RequestDefault(string reason) {
        Request(false, reason);
    }

    /// <summary>
    /// Whether any save slot file exists in the default (single-player) save folder.
    /// </summary>
    public static bool HasDefaultSaves() {
        var platform = Platform.Current as DesktopPlatform;
        if (platform == null) {
            return false;
        }

        var defaultDir = GetUnswappedSaveDirPath(platform);
        foreach (var (slot, usage, _) in GetSlotFiles(platform)) {
            if (usage == Platform.SaveSlotFileNameUsage.Primary && File.Exists(GetSlotPath(platform, defaultDir, slot, usage))) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Copy all existing save slots (main slot files, their backups, and restore points/version backups) from the
    /// default folder into the multiplayer folder. Files that already exist in the multiplayer folder are never
    /// overwritten. Logs the test event <c>save_import</c>.
    /// </summary>
    /// <param name="source">What triggered the import, for logging.</param>
    /// <param name="copied">The files that were copied (relative paths).</param>
    /// <param name="skipped">The files that were skipped because they already exist (relative paths).</param>
    /// <returns>True if no error occurred.</returns>
    public static bool ImportDefaultSaves(string source, out List<string> copied, out List<string> skipped) {
        copied = [];
        skipped = [];
        var ok = true;

        var platform = Platform.Current as DesktopPlatform;
        if (platform == null) {
            Logger.Warn("Cannot import saves: the platform is not a desktop platform");
            TestEventLog.Log("save_import", ("source", source), ("copied", copied), ("skipped", skipped), ("ok", false));
            return false;
        }

        var defaultDir = GetUnswappedSaveDirPath(platform);
        var multiplayerDir = Path.Combine(defaultDir, FolderName);

        try {
            Directory.CreateDirectory(multiplayerDir);

            // The save slot files themselves (required)
            foreach (var (slot, usage, _) in GetSlotFiles(platform)) {
                if (usage == Platform.SaveSlotFileNameUsage.BackupMarkedForDeletion) {
                    continue;
                }

                var sourcePath = GetSlotPath(platform, defaultDir, slot, usage);
                var targetPath = GetSlotPath(platform, multiplayerDir, slot, usage);
                ok &= CopyNoOverwrite(sourcePath, targetPath, defaultDir, copied, skipped);
            }

            // Restore points and version backups (optional, failures are logged but do not fail the import)
            var defaultHandler = IsMultiplayerActive ? _defaultRestoreHandler : platform.desktopSaveRestoreHandler;
            var multiplayerHandler = GetMultiplayerRestoreHandler(defaultDir, defaultHandler, multiplayerDir);
            if (defaultHandler != null && multiplayerHandler != null) {
                foreach (var slot in GetSlotIndices()) {
                    try {
                        CopyNoOverwrite(
                            defaultHandler.GetDirectoryPath(slot),
                            multiplayerHandler.GetDirectoryPath(slot),
                            defaultDir, copied, skipped
                        );
                        CopyNoOverwrite(
                            defaultHandler.GetFullVersionBackupPath(slot),
                            multiplayerHandler.GetFullVersionBackupPath(slot),
                            defaultDir, copied, skipped
                        );
                    } catch (Exception e) {
                        Logger.Warn($"Could not import restore points of slot {slot}: {e.Message}");
                    }
                }
            }
        } catch (Exception e) {
            Logger.Error($"Error while importing saves into multiplayer folder:\n{e}");
            ok = false;
        }

        Logger.Info(
            $"Imported saves into multiplayer folder '{multiplayerDir}' ({source}): {copied.Count} copied, " +
            $"{skipped.Count} skipped, ok: {ok}"
        );
        TestEventLog.Log("save_import", ("source", source), ("copied", copied), ("skipped", skipped), ("ok", ok));

        if (copied.Count > 0 && IsMultiplayerActive) {
            InvalidateSlotCaches();
        }

        return ok;
    }

    /// <summary>
    /// Set the requested location and try to apply it immediately.
    /// </summary>
    private static void Request(bool multiplayer, string reason) {
        if (_wantMultiplayer != multiplayer) {
            Logger.Info($"Requested {(multiplayer ? "multiplayer" : "default")} save folder ({reason})");
        }

        _wantMultiplayer = multiplayer;
        _requestReason = reason;
        _lastBlockReason = null;
        TryApply();
    }

    /// <summary>
    /// Retry pending swap requests every frame.
    /// </summary>
    private static void OnUpdate() {
        if (MultiplayerFlowActive != null && IsAtMainMenu) {
            bool inFlow;
            try {
                inFlow = MultiplayerFlowActive();
            } catch (Exception e) {
                Logger.Warn($"Could not evaluate multiplayer flow state: {e.Message}");
                inFlow = _wantMultiplayer;
            }

            if (!inFlow) _wantWorldCache = false;
            var want = inFlow && IsRequired;
            if (want != _wantMultiplayer) {
                Request(want, want ? "multiplayer_flow" : "multiplayer_flow_ended");
            }
        }

        if (NeedsSwap) {
            TryApply();
        }
    }

    private static bool NeedsSwap =>
        _wantMultiplayer != IsMultiplayerActive || IsMultiplayerActive && _wantWorldCache != _activeWorldCache;

    /// <summary>
    /// Apply the requested location if it differs from the active one and it is safe to swap.
    /// </summary>
    private static void TryApply() {
        if (!NeedsSwap) {
            return;
        }

        if (Platform.Current is not DesktopPlatform platform) {
            if (!_loggedUnsupported) {
                _loggedUnsupported = true;
                Logger.Warn("Separate multiplayer saves are only supported on the desktop platform");
            }

            // Give up on the request, there is nothing we can swap
            _wantMultiplayer = IsMultiplayerActive;
            return;
        }

        if (!IsSafeToSwap(out var blockReason)) {
            if (_lastBlockReason != blockReason) {
                _lastBlockReason = blockReason;
                Logger.Info($"Save folder swap postponed: {blockReason}");
            }

            return;
        }

        _lastBlockReason = null;

        try {
            if (_wantMultiplayer) {
                // Between the two multiplayer folders: by way of the default one
                if (IsMultiplayerActive) SwapToDefault(platform);
                SwapToMultiplayer(platform);
            } else {
                SwapToDefault(platform);
            }
        } catch (Exception e) {
            Logger.Error($"Could not swap save folder:\n{e}");
            // Do not retry every frame
            _wantMultiplayer = IsMultiplayerActive;
            _wantWorldCache = _activeWorldCache;
        }
    }

    /// <summary>
    /// Swap the platform to the multiplayer folder.
    /// </summary>
    private static void SwapToMultiplayer(DesktopPlatform platform) {
        // Capture the current (default) values; they may have changed since the last swap (e.g. user switch)
        _defaultSaveDirPath = platform.saveDirPath;
        _defaultRestoreHandler = platform.desktopSaveRestoreHandler;
        _defaultSharedData = platform.roamingSharedData;

        var multiplayerDir = Path.Combine(_defaultSaveDirPath, FolderName);
        if (_wantWorldCache) multiplayerDir = Path.Combine(SessionFolder(multiplayerDir), WorldCacheFolderName);
        Directory.CreateDirectory(multiplayerDir);

        var multiplayerHandler =
            GetMultiplayerRestoreHandler(_defaultSaveDirPath, _defaultRestoreHandler, multiplayerDir);

        // Before anything changes: multiplayer with the single-player shared data would write into the default folder
        var multiplayerSharedData = GetMultiplayerSharedData(multiplayerDir);
        if (multiplayerSharedData == null && _defaultSharedData != null) {
            throw new IOException("The multiplayer save folder has no shared data of its own");
        }

        platform.saveDirPath = multiplayerDir;
        if (multiplayerHandler != null) {
            platform.desktopSaveRestoreHandler = multiplayerHandler;
        }

        if (multiplayerSharedData != null) {
            platform.roamingSharedData = multiplayerSharedData;
        }

        IsMultiplayerActive = true;
        _activeWorldCache = _wantWorldCache;
        InvalidateSlotCaches();

        Logger.Info(
            $"Save folder swapped to multiplayer: '{multiplayerDir}' (restore points: " +
            $"'{multiplayerHandler?.DATA_PATH ?? "unchanged"}', reason: {_requestReason})"
        );
        TestEventLog.Log("save_location_changed", ("active", "multiplayer"), ("path", multiplayerDir),
            ("reason", _requestReason));
    }

    /// <summary>
    /// Swap the platform back to the default folder.
    /// </summary>
    private static void SwapToDefault(DesktopPlatform platform) {
        if (_defaultSaveDirPath != null) {
            platform.saveDirPath = _defaultSaveDirPath;
        }

        if (_defaultRestoreHandler != null) {
            platform.desktopSaveRestoreHandler = _defaultRestoreHandler;
        }

        if (_defaultSharedData != null) {
            platform.roamingSharedData = _defaultSharedData;
        }

        IsMultiplayerActive = false;
        _activeWorldCache = false;
        InvalidateSlotCaches();

        Logger.Info($"Save folder swapped back to default: '{platform.saveDirPath}' (reason: {_requestReason})");
        TestEventLog.Log("save_location_changed", ("active", "default"), ("path", platform.saveDirPath),
            ("reason", _requestReason));
    }

    /// <summary>
    /// Get (or create) the restore handler for the multiplayer folder that belongs to the given default save dir.
    /// Its data path is the default handler's data path with the default save dir replaced by the multiplayer
    /// folder (or a folder inside the multiplayer folder if the data path lies elsewhere).
    /// </summary>
    private static DesktopSaveRestoreHandler? GetMultiplayerRestoreHandler(
        string defaultSaveDir,
        DesktopSaveRestoreHandler? defaultHandler,
        string multiplayerDir
    ) {
        if (defaultHandler == null) {
            return null;
        }

        if (_multiplayerRestoreHandler != null && _multiplayerRestoreHandlerFor == multiplayerDir) {
            return _multiplayerRestoreHandler;
        }

        var defaultDataPath = defaultHandler.DATA_PATH ?? defaultSaveDir;

        string dataPath;
        var normalizedDefaultDir = defaultSaveDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (defaultDataPath.StartsWith(normalizedDefaultDir, StringComparison.OrdinalIgnoreCase)) {
            var relative = defaultDataPath.Substring(normalizedDefaultDir.Length)
                                          .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            dataPath = relative.Length == 0 ? multiplayerDir : Path.Combine(multiplayerDir, relative);
        } else {
            var name = Path.GetFileName(
                defaultDataPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            );
            dataPath = Path.Combine(multiplayerDir, name.Length == 0 ? "Restore_Points" : name);
        }

        Logger.Info($"Creating multiplayer restore handler for '{dataPath}' (default: '{defaultDataPath}')");
        _multiplayerRestoreHandler = new DesktopSaveRestoreHandler(dataPath);
        _multiplayerRestoreHandlerFor = multiplayerDir;
        return _multiplayerRestoreHandler;
    }

    /// <summary>
    /// Get (or create) the roaming shared data for the multiplayer folder. If <c>shared.dat</c> does not exist there
    /// yet, the default one is copied first, so that unlocks (e.g. Steel Soul, menu styles) carry over.
    /// </summary>
    private static JsonSharedData? GetMultiplayerSharedData(string multiplayerDir) {
        if (_multiplayerSharedData != null && _multiplayerSharedDataFor == multiplayerDir) {
            return _multiplayerSharedData;
        }

        try {
            var target = Path.Combine(multiplayerDir, SharedDataFileName);
            var source = Path.Combine(_defaultSaveDirPath ?? multiplayerDir, SharedDataFileName);
            if (!File.Exists(target) && File.Exists(source)) {
                File.Copy(source, target, false);
            }

            _multiplayerSharedData = new JsonSharedData(multiplayerDir, SharedDataFileName, true);
            _multiplayerSharedDataFor = multiplayerDir;
            return _multiplayerSharedData;
        } catch (Exception e) {
            Logger.Warn($"Could not create multiplayer shared data, the folder is not used: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Whether it is safe to swap the save folder now: in the main menu, not loading, and no save pending or running.
    /// </summary>
    private static bool IsSafeToSwap(out string reason) {
        if (!SaveOriginGuard.IsActive) {
            reason = "saves are not tied to their folder";
            return false;
        }

        // On the way back to the menu the old game manager is gone before the new one exists, while the last save may
        // still wait to be written: a swap here once overwrote a single-player save
        var gameManager = global::GameManager.SilentInstance;
        if (gameManager == null) {
            reason = "no game manager";
            return false;
        }

        if (gameManager.GameState != GameState.MAIN_MENU) {
            reason = $"not in main menu (state {gameManager.GameState})";
            return false;
        }

        if (gameManager.isLoading || gameManager.IsInSceneTransition) {
            reason = "a scene is loading";
            return false;
        }

        if (gameManager.isSaveGameQueued || gameManager.isAutoSaveQueued || gameManager.saveIconShowCounter > 0) {
            reason = "a save is queued or in progress";
            return false;
        }

        try {
            var runningTask = SaveDataUtility._runningSaveTask;
            if (runningTask is { IsCompleted: false } || SaveDataUtility._saveTaskQueue is { Count: > 0 }) {
                reason = "an asynchronous save task is running";
                return false;
            }
        } catch (Exception e) {
            Logger.Debug($"Could not check asynchronous save tasks: {e.Message}");
        }

        reason = "";
        return true;
    }

    /// <summary>
    /// Clear the main menu's cached save slot previews so that they are reloaded from the active folder.
    /// </summary>
    public static void InvalidateSlotCaches() {
        var uiManager = UIManager.instance;
        if (uiManager == null) {
            return;
        }

        try {
            uiManager.ClearSaveCache();

            foreach (var slotButton in new[] {
                         uiManager.slotOne, uiManager.slotTwo, uiManager.slotThree, uiManager.slotFour
                     }) {
                if (slotButton != null) {
                    slotButton.ClearCache();
                }
            }
        } catch (Exception e) {
            Logger.Warn($"Could not clear save slot caches: {e.Message}");
        }
    }

    /// <summary>
    /// Get the valid save slot indices of the platform.
    /// </summary>
    private static IEnumerable<int> GetSlotIndices() {
        for (var slot = 0; slot <= Platform.SaveSlotCount; slot++) {
            if (Platform.IsSaveSlotIndexValid(slot)) {
                yield return slot;
            }
        }
    }

    /// <summary>
    /// Get all (slot, usage, file name) combinations of save slot files of the platform.
    /// </summary>
    private static IEnumerable<(int Slot, Platform.SaveSlotFileNameUsage Usage, string FileName)> GetSlotFiles(
        Platform platform
    ) {
        foreach (var slot in GetSlotIndices()) {
            foreach (Platform.SaveSlotFileNameUsage usage in Enum.GetValues(typeof(Platform.SaveSlotFileNameUsage))) {
                yield return (slot, usage, platform.GetSaveSlotFileName(slot, usage));
            }
        }
    }

    /// <summary>
    /// Get the path of a save slot file inside the given folder. Uses the game's own path logic
    /// (<see cref="DesktopPlatform.GetSaveSlotPath"/>) relative to the active save directory, so that any
    /// sub-folders the game uses are preserved.
    /// </summary>
    private static string GetSlotPath(
        DesktopPlatform platform,
        string folder,
        int slot,
        Platform.SaveSlotFileNameUsage usage
    ) {
        var activeDir = platform.saveDirPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var gamePath = platform.GetSaveSlotPath(slot, usage);

        string relative;
        if (gamePath.StartsWith(activeDir, StringComparison.OrdinalIgnoreCase)) {
            relative = gamePath.Substring(activeDir.Length)
                               .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        } else {
            relative = platform.GetSaveSlotFileName(slot, usage);
        }

        return Path.Combine(folder, relative);
    }

    /// <summary>
    /// Copy a file or directory (recursively) without overwriting anything that already exists at the target.
    /// </summary>
    /// <returns>False if an error occurred while copying.</returns>
    private static bool CopyNoOverwrite(
        string? source,
        string? target,
        string baseDir,
        List<string> copied,
        List<string> skipped
    ) {
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(target) || source == target) {
            return true;
        }

        if (Directory.Exists(source)) {
            var ok = true;
            foreach (var file in Directory.GetFiles(source!, "*", SearchOption.AllDirectories)) {
                var relative = file.Substring(source!.Length)
                                   .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                ok &= CopyNoOverwrite(file, Path.Combine(target!, relative), baseDir, copied, skipped);
            }

            return ok;
        }

        if (!File.Exists(source)) {
            return true;
        }

        var displayName = MakeRelative(source!, baseDir);
        if (File.Exists(target) || Directory.Exists(target)) {
            skipped.Add(displayName);
            return true;
        }

        try {
            var targetDir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(targetDir)) {
                Directory.CreateDirectory(targetDir);
            }

            File.Copy(source!, target!, false);
            copied.Add(displayName);
            return true;
        } catch (Exception e) {
            Logger.Warn($"Could not copy '{source}' to '{target}': {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Make a path relative to the given base dir for logging, if it lies inside it.
    /// </summary>
    private static string MakeRelative(string path, string baseDir) {
        var normalizedBase = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!path.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase)) {
            return path;
        }

        return path.Substring(normalizedBase.Length)
                   .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                   .Replace('\\', '/');
    }
}
