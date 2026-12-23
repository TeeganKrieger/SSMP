using System;
using System.Collections.Generic;
using SSMP.Logging;
using SSMP.Networking.Packet.Data;

namespace SSMP.Networking.Packet.Update;

/// <summary>
/// Abstract base class for the update packet.
/// </summary>
/// <typeparam name="TPacketId"></typeparam>
internal abstract class UpdatePacket<TPacketId> : BasePacket<TPacketId> where TPacketId : Enum {
    /// <summary>
    /// The sequence number of this packet.
    /// </summary>
    public ushort Sequence { get; set; }

    /// <summary>
    /// The acknowledgement number of this packet.
    /// </summary>
    public ushort Ack { get; set; }

    /// <summary>
    /// An array containing booleans that indicate whether sequence number (Ack - x) is also acknowledged
    /// for the x-th value in the array.
    /// </summary>
    public bool[] AckField { get; private set; } = new bool[ConnectionManager.AckSize];

    /// <summary>
    /// Resend packet data indexed by sequence number it originates from.
    /// </summary>
    /// <summary>
    /// Reliable data of lost packets that this packet carries, oldest first when sending.
    /// </summary>
    private readonly List<ResendEntry> _resends = new();

    /// <summary>
    /// Write header info into the given packet (sequence number, acknowledgement number and ack field).
    /// </summary>
    /// <param name="packet">The packet to write the header info into.</param>
    private void WriteHeaders(Packet packet) {
        packet.Write(Sequence);
        packet.Write(Ack);

        ulong ackFieldInt = 0;
        ulong currentFieldValue = 1;
        for (var i = 0; i < ConnectionManager.AckSize; i++) {
            if (AckField[i]) {
                ackFieldInt |= currentFieldValue;
            }

            currentFieldValue *= 2;
        }

        packet.Write(ackFieldInt);
    }

    /// <summary>
    /// Read header info from the given packet (sequence number, acknowledgement number and ack field).
    /// </summary>
    /// <param name="packet">The packet to read header info from.</param>
    private void ReadHeaders(Packet packet) {
        Sequence = packet.ReadUShort();
        Ack = packet.ReadUShort();

        // Reuse the AckField array if it's already allocated with the correct size.
        // This avoids allocating a new bool array on every single received packet, greatly reducing GC pressure.
        if (AckField.Length != ConnectionManager.AckSize) {
            AckField = new bool[ConnectionManager.AckSize];
        }

        var ackFieldInt = packet.ReadULong();
        ulong currentFieldValue = 1;
        for (var i = 0; i < ConnectionManager.AckSize; i++) {
            AckField[i] = (ackFieldInt & currentFieldValue) != 0;

            currentFieldValue *= 2;
        }
    }

    /// <inheritdoc />
    public override void CreatePacket(Packet packet) {
        WriteHeaders(packet);

        base.CreatePacket(packet);

        // Then the resent data, each with the sequence number of the packet it was first sent in
        packet.Write((ushort) _resends.Count);
        foreach (var entry in _resends) {
            packet.Write(entry.Origin);
            packet.Write(entry.Part);
            packet.Write(entry.Bytes!);
            ContainsReliableData = true;
        }

        // Where the resent addon data used to be; keeps the handshake readable for other builds, which are then
        // refused by the version check
        packet.Write((ushort) 0);

        packet.WriteLength();
    }

    /// <inheritdoc />
    public override bool ReadPacket(Packet packet) {
        // TODO: maybe get rid of exception catching in packet reading and rely on bool return values for all
        // packet reading methods (including Packet class)
        try {
            ReadHeaders(packet);
        } catch (Exception e) {
            Logger.Debug($"Exception while reading headers of packet:\n{e}");
            return false;
        }

        if (!base.ReadPacket(packet)) {
            return false;
        }

        try {
            var resendLength = packet.ReadUShort();

            while (resendLength-- > 0) {
                var entry = new ResendEntry(packet.ReadUShort(), packet.ReadByte());
                ReadPacketData(packet, entry.Data);
                ReadAddonDataDict(packet, entry.AddonData);
                _resends.Add(entry);
            }

            packet.ReadUShort();
        } catch (Exception e) {
            Logger.Debug($"Exception while reading update packet resend data:\n{e}");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Set the reliable packet data contained in the lost packet as resend data in this one.
    /// </summary>
    /// <param name="lostPacket">The update packet instance that was lost.</param>
    /// <param name="queue">The waiting resends of the connection, to which the pieces are added.</param>
    public void SetLostReliableData(UpdatePacket<TPacketId> lostPacket, List<ResendEntry> queue) {
        // What the lost packet resent itself keeps the sequence number it was first sent with
        foreach (var entry in lostPacket._resends) {
            Enqueue(queue, entry, lostPacket.Sequence);
        }

        // Retrieve the lost packet data
        var lostPacketData = lostPacket.GetPacketData();

        var reliablePacketData = CopyReliableDataDict(
            lostPacketData,
            t => NormalPacketData.ContainsKey(t)
        );

        foreach (var (packetId, lostData) in lostPacketData) {
            if (lostData is not PacketDataCollection<ReliableEntityUpdate> lostEntityUpdates
                || !NormalPacketData.TryGetValue(packetId, out var currentData)
                || currentData is not PacketDataCollection<ReliableEntityUpdate> currentEntityUpdates) {
                continue;
            }

            var resendEntityUpdates = new PacketDataCollection<ReliableEntityUpdate>();
            var currentHostFsmDataByEntity = new Dictionary<ushort, IReadOnlyDictionary<byte, EntityHostFsmData>>();

            foreach (var currentEntityUpdate in currentEntityUpdates.DataInstances) {
                var reliableEntityUpdate = (ReliableEntityUpdate) currentEntityUpdate;
                if (reliableEntityUpdate.UpdateTypes.Contains(EntityUpdateType.HostFsm)) {
                    currentHostFsmDataByEntity[reliableEntityUpdate.Id] = reliableEntityUpdate.HostFsmData;
                }
            }

            foreach (var lostEntityUpdate in lostEntityUpdates.DataInstances) {
                var reliableEntityUpdate = (ReliableEntityUpdate) lostEntityUpdate;
                if (!currentHostFsmDataByEntity.TryGetValue(reliableEntityUpdate.Id, out var newerHostFsmData)
                    || !reliableEntityUpdate.UpdateTypes.Contains(EntityUpdateType.HostFsm)) {
                    resendEntityUpdates.DataInstances.Add(reliableEntityUpdate);
                    continue;
                }

                var reliableCopy = reliableEntityUpdate.CloneWithoutSupersededHostFsm(newerHostFsmData);
                if (reliableCopy != null) {
                    resendEntityUpdates.DataInstances.Add(reliableCopy);
                }
            }

            if (resendEntityUpdates.DataInstances.Count > 0) {
                reliablePacketData[packetId] = resendEntityUpdates;
            } else {
                reliablePacketData.Remove(packetId);
            }
        }

        // Split into pieces that fit in a datagram, so that resent data does not depend on many fragments
        byte part = 0;

        void AddEntry(Dictionary<TPacketId, IPacketData> data, Dictionary<byte, AddonPacketData> addonData) {
            var packet = new Packet();
            WritePacketData(packet, data);
            WriteAddonDataDict(packet, addonData);
            Enqueue(queue, new ResendEntry(lostPacket.Sequence, part++) { Bytes = packet.ToArray() },
                lostPacket.Sequence);
        }

        var noAddonData = new Dictionary<byte, AddonPacketData>();
        foreach (var (packetId, data) in reliablePacketData) {
            if (data is not RawPacketDataCollection collection) {
                AddEntry(new Dictionary<TPacketId, IPacketData> { [packetId] = data }, noAddonData);
                continue;
            }

            var chunk = collection.CreateEmpty();
            var size = 0;
            foreach (var instance in collection.DataInstances) {
                var measure = new Packet();
                instance.WriteData(measure);

                if (size > 0 && size + measure.Length > ResendBudget) {
                    AddEntry(new Dictionary<TPacketId, IPacketData> { [packetId] = (IPacketData) chunk }, noAddonData);
                    chunk = collection.CreateEmpty();
                    size = 0;
                }

                chunk.DataInstances.Add(instance);
                size += measure.Length;
            }

            if (size > 0) {
                AddEntry(new Dictionary<TPacketId, IPacketData> { [packetId] = (IPacketData) chunk }, noAddonData);
            }
        }

        // The reliable data of each addon
        foreach (var (addonId, addonPacketData) in lostPacket.GetAddonPacketData()) {
            var newAddonPacketData = addonPacketData.GetEmptyCopy();
            newAddonPacketData.PacketData = CopyReliableDataDict(
                addonPacketData.PacketData,
                rawPacketId =>
                    AddonPacketData.TryGetValue(addonId, out var existingAddonData)
                    && existingAddonData.PacketData.ContainsKey(rawPacketId)
            );

            if (newAddonPacketData.PacketData.Count > 0) {
                AddEntry(
                    new Dictionary<TPacketId, IPacketData>(),
                    new Dictionary<byte, AddonPacketData> { [addonId] = newAddonPacketData }
                );
            }
        }
    }

    /// <summary>
    /// Inserts an entry so that the queue stays oldest first.
    /// </summary>
    private static void Enqueue(List<ResendEntry> queue, ResendEntry entry, ushort now) {
        var age = (ushort) (now - entry.Origin);
        var index = queue.Count;
        while (index > 0) {
            var previous = queue[index - 1];
            var previousAge = (ushort) (now - previous.Origin);
            if (previousAge > age || previousAge == age && previous.Part < entry.Part) {
                break;
            }

            index--;
        }

        queue.Insert(index, entry);
    }

    /// <summary>
    /// Moves the oldest waiting resends into this packet, up to about one datagram of them. The rest follows in the
    /// next packets, which also keeps a packet within its size limit.
    /// </summary>
    public void TakeResends(List<ResendEntry> queue, bool limited) {
        var budget = limited ? ResendBudget : ushort.MaxValue / 2;
        var size = 0;
        var count = 0;
        while (count < queue.Count && (count == 0 || size + queue[count].Bytes!.Length <= budget)) {
            size += queue[count].Bytes!.Length;
            _resends.Add(queue[count]);
            count++;
        }

        queue.RemoveRange(0, count);
    }

    private Dictionary<TKey, IPacketData> CopyReliableDataDict<TKey>(
        Dictionary<TKey, IPacketData> lostPacketData,
        Func<TKey, bool> reliabilityCheck
    ) {
        // Create a new dictionary of packet data in which we store all reliable data
        var reliablePacketData = new Dictionary<TKey, IPacketData>();

        foreach (var keyDataPair in lostPacketData) {
            var key = keyDataPair.Key;
            var data = keyDataPair.Value;

            // Check if the packet data is supposed to be reliable
            if (!data.IsReliable) {
                continue;
            }

            // Check whether we can drop it since a newer version of that data already exists
            if (data.DropReliableDataIfNewerExists && reliabilityCheck(key)) {
                continue;
            }

            // Logger.Info($"  Resending {data.GetType()} data");
            reliablePacketData[key] = data;
        }

        return reliablePacketData;
    }

    /// <inheritdoc />
    protected override void CacheAllPacketData() {
        if (_resends.Count == 0) {
            base.CacheAllPacketData();
            IsAllPacketDataCached = true;
            return;
        }

        CachedAllPacketData = new Dictionary<TPacketId, IPacketData>();
        CachedAllAddonData = new Dictionary<byte, AddonPacketData>();

        // Oldest first: collections are applied in the order they were sent, and a newer single value replaces an
        // older one
        void Merge<TKey>(Dictionary<TKey, IPacketData> data, Dictionary<TKey, IPacketData> cachedData) {
            foreach (var (packetId, packetData) in data) {
                if (cachedData.TryGetValue(packetId, out var existing)
                    && existing is RawPacketDataCollection existingCollection
                    && packetData is RawPacketDataCollection collection) {
                    existingCollection.DataInstances.AddRange(collection.DataInstances);
                } else {
                    cachedData[packetId] = packetData;
                }
            }
        }

        void MergeAll(Dictionary<TPacketId, IPacketData> data, Dictionary<byte, AddonPacketData> addonData) {
            Merge(data, CachedAllPacketData);

            foreach (var (addonId, addonPacketData) in addonData) {
                if (CachedAllAddonData.TryGetValue(addonId, out var existing)) {
                    Merge(addonPacketData.PacketData, existing.PacketData);
                } else {
                    CachedAllAddonData[addonId] = addonPacketData;
                }
            }
        }

        SortResends();
        foreach (var entry in _resends) {
            MergeAll(entry.Data, entry.AddonData);
        }

        MergeAll(NormalPacketData, AddonPacketData);

        IsAllPacketDataCached = true;
    }

    private void SortResends() => _resends.Sort((a, b) => {
        var order = ((ushort) (Sequence - b.Origin)).CompareTo((ushort) (Sequence - a.Origin));
        return order != 0 ? order : a.Part.CompareTo(b.Part);
    });

    /// <summary>
    /// Takes out of a received packet what arrived before and what is older than what was applied already. To be called
    /// before the data is read.
    /// </summary>
    /// <param name="order">What is known about the order of this connection.</param>
    /// <param name="sequenced">Whether the transport can deliver a packet twice, or lets us resend.</param>
    public void ApplyOrder(ReceiveOrder order, bool sequenced) {
        var packetOrder = order.Order(Sequence);

        // Slices are numbered and handled by the chunk receiver, they carry nothing that goes out of date
        if (sequenced && !order.AddPacket(packetOrder)) {
            NormalPacketData.Clear();
            AddonPacketData.Clear();
            _resends.Clear();
            return;
        }

        // Newest first, so that older data in the same packet is recognised
        Filter(order, NormalPacketData, packetOrder);

        if (_resends.Count == 0) {
            return;
        }

        SortResends();
        for (var i = _resends.Count - 1; i >= 0; i--) {
            var entry = _resends[i];
            var entryOrder = packetOrder - (ushort) (Sequence - entry.Origin);
            if (!order.AddResend(entryOrder, entry.Part)) {
                _resends.RemoveAt(i);
                continue;
            }

            Filter(order, entry.Data, entryOrder);
        }
    }

    private static void Filter(ReceiveOrder order, Dictionary<TPacketId, IPacketData> data, long packetOrder) {
        List<TPacketId>? old = null;
        foreach (var pair in data) {
            if (!order.Filter(pair.Value, packetOrder)) {
                (old ??= []).Add(pair.Key);
            }
        }

        if (old == null) {
            return;
        }

        foreach (var key in old) {
            data.Remove(key);
        }
    }

    /// <summary>
    /// Whether this received packet has data that is lost for good if it is acknowledged and not handled.
    /// </summary>
    public bool HasReliableData() {
        if (_resends.Count > 0 || AddonPacketData.Count > 0) {
            return true;
        }

        foreach (var pair in NormalPacketData) {
            if (pair.Value.IsReliable) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reliable data of one lost packet, or a piece of it.
    /// </summary>
    internal class ResendEntry(ushort origin, byte part) {
        public ushort Origin { get; } = origin;
        public byte Part { get; } = part;

        /// <summary>The data as it is written in a packet; only on the sending side.</summary>
        public byte[]? Bytes { get; init; }

        public Dictionary<TPacketId, IPacketData> Data { get; } = new();
        public Dictionary<byte, AddonPacketData> AddonData { get; } = new();
    }

    private const int ResendBudget = 1000;
}
