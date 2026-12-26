// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;

namespace SSMP.Networking.Packet;

/// <summary>
/// Splits packets that do not fit in one datagram and puts them together again, one instance per connection on the
/// receiving side. A fragment is [0, 0][message id][index][count][bytes]: a normal datagram starts with the length of
/// its packet, which is never zero. A message with a missing fragment is never completed, so its packet is never
/// acknowledged and the reliability resends what was in it.
/// </summary>
internal class FragmentAssembler {
    public const int HeaderSize = 6;

    /// <summary>A packet is at most its 2 length bytes and 65535 bytes.</summary>
    public const int MaxMessageSize = ushort.MaxValue + 2;

    public const int MaxFragments = 64;

    /// <summary>Incomplete messages kept at once; a newer one with the same slot pushes the older one out.</summary>
    private const int Slots = 32;

    private const int TimeoutMillis = 5000;

    private class Message {
        public ushort Id;
        public byte[]?[] Parts = [];
        public int Received;
        public int Bytes;
        public int StartTick;
    }

    private readonly Message?[] _messages = new Message?[Slots];

    public static bool IsFragment(byte[] data, int length) => length >= 2 && data[0] == 0 && data[1] == 0;

    public static byte[] CreateFragment(Packet packet, ushort messageId, int index, int count, int offset, int size) {
        var fragment = new byte[HeaderSize + size];
        fragment[2] = (byte) messageId;
        fragment[3] = (byte) (messageId >> 8);
        fragment[4] = (byte) index;
        fragment[5] = (byte) count;
        packet.CopyTo(fragment, HeaderSize, offset, size);
        return fragment;
    }

    /// <summary>
    /// Takes one fragment, in any order and any number of times. Returns the whole message with the last one.
    /// </summary>
    public byte[]? Add(byte[] data, int length) => Add(data, length, Environment.TickCount);

    public byte[]? Add(byte[] data, int length, int tick) {
        if (length <= HeaderSize) {
            return null;
        }

        var id = (ushort) (data[2] | (data[3] << 8));
        int index = data[4];
        int count = data[5];
        if (count < 2 || count > MaxFragments || index >= count) {
            return null;
        }

        var message = _messages[id % Slots];
        if (message == null || message.Id != id || message.Parts.Length != count ||
            unchecked(tick - message.StartTick) > TimeoutMillis) {
            message = new Message { Id = id, Parts = new byte[count][], StartTick = tick };
            _messages[id % Slots] = message;
        }

        // A completed message keeps its slot, so that late duplicates do not start it again
        var size = length - HeaderSize;
        if (message.Received == count || message.Parts[index] != null || message.Bytes + size > MaxMessageSize) {
            return null;
        }

        var part = new byte[size];
        Array.Copy(data, HeaderSize, part, 0, size);
        message.Parts[index] = part;
        message.Bytes += size;

        if (++message.Received < count) {
            return null;
        }

        var whole = new byte[message.Bytes];
        var position = 0;
        for (var i = 0; i < count; i++) {
            var bytes = message.Parts[i]!;
            Array.Copy(bytes, 0, whole, position, bytes.Length);
            position += bytes.Length;
            message.Parts[i] = [];
        }

        return whole;
    }

    public void Reset() => Array.Clear(_messages, 0, _messages.Length);
}
