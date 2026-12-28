// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SSMP.Game.World;

/// <summary>What /door or /flags asks of a player's game.</summary>
/// <param name="Verb">"list", "open", "close" or "flags".</param>
/// <param name="Selector">The doors (number, name or "all"), or the filter of the flags.</param>
/// <param name="Save">Whether a forced door is to be written to the world.</param>
/// <param name="Page">The page of a list, from 1.</param>
internal record RoomAdminRequest(string Verb, string Selector, bool Save, int Page) {
    public string Encode() =>
        string.Join("\n", Verb, Selector, Save ? "1" : "0", Page.ToString(CultureInfo.InvariantCulture));

    public static RoomAdminRequest? Decode(string key) {
        var parts = key.Split('\n');
        return parts.Length == 4 && int.TryParse(parts[3], out var page)
            ? new RoomAdminRequest(parts[0], parts[1], parts[2] == "1", page)
            : null;
    }
}

/// <summary>The words and pages of the room commands of admins. Nothing of the game in here.</summary>
internal static class RoomAdmin {
    /// <summary>Lines of a list that fit into the chat at once.</summary>
    public const int PageLines = 6;

    public const string DoorUsage =
        "Usage: /door list [page] or /door open|close <number|name|all> [--save]";

    /// <summary>The arguments of /door, with the command itself first. Null if they make no sense.</summary>
    public static RoomAdminRequest? ParseDoor(string[] args) {
        var rest = args.Skip(1).ToList();
        var save = rest.RemoveAll(a => a.Equals("--save", StringComparison.OrdinalIgnoreCase)) > 0;
        var verb = rest.Count == 0 ? "list" : rest[0].ToLowerInvariant();
        var selector = string.Join(" ", rest.Skip(1));
        switch (verb) {
            case "list" when !save:
                if (selector.Length == 0) return new RoomAdminRequest(verb, "", false, 1);
                return TryPage(selector, out var page) ? new RoomAdminRequest(verb, "", false, page) : null;
            case "open" or "close" when selector.Length > 0:
                return new RoomAdminRequest(verb, selector, save, 1);
            default:
                return null;
        }
    }

    /// <summary>The arguments of /flags [filter] [page], with the command itself first.</summary>
    public static RoomAdminRequest ParseFlags(string[] args) {
        var rest = args.Skip(1).ToList();
        var page = 1;
        if (rest.Count > 0 && TryPage(rest[^1], out var last)) {
            page = last;
            rest.RemoveAt(rest.Count - 1);
        }

        return new RoomAdminRequest("flags", string.Join(" ", rest), false, page);
    }

    private static bool TryPage(string text, out int page) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out page) && page > 0;

    /// <summary>
    /// The places of the meant doors in the list: a number from 1, "all", or a part of the name. An exact name counts
    /// before parts of others.
    /// </summary>
    public static List<int> Pick(IReadOnlyList<string> names, string selector) {
        var all = Enumerable.Range(0, names.Count);
        if (selector.Equals("all", StringComparison.OrdinalIgnoreCase)) return all.ToList();
        if (TryPage(selector, out var number)) return number <= names.Count ? [number - 1] : [];

        var exact = all.Where(i => names[i].Equals(selector, StringComparison.OrdinalIgnoreCase)).ToList();
        return exact.Count > 0
            ? exact
            : all.Where(i => names[i].IndexOf(selector, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
    }

    /// <summary>One page of a list with its heading. A page past the end is the last one.</summary>
    /// <param name="next">The command for another page, without the number.</param>
    public static List<string> Page(string title, IReadOnlyList<string> lines, int page, string next) {
        var pages = System.Math.Max(1, (lines.Count + PageLines - 1) / PageLines);
        page = System.Math.Min(System.Math.Max(1, page), pages);
        var result = new List<string> {
            pages == 1 ? $"{title} ({lines.Count}):" : $"{title} ({lines.Count}, page {page}/{pages}, {next} <page>):"
        };
        result.AddRange(lines.Skip((page - 1) * PageLines).Take(PageLines));
        return result;
    }

    private static string Quote(string text) => text.Contains(' ') ? $"\"{text}\"" : text;

    /// <summary>How an item of a room is changed with /wd.</summary>
    /// <param name="world">Null if the item is not synchronised.</param>
    public static string ItemLine(string scene, string id, bool isInt, string value, bool? world) {
        var name = isInt ? $"{id}|int" : id;
        return world switch {
            true => $"{name} = {value} [world] /wd set {scene} {Quote(name)} <{(isInt ? "number" : "true|false")}>",
            false => $"{name} = {value} [personal]",
            _ => $"{name} = {value} [not synced]"
        };
    }

    /// <summary>A value of PlayerData and how it is changed with /wd.</summary>
    /// <param name="perPlayer">The server keeps it for each player: /wd needs a name.</param>
    public static string DataLine(string name, string value, bool world, bool perPlayer) => world
        ? $"{name} = {value} [world] /wd set pd {name} <value>{(perPlayer ? " <player>" : "")}"
        : $"{name} = {value} [personal]";
}
