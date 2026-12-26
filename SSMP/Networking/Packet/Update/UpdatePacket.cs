// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01: Reuse the acknowledgement array instead of allocating one for every received packet
// 2026-12-22 to 2026-12-23: Rewrote resending of lost data as an ordered queue of size-limited pieces
// 2026-12-22 to 2026-12-23: Drop duplicate, late and out-of-date received data by sequence order

using System;
using System.Collections.Generic;
using System.Linq;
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

    /// <summary>The connection's waiting resends, of which this packet takes what fits when it is written.</summary>
    private List<ResendEntry>? _waiting;

    private int _resendBudget;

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

        if (_waiting != null) {
            TakeResends(_waiting, packet.Length);
            _waiting = null;
        }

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
            Enqueue(queue, entry);
        }

        // The reliable data of the lost packet, in the order its handlers run, packed into pieces of about one
        // datagram. Nothing is left out for being old: every piece is handled by the receiver as a packet of its own,
        // older than what comes after it, and values that are out of date are dropped there
        var data = new Dictionary<TPacketId, IPacketData>();
        var addonData = new Dictionary<byte, AddonPacketData>();
        var size = 0;
        byte part = 0;

        void Flush() {
            if (data.Count == 0 && addonData.Count == 0) {
                return;
            }

            var packet = new Packet();
            WritePacketData(packet, data);
            WriteAddonDataDict(packet, addonData);
            Enqueue(queue, new ResendEntry(lostPacket.Sequence, part++) { Bytes = packet.ToArray() });

            data.Clear();
            addonData.Clear();
            size = 0;
        }

        void Reserve(IPacketData packetData) {
            var measure = new Packet();
            packetData.WriteData(measure);

            if (size > 0 && size + measure.Length > ResendBudget) {
                Flush();
            }

            size += measure.Length;
        }

        var lostPacketData = lostPacket.GetPacketData();
        var packetIds = new List<TPacketId>(lostPacketData.Keys);
        packetIds.Sort();

        foreach (var packetId in packetIds) {
            var lostData = lostPacketData[packetId];
            if (!lostData.IsReliable) {
                continue;
            }

            if (lostData is not RawPacketDataCollection collection) {
                Reserve(lostData);
                data[packetId] = lostData;
                continue;
            }

            foreach (var instance in collection.DataInstances) {
                Reserve(instance);
                if (!data.TryGetValue(packetId, out var piece)) {
                    piece = (IPacketData) collection.CreateEmpty();
                    data[packetId] = piece;
                }

                ((RawPacketDataCollection) piece).DataInstances.Add(instance);
            }
        }

        // The reliable data of each addon
        foreach (var (addonId, addonPacketData) in lostPacket.GetAddonPacketData()) {
            var reliable = addonPacketData.GetEmptyCopy();
            foreach (var (rawPacketId, packetData) in addonPacketData.PacketData) {
                // An addon can say that only the newest of its data counts
                if (!packetData.IsReliable || packetData.DropReliableDataIfNewerExists
                    && AddonPacketData.TryGetValue(addonId, out var current)
                    && current.PacketData.ContainsKey(rawPacketId)) {
                    continue;
                }

                Reserve(packetData);
                reliable.PacketData[rawPacketId] = packetData;
            }

            if (reliable.PacketData.Count > 0) {
                addonData[addonId] = reliable;
            }
        }

        Flush();
    }

    /// <summary>
    /// Inserts an entry so that the queue stays oldest first, by the sequence numbers with their wrap-around.
    /// </summary>
    private static void Enqueue(List<ResendEntry> queue, ResendEntry entry) {
        var index = queue.Count;
        while (index > 0) {
            var previous = queue[index - 1];
            var difference = (short) (previous.Origin - entry.Origin);
            if (difference < 0 || difference == 0 && previous.Part < entry.Part) {
                break;
            }

            index--;
        }

        queue.Insert(index, entry);
    }

    /// <summary>
    /// Lets this packet carry the oldest waiting resends, up to about one datagram of them; the rest follows in the
    /// next packets. The last packet of a connection takes all that fit.
    /// </summary>
    public void SetWaitingResends(List<ResendEntry> queue, bool limited) {
        _waiting = queue;
        _resendBudget = limited ? ResendBudget : MaxPacketBytes;
    }

    /// <summary>
    /// Moves entries from the queue into this packet, never beyond what a packet can hold.
    /// </summary>
    private void TakeResends(List<ResendEntry> queue, int currentLength) {
        var size = 0;
        var count = 0;
        while (count < queue.Count) {
            var length = queue[count].Bytes!.Length + ResendHeaderBytes;
            if (currentLength + size + length > MaxPacketBytes || count > 0 && size + length > _resendBudget) {
                break;
            }

            size += length;
            _resends.Add(queue[count]);
            count++;
        }

        queue.RemoveRange(0, count);

        // A single value that fills a packet by itself would hold up the queue forever
        if (count == 0 && queue.Count > 0 && queue[0].Bytes!.Length + ResendHeaderBytes > MaxPacketBytes - 1000) {
            Logger.Error($"Resent data of {queue[0].Bytes!.Length} bytes does not fit in a packet, it is lost");
            queue.RemoveAt(0);
        }
    }

    protected override void CacheAllPacketData() {
        base.CacheAllPacketData();
        IsAllPacketDataCached = true;
    }

    /// <summary>
    /// The resent data of a received packet, oldest first. Each piece is handled like a packet of its own, before the
    /// packet's current data.
    /// </summary>
    public IReadOnlyList<ResendEntry> Resends => _resends;

    public void ApplyOrder(ReceiveOrder order) {
        var packetOrder = order.Order(Sequence);

        // Slices are numbered and handled by the chunk receiver, they carry nothing that goes out of date
        if (!order.AddPacket(packetOrder)) {
            NormalPacketData.Clear();
            AddonPacketData.Clear();
            _resends.Clear();
            return;
        }

        // Too late: it was declared lost and its reliable data is sent again, events must not run twice
        if (order.WasResent(packetOrder)) {
            RemoveReliable();
        }

        // Newest first, so that older data in the same packet is recognised
        Filter(order, NormalPacketData, packetOrder);

        if (_resends.Count == 0) {
            return;
        }

        _resends.Sort((a, b) => {
            var age = ((ushort) (Sequence - b.Origin)).CompareTo((ushort) (Sequence - a.Origin));
            return age != 0 ? age : a.Part.CompareTo(b.Part);
        });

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

    private void RemoveReliable() {
        foreach (var id in NormalPacketData.Where(pair => pair.Value.IsReliable).Select(pair => pair.Key).ToList()) {
            NormalPacketData.Remove(id);
        }

        foreach (var addon in AddonPacketData.Values) {
            foreach (var id in addon.PacketData.Where(pair => pair.Value.IsReliable).Select(pair => pair.Key)
                                   .ToList()) {
                addon.PacketData.Remove(id);
            }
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

    /// <summary>The length of a packet is a ushort; some room for the counts around the data.</summary>
    private const int MaxPacketBytes = ushort.MaxValue - 16;

    /// <summary>The sequence number and part of a resend entry.</summary>
    private const int ResendHeaderBytes = 3;
}
