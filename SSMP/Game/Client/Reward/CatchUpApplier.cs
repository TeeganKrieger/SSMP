// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using SSMP.Game.Client.Save;
using SSMP.Game.History;
using SSMP.Game.World;
using SSMP.Networking.Client;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// Gives the player's character what the server says: the catch-up after picking a character and the /give and /wd
/// commands of admins (docs/design/catch-up.md). Only ever adds, except for a value that an admin sets, and only in
/// the loaded character of a world, never in a save of single player.
/// </summary>
internal class CatchUpApplier {
    private const int MaxMasks = 10;
    private const int MaxSilk = 18;
    private const int MaxToolUpgrades = 4;

    private readonly NetClient _netClient;

    private readonly List<(List<string> Grants, Action<string>? Reply, string By)> _waiting = [];

    /// <summary>Whether the data of the game is that of the character of a session.</summary>
    public Func<bool> OwnCharacter { get; set; } = () => false;

    /// <summary>Whether the player is down in a boss fight.</summary>
    public Func<bool> IsDown { get; set; } = () => false;

    /// <summary>The character was changed by the mod: nothing of it is news. The line for the History page, or null.</summary>
    public Action<string?>? Changed { get; set; }

    public CatchUpApplier(NetClient netClient) {
        _netClient = netClient;
    }

    public void RegisterHooks() {
        _waiting.Clear();
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
    }

    public void DeregisterHooks() {
        _waiting.Clear();
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
    }

    /// <summary>The catch-up that came with the picked character: given once it is loaded and free to move.</summary>
    public void CatchUp(List<string>? grants) {
        // A character picked before this one gets nothing of its list
        _waiting.Clear();
        if (grants is { Count: > 0 }) _waiting.Add((grants, null, ""));
    }

    /// <summary>A command of an admin.</summary>
    public void Handle(PersonalRequest request, Action<string> reply) {
        if (!_netClient.IsConnected || !IsSessionCharacter(out var pd)) {
            reply(Texts.Get("commands.give.not_loaded"));
            return;
        }

        try {
            if (request.Grants != null) {
                _waiting.Add((request.Grants, reply, request.By));
            } else if (request.Get != null) {
                reply(Field(request.Get) is { } field
                    ? Texts.Get("commands.give.field_value", ("field", field.Name), ("value", Text(field.GetValue(pd))))
                    : Texts.Get("commands.give.no_field", ("field", request.Get)));
            } else if (request.Set != null) {
                reply(Write(pd, request.Set, request.Value, request.By));
            }
        } catch (Exception e) {
            Logger.Warn($"Could not carry out the command of {request.By}: {e}");
            reply(Texts.Get("commands.give.did_not_work", ("error", e.Message)));
        }
    }

    private bool IsSessionCharacter(out PlayerData pd) {
        pd = PlayerData.instance;
        return pd != null && pd.profileID > 0 && MultiplayerSaveLocation.IsWorldCacheActive && OwnCharacter();
    }

    private void OnUpdate() {
        if (_waiting.Count == 0 || !_netClient.IsConnected || !IsSessionCharacter(out var pd)) return;

        var gameManager = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        if (gameManager == null || gameManager.GameState != GameState.PLAYING || hero == null ||
            gameManager.IsMemoryScene() || IsDown() || hero.controlReqlinquished && !pd.atBench) {
            return;
        }

        var jobs = _waiting.ToList();
        _waiting.Clear();
        foreach (var (grants, reply, by) in jobs) {
            var given = new List<string>();
            var failed = new List<string>();
            var changed = 0;
            foreach (var grant in grants) {
                try {
                    var (done, name) = Give(pd, grant);
                    if (!done) continue;

                    changed++;
                    if (name.Length > 0) given.Add(name);
                } catch (Exception e) {
                    failed.Add(grant);
                    Logger.Warn($"Could not give {grant}: {e.Message}");
                }
            }

            var names = Merge(given);
            var line = reply == null ? Game.World.CatchUp.Message(names) : null;
            if (changed > 0) Changed?.Invoke(line);

            if (line != null) UiManager.InternalChatBox.AddMessage(line);
            if (reply != null) {
                if (names.Count > 0) UiManager.InternalChatBox.AddMessage(Texts.Get("commands.give.gave_you", ("by", by), ("items", string.Join(", ", names))));
                var answer = changed == 0 ? Texts.Get("commands.give.nothing_new")
                    : names.Count > 0 ? Texts.Get("commands.give.given_items", ("items", string.Join(", ", names)))
                    : Texts.Get("commands.give.given");
                if (failed.Count > 0) {
                    answer = Texts.Get("commands.give.not_possible", ("answer", answer), ("items", string.Join(", ", failed)));
                }
                reply(answer);
            }

            TestEventLog.Log(
                "catchup_applied",
                ("asked", grants.Count), ("given", changed), ("names", names), ("failed", failed), ("by", by)
            );
        }
    }

    /// <summary>Abilities are named first. Single things of one sort are counted: "3 Mask Shards".</summary>
    private static List<string> Merge(List<string> names) =>
        names.GroupBy(n => n)
             .OrderByDescending(g => NewsTables.Abilities.Values.Contains(g.Key))
             // "+map" and the like name a sort of thing in texts.json, to be counted
             .Select(g => !g.Key.StartsWith("+", StringComparison.Ordinal) ? g.Key
                 : g.Count() == 1 ? Texts.Get("items.one_" + g.Key.Substring(1))
                 : Texts.Get("items.many_" + g.Key.Substring(1), ("count", g.Count())))
             .ToList();

    /// <returns>Whether the character has something it did not have, and what to call it, empty for nothing to say.</returns>
    private static (bool Done, string Name) Give(PlayerData pd, string grant) {
        var split = grant.IndexOf(':');
        if (split < 0) throw new ArgumentException("no kind");

        var kind = grant.Substring(0, split);
        var name = grant.Substring(split + 1);
        switch (kind) {
            case "pd": {
                var field = Field(name);
                if (field == null || field.FieldType != typeof(bool)) throw new ArgumentException("no such field");
                if ((bool) field.GetValue(pd)) return (false, "");

                pd.SetBool(name, true);
                pd.InvPaneHasNew = true;
                if (name == nameof(PlayerData.hasChargeSlash)) pd.InvNailHasNew = true;
                return (true, NameOfBool(name));
            }
            case "int":
                return Raise(pd, name);
            case "tool":
            case "skill": {
                var tool = ToolItemManager.GetToolByName(name) ?? throw new ArgumentException("no such tool");
                if (kind == "skill" && tool.Type != ToolItemType.Skill) return (false, "");
                if (tool.IsUnlocked || HasBetterTool(tool)) return (false, "");

                tool.Unlock(null, ToolItem.PopupFlags.None);
                return (true, tool.GetPopupName());
            }
            case "crest": {
                var crest = ToolItemManager.GetCrestByName(name) ?? throw new ArgumentException("no such crest");
                if (crest.IsUnlocked) return (false, "");

                crest.Unlock();
                string shown = crest.DisplayName;
                return (true, shown.Length > 0 ? shown + " Crest" : "");
            }
            case "item": {
                var item = CollectableItemManager.GetItemByName(name) ?? throw new ArgumentException("no such item");
                if (item.CollectedAmount > 0) return (false, "");

                item.Get(false);
                return (true, item.GetPopupName());
            }
            case "shard":
            case "spool":
            case "kit":
            case "pouch":
                return Piece(pd, kind, name);
            default:
                throw new ArgumentException("unknown kind");
        }
    }

    private static (bool, string) Raise(PlayerData pd, string grant) {
        var split = grant.IndexOf(':');
        var name = grant.Substring(0, split);
        var text = grant.Substring(split + 1);
        var field = Field(name);
        if (!Game.World.CatchUp.Counters.TryGetValue(name, out var max) || field == null) {
            throw new ArgumentException("no such counter");
        }

        var current = (int) field.GetValue(pd);
        // "+1" of the command, a number of the catch-up
        var target = int.Parse(text, CultureInfo.InvariantCulture);
        if (text.StartsWith("+", StringComparison.Ordinal)) target += current;
        target = System.Math.Min(target, max);
        if (target <= current) return (false, "");

        if (name == nameof(PlayerData.silkRegenMax)) {
            HeroController.instance.AddToMaxSilkRegen(target - current);
        } else {
            field.SetValue(pd, target);
        }

        pd.InvPaneHasNew = true;
        if (name == nameof(PlayerData.nailUpgrades)) {
            pd.InvNailHasNew = true;
            return (true, Texts.Get("items.stronger_needle"));
        }

        return (true, name == nameof(PlayerData.silkRegenMax) ? Texts.Get("items.silk_heart") : "");
    }

    /// <summary>One single mask shard, spool fragment or tool upgrade, and its source marked as done.</summary>
    private static (bool, string) Piece(PlayerData pd, string kind, string source) {
        var taken = Game.World.CatchUp.TakeSource(
            source, SceneManager.GetActiveScene().name,
            (room, id) => SceneData.instance.PersistentBools.TryGetValue(room, id, out var item) && item.Value,
            (room, id) => SceneData.instance.PersistentBools.SetValue(
                new PersistentItemData<bool> { SceneName = room, ID = id, Value = true }
            ),
            flag => pd.GetBool(flag),
            flag => pd.SetBool(flag, true),
            name => pd.QuestCompletionData.GetData(name) is var done && (done.IsCompleted || done.WasEverCompleted),
            name => {
                var wish = pd.QuestCompletionData.GetData(name);
                wish.HasBeenSeen = true;
                wish.IsAccepted = true;
                wish.SetCompleted();
                pd.QuestCompletionData.SetData(name, wish);
            },
            field => pd.GetInt(field),
            (field, value) => pd.SetInt(field, value)
        );
        if (!taken) return (false, "");

        // The source counts as done also at the maximum, which the piece never passes
        switch (kind) {
            case "shard":
                if (pd.maxHealthBase >= MaxMasks) return (source.Length > 0, "");

                pd.InvPaneHasNew = true;
                if (++pd.heartPieces >= 4) {
                    pd.heartPieces = 0;
                    HeroController.instance.AddToMaxHealth(1);
                    HeroController.instance.MaxHealthInstant();
                    // The HUD only shows a new mask once this is sent
                    EventRegister.SendEvent("MAX HP UP");
                }

                return (true, "+mask_shard");
            case "spool":
                if (pd.silkMax >= MaxSilk) return (source.Length > 0, "");

                SpoolPiece.Give(pd);
                return (true, "+spool_piece");
            case "kit":
                if (pd.ToolKitUpgrades >= MaxToolUpgrades) return (source.Length > 0, "");

                pd.ToolKitUpgrades++;
                return (true, "+crafting_kit");
            default:
                if (pd.ToolPouchUpgrades >= MaxToolUpgrades) return (source.Length > 0, "");

                pd.ToolPouchUpgrades++;
                return (true, "+tool_pouch");
        }
    }

    /// <summary>Whether a tool that replaces this one is unlocked: the old one stays gone.</summary>
    private static bool HasBetterTool(ToolItem tool) {
        var replaces = typeof(ToolItem).GetField("getReplaces", BindingFlags.NonPublic | BindingFlags.Instance);
        return replaces != null && ToolItemManager.GetAllTools().Any(
            other => other != null && other.IsUnlocked && replaces.GetValue(other) is ToolItem old && old == tool
        );
    }

    private static string NameOfBool(string name) {
        if (NewsTables.Abilities.TryGetValue(name, out var ability)) return ability;
        if (name.StartsWith("Has", StringComparison.Ordinal) && name.EndsWith("Map", StringComparison.Ordinal)) {
            return "+map";
        }

        if (name.StartsWith("hasPin", StringComparison.Ordinal)) return Texts.Get("items.map_pins");
        if (name.StartsWith("HasSlabKey", StringComparison.Ordinal) || name.StartsWith("collected", StringComparison.Ordinal) ||
            name == nameof(PlayerData.CollectedDustCageKey)) {
            return "+key";
        }

        return name switch {
            nameof(PlayerData.hasQuill) => Texts.Get("items.quill"),
            nameof(PlayerData.hasJournal) => Texts.Get("items.journal"),
            _ => ""
        };
    }

    private static FieldInfo? Field(string name) =>
        typeof(PlayerData).GetField(name, BindingFlags.Public | BindingFlags.Instance);

    private static string Text(object? value) =>
        Convert.ToString(value, CultureInfo.InvariantCulture) ?? "nothing";

    private string Write(PlayerData pd, string name, string text, string by) {
        var field = Field(name);
        if (field == null) return Texts.Get("commands.give.no_field", ("field", name));

        object? value = null;
        if (field.FieldType == typeof(bool) && bool.TryParse(text, out var on)) value = on;
        else if (field.FieldType == typeof(int) &&
                 int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) value = number;
        else if (field.FieldType == typeof(float) &&
                 float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real)) value = real;
        else if (field.FieldType == typeof(string)) value = text;

        if (value == null) return Texts.Get("commands.give.cannot_set", ("field", field.Name), ("type", field.FieldType.Name), ("text", text));

        var previous = Text(field.GetValue(pd));
        field.SetValue(pd, value);
        Changed?.Invoke(null);
        UiManager.InternalChatBox.AddMessage(Texts.Get("commands.give.set_for_you", ("by", by), ("field", field.Name), ("value", Text(value))));
        TestEventLog.Log("personal_set", ("name", field.Name), ("value", Text(value)), ("previous", previous), ("by", by));
        return Texts.Get("commands.give.field_set", ("field", field.Name), ("value", Text(value)), ("previous", previous));
    }
}
