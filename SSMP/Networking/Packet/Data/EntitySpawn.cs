// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-19: spawn data now carries spawner ID, position, rotation, prefab name and child IDs; added Clone

using System.Collections.Generic;
using SSMP.Game.Client.Entity;
using SSMP.Math;

namespace SSMP.Networking.Packet.Data; 

/// <summary>
/// Packet data for an entity spawn. Either from entering a scene or from spawning while in a scene.
/// </summary>
internal class EntitySpawn : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>
    /// The ID of the spawned entity.
    /// </summary>
    public ushort Id { get; set; }
    
    /// <summary>
    /// The type of the entity that spawned the new entity.
    /// </summary>
    public EntityType SpawningType { get; set; }
    
    /// <summary>
    /// The type of the entity that was spawned.
    /// </summary>
    public EntityType SpawnedType { get; set; }

    /// <summary>
    /// Value of <see cref="SpawnerId"/> when the spawner is not an entity (a scene script or battle director).
    /// </summary>
    public const ushort NoSpawner = ushort.MaxValue;

    /// <summary>
    /// The ID of the entity that spawned the new entity, or <see cref="NoSpawner"/>. Lets the client use the exact
    /// spawner instance as template instead of the first entity of the spawning type.
    /// </summary>
    public ushort SpawnerId { get; set; } = NoSpawner;

    /// <summary>
    /// The world position of the spawned object at spawn time.
    /// </summary>
    public Vector3 Position { get; set; } = new(0f, 0f, 0f);

    /// <summary>
    /// The Z rotation (degrees) of the spawned object at spawn time.
    /// </summary>
    public float RotationZ { get; set; }

    /// <summary>
    /// The name of the prefab the object was spawned from (empty if unknown). Used to find the prefab on clients
    /// when the spawner is not an entity.
    /// </summary>
    public string PrefabName { get; set; } = "";

    /// <summary>
    /// The IDs the host assigned to the child entities of the spawned entity, in registration order. Children are
    /// not announced separately, so the IDs have to travel with the spawn.
    /// </summary>
    public List<ushort> ChildIds { get; } = [];

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Id);
        packet.Write((ushort) SpawningType);
        packet.Write((ushort) SpawnedType);
        packet.Write(SpawnerId);
        packet.Write(Position);
        packet.Write(RotationZ);
        packet.Write(PrefabName.Length > byte.MaxValue ? PrefabName.Substring(0, byte.MaxValue) : PrefabName);

        var count = System.Math.Min(ChildIds.Count, byte.MaxValue);
        packet.Write((byte) count);
        for (var i = 0; i < count; i++) {
            packet.Write(ChildIds[i]);
        }
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Id = packet.ReadUShort();
        SpawningType = (EntityType) packet.ReadUShort();
        SpawnedType = (EntityType) packet.ReadUShort();
        SpawnerId = packet.ReadUShort();
        Position = packet.ReadVector3();
        RotationZ = packet.ReadFloat();
        PrefabName = packet.ReadString();

        ChildIds.Clear();
        var count = packet.ReadByte();
        for (var i = 0; i < count; i++) {
            ChildIds.Add(packet.ReadUShort());
        }
    }

    /// <summary>
    /// Create a copy of this instance, used when relaying to other clients.
    /// </summary>
    public EntitySpawn Clone() {
        var clone = new EntitySpawn {
            Id = Id,
            SpawningType = SpawningType,
            SpawnedType = SpawnedType,
            SpawnerId = SpawnerId,
            Position = Position,
            RotationZ = RotationZ,
            PrefabName = PrefabName
        };
        clone.ChildIds.AddRange(ChildIds);
        return clone;
    }
}
