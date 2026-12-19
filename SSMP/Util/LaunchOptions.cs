using System;
using System.Globalization;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Util;

/// <summary>
/// Launch arguments and environment variables that automated tests (and users) can use to steer the client without
/// UI interaction: <c>--ssmp-join-slot=&lt;1-4&gt;</c> / <c>SSMP_JOIN_SLOT</c> chooses the save slot of a joining client
/// and <c>--ssmp-adopt-story</c> / <c>SSMP_ADOPT_STORY=1</c> turns on "adopt host's story progress" (decision D1).
/// </summary>
internal static class LaunchOptions {
    private const string JoinSlotArgument = "--ssmp-join-slot=";
    private const string JoinSlotEnvironment = "SSMP_JOIN_SLOT";
    private const string AdoptStoryArgument = "--ssmp-adopt-story";
    private const string AdoptStoryEnvironment = "SSMP_ADOPT_STORY";

    /// <summary>
    /// The save slot (1-4) that a joining client should use without showing the slot selection, or null.
    /// </summary>
    public static int? JoinSlot { get; } = ReadJoinSlot();

    /// <summary>
    /// Whether adopting the host's story progress was requested on the command line or environment.
    /// </summary>
    public static bool AdoptStory { get; } = ReadAdoptStory();

    private static int? ReadJoinSlot() {
        string? value = null;
        try {
            foreach (var arg in Environment.GetCommandLineArgs()) {
                if (arg.StartsWith(JoinSlotArgument, StringComparison.OrdinalIgnoreCase)) {
                    value = arg.Substring(JoinSlotArgument.Length);
                }
            }
        } catch (Exception e) {
            Logger.Debug($"Could not read command line arguments: {e.Message}");
        }

        value ??= Environment.GetEnvironmentVariable(JoinSlotEnvironment);
        if (string.IsNullOrWhiteSpace(value)) {
            return null;
        }

        if (int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var slot) &&
            slot is >= 1 and <= 4) {
            return slot;
        }

        Logger.Warn($"Ignoring invalid join slot '{value}' (expected 1-4)");
        return null;
    }

    private static bool ReadAdoptStory() {
        try {
            foreach (var arg in Environment.GetCommandLineArgs()) {
                if (arg.Equals(AdoptStoryArgument, StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals(AdoptStoryArgument + "=true", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals(AdoptStoryArgument + "=1", StringComparison.OrdinalIgnoreCase)) {
                    return true;
                }
            }
        } catch (Exception e) {
            Logger.Debug($"Could not read command line arguments: {e.Message}");
        }

        var env = Environment.GetEnvironmentVariable(AdoptStoryEnvironment);
        return env is "1" || string.Equals(env, "true", StringComparison.OrdinalIgnoreCase);
    }
}
