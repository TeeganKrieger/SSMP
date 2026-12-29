// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Text.RegularExpressions;
using SSMP.Game.Server;
using SSMP.Logging;
using SSMP.Util;

namespace SSMPServer.Web;

/// <summary>
/// "WebPageMapSource" in consolesettings.json: what differs from the built-in values of <see cref="SketchMap"/>, for
/// when the site of the picture changes it. Everything may be left out.
/// </summary>
internal class SketchMapSource {
    /// <summary>The address of the tiles with {z}, {x} and {y}.</summary>
    public string? Tiles { get; set; }

    /// <summary>The page that the credit under the map links to.</summary>
    public string? Page { get; set; }

    public double? Scale { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }

    /// <summary>Places of the areas that the picture shows apart, by the beginning of their rooms' names.</summary>
    public Dictionary<string, SketchPlace>? Areas { get; set; }
}

/// <summary>
/// How a part of the game's map lies on the picture: a place of the game is at (X + Scale * x, Y - Scale * y), measured
/// from the reference room. Without a scale nobody is drawn there.
/// </summary>
internal record SketchPlace(double? Scale, double X, double Y);

/// <summary>
/// The sketch map of the web page. The picture is loaded by the browser of the visitor from the site that has it; this
/// server neither has nor passes on any of it. Everything known about that picture stands here and nowhere else.
/// </summary>
internal sealed class SketchMap {
    /// <summary>
    /// Units of the picture: 2048 x 1024 for the whole; its content ends earlier. A tile has 1024 pixels and shows 128
    /// units at the finest level (1), twice as many at each further one (up to 5).
    /// </summary>
    private const int Width = 1600, Height = 900, FinestLevel = 1, CoarsestLevel = 5, FinestTile = 128;

    private const string Tiles = "https://scripterswarmap.b-cdn.net/ss_sketch_v3/{z}_{x}_{y}.webp?v=1";
    private const string Page = "https://scripterswar.com/silksong/map?image=sketch";

    /// <summary>Pharloom. Found by laying the rooms of all 33 areas over the picture; they agree to half a unit.</summary>
    private static readonly SketchPlace Main = new(19.2, 197.9, 673.9);

    /// <summary>
    /// Rooms that are not where the rest of the map is, by the beginning of their names; the first that fits counts. In
    /// the game the islands lie over one another, the picture shows them side by side. Their places were found like the
    /// one of <see cref="Main"/>, each with a clear match.
    /// </summary>
    private static readonly (string Rooms, string Area, SketchPlace Place)[] Apart = [
        ("Bay_Island_Twins", "twin_isles", new SketchPlace(19.1, 178.3, 764.2)),
        ("Bay_Island_Tavern", "salty_shell", new SketchPlace(19.2, 162.6, 649.7)),
        ("Bay_Island_Pillars", "pillars", new SketchPlace(19.2, 148.4, 586.1)),
        ("Bay_Island_Clam", "clambite_cove", new SketchPlace(19.3, 228.0, 685.5)),
        ("Bay_Island_Test", "sharpshoal_reef", new SketchPlace(19.3, 264.2, 816.9)),
        ("Bay_Island", "gamorga", new SketchPlace(19.3, 275.1, 522.6)),
        ("Bay_Mansion", "saltbreak_manor", new SketchPlace(19.2, 603.6, 662.2)),
        ("Bay_Fort", "scourers_fort", new SketchPlace(19.3, 504.8, 832.8)),
        ("Bay_Cave", "drowned_depths", new SketchPlace(19.3, 396.4, 570.1)),
        ("Bay_Ship", "dauntilus", new SketchPlace(20.7, 229.4, 770.4)),
        // Not on the picture
        ("Bay_Treasure_Island", "hatchery_rock", new SketchPlace(null, 0, 0)),
        ("Bay_Armada", "hatchery_rock", new SketchPlace(null, 0, 0)),
        ("Bay_Raft", "open_sea", new SketchPlace(null, 0, 0)),
        ("Bay_Open_Sea", "open_sea", new SketchPlace(null, 0, 0)),
        ("Abandoned_Town", "surface", new SketchPlace(null, 0, 0)),
        ("Cradle_Destroyed_Challenge", "surface", new SketchPlace(null, 0, 0))
    ];

    /// <summary>
    /// The zones of the game and their names in "map_areas" of texts.json, as the game calls them in English. Those
    /// without a name there are made readable by <see cref="Readable"/>. The areas of <see cref="Apart"/> are names of
    /// "map_areas" too.
    /// </summary>
    private static readonly Dictionary<string, string> Zones = new() {
        ["PATH_OF_BONE"] = "marrow", ["GREYMOOR"] = "greymoor", ["SHELLWOOD_THICKET"] = "shellwood",
        ["RED_CORAL_GORGE"] = "sands_of_karak", ["CITY_OF_SONG"] = "choral_chambers", ["THE_SLAB"] = "slab",
        ["DUSTPENS"] = "sinners_road", ["BELLTOWN"] = "bellhart", ["HUNTERS_NEST"] = "hunters_march",
        ["BONETOWN"] = "bone_bottom", ["MOSS_CAVE"] = "moss_grotto", ["PHARLOOM_BAY"] = "pharloom_bay",
        ["DOCKS"] = "deep_docks", ["WILDS"] = "far_fields", ["WEAVER_SHRINE"] = "weavenest_atla",
        ["BONECHURCH"] = "ruined_chapel", ["MOSSTOWN"] = "mosshome", ["LIBRARY"] = "whispering_vaults",
        ["CLOVER"] = "verdania", ["UNDERSTORE"] = "underworks", ["COG_CORE"] = "cogwork_core", ["PEAK"] = "mount_fay",
        ["DUST_MAZE"] = "mist", ["WARD"] = "whiteward", ["HANG"] = "high_halls", ["ARBORIUM"] = "memorium",
        ["CRADLE"] = "cradle", ["PILGRIMS_REST"] = "pilgrims_rest", ["HALFWAY_HOUSE"] = "halfway_home",
        ["JUDGE_STEPS"] = "blasted_steps", ["MEMORY"] = "memory", ["CRAWLSPACE"] = "wormways",
        ["WISP"] = "wisp_thicket", ["SWAMP"] = "bilewater", ["ABYSS"] = "abyss", ["AQUEDUCT"] = "putrified_ducts",
        ["SURFACE"] = "surface", ["FRONT_GATE"] = "grand_gate", ["KELP_FOREST"] = "drowned_depths",
        ["BAY_FORT"] = "scourers_fort", ["UNDERSEA"] = "undersea"
    };

    /// <summary>The zone of the whole Citadel, also given to rooms that the map has in one of its parts.</summary>
    private const string Citadel = "CITY_OF_SONG";

    private readonly SketchPlace _main = Main;
    private readonly Dictionary<string, SketchPlace> _apart = Apart.ToDictionary(a => a.Rooms, a => a.Place);

    /// <summary>What the page needs to know to show the picture.</summary>
    public object Picture { get; }

    /// <summary>The only foreign host that the page may load pictures from.</summary>
    public string Host { get; }

    public SketchMap(SketchMapSource? source) {
        var tiles = source?.Tiles ?? Tiles;
        if (!TryGetHost(tiles, out var host) || !tiles.Contains("{z}") || !tiles.Contains("{x}") || !tiles.Contains("{y}")) {
            Logger.Warn("Web page: \"Tiles\" of \"WebPageMapSource\" is no address with {z}, {x} and {y}, the built-in one is used");
            tiles = Tiles;
            TryGetHost(tiles, out host);
        }

        var page = source?.Page ?? Page;
        if (!TryGetHost(page, out _)) page = Page;

        Host = host;
        Picture = new {
            tiles, page, site = new Uri(page).Host, width = Width, height = Height,
            finest = FinestLevel, coarsest = CoarsestLevel, tile = FinestTile
        };
        if (source == null) return;

        _main = new SketchPlace(source.Scale ?? Main.Scale, source.X ?? Main.X, source.Y ?? Main.Y);
        foreach (var (rooms, place) in source.Areas ?? []) {
            if (_apart.ContainsKey(rooms) && place != null) _apart[rooms] = place;
            else Logger.Warn($"Web page: \"WebPageMapSource\" has no area \"{rooms}\"");
        }
    }

    /// <summary>
    /// The scheme and host of an address, safe to stand in the content policy: https, or http on this computer.
    /// </summary>
    private static bool TryGetHost(string address, out string host) {
        host = "";
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback) ||
            uri.UserInfo.Length > 0 || !Regex.IsMatch(uri.Authority, @"\A[A-Za-z0-9.-]+(:[0-9]+)?\z")) {
            return false;
        }

        host = $"{uri.Scheme}://{uri.Authority}";
        return true;
    }

    /// <summary>
    /// The name of the area a player is in. The name of a room is never shown.
    /// </summary>
    public static string Area(ServerPlayerData player) {
        if (player.Whereabouts is not { } at) return player.Room.Name.Length == 0 ? "" : AreaName("unknown");

        foreach (var (rooms, area, _) in Apart) {
            if (IsRoom(at.MapRoom, rooms) || IsRoom(at.Scene, rooms)) return AreaName(area);
        }

        var zone = at.Zone is "" or "NONE" || at.Zone == Citadel && at.MapZone is not ("" or "NONE")
            ? at.MapZone
            : at.Zone;
        if (zone is "" or "NONE") return AreaName("unknown");

        return Zones.TryGetValue(zone, out var known) ? AreaName(known) : Readable(zone);
    }

    private static string AreaName(string name) => Texts.Get($"map_areas.{name}");

    /// <summary>
    /// Where the player is on the picture, or was last: null if never on it. Current is false for a last place, and
    /// Drawn is false if the player is on the map of the game now, but not on the picture.
    /// </summary>
    public (double X, double Y, bool Current)? Place(ServerPlayerData player, out bool drawn) {
        drawn = true;
        if (player.LastPlace is not { } at) return null;

        var place = _main;
        foreach (var (rooms, _, _) in Apart) {
            if (!IsRoom(at.MapRoom, rooms)) continue;

            place = _apart[rooms];
            break;
        }

        var current = ReferenceEquals(at, player.Whereabouts);
        if (place.Scale is not { } scale) {
            drawn = !current;
            return null;
        }

        var x = System.Math.Round(place.X + scale * at.Place.X, 1);
        var y = System.Math.Round(place.Y - scale * at.Place.Y, 1);
        if (x is >= 0 and <= Width && y is >= 0 and <= Height) return (x, y, current);

        drawn = !current;
        return null;
    }

    /// <summary>"Bay_Fort" is the beginning of "Bay_Fort_01" and "Bay_Fort", not of "Bay_Fortune".</summary>
    private static bool IsRoom(string room, string beginning) =>
        room.StartsWith(beginning, StringComparison.OrdinalIgnoreCase) &&
        (room.Length == beginning.Length || room[beginning.Length] == '_');

    /// <summary>"CORAL_CAVERNS" as "Coral Caverns".</summary>
    private static string Readable(string zone) => string.Join(' ', zone
        .Split('_', StringSplitOptions.RemoveEmptyEntries)
        .Select(word => char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()));
}
