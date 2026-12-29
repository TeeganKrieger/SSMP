// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Game.Settings;
using SSMP.Ui;
using SSMP.Util;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Client command for viewing and changing the local player's own difficulty (assist) profile, which is stored in the
/// mod settings. Changes are persisted and, while connected, applied immediately and sent to the server.
/// <para>
/// Syntax:
/// <c>/difficulty</c> (show own profile),
/// <c>/difficulty presets</c> (list presets and settings),
/// <c>/difficulty &lt;preset&gt;</c>,
/// <c>/difficulty reset</c>,
/// <c>/difficulty set &lt;setting&gt; &lt;value&gt;</c> (multipliers as percentage <c>200</c>/<c>200%</c> or
/// multiplier <c>2x</c>),
/// <c>/difficulty &lt;player&gt;</c> (read-only view of another player's profile; forwarded to the server).
/// </para>
/// </summary>
internal class DifficultyCommand : IClientCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/difficulty";

    /// <inheritdoc />
    public string[] Aliases => ["/diff", "/assist"];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.difficulty_own.description");

    /// <summary>
    /// The mod settings that store the profile.
    /// </summary>
    private readonly ModSettings _modSettings;

    /// <summary>
    /// Function that sends the given chat message to the server as is and returns whether it was sent (i.e. whether
    /// the client is connected).
    /// </summary>
    private readonly Func<string, bool> _sendToServer;

    /// <summary>The own name while the server has a world open, null otherwise.</summary>
    private readonly Func<string?> _nameInWorld;

    public DifficultyCommand(ModSettings modSettings, Func<string, bool> sendToServer, Func<string?> nameInWorld) {
        _modSettings = modSettings;
        _sendToServer = sendToServer;
        _nameInWorld = nameInWorld;
    }

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        if (_nameInWorld() is { } own) {
            ShowFromServer(arguments, own);
            return;
        }

        if (arguments.Length < 2) {
            ShowOwn();
            return;
        }

        var action = arguments[1].ToLowerInvariant();
        switch (action) {
            case "presets":
            case "list":
            case "help":
                ShowPresets();
                return;
            case "reset":
                SetProfile(new DifficultyProfile());
                return;
            case "set":
                if (arguments.Length < 4) {
                    Reply(Texts.Get("commands.difficulty_own.usage_set", ("trigger", Trigger)));
                    return;
                }

                var profile = _modSettings.Difficulty.Clone();
                if (!profile.TrySetSetting(arguments[2], arguments[3], out var result)) {
                    Reply(result);
                    return;
                }

                Reply(result);
                SetProfile(profile);
                return;
        }

        if (DifficultyProfile.TryCreateFromPreset(action, out var presetProfile)) {
            SetProfile(presetProfile);
            return;
        }

        // Not a keyword or preset, so treat it as a player name and let the server answer with their profile
        var message = $"{Trigger} {string.Join(" ", arguments.Skip(1))}";
        var sent = _sendToServer(message);
        TestEventLog.Log(
            "difficulty_view_request",
            ("target", string.Join(" ", arguments.Skip(1))),
            ("sent", sent)
        );

        if (!sent) {
            Reply(
                Texts.Get("commands.difficulty_own.unknown_preset_presets_viewing_other", ("preset", arguments[1]), ("presets", string.Join(", ", DifficultyProfile.PresetNames)))
            );
        }
    }

    /// <summary>
    /// With a world open the difficulty belongs to the character and the server knows it: every way of the command
    /// only shows.
    /// </summary>
    private void ShowFromServer(string[] arguments, string own) {
        var target = own;
        if (arguments.Length >= 2) {
            var first = arguments[1].ToLowerInvariant();
            if (first is "set" or "reset" || DifficultyProfile.TryCreateFromPreset(first, out _)) {
                Reply(Texts.Get("commands.difficulty_own.the_difficulty_belongs_to_your"));
            } else if (first is "presets" or "list" or "help") {
                ShowPresets();
                return;
            } else {
                target = string.Join(" ", arguments.Skip(1));
            }
        }

        var sent = _sendToServer($"{Trigger} {target}");
        TestEventLog.Log("difficulty_view_request", ("target", target), ("sent", sent));
    }

    /// <summary>
    /// Store the given profile in the mod settings (which persists it, applies it and syncs it while connected) and
    /// show the result.
    /// </summary>
    private void SetProfile(DifficultyProfile profile) {
        _modSettings.SetDifficulty(profile, "command");
        ShowOwn();
    }

    /// <summary>
    /// Show the local player's profile in chat.
    /// </summary>
    private void ShowOwn() {
        var lines = _modSettings.Difficulty.ToDisplayString().Split('\n');
        Reply(Texts.Get("commands.difficulty_own.your_difficulty", ("profile", lines[0])));
        foreach (var line in lines.Skip(1)) {
            Reply(line);
        }
    }

    /// <summary>
    /// Show the available presets and settings in chat.
    /// </summary>
    private void ShowPresets() {
        Reply(Texts.Get("commands.difficulty_own.presets", ("presets", string.Join(", ", DifficultyProfile.PresetNames))));
        Reply(Texts.Get("commands.difficulty_own.usage_reset_set", ("trigger", Trigger)));
        foreach (var (name, description) in DifficultyProfile.SettingDescriptions) {
            Reply($"  {name}: {description}");
        }
    }

    /// <summary>
    /// Write a message to the local chat box.
    /// </summary>
    private static void Reply(string message) {
        UiManager.InternalChatBox.AddMessage(message);
    }
}
