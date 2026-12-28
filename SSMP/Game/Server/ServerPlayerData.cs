// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01: Added the last hosted scene
// 2026-12-18: Added the player's difficulty profile and whether it was received
// 2026-12-23: Added the map zone of the map position
// 2026-12-24: Added whereabouts, last map place and current room for the web page
// 2026-12-25: Added watching a player anywhere in the world
// 2026-12-27: Added whose display is seen from a boss fight
// 2026-12-27: The name of a player can change while connected

using System;
using SSMP.Api.Server;
using SSMP.Game.Server.Auth;
using SSMP.Game.Settings;
using SSMP.Internals;
using SSMP.Math;
using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Server;

/// <inheritdoc />
internal class ServerPlayerData : IServerPlayer {
    /// <inheritdoc />
    public ushort Id { get; }

    /// <inheritdoc />
    public string UniqueClientIdentifier { get; }

    /// <inheritdoc />
    public string AuthKey { get; }

    /// <inheritdoc />
    public bool IsAuthorized => _authorizedList.Contains(AuthKey);

    /// <inheritdoc />
    public string Username { get; set; }

    /// <inheritdoc />
    public string CurrentScene { get; set; }

    /// <inheritdoc />
    public Vector2? Position { get; set; }

    /// <inheritdoc />
    public bool Scale { get; set; }

    /// <inheritdoc />
    public bool HasMapIcon { get; set; }

    /// <inheritdoc />
    public Vector2? MapPosition { get; set; }

    /// <summary>
    /// The map zone of the map position.
    /// </summary>
    public byte MapZone { get; set; }

    /// <inheritdoc />
    public ushort AnimationId { get; set; }

    /// <inheritdoc />
    public Team Team { get; set; } = Team.None;

    /// <inheritdoc />
    public byte SkinId { get; set; }

    /// <inheritdoc />
    public CrestType CrestType { get; set; } = CrestType.Hunter;
    
    /// <summary>
    /// Whether this player is the host of their current scene.
    /// </summary>
    public bool IsSceneHost { get; set; }

    /// <summary>
    /// Whether the player watches others anywhere in the world. They are in no room then (<see cref="CurrentScene"/> is
    /// empty), so that nothing counts them; only what happens in the room they look at is sent to them.
    /// </summary>
    public bool IsSpectating { get; set; }

    /// <summary>The player that a spectator watches.</summary>
    public ushort? SpectateTarget { get; set; }

    /// <summary>Whose display a player sees who watches them in a boss fight, without spectating the world.</summary>
    public ushort? DisplayTarget { get; set; }

    /// <summary>The room that a spectator has loaded, empty while there is none.</summary>
    public string WatchedScene { get; set; } = "";

    /// <summary>The count of the loads of a spectator, as last reported.</summary>
    public ushort SpectateLoad { get; set; }

    /// <summary>Whether this player was told that somebody watches them.</summary>
    public bool IsHudWanted { get; set; }

    /// <summary>The display of this player as last reported while watched.</summary>
    public HudValues? Hud { get; set; }

    /// <summary>Counted up with every room the player enters.</summary>
    public ushort SceneVisit { get; set; }

    /// <summary>The room whose happenings this player is sent: their own, or the watched one.</summary>
    public string ViewedScene => IsSpectating ? WatchedScene : CurrentScene;

    /// <summary>
    /// The name of the scene this player last hosted before dying or leaving.
    /// </summary>
    public string? LastHostedScene { get; set; }

    /// <summary>
    /// The difficulty (assist) profile that this player chose for themselves, as last reported by their client.
    /// Only kept for the session. Replaced as a whole (never mutated), so it can be read from other threads.
    /// </summary>
    public DifficultyProfile Difficulty { get; set; } = new();

    /// <summary>
    /// Whether the client of this player has sent its difficulty profile at least once in this session.
    /// </summary>
    public bool HasReceivedDifficulty { get; set; }

    /// <summary>
    /// Where the player last said to be on the map; null until then. Replaced as a whole, never changed: the web page
    /// reads it from other threads. Only kept while the player is connected.
    /// </summary>
    public WhereaboutsUpdate? Whereabouts { get; private set; }

    /// <summary>
    /// The last whereabouts that had a place on the map.
    /// </summary>
    public WhereaboutsUpdate? LastPlace { get; private set; }

    /// <summary>
    /// The room that the player entered last, and when.
    /// </summary>
    public (string Name, DateTime Since) Room { get; private set; } = ("", DateTime.UtcNow);

    /// <summary>
    /// Note the room the player enters; one entered again, for example after a death, does not count as new.
    /// </summary>
    public void EnterRoom(string name) {
        if (name != Room.Name) Room = (name, DateTime.UtcNow);
    }

    /// <summary>
    /// Note where the player is. What cannot be a place on the map is taken for none.
    /// </summary>
    public void SetWhereabouts(WhereaboutsUpdate update) {
        // Also false for NaN
        if (!(System.Math.Abs(update.Place.X) < 1000 && System.Math.Abs(update.Place.Y) < 1000)) {
            update.HasPlace = false;
        }

        Whereabouts = update;
        if (update.HasPlace) LastPlace = update;
    }

    /// <summary>
    /// Reference of the authorized list for checking whether this player is authorized.
    /// </summary>
    private readonly AuthKeyList _authorizedList;

    /// <summary>
    /// Constructs new server player data given ID, name, auth key and reference of authorized list.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="uniqueClientIdentifier">The SteamID or IP Address of the client as a string.</param>
    /// <param name="username">The username of the player.</param>
    /// <param name="authKey">The authentication key of the player.</param>
    /// <param name="authorizedList">A reference to the authorized list of the server.</param>
    public ServerPlayerData(
        ushort id,
        string uniqueClientIdentifier,
        string username,
        string authKey,
        AuthKeyList authorizedList
    ) {
        Id = id;
        UniqueClientIdentifier = uniqueClientIdentifier;
        Username = username;
        AuthKey = authKey;

        CurrentScene = "";

        _authorizedList = authorizedList;
    }
}
