using System;
using System.Globalization;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Util;

/// <summary>
/// Launch arguments and environment variables that automated tests (and users) can use to steer the client without
/// UI interaction: <c>--ssmp-join-slot=&lt;1-4&gt;</c> / <c>SSMP_JOIN_SLOT</c> chooses the save slot of a joining client
/// and the world and character of a session.
/// </summary>
internal static class LaunchOptions {
    private const string JoinSlotArgument = "--ssmp-join-slot=";
    private const string JoinSlotEnvironment = "SSMP_JOIN_SLOT";
    private const string WorldArgument = "--ssmp-world=";
    private const string CharacterArgument = "--ssmp-character=";
    private const string ExportArgument = "--ssmp-export=";

    /// <summary>The world a host picks without the menus (<c>SSMP_WORLD</c>), or null.</summary>
    public static string? World { get; } = Read(WorldArgument, "SSMP_WORLD");

    /// <summary>The character that is picked without the menus (<c>SSMP_CHARACTER</c>), or null.</summary>
    public static string? Character { get; } = Read(CharacterArgument, "SSMP_CHARACTER");

    /// <summary>An export without the menus: <c>world|character|slot</c> (<c>SSMP_EXPORT</c>), or null.</summary>
    public static string? Export { get; } = Read(ExportArgument, "SSMP_EXPORT");

    private static string? Read(string argument, string variable) {
        string? value = null;
        try {
            foreach (var arg in Environment.GetCommandLineArgs()) {
                if (arg.StartsWith(argument, StringComparison.OrdinalIgnoreCase)) value = arg.Substring(argument.Length);
            }
        } catch (Exception e) {
            Logger.Debug($"Could not read command line arguments: {e.Message}");
        }

        value ??= Environment.GetEnvironmentVariable(variable);
        return string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
    }

    /// <summary>
    /// The save slot (1-4) that a joining client should use without showing the slot selection, or null.
    /// </summary>
    public static int? JoinSlot { get; } = ReadJoinSlot();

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
}
