// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-20: Semi-persistent flag in the index's top bit; current save lists semi-persistent indices
// 2026-12-23 to 2026-12-24: Reserved indices for host boss presence, world ID and random roll owner

using System;
using System.Collections.Generic;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for when values in the save update.
/// </summary>
internal class SaveUpdate : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;
    
    /// <summary>
    /// Bit of the written index that marks a semi-persistent scene item (reset when a player rests at a bench). Save
    /// data indices stay far below 0x8000 (about 5300 entries), so the flag costs no extra byte.
    /// </summary>
    internal const ushort SemiPersistentFlag = 0x8000;

    /// <summary>
    /// Not a save data entry: the save host's values of the personal fields that decide whether a boss is there (see
    /// BossPresence). Sent by who hosts, kept by the server apart from the world and passed to the other players.
    /// </summary>
    internal const ushort HostPresenceIndex = 0x7FFF;

    /// <summary>
    /// Not a save data entry: an ID of the world in the snapshot of a joining player, the same for the same world. An
    /// owed opening of Act 3 is remembered with it.
    /// </summary>
    internal const ushort WorldIdIndex = 0x7FFE;

    /// <summary>
    /// Not a save data entry: on a server without a hosting player, tells one player (in the snapshot of their join or
    /// later) that their game's random rolls (see SaveDataMapping.SharedRolls) are the ones that count.
    /// </summary>
    internal const ushort RollOwnerIndex = 0x7FFD;

    /// <summary>
    /// The index of the save data entry that got updated.
    /// </summary>
    public ushort SaveDataIndex { get; set; }

    /// <summary>
    /// Whether the updated entry is a semi-persistent scene item. The sender knows this from the component or its
    /// scene data entry; the server stores it with the item (see docs/design/own-saves-world-sync.md).
    /// </summary>
    public bool IsSemiPersistent { get; set; }

    /// <summary>
    /// The encoded value of the save data in a byte array.
    /// </summary>
    public byte[] Value { get; set; } = null!;

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write((ushort) (IsSemiPersistent ? SaveDataIndex | SemiPersistentFlag : SaveDataIndex));

        if (Value.Length > ushort.MaxValue) {
            throw new Exception($"Number of bytes exceeds ushort max value: {Value.Length}");
        }

        var length = (ushort) Value.Length;
        packet.Write(length);
        for (var i = 0; i < length; i++) {
            packet.Write(Value[i]);
        }
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        var rawIndex = packet.ReadUShort();
        IsSemiPersistent = (rawIndex & SemiPersistentFlag) != 0;
        SaveDataIndex = (ushort) (rawIndex & ~SemiPersistentFlag);

        var length = packet.ReadUShort();
        Value = new byte[length];
        for (var i = 0; i < length; i++) {
            Value[i] = packet.ReadByte();
        }
    }
}

/// <summary>
/// Packet data for when an entire save is networked.
/// </summary>
internal class CurrentSave : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>
    /// Whether this save is new file the player. As in, there is no player-specific save data in the save yet.
    /// </summary>
    public bool NewForPlayer { get; set; }

    /// <summary>
    /// Dictionary mapping save data indices to encoded values in byte array form.
    /// </summary>
    public Dictionary<ushort, byte[]> SaveData { get; set; }

    /// <summary>
    /// The indices in <see cref="SaveData"/> that are semi-persistent scene items, so the joining client treats them
    /// as such before it has visited their scenes.
    /// </summary>
    public HashSet<ushort> SemiPersistentIndices { get; set; } = [];

    public CurrentSave() {
        SaveData = new Dictionary<ushort, byte[]>();
    }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(NewForPlayer);

        WriteSaveDataDict(SaveData, packet);

        var semiCount = (ushort) System.Math.Min(SemiPersistentIndices.Count, ushort.MaxValue);
        packet.Write(semiCount);
        var written = 0;
        foreach (var index in SemiPersistentIndices) {
            if (written++ >= semiCount) {
                break;
            }

            packet.Write(index);
        }
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        NewForPlayer = packet.ReadBool();

        SaveData = ReadSaveDataDict(packet);

        var semiCount = packet.ReadUShort();
        SemiPersistentIndices = [];
        for (var i = 0; i < semiCount; i++) {
            SemiPersistentIndices.Add(packet.ReadUShort());
        }
    }

    /// <summary>
    /// Writes a save data dictionary to the given packet.
    /// </summary>
    /// <param name="dataDict">The dictionary mapping indices to byte encoded values to write.</param>
    /// <param name="packet">The packet to write the data into.</param>
    /// <exception cref="Exception">Thrown if the number of keys in the given save data dictionary is too large to
    /// be written (> max ushort).</exception>
    public static void WriteSaveDataDict(Dictionary<ushort, byte[]> dataDict, IPacket packet) {
        var saveDataKeyCount = dataDict.Keys.Count;
        if (saveDataKeyCount > ushort.MaxValue) {
            throw new Exception("Number of keys in save data is too large");
        }

        var dataLength = (ushort) saveDataKeyCount;

        packet.Write(dataLength);

        foreach (var keyValuePair in dataDict) {
            var saveDataIndex = keyValuePair.Key;
            var value = keyValuePair.Value;
            
            packet.Write(saveDataIndex);

            var length = (ushort) System.Math.Min(value.Length, ushort.MaxValue);
            packet.Write(length);
            for (var i = 0; i < length; i++) {
                packet.Write(value[i]);
            }
        }
    }

    /// <summary>
    /// Reads a save data dictionary that maps indices to byte encoded values from the given
    /// packet.
    /// </summary>
    /// <param name="packet">The packet interface to read from.</param>
    /// <returns>A dictionary mapping save data indices to byte encoded values.</returns>
    public static Dictionary<ushort, byte[]> ReadSaveDataDict(IPacket packet) {
        var saveData = new Dictionary<ushort, byte[]>();
        var dataLength = packet.ReadUShort();

        for (var i = 0; i < dataLength; i++) {
            var saveDataIndex = packet.ReadUShort();

            var length = packet.ReadUShort();
            var value = new byte[length];
            for (var j = 0; j < length; j++) {
                value[j] = packet.ReadByte();
            }

            saveData.Add(saveDataIndex, value);
        }

        return saveData;
    }
}
