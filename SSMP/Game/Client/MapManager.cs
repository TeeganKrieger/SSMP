// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-23: Map icons are reported again when a player joins and missing icons are made when the map opens
// 2026-12-23: Position updates carry the map zone; other players are shown on the overview of all areas
// 2026-12-23: Remote icons are parented like the game's own so their positions are right
// 2026-12-25: A spectator has no map icon
// 2026-12-25: Nor has who waits or is dead in a Manhunt match

using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using GlobalSettings;
using SSMP.Api.Client;
using SSMP.Game.Client.Hunt;
using SSMP.Game.Settings;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Math_Vector2 = SSMP.Math.Vector2;
using Vector2 = UnityEngine.Vector2;

namespace SSMP.Game.Client;

/// <summary>
/// A class that manages player locations on the in-game map.
/// </summary>
internal class MapManager : IMapManager {
    /// <summary>
    /// The net client instance.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The current server settings.
    /// </summary>
    private readonly ServerSettings _serverSettings;

    /// <summary>
    /// Dictionary containing map icon objects per player ID.
    /// </summary>
    private readonly Dictionary<ushort, PlayerMapEntry> _mapEntries;

    /// <summary>
    /// The last sent map position.
    /// </summary>
    private Vector2 _lastPosition;

    /// <summary>
    /// The map zone that went with the last sent position.
    /// </summary>
    private byte _lastZone;

    /// <summary>
    /// The icons of other players on the overview of all areas.
    /// </summary>
    private readonly List<GameObject> _overviewIcons = [];

    /// <summary>
    /// The value of the last sent whether the map icon was active. If true, we have sent to the server
    /// that we have a map icon active. Otherwise, we have sent to the server that we don't have a map
    /// icon active.
    /// </summary>
    private bool _lastSentMapIcon;

    /// <summary>
    /// Whether to report our icon again although nothing changed, for a player who joined.
    /// </summary>
    private bool _resend;

    /// <summary>
    /// Whether we should display the map icons. True if the map is opened, false otherwise.
    /// </summary>
    private bool _displayingIcons;

    public MapManager(NetClient netClient, ServerSettings serverSettings) {
        _netClient = netClient;
        _serverSettings = serverSettings;

        _mapEntries = new Dictionary<ushort, PlayerMapEntry>();
    }

    /// <summary>
    /// Initialize the map manager.
    /// </summary>
    public void Initialize() {
        // Register the disconnect event so we can remove map icons
        _netClient.DisconnectEvent += OnDisconnect;

        // Somebody may die, or come back, while the map is open
        HuntLink.Current.Changed += UpdateMapIconsActive;
    }

    /// <summary>
    /// Register the hooks needed for map related operations.
    /// </summary>
    public void RegisterHooks() {
        // Register a hero controller update callback, so we can update the map icon position
        EventHooks.HeroControllerUpdate += HeroControllerOnUpdate;

        // Register when the player closes their map, so we can hide the icons
        EventHooks.GameMapCloseQuickMap += OnCloseQuickMap;

        // Register when the player opens their map, which is when the compass position is calculated
        EventHooks.GameMapPositionCompassAndCorpse += OnPositionCompass;

        // The overview of all areas has icons of its own
        EventHooks.InventoryWideMapUpdatePositions += OnOverviewPositions;
    }

    /// <summary>
    /// Deregister the hooks needed for map related operations.
    /// </summary>
    public void DeregisterHooks() {
        EventHooks.HeroControllerUpdate -= HeroControllerOnUpdate;

        EventHooks.GameMapCloseQuickMap -= OnCloseQuickMap;

        EventHooks.GameMapPositionCompassAndCorpse -= OnPositionCompass;
        EventHooks.InventoryWideMapUpdatePositions -= OnOverviewPositions;
        RemoveOverviewIcons();
    }

    /// <summary>
    /// Callback method for the HeroController#Update method.
    /// </summary>
    private void HeroControllerOnUpdate(HeroController heroController) {
        // If we are not connect, we don't have to send anything
        if (!_netClient.IsConnected) {
            return;
        }
    
        // Check whether the player has a map position for an icon
        var hasMapPosition = TryGetMapPosition(out var newPosition);
    
        // Whether we have a map icon active. A spectator is nowhere for the others
        var hasMapIcon = hasMapPosition && !Spectate.WorldSpectator.IsSpectating;
        if (!_serverSettings.AlwaysShowMapIcons) {
            if (!_serverSettings.OnlyBroadcastMapIconWithCompass) {
                hasMapIcon = false;
            } else {
                // OnlyBroadcastMapIconWithCompass: suppress unless the compass tool exists and is equipped.
                if (!Gameplay.CompassTool || !Gameplay.CompassTool.IsEquipped) {
                    hasMapIcon = false;
                }
            }
        }
    
        if (hasMapIcon != _lastSentMapIcon || _resend) {
            _resend = false;
            _lastSentMapIcon = hasMapIcon;
    
            _netClient.UpdateManager.UpdatePlayerMapIcon(hasMapIcon);
    
            // If we don't have a map icon anymore, we reset the last position so that
            // if we have an icon again, we will immediately also send a map position update
            if (!hasMapIcon) {
                _lastPosition = Vector2.zero;
            }
        }
    
        // If we don't currently have a map icon active or if we are in a scene transition,
        // we don't send map position updates
        if (!hasMapIcon || global::GameManager.instance.IsInSceneTransition) {
            return;
        }
    
        // Only send update if the position or the zone changed
        var zone = (byte) global::GameManager.instance.gameMap.currentSceneMapZone;
        if (newPosition != _lastPosition || zone != _lastZone) {
            var vec2 = new Math_Vector2(newPosition.x, newPosition.y);
    
            _netClient.UpdateManager.UpdatePlayerMapPosition(vec2, zone);
    
            // Update the last position, since it changed
            _lastPosition = newPosition;
            _lastZone = zone;
        }
    }

    /// <summary>
    /// Report the icon and position again with the next update. The server only passes on changes, so a player who
    /// joined after ours would never learn that we have an icon.
    /// </summary>
    public void Resend() {
        _resend = true;
        _lastPosition = Vector2.zero;
    }

    /// <summary>
    /// Try to get the current map position of the local player.
    /// </summary>
    /// <param name="mapPosition">A Vector2 representing the map position or the zero vector if the map position could
    /// not be found.</param>
    /// <returns>True if the map position could be found; false otherwise.</returns>
    private bool TryGetMapPosition(out Vector2 mapPosition) {
        // Set the default value for the map position
        mapPosition = Vector2.zero;

        var hc = HeroController.instance;
        if (hc == null) {
            return false;
        }

        var gm = global::GameManager.instance;
        if (gm == null) {
            return false;
        }

        var gameMap = GetGameMap();
        if (gameMap == null) {
            return false;
        }

        string sceneName;
        MapZone mapZone;
        if (!string.IsNullOrEmpty(gameMap.overriddenSceneName)) {
            sceneName = gameMap.overriddenSceneName;
            mapZone = gameMap.overriddenSceneRegion;
        } else if (MazeController.NewestInstance && !MazeController.NewestInstance.IsCapScene) {
            sceneName = "DustMazeCompassMarker";
            mapZone = gameMap.currentSceneMapZone;
        } else {
            sceneName = gm.sceneName;
            mapZone = gameMap.currentSceneMapZone;
        }

        gameMap.GetSceneInfo(
            sceneName, 
            mapZone, 
            out var currentScene, 
            out var currentSceneObj, 
            out var currentScenePos
        );

        var heroPos = (Vector2) hc.transform.position;
        mapPosition = gameMap.GetMapPosition(
            heroPos, 
            currentScene, 
            currentSceneObj, 
            currentScenePos,
            gameMap.currentSceneSize
        );
        return true;
    }

    /// <summary>
    /// Update whether the given player has an active map icon.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="hasMapIcon">Whether the player has an active map icon.</param>
    public void UpdatePlayerHasIcon(ushort id, bool hasMapIcon) {
        // If there does not exist an entry for this ID yet, we create it
        if (!_mapEntries.TryGetValue(id, out var mapEntry)) {
            _mapEntries[id] = mapEntry = new PlayerMapEntry();
        }

        // Noted first: should making the icon fail, the next position makes it
        var had = mapEntry.HasMapIcon;
        mapEntry.HasMapIcon = hasMapIcon;

        if (had) {
            if (!hasMapIcon) {
                // If the player had an active map icon, but we receive that they do not anymore
                // we destroy the map icon object if it exists
                if (mapEntry.GameObject != null) {
                    Object.Destroy(mapEntry.GameObject);
                }
            }
        } else {
            if (hasMapIcon) {
                // If the player did not have an active map icon, but we receive that they do we
                // create an icon
                CreatePlayerIcon(id, mapEntry.Position);
            }
        }
    }

    /// <summary>
    /// Update the map icon of a given player with the given position.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="position">The new position on the map.</param>
    /// <param name="zone">The map zone of the position.</param>
    public void UpdatePlayerIcon(ushort id, Math_Vector2 position, byte zone) {
        // If there does not exist an entry for this id yet, we create it
        if (!_mapEntries.TryGetValue(id, out var mapEntry)) {
            _mapEntries[id] = mapEntry = new PlayerMapEntry();
        }

        // Always store the position in case we later get an active map icon without position
        mapEntry.Position = position;
        mapEntry.Zone = (MapZone) zone;

        // If the player does not have an active map icon
        if (!mapEntry.HasMapIcon) {
            return;
        }

        // Check whether the object still exists
        var mapObject = mapEntry.GameObject;
        if (mapObject == null) {
            CreatePlayerIcon(id, position);
            return;
        }

        // Check if the transform is still valid and otherwise destroy the object
        // This is possible since whenever we receive a new update packet, we
        // will just create a new map icon
        var transform = mapObject.transform;
        if (transform == null) {
            Object.Destroy(mapObject);
            return;
        }

        var unityPosition = new Vector3(
            position.X,
            position.Y,
            transform.localPosition.z
        );

        // Update the position of the player icon
        transform.localPosition = unityPosition;
    }

    /// <summary>
    /// Callback method on the GameMap#CloseQuickMap method.
    /// </summary>
    /// <param name="gameMap">The GameMap instance.</param>
    private void OnCloseQuickMap(GameMap gameMap) {
    
        // We have closed the map, so we can disable the icons
        _displayingIcons = false;
        UpdateMapIconsActive();
    }

    /// <summary>
    /// Callback method on the GameMap#PositionCompass method.
    /// </summary>
    /// <param name="gameMap">The GameMap instance.</param>
    private void OnPositionCompass(GameMap gameMap) {
        // Otherwise, we have opened the map
        _displayingIcons = true;
        MakeMissingIcons();
        UpdateMapIconsActive();

        TestEventLog.Log(
            "map_icons_shown",
            ("players", _mapEntries.Values.Count(entry => entry.HasMapIcon && entry.GameObject != null))
        );
    }

    /// <summary>
    /// The icon of a player who stands still is told once, at the join: before this player's map exists. It is made up
    /// for when the map is looked at.
    /// </summary>
    private void MakeMissingIcons() {
        foreach (var (id, entry) in _mapEntries.ToList()) {
            if (entry.HasMapIcon && entry.GameObject == null && (entry.Position.X != 0f || entry.Position.Y != 0f)) {
                CreatePlayerIcon(id, entry.Position);
            }
        }
    }

    /// <summary>
    /// Put an icon for each other player on the overview of all areas, the way the game places its own there: in the
    /// area of the player's zone. Like the own one it is placed when the overview is shown.
    /// </summary>
    private void OnOverviewPositions(InventoryWideMap wideMap) {
        RemoveOverviewIcons();
        MakeMissingIcons();

        var gameMap = GetGameMap();
        var ownIcon = wideMap.compassIcon;
        // The game hides the own icon while the player is lost without the map of the Abyss
        if (gameMap == null || !ownIcon || gameMap.IsLostInAbyssPreMap()) {
            return;
        }

        foreach (var (id, entry) in _mapEntries) {
            if (!entry.HasMapIcon || entry.GameObject == null || HuntLink.Current.IsHidden(id)) continue;

            // Zones that no area of the overview stands for (and no zone at all) have no place for an icon
            var zone = entry.Zone;
            if (!wideMap.DefaultSelectables.Any(area => area.EnumerateMapZones().Contains(zone))) continue;

            var icon = Object.Instantiate(ownIcon.gameObject, ownIcon.parent);
            icon.name = "REMOTE MAP ICON";
            var bounds = gameMap.GetPositionLocalBounds(new Vector2(entry.Position.X, entry.Position.Y), zone);
            wideMap.PositionIcon(icon.transform, bounds, true, zone);
            _overviewIcons.Add(icon);
        }

        TestEventLog.Log("map_overview_icons_shown", ("players", _overviewIcons.Count));
    }

    /// <summary>
    /// Remove the icons of other players from the overview.
    /// </summary>
    private void RemoveOverviewIcons() {
        foreach (var icon in _overviewIcons) {
            if (icon) Object.Destroy(icon);
        }

        _overviewIcons.Clear();
    }

    /// <summary>
    /// Update all existing map icons based on whether they should be active according to server settings.
    /// </summary>
    private void UpdateMapIconsActive() {
        foreach (var (id, mapEntry) in _mapEntries) {
            if (mapEntry.HasMapIcon && mapEntry.GameObject != null) {
                mapEntry.GameObject.SetActive(_displayingIcons && !HuntLink.Current.IsHidden(id));
            }
        }
    }

    /// <summary>
    /// Create a map icon for a player and store it in the mapping.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="position">The position of the map icon.</param>
    private void CreatePlayerIcon(ushort id, Math_Vector2 position) {
        if (!_mapEntries.TryGetValue(id, out var mapEntry)) {
            return;
        }

        var gameMap = GetGameMap();
        if (gameMap == null) {
            return;
        }

        var compassIconPrefab = gameMap.compassIcon;
        if (compassIconPrefab == null) {
            Logger.Warn("CompassIcon prefab is null");
            return;
        }

        // Create a new player icon relative to the game map
        var mapIcon = Object.Instantiate(
            compassIconPrefab,
            // The position is relative to the parent of the game's own icon
            compassIconPrefab.transform.parent
        );
        mapIcon.SetActive(_displayingIcons && !HuntLink.Current.IsHidden(id));

        var unityPosition = new Vector3(
            position.X,
            position.Y,
            compassIconPrefab.transform.localPosition.z
        );

        // Set the position of the player icon
        mapIcon.transform.localPosition = unityPosition;

        // Remove the bob effect when walking with the map
        Object.Destroy(mapIcon.LocateMyFSM("Mapwalk Bob"));

        // Put it in the list
        mapEntry.GameObject = mapIcon;
    }

    /// <summary>
    /// Remove a map entry for a player. For example, if they disconnect from the server.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    public void RemoveEntryForPlayer(ushort id) {
        if (_mapEntries.TryGetValue(id, out var mapEntry)) {
            if (mapEntry.GameObject != null) {
                Object.Destroy(mapEntry.GameObject);
            }

            _mapEntries.Remove(id);
        }
    }

    /// <summary>
    /// Remove all map icons.
    /// </summary>
    public void RemoveAllIcons() {
        RemoveOverviewIcons();

        // Destroy all existing map icons
        foreach (var mapEntry in _mapEntries.Values) {
            if (mapEntry.GameObject != null) {
                Object.Destroy(mapEntry.GameObject);
            }
        }
    }

    /// <summary>
    /// Callback method for when the local user disconnects.
    /// </summary>
    private void OnDisconnect() {
        RemoveAllIcons();

        _mapEntries.Clear();

        // Reset variables to their initial values
        _lastPosition = Vector3.zero;
        _lastSentMapIcon = false;
    }

    /// <summary>
    /// Get a valid instance of the GameMap class.
    /// </summary>
    /// <returns>An instance of GameMap.</returns>
    private GameMap? GetGameMap() {
        var gameManager = global::GameManager.instance;
        if (gameManager == null) {
            return null;
        }

        var gameMap = gameManager.gameMap;
        if (gameMap == null) {
            return null;
        }

        return gameMap;
    }

    /// <inheritdoc />
    public bool TryGetEntry(ushort id, out IPlayerMapEntry? playerMapEntry) {
        var found = _mapEntries.TryGetValue(id, out var entry);
        playerMapEntry = entry;

        return found;
    }

    /// <summary>
    /// An entry for an icon of a player.
    /// </summary>
    private class PlayerMapEntry : IPlayerMapEntry {
        /// <inheritdoc />
        public bool HasMapIcon { get; set; }

        /// <inheritdoc />
        public Math_Vector2 Position { get; set; } = Math_Vector2.Zero;

        /// <summary>
        /// The map zone of the position.
        /// </summary>
        public MapZone Zone { get; set; }

        /// <summary>
        /// The game object corresponding to the map icon.
        /// </summary>
        public GameObject? GameObject { get; set; }
    }
}
