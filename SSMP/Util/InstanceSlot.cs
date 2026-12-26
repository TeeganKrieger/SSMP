// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Globalization;
using System.Threading;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Util;

/// <summary>
/// Per-process SSMP instance slot, so that several game instances on the same machine (which share the same save
/// directory and thus the same SSMP config folder) do not share their client settings, in particular the auth key
/// that servers use to identify a player.
/// <para>
/// On startup the process claims the lowest free slot by creating a named system mutex
/// (<c>Local\SSMP_Instance_&lt;n&gt;</c>) that is held for the lifetime of the process. The slot can also be chosen
/// explicitly with the launch argument <c>--ssmp-instance=&lt;n&gt;</c> or the environment variable
/// <c>SSMP_INSTANCE</c>. Slot 0 uses the regular settings file; slot n &gt; 0 uses
/// <c>modsettings.instance&lt;n&gt;.json</c>.
/// </para>
/// </summary>
internal static class InstanceSlot {
    /// <summary>
    /// The highest slot that is claimed automatically.
    /// </summary>
    private const int MaxAutomaticSlot = 15;

    /// <summary>
    /// The name of the launch argument for choosing the slot explicitly.
    /// </summary>
    private const string LaunchArgument = "--ssmp-instance=";

    /// <summary>
    /// The name of the environment variable for choosing the slot explicitly.
    /// </summary>
    private const string EnvironmentVariable = "SSMP_INSTANCE";

    /// <summary>
    /// The name of the settings file of slot 0.
    /// </summary>
    public const string DefaultSettingsFileName = "modsettings.json";

    /// <summary>
    /// The mutex that is held for the claimed slot. Kept in a static field so that it is not garbage collected (which
    /// would release it) while the process runs.
    /// </summary>
    // ReSharper disable once NotAccessedField.Local
    private static Mutex? _mutex;

    /// <summary>
    /// Whether <see cref="Initialize"/> was called.
    /// </summary>
    private static bool _initialized;

    /// <summary>
    /// The slot of this process. 0 until <see cref="Initialize"/> is called.
    /// </summary>
    public static int Slot { get; private set; }

    /// <summary>
    /// How the slot was chosen: "auto", "arg", "env" or "fallback" (named mutexes unavailable).
    /// </summary>
    public static string Source { get; private set; } = "auto";

    /// <summary>
    /// The name of the settings file of this process (within the SSMP config folder).
    /// </summary>
    public static string SettingsFileName => GetSettingsFileName(Slot);

    /// <summary>
    /// Get the name of the settings file of the given slot.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The file name.</returns>
    public static string GetSettingsFileName(int slot) {
        return slot == 0 ? DefaultSettingsFileName : $"modsettings.instance{slot}.json";
    }

    /// <summary>
    /// Determine and claim the slot of this process. Safe to call multiple times; only the first call has an effect.
    /// </summary>
    public static void Initialize() {
        if (_initialized) {
            return;
        }

        _initialized = true;

        if (TryGetExplicitSlot(out var explicitSlot, out var source)) {
            Slot = explicitSlot;
            Source = source;

            if (!TryClaim(explicitSlot, out var claimed)) {
                Logger.Warn($"Could not create the mutex for SSMP instance slot {explicitSlot}, using it anyway");
            } else if (!claimed) {
                Logger.Warn(
                    $"SSMP instance slot {explicitSlot} was chosen explicitly but is already in use by another " +
                    "process; both processes will share the same settings file"
                );
            }

            Logger.Info($"Using SSMP instance slot {Slot} (from {Source})");
            return;
        }

        for (var slot = 0; slot <= MaxAutomaticSlot; slot++) {
            if (!TryClaim(slot, out var claimed)) {
                Logger.Warn("Named mutexes are not available, using SSMP instance slot 0");
                Slot = 0;
                Source = "fallback";
                return;
            }

            if (claimed) {
                Slot = slot;
                Source = "auto";
                Logger.Info($"Claimed SSMP instance slot {Slot}");
                return;
            }
        }

        Logger.Warn($"All SSMP instance slots up to {MaxAutomaticSlot} are in use, using slot 0");
        Slot = 0;
        Source = "fallback";
    }

    /// <summary>
    /// Release the mutex of the claimed slot. Called on application quit from the main thread (which created the
    /// mutex, so it owns it); the operating system would release it at process exit anyway. Never throws.
    /// </summary>
    public static void Release() {
        var mutex = _mutex;
        _mutex = null;
        if (mutex == null) {
            return;
        }

        try {
            mutex.ReleaseMutex();
        } catch (Exception e) {
            Logger.Debug($"Could not release instance mutex: {e.GetType().Name}");
        }

        try {
            mutex.Dispose();
        } catch (Exception) {
            // Ignored, the process is exiting
        }
    }

    /// <summary>
    /// Try to claim the mutex of the given slot.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="claimed">Whether the slot was free and is now held by this process.</param>
    /// <returns>False if named mutexes could not be used at all.</returns>
    private static bool TryClaim(int slot, out bool claimed) {
        claimed = false;

        Mutex mutex;
        try {
            mutex = new Mutex(true, $"Local\\SSMP_Instance_{slot}", out claimed);
        } catch (Exception e) {
            Logger.Debug($"Could not create instance mutex: {e.GetType().Name}: {e.Message}");
            return false;
        }

        if (claimed) {
            _mutex = mutex;
        } else {
            mutex.Dispose();
        }

        return true;
    }

    /// <summary>
    /// Get the slot from the launch arguments or environment, if given.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="source">"arg" or "env".</param>
    /// <returns>True if a valid slot was given explicitly.</returns>
    private static bool TryGetExplicitSlot(out int slot, out string source) {
        slot = 0;
        source = "";

        try {
            foreach (var arg in Environment.GetCommandLineArgs()) {
                if (!arg.StartsWith(LaunchArgument, StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }

                if (TryParseSlot(arg.Substring(LaunchArgument.Length), out slot)) {
                    source = "arg";
                    return true;
                }

                Logger.Warn($"Ignoring invalid launch argument '{arg}'");
            }
        } catch (Exception e) {
            Logger.Debug($"Could not read command line arguments: {e.Message}");
        }

        var env = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrEmpty(env)) {
            if (TryParseSlot(env, out slot)) {
                source = "env";
                return true;
            }

            Logger.Warn($"Ignoring invalid {EnvironmentVariable} value '{env}'");
        }

        return false;
    }

    /// <summary>
    /// Parse a slot number (0-99).
    /// </summary>
    private static bool TryParseSlot(string value, out int slot) {
        return int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out slot) &&
               slot is >= 0 and <= 99;
    }
}
