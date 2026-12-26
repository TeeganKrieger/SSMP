// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-19: Stores the whole spawn data instead of only the spawning and spawned types

using System.Collections.Generic;
using SSMP.Game.Client.Entity;
using SSMP.Math;
using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Server;

/// <summary>
/// Class containing all the relevant data managed by the server about an entity.
/// </summary>
internal class ServerEntityData {
    /// <summary>
    /// Whether this entity spawned while in a scene already.
    /// </summary>
    public bool Spawned { get; set; }
    /// <summary>
    /// The spawn data as last received from the scene host (replayed for players entering the scene later).
    /// </summary>
    public EntitySpawn? SpawnData { get; set; }

    /// <summary>
    /// The last position of the entity.
    /// </summary>
    public Vector2? Position { get; set; }
    /// <summary>
    /// The last scale data of the entity.
    /// </summary>
    public EntityUpdate.ScaleData Scale { get; set; }
    /// <summary>
    /// The ID of the last played animation.
    /// </summary>
    public byte? AnimationId { get; set; }
    /// <summary>
    /// The wrap mode of the last played animation.
    /// </summary>
    public byte AnimationWrapMode { get; set; }
    /// <summary>
    /// Whether the entity is active.
    /// </summary>
    public bool? IsActive { get; set; }
    
    /// <summary>
    /// Generic data associated with this entity.
    /// </summary>
    public List<EntityNetworkData> GenericData { get; }
    
    /// <summary>
    /// Host FSM data to keep track of for transferring scene host.
    /// </summary>
    public Dictionary<byte, EntityHostFsmData> HostFsmData { get; }

    public ServerEntityData() {
        Scale = new EntityUpdate.ScaleData();
        GenericData = [];
        HostFsmData = new Dictionary<byte, EntityHostFsmData>();
    }
}
