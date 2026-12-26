// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Buffers.Binary;
using System.IO.Compression;

namespace SSMPServer.Web;

/// <summary>
/// Checks a picture that a player's game sent, before a browser gets it. Only the plain kind that the mod makes is
/// taken: PNG, up to 256 x 256, eight bits of red, green, blue and alpha, not interlaced.
/// </summary>
internal static class PngPicture {
    private const int MaxSide = 256;

    private static readonly byte[] Signature = [0x89, (byte) 'P', (byte) 'N', (byte) 'G', 13, 10, 26, 10];
    private static readonly uint[] CrcTable = CreateCrcTable();

    /// <summary>
    /// The picture put together anew from its size and its pixels alone, or null if it is anything else.
    /// </summary>
    public static byte[]? Clean(byte[] data) {
        if (!data.AsSpan().StartsWith(Signature)) return null;

        var header = Array.Empty<byte>();
        var pixels = new MemoryStream();
        var position = Signature.Length;
        while (true) {
            // Length, kind, content, checksum
            if (data.Length - position < 12) return null;

            var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position));
            if (length > data.Length - position - 12) return null;

            var content = data.AsSpan(position + 8, (int) length);
            var kind = System.Text.Encoding.Latin1.GetString(data, position + 4, 4);
            if (Crc(data.AsSpan(position + 4, (int) length + 4)) !=
                BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position + 8 + (int) length))) {
                return null;
            }

            position += 12 + (int) length;
            if (header.Length == 0 != (kind == "IHDR")) return null;

            if (kind == "IHDR") {
                header = content.ToArray();
                if (header.Length != 13 || !header.AsSpan(8).SequenceEqual(new byte[] { 8, 6, 0, 0, 0 })) return null;
            } else if (kind == "IDAT") {
                pixels.Write(content);
            } else if (kind == "IEND") {
                break;
            } else if (char.IsUpper(kind[0])) {
                // Something a browser would have to understand; the rest is left out
                return null;
            }
        }

        if (position != data.Length) return null;

        var width = BinaryPrimitives.ReadUInt32BigEndian(header);
        var height = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
        if (width is 0 or > MaxSide || height is 0 or > MaxSide) return null;

        // One byte more than there may be: more than that is never unpacked
        var line = 1 + (int) width * 4;
        var raw = new byte[line * (int) height + 1];
        int size;
        try {
            pixels.Position = 0;
            using var unpacked = new ZLibStream(pixels, CompressionMode.Decompress);
            size = unpacked.ReadAtLeast(raw, raw.Length, false);
        } catch (InvalidDataException) {
            return null;
        }

        if (size != raw.Length - 1) return null;
        for (var y = 0; y < height; y++) {
            if (raw[y * line] > 4) return null;
        }

        var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, true)) zlib.Write(raw, 0, size);

        var result = new MemoryStream();
        result.Write(Signature);
        WriteChunk(result, "IHDR", header);
        WriteChunk(result, "IDAT", packed.ToArray());
        WriteChunk(result, "IEND", []);
        return result.ToArray();
    }

    private static void WriteChunk(Stream stream, string kind, byte[] content) {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, content.Length);
        stream.Write(number);
        byte[] body = [..System.Text.Encoding.ASCII.GetBytes(kind), ..content];
        stream.Write(body);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc(body));
        stream.Write(number);
    }

    private static uint Crc(ReadOnlySpan<byte> data) {
        var crc = uint.MaxValue;
        foreach (var value in data) crc = CrcTable[(crc ^ value) & 0xff] ^ (crc >> 8);
        return ~crc;
    }

    private static uint[] CreateCrcTable() {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++) {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xedb88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }

        return table;
    }
}
