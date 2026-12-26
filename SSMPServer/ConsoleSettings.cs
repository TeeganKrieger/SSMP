// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-24: Added settings for the world name and the web page, including its map
// 2026-12-25: Added gamemode, preset and rules of a new world

namespace SSMPServer;

/// <summary>
/// Class that houses settings for the console program specifically. Settings that should be known upon starting
/// the console program specifically.
/// </summary>
internal class ConsoleSettings {
    /// <summary>
    /// The port that the console program should run on.
    /// </summary>
    public int Port { get; set; } = 26960;
        
    /// <summary>
    /// Whether full synchronisation of bosses, enemies, worlds, and saves is enabled.
    /// </summary>
    public bool FullSynchronisation { get; set; }

    /// <summary>
    /// The name of the world to play, in the folder "worlds" beside the program; created if there is none. A world means
    /// full synchronisation. Empty: no world, nothing is saved.
    /// </summary>
    public string World { get; set; } = "world";

    /// <summary>
    /// The gamemode of a NEW world: "standard" (or empty) or "steelsoul". An existing world keeps its own, as its preset
    /// and rules.
    /// </summary>
    public string Gamemode { get; set; } = "";

    /// <summary>
    /// The preset of the rules of a new Steel Soul world: standard (or empty), forgiving, brutal or original.
    /// </summary>
    public string Preset { get; set; } = "";

    /// <summary>
    /// Single rules of a new world that differ from the preset, e.g. "revivals": "1".
    /// </summary>
    public Dictionary<string, string>? Rules { get; set; }

    /// <summary>
    /// Whether the web page to manage the server is on.
    /// </summary>
    public bool WebPage { get; set; } = true;

    /// <summary>
    /// The address the web page listens on; empty or "localhost" means this computer only. Any other address is reachable
    /// from outside and not encrypted.
    /// </summary>
    public string WebPageAddress { get; set; } = "localhost";

    /// <summary>
    /// The TCP port of the web page; not the port of the game.
    /// </summary>
    public int WebPagePort { get; set; } = 26980;

    /// <summary>
    /// Further names the web page is opened under (e.g. the domain of a reverse proxy), separated by commas. Needed only
    /// for names other than "localhost" and the address it listens on.
    /// </summary>
    public string WebPageHostNames { get; set; } = "";

    /// <summary>
    /// Whether the web page has the map. Its picture is loaded by the visitor's browser from another site.
    /// </summary>
    public bool WebPageMap { get; set; } = true;

    /// <summary>
    /// What to change about the picture of the map if its site changes it; null for the built-in values.
    /// </summary>
    public Web.SketchMapSource? WebPageMapSource { get; set; }
}
