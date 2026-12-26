// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Ties every save to the folder that was active when it was started. The game serializes and encrypts a save on other
/// threads and only then asks the platform for the path, so a swap of the save folder in between (see
/// <see cref="MultiplayerSaveLocation"/>) would write a multiplayer save over a single-player one or the other way
/// around. The origin is handed through each step of the game's save queue, and a write whose origin is no longer
/// active goes to its origin.
/// </summary>
internal static class SaveOriginGuard {
    /// <summary>A save folder with its restore handler.</summary>
    private class Origin(string directory, DesktopSaveRestoreHandler? handler) {
        public readonly string Directory = directory;
        public readonly DesktopSaveRestoreHandler? Handler = handler;
    }

    /// <summary>The origin of the save step that runs on this thread.</summary>
    [ThreadStatic]
    private static Origin? _current;

    private static readonly List<Hook> Hooks = [];

    /// <summary>
    /// Whether all hooks are in place. Without them the folder must not be swapped back.
    /// </summary>
    public static bool IsActive { get; private set; }

    public static void Initialize() {
        if (Hooks.Count > 0) {
            return;
        }

        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static |
                                   BindingFlags.Instance;
        try {
            Hooks.Add(new Hook(
                typeof(SaveDataUtility).GetMethod(
                    nameof(SaveDataUtility.AddTaskToAsyncQueue), flags, null,
                    [typeof(Action<TaskCompletionSource<string>>), typeof(Action<bool, string>)], null
                ), OnAddTaskWithResult
            ));
            Hooks.Add(new Hook(
                typeof(SaveDataUtility).GetMethod(
                    nameof(SaveDataUtility.AddTaskToAsyncQueue), flags, null, [typeof(Action)], null
                ), OnAddTask
            ));
            Hooks.Add(new Hook(
                typeof(global::GameManager).GetMethod(
                    nameof(global::GameManager.GetBytesForSaveJsonAsync), flags, null,
                    [typeof(string), typeof(Action<byte[]>)], null
                ), OnGetBytes
            ));
            Hooks.Add(new Hook(
                typeof(DesktopPlatform).GetMethod(
                    nameof(DesktopPlatform.WriteSaveSlot), flags, null,
                    [typeof(int), typeof(byte[]), typeof(Action<bool>)], null
                ), OnWriteSaveSlot
            ));
            Hooks.Add(new Hook(
                typeof(Platform).GetMethod(
                    nameof(Platform.WriteSaveBackup), flags, null,
                    [typeof(int), typeof(byte[]), typeof(Action<bool>)], null
                ), OnWriteSaveBackup
            ));
            Hooks.Add(new Hook(
                typeof(Platform).GetMethod(
                    nameof(Platform.CreateSaveRestorePoint), flags, null,
                    [
                        typeof(int), typeof(string), typeof(bool), typeof(bool), typeof(byte[]), typeof(Action<bool>)
                    ], null
                ), OnCreateRestorePoint
            ));
            IsActive = true;
        } catch (Exception e) {
            Logger.Error($"Could not tie saves to their folder, the save folder will not be swapped:\n{e}");
        }

        TestEventLog.Log("save_origin_guard", ("active", IsActive));
    }

    private static Origin? Capture() {
        return _current ?? (Platform.Current is DesktopPlatform platform
            ? new Origin(platform.saveDirPath, platform.desktopSaveRestoreHandler)
            : null);
    }

    private static void RunWith(Origin? origin, Action action) {
        var previous = _current;
        _current = origin;
        try {
            action();
        } finally {
            _current = previous;
        }
    }

    private static void OnAddTaskWithResult(
        Action<Action<TaskCompletionSource<string>>, Action<bool, string>> orig,
        Action<TaskCompletionSource<string>> taskToRun,
        Action<bool, string> onComplete
    ) {
        var origin = Capture();
        orig(
            taskToRun == null ? null! : tcs => RunWith(origin, () => taskToRun(tcs)),
            onComplete == null ? null! : (success, result) => RunWith(origin, () => onComplete(success, result))
        );
    }

    private static void OnAddTask(Action<Action> orig, Action taskToRun) {
        var origin = Capture();
        orig(taskToRun == null ? null! : () => RunWith(origin, taskToRun));
    }

    private static void OnGetBytes(
        Action<global::GameManager, string, Action<byte[]>> orig,
        global::GameManager self,
        string jsonData,
        Action<byte[]> callback
    ) {
        // The callback runs on the main thread later, outside of the queue
        var origin = Capture();
        orig(self, jsonData, callback == null ? null! : bytes => RunWith(origin, () => callback(bytes)));
    }

    /// <summary>
    /// The origin of the running save if it is not the active folder any more, otherwise null.
    /// </summary>
    private static Origin? Moved(Platform platform, string what, int slot) {
        if (_current == null || platform is not DesktopPlatform desktop || desktop.saveDirPath == _current.Directory) {
            return null;
        }

        Logger.Warn($"Save folder changed while saving slot {slot} ({what}), writing to '{_current.Directory}'");
        TestEventLog.Log(
            "save_redirected", ("what", what), ("slot", slot), ("to", _current.Directory),
            ("active", desktop.saveDirPath)
        );
        return _current;
    }

    private static void OnWriteSaveSlot(
        Action<DesktopPlatform, int, byte[], Action<bool>> orig,
        DesktopPlatform self,
        int slotIndex,
        byte[] bytes,
        Action<bool> callback
    ) {
        var origin = Moved(self, "slot", slotIndex);
        if (origin == null) {
            orig(self, slotIndex, bytes, callback);
            return;
        }

        // The file is written before this returns, and on the main thread like every swap
        var active = self.saveDirPath;
        self.saveDirPath = origin.Directory;
        try {
            orig(self, slotIndex, bytes, callback);
        } finally {
            self.saveDirPath = active;
        }
    }

    private static void OnWriteSaveBackup(
        Action<Platform, int, byte[], Action<bool>?> orig,
        Platform self,
        int slot,
        byte[] bytes,
        Action<bool>? callback
    ) {
        var origin = Moved(self, "version_backup", slot);
        if (origin == null) {
            orig(self, slot, bytes, callback);
        } else if (origin.Handler == null) {
            callback?.Invoke(false);
        } else {
            origin.Handler.WriteVersionBackup(slot, bytes, OnMainThread(callback));
        }
    }

    private static void OnCreateRestorePoint(
        Action<Platform, int, string, bool, bool, byte[], Action<bool>?> orig,
        Platform self,
        int slot,
        string identifier,
        bool noTrim,
        bool trimDups,
        byte[] bytes,
        Action<bool>? callback
    ) {
        var origin = Moved(self, "restore_point", slot);
        if (origin == null) {
            orig(self, slot, identifier, noTrim, trimDups, bytes, callback);
        } else if (origin.Handler == null) {
            callback?.Invoke(false);
        } else {
            origin.Handler.WriteSaveRestorePoint(slot, identifier, noTrim, trimDups, bytes, OnMainThread(callback));
        }
    }

    private static Action<bool>? OnMainThread(Action<bool>? callback) {
        return callback == null ? null : success => CoreLoop.InvokeSafe(() => callback(success));
    }
}
