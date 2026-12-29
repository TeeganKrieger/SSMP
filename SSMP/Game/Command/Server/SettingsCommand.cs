// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-18: Accept 16-bit number settings and report the value actually stored after limiting
// 2026-12-21 to 2026-12-24: Accept boss death and boss join modes by name
// 2026-12-24: Accept decimal number settings
// 2026-12-25: Refuse settings that the world has locked
// 2026-12-29: The texts that players read come from texts.json

using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using SSMP.Api.Command.Server;
using SSMP.Game.Server;
using SSMP.Game.Settings;
using SSMP.Api.Command;
using SSMP.Util;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Command for managing server settings.
/// </summary>
internal class SettingsCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/set";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.settings.description");

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <summary>
    /// The server manager instance.
    /// </summary>
    private readonly ServerManager _serverManager;

    /// <summary>
    /// The server settings.
    /// </summary>
    protected readonly ServerSettings ServerSettings;

    public SettingsCommand(ServerManager serverManager, ServerSettings serverSettings) {
        _serverManager = serverManager;
        ServerSettings = serverSettings;
    }

    /// <inheritdoc />
    public virtual void Execute(ICommandSender commandSender, string[] args) {
        if (args.Length < 2) {
            commandSender.SendMessage(Texts.Get("commands.settings.usage_value", ("trigger", Trigger)));
            return;
        }

        var settingName = args[1].ToLower().Replace("_", "").Replace("-", "");

        var propertyInfos = typeof(ServerSettings).GetProperties();

        PropertyInfo? settingProperty = null;
        foreach (var prop in propertyInfos) {
            // Check if the property name in lower case equals the argument
            if (prop.Name.ToLower().Equals(settingName)) {
                settingProperty = prop;
                break;
            }
            
            // Alternatively check for the alias attribute and all aliases
            var aliasAttribute = prop.GetCustomAttribute<SettingAliasAttribute>();
            if (aliasAttribute != null) {
                if (aliasAttribute.Aliases.Contains(settingName)) {
                    settingProperty = prop;
                    break;
                }
            }
        }

        if (settingProperty == null || !settingProperty.CanRead) {
            commandSender.SendMessage(Texts.Get("commands.settings.could_not_find_setting_with", ("settingName", settingName)));
            return;
        }
        
        var propName = settingProperty.Name;

        if (args.Length < 3) {
            // The user only supplied the name of the setting, so we print its value
            var currentValue = settingProperty.GetValue(ServerSettings, null);

            commandSender.SendMessage(Texts.Get("commands.settings.setting_currently_has_value", ("propName", propName), ("currentValue", currentValue)));
            return;
        }

        var newValueString = args[2];

        if (_serverManager.Worlds.SettingRefusal(propName) is { } locked) {
            commandSender.SendMessage(locked);
            return;
        }

        if (!settingProperty.CanWrite) {
            commandSender.SendMessage(Texts.Get("commands.settings.could_not_change_value_of", ("propName", propName)));
            return;
        }

        object newValueObject;

        if (settingProperty.PropertyType == typeof(bool)) {
            if (!bool.TryParse(newValueString, out var newValueBool)) {
                commandSender.SendMessage(Texts.Get("commands.settings.please_provide_a_boolean_value"));
                return;
            }

            newValueObject = newValueBool;
        } else if (propName == nameof(ServerSettings.BossDeathMode) &&
                   Enum.TryParse<BossDeathMode>(newValueString, true, out var deathMode)) {
            if (!Enum.IsDefined(typeof(BossDeathMode), deathMode)) {
                commandSender.SendMessage(Texts.Get("commands.settings.please_provide_normal_downed_respawnoutside"));
                return;
            }

            newValueObject = (byte) deathMode;
        } else if (propName == nameof(ServerSettings.BossJoinMode) &&
                   Enum.TryParse<BossJoinMode>(newValueString, true, out var joinMode)) {
            if (!Enum.IsDefined(typeof(BossJoinMode), joinMode)) {
                commandSender.SendMessage(Texts.Get("commands.settings.please_provide_off_ask_or"));
                return;
            }

            newValueObject = (byte) joinMode;
        } else if (settingProperty.PropertyType == typeof(byte)) {
            if (!byte.TryParse(newValueString, out var newValueByte)) {
                commandSender.SendMessage(Texts.Get("commands.settings.please_provide_a_byte_value"));
                return;
            }

            newValueObject = newValueByte;
        } else if (settingProperty.PropertyType == typeof(ushort)) {
            if (!ushort.TryParse(newValueString, out var newValueUShort)) {
                commandSender.SendMessage(Texts.Get("commands.settings.please_provide_a_whole_number"));
                return;
            }

            newValueObject = newValueUShort;
        } else if (settingProperty.PropertyType == typeof(float)) {
            if (!float.TryParse(
                    newValueString.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture,
                    out var newValueFloat
                )) {
                commandSender.SendMessage(Texts.Get("commands.settings.please_provide_a_number_e"));
                return;
            }

            newValueObject = newValueFloat;
        } else {
            commandSender.SendMessage(
                Texts.Get("commands.settings.could_not_change_value_of_2", ("propName", propName)));
            return;
        }

        if (settingProperty.GetValue(ServerSettings).Equals(newValueObject)) {
            commandSender.SendMessage(Texts.Get("commands.settings.setting_already_has_value", ("propName", propName), ("newValueObject", newValueObject)));
            return;
        }

        settingProperty.SetValue(ServerSettings, newValueObject, null);

        // Setters may clamp the value, so report the value that was actually stored
        newValueObject = settingProperty.GetValue(ServerSettings);

        commandSender.SendMessage(Texts.Get("commands.settings.changed_setting_to", ("propName", propName), ("newValueObject", newValueObject)));

        _serverManager.OnUpdateServerSettings();
    }
}
