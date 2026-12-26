// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Globalization;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Util;

/// <summary>
/// Launch arguments and environment variables that automated tests (and users) can use to steer the client without
/// UI interaction: <c>--ssmp-join-slot=&lt;1-4&gt;</c> / <c>SSMP_JOIN_SLOT</c> chooses the save slot of a joining client
/// and the world and character of a session. For a world that a test makes: <c>--ssmp-gamemode=</c>,
/// <c>--ssmp-preset=</c> and <c>--ssmp-rules=</c>; for a character: <c>--ssmp-difficulty=</c>. In a Manhunt lobby:
/// <c>--ssmp-team=</c> and <c>--ssmp-hunt-start=</c>.
/// </summary>
internal static class LaunchOptions {
    private const string JoinSlotArgument = "--ssmp-join-slot=";
    private const string JoinSlotEnvironment = "SSMP_JOIN_SLOT";
    private const string WorldArgument = "--ssmp-world=";
    private const string CharacterArgument = "--ssmp-character=";

    /// <summary>The world a host picks without the menus (<c>SSMP_WORLD</c>), or null.</summary>
    public static string? World { get; } = Read(WorldArgument, "SSMP_WORLD");

    /// <summary>The character that is picked without the menus (<c>SSMP_CHARACTER</c>), or null.</summary>
    public static string? Character { get; } = Read(CharacterArgument, "SSMP_CHARACTER");

    /// <summary>The gamemode of a world that is made without the menus (<c>SSMP_GAMEMODE</c>): standard, steelsoul or manhunt.</summary>
    public static string? Gamemode { get; } = Read("--ssmp-gamemode=", "SSMP_GAMEMODE");

    /// <summary>The preset of its rules (<c>SSMP_PRESET</c>), such as brutal.</summary>
    public static string? Preset { get; } = Read("--ssmp-preset=", "SSMP_PRESET");

    /// <summary>Single rules on top of the preset (<c>SSMP_RULES</c>): <c>silkBase=5,revivals=0</c>.</summary>
    public static string? Rules { get; } = Read("--ssmp-rules=", "SSMP_RULES");

    /// <summary>The preset of the difficulty of a character (<c>SSMP_DIFFICULTY</c>), such as easy.</summary>
    public static string? Difficulty { get; } = Read("--ssmp-difficulty=", "SSMP_DIFFICULTY");

    /// <summary>The team to take in a Manhunt lobby (<c>SSMP_TEAM</c>): runner or hunter.</summary>
    public static string? Team { get; } = Read("--ssmp-team=", "SSMP_TEAM");

    /// <summary>
    /// The host starts the match when this many players have a team (<c>SSMP_HUNT_START</c>), or null.
    /// </summary>
    public static int? HuntStart { get; } =
        int.TryParse(Read("--ssmp-hunt-start=", "SSMP_HUNT_START"), out var players) && players > 0 ? players : null;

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
