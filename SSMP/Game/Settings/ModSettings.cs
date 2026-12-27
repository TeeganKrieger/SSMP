// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-18: Settings file per game instance, copied from the first with a new auth key
// 2026-12-18: Added the player's difficulty profile and the multiplayer save import prompt flag
// 2026-12-19: Added entity spawn switches and a preset join slot
// 2026-12-24: Added test-only world, character and worlds folder overrides
// 2026-12-25: Removed the setting that let multiplayer use the single-player save folder
// 2026-12-25: Full synchronisation is on by default, saved under a new key to drop the old default
// 2026-12-27: Added how solid other players are shown in boss fights
// 2026-12-27: Chat news

using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using SSMP.Api.Client;
using SSMP.Serialization;
using SSMP.Ui.Menu;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Settings;

/// <summary>
/// Settings class that stores user preferences.
/// </summary>
internal class ModSettings : IModSettings {
    /// <summary>
    /// The name of the file containing the mod settings of this process, which depends on the SSMP instance slot
    /// (see <see cref="InstanceSlot"/>).
    /// </summary>
    private static string ModSettingsFileName => InstanceSlot.SettingsFileName;

    /// <summary>
    /// Whether the settings file of this (non-zero) instance slot was created during <see cref="Load"/> by copying
    /// the settings of slot 0.
    /// </summary>
    [JsonIgnore]
    public bool CreatedFromDefaultInstance { get; private set; }

    /// <inheritdoc/>
    public event System.Action<string>? ChangedEvent;
    
    /// <summary>
    /// The authentication key for the user.
    /// </summary>
    public string? AuthKey { get; set; }

    /// <summary>
    /// The keybinds for SSMP.
    /// </summary>
    [JsonConverter(typeof(PlayerActionSetConverter))]
    public Keybinds Keybinds { get; } = new();

    /// <inheritdoc/>
    public string ConnectAddress {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(ConnectAddress));
        }
    } = "";

    /// <summary>How solid the other players are shown during a boss fight, in percent. 100 is not faded.</summary>
    public int BossFightOpacity { get; set; } = 100;

    /// <summary>Whether the chat tells what the players have done.</summary>
    public bool NewsInChat { get; set; } = true;

    /// <inheritdoc/>
    public int ConnectPort {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(ConnectPort));
        }
    } = -1;

    /// <inheritdoc/>
    public string Username {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(Username));
        }
    } = "";

    /// <inheritdoc/>
    public bool DisplayPing {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(DisplayPing));
        }
    } = true;

    /// <summary>
    /// Set of addon names for addons that are disabled by the user.
    /// </summary>
    // ReSharper disable once AutoPropertyCanBeMadeGetOnly.Global
    public HashSet<string> DisabledAddons { get; set; } = [];

    /// <inheritdoc/>
    /// <remarks>
    /// Saved under its own name: older files hold the old default (off), which no menu could change. Without it a host
    /// gets the game's save slots instead of the worlds, and enemies and the world are not synchronised.
    /// </remarks>
    [JsonProperty("SyncEverything")]
    // ReSharper disable once AutoPropertyCanBeMadeGetOnly.Global
    public bool FullSynchronisation {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(FullSynchronisation));
        }
    } = true;

    /// <summary>
    /// The last used server settings in a hosted server.
    /// </summary>
    public ServerSettings? ServerSettings { get; set; }

    /// <summary>
    /// The settings for the MatchMaking Server (MMS).
    /// </summary>
    public MmsSettings MmsSettings { get; set; } = new();

    /// <summary>The world a host picks without the menus (tests), or null to ask.</summary>
    [Newtonsoft.Json.JsonIgnore]
    public string? World { get; set; }

    /// <summary>The character that is picked without the menus (tests), or null to ask.</summary>
    [Newtonsoft.Json.JsonIgnore]
    public string? Character { get; set; }

    /// <summary>
    /// An own folder for the worlds of this game (tests with several games on one computer), null for the normal one.
    /// </summary>
    [Newtonsoft.Json.JsonIgnore]
    public string? DevWorldsFolder { get; set; }

    /// <summary>
    /// Whether clients create entities that the scene host spawned (summons, projectiles that are entities) by
    /// resolving the prefab from the spawning entity's FSM actions. Default on. Off keeps only the Grass Ball case.
    /// See docs/design/summon-sync.md.
    /// </summary>
    public bool GenericEntitySpawn { get; set; } = true;

    /// <summary>
    /// Whether a scene client deactivates entity-type objects (enemies, summons) that its own scripts spawn from the
    /// global pool, because the scene host spawns them and sends them with an EntitySpawn packet. Without this the
    /// client would run a second, unsynchronised copy. Default on. See docs/design/summon-sync.md.
    /// </summary>
    public bool SuppressClientSummons { get; set; } = true;

    /// <summary>
    /// The save slot (1-4) a joining client uses without showing the slot screen, or null to ask (show the slot
    /// screen). Set with <c>/joinslot</c>; the launch argument <c>--ssmp-join-slot</c> still wins. Slot 0 is invalid.
    /// </summary>
    public int? JoinSlot { get; set; }

    /// <summary>
    /// The join slot in effect and where it comes from ("argument" for the launch option, "setting" for
    /// <see cref="JoinSlot"/>), or null slot to show the slot screen.
    /// </summary>
    [Newtonsoft.Json.JsonIgnore]
    public (int? Slot, string Source) EffectiveJoinSlot =>
        Util.LaunchOptions.JoinSlot != null ? (Util.LaunchOptions.JoinSlot, "argument") :
        JoinSlot is >= 1 and <= 4 ? (JoinSlot, "setting") : (null, "ui");

    /// <summary>
    /// Whether the one-time prompt to copy single-player saves into the multiplayer save folder was handled.
    /// </summary>
    public bool MultiplayerSaveImportPrompted { get; set; }

    /// <summary>
    /// The difficulty (assist) profile that the local player chose for themselves. Applied locally while connected
    /// to a server and sent to the server. Use <see cref="SetDifficulty"/> to change it from code, so that the change
    /// is persisted and logged. Setting a different profile invokes <see cref="ChangedEvent"/>.
    /// </summary>
    public DifficultyProfile Difficulty {
        get;
        set {
            value ??= new DifficultyProfile();
            if (value.Equals(field)) return;
            field = value;
            ChangedEvent?.Invoke(nameof(Difficulty));
        }
    } = new();

    /// <summary>
    /// Change the difficulty profile, save the mod settings and log the change as a test event.
    /// </summary>
    /// <param name="profile">The new profile. A copy is stored.</param>
    /// <param name="source">Where the change came from, for logging (e.g. "ui" or "command").</param>
    public void SetDifficulty(DifficultyProfile profile, string source) {
        var copy = profile.Clone();
        copy.Sanitize();

        Logger.Info($"Difficulty profile set from {source}: {copy.ToDisplayString()}");
        TestEventLog.Log(
            "difficulty_set",
            ("player", Username),
            ("source", source),
            ("profile", copy.ToLogObject())
        );

        Difficulty = copy;
        Save();
    }
    
    /// <summary>
    /// Load the mod settings from file or create a new instance.
    /// </summary>
    /// <returns>The mod settings instance.</returns>
    public static ModSettings Load() {
        var path = FileUtil.GetConfigPath();
        var filePath = Path.Combine(path, ModSettingsFileName);
        if (!Directory.Exists(path)) {
            return New();
        }

        // Try to load the mod settings from the file or construct a new instance if the util returns null
        var modSettings = File.Exists(filePath) ? FileUtil.LoadObjectFromJsonFile<ModSettings>(filePath) : null;
        if (modSettings == null && InstanceSlot.Slot != 0) {
            modSettings = CreateFromDefaultInstance(path);
        }

        if (modSettings == null) {
            return New();
        }

        // The file may have been edited by hand, so make sure the difficulty profile is valid
        // ReSharper disable once ConstantNullCoalescingCondition
        modSettings.Difficulty ??= new DifficultyProfile();
        modSettings.Difficulty.Sanitize();

        return modSettings;

        ModSettings New() {
            var newModSettings = new ModSettings();
            newModSettings.Save();
            return newModSettings;
        }
    }

    /// <summary>
    /// Create the settings of a non-zero instance slot by copying the settings of slot 0 (if they exist) with a
    /// freshly generated auth key, so that servers see this instance as a different player.
    /// </summary>
    /// <param name="path">The SSMP config folder.</param>
    /// <returns>The new settings, already saved, or null if slot 0 has no settings file.</returns>
    private static ModSettings? CreateFromDefaultInstance(string path) {
        var defaultFilePath = Path.Combine(path, InstanceSlot.DefaultSettingsFileName);
        if (!File.Exists(defaultFilePath)) {
            return null;
        }

        var modSettings = FileUtil.LoadObjectFromJsonFile<ModSettings>(defaultFilePath);
        if (modSettings == null) {
            return null;
        }

        modSettings.AuthKey = AuthUtil.GenerateAuthKey();
        modSettings.CreatedFromDefaultInstance = true;
        modSettings.Save();

        Logger.Info(
            $"Created settings for SSMP instance slot {InstanceSlot.Slot} from {InstanceSlot.DefaultSettingsFileName}" +
            " with a new auth key"
        );
        return modSettings;
    }

    /// <summary>
    /// Save the mod settings to file.
    /// </summary>
    public void Save() {
        var path = FileUtil.GetConfigPath();
        var filePath = Path.Combine(path, ModSettingsFileName);

        if (!Directory.Exists(path)) {
            Directory.CreateDirectory(path);
        }

        FileUtil.WriteObjectToJsonFile(this, filePath);
    }
}
