// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-27: Carries a new name of a player
using System.Collections.Generic;
using SSMP.Game;
using SSMP.Internals;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for client-bound player setting update.
/// </summary>
internal class ClientPlayerSettingUpdate : GenericClientData {
    /// <summary>
    /// Whether the update is for the player receiving this packet.
    /// </summary>
    public bool Self { get; set; }

    /// <summary>
    /// Set of the types of updates that this packet contains. For example, only a skin update, or a skin and a team
    /// update.
    /// </summary>
    public ISet<PlayerSettingUpdateType> UpdateTypes { get; set; }

    /// <summary>
    /// The team of the player.
    /// </summary>
    public Team Team { get; set; }

    /// <summary>
    /// The ID of the skin.
    /// </summary>
    public byte SkinId { get; set; }

    /// <summary>
    /// The type of crest the player is using.
    /// </summary>
    public CrestType CrestType { get; set; }

    /// <summary>
    /// The name of the player. For the own player it is the name they have now, also after a refusal.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Only for the own player: why the name was not taken, or empty if it was.
    /// </summary>
    public string NameRefusal { get; set; } = "";

    public ClientPlayerSettingUpdate() {
        UpdateTypes = new HashSet<PlayerSettingUpdateType>();
    }

    /// <inheritdoc />
    public override void WriteData(IPacket packet) {
        packet.Write(Self);

        if (!Self) {
            packet.Write(Id);
        }

        packet.WriteBitFlag(UpdateTypes);

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Team)) {
            packet.Write((byte) Team);
        }

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Skin)) {
            packet.Write(SkinId);
        }

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Crest)) {
            packet.Write((byte) CrestType);
        }

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Name)) {
            packet.Write(Name);
            if (Self) {
                packet.Write(NameRefusal);
            }
        }
    }

    /// <inheritdoc />
    public override void ReadData(IPacket packet) {
        Self = packet.ReadBool();

        if (!Self) {
            Id = packet.ReadUShort();
        }

        UpdateTypes = packet.ReadBitFlag<PlayerSettingUpdateType>();

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Team)) {
            Team = (Team) packet.ReadByte();
        }

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Skin)) {
            SkinId = packet.ReadByte();
        }

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Crest)) {
            CrestType = (CrestType) packet.ReadByte();
        }

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Name)) {
            Name = packet.ReadString();
            if (Self) {
                NameRefusal = packet.ReadString();
            }
        }
    }
}

/// <summary>
/// Packet data for server-bound player setting update.
/// </summary>
internal class ServerPlayerSettingUpdate : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;
    
    /// <summary>
    /// Set of the types of updates that this packet contains. For example, only a skin update, or a skin and a team
    /// update.
    /// </summary>
    public ISet<PlayerSettingUpdateType> UpdateTypes { get; set; }

    /// <summary>
    /// The team of the player.
    /// </summary>
    public Team Team { get; set; }

    /// <summary>
    /// The ID of the skin.
    /// </summary>
    public byte SkinId { get; set; }

    /// <summary>
    /// The type of crest the player is using.
    /// </summary>
    public CrestType CrestType { get; set; }

    /// <summary>
    /// The name the player wants to have from now on.
    /// </summary>
    public string Name { get; set; } = "";

    public ServerPlayerSettingUpdate() {
        UpdateTypes = new HashSet<PlayerSettingUpdateType>();
    }
    
    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.WriteBitFlag(UpdateTypes);

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Team)) {
            packet.Write((byte) Team);
        }

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Skin)) {
            packet.Write(SkinId);
        }
        
        if (UpdateTypes.Contains(PlayerSettingUpdateType.Crest)) {
            packet.Write((byte) CrestType);
        }

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Name)) {
            packet.Write(Name);
        }
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        UpdateTypes = packet.ReadBitFlag<PlayerSettingUpdateType>();

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Team)) {
            Team = (Team) packet.ReadByte();
        }

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Skin)) {
            SkinId = packet.ReadByte();
        }
        
        if (UpdateTypes.Contains(PlayerSettingUpdateType.Crest)) {
            CrestType = (CrestType) packet.ReadByte();
        }

        if (UpdateTypes.Contains(PlayerSettingUpdateType.Name)) {
            Name = packet.ReadString();
        }
    }
}

/// <summary>
/// Enum for the type of player setting update.
/// </summary>
internal enum PlayerSettingUpdateType {
    Team = 0,
    Skin = 1,
    Crest = 2,
    Name = 3
}
