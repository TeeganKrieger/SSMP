// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
using System.Collections.Concurrent;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using SSMP.Game.Server;
using SSMP.Game.Server.Auth;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMPServer.Web;

namespace WebTest;

/// <summary>Hornet's face from the game of a player: the transfer, and everything a hostile player may send.</summary>
internal static class PictureTests {
    private static uint Crc(byte[] data) {
        var crc = uint.MaxValue;
        foreach (var b in data) {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xedb88320 ^ (crc >> 1) : crc >> 1;
        }

        return ~crc;
    }

    private static byte[] Int(uint value) {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Chunk(string kind, byte[] content) {
        byte[] body = [..Encoding.ASCII.GetBytes(kind), ..content];
        return [..Int((uint) content.Length), ..body, ..Int(Crc(body))];
    }

    private static byte[] Zip(byte[] raw) {
        var stream = new MemoryStream();
        using (var zlib = new ZLibStream(stream, CompressionLevel.Optimal, true)) zlib.Write(raw);
        return stream.ToArray();
    }

    private static readonly byte[] Start = [0x89, 0x50, 0x4e, 0x47, 13, 10, 26, 10];

    private static byte[] Header(uint width, uint height, byte bits = 8, byte colour = 6, byte interlace = 0) =>
        Chunk("IHDR", [..Int(width), ..Int(height), bits, colour, 0, 0, interlace]);

    private static byte[] Png(uint width, uint height, params byte[][] extra) =>
        [..Start, ..Header(width, height), ..extra.SelectMany(e => e), ..Chunk("IDAT", Zip(new byte[(width * 4 + 1) * height])), ..Chunk("IEND", [])];

    /// <summary>Gives the server a picture the way a player's game would.</summary>
    public static bool Give(ServerManager manager, ushort id, byte[] picture) {
        manager.Picture.Want(manager.Players.Cast<ServerPlayerData>());
        for (var offset = 0; offset < picture.Length; offset += PicturePart.MaxLength) Send(manager, id, picture, offset);
        return manager.Picture.Picture != null;
    }

    private static void Send(ServerManager manager, ushort id, byte[] picture, int offset) => typeof(ServerManager)
        .GetMethod("OnPicturePart", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(manager, [id, new PicturePart {
            Total = picture.Length, Offset = offset, Data = picture[offset..System.Math.Min(picture.Length, offset + PicturePart.MaxLength)]
        }]);

    public static void Run(
        Action<bool, string> check, Func<string, string?, (int, JObject, HttpResponseMessage)> get,
        ConcurrentDictionary<ushort, ServerPlayerData> list, ServerManager manager, AuthKeyList authorized
    ) {
        // The check of the picture
        var good = Png(128, 128);
        var clean = PngPicture.Clean(good);
        check(clean != null && PngPicture.Clean(clean) != null, "good picture");
        check(PngPicture.Clean(Png(256, 256)) != null && PngPicture.Clean(Png(1, 1)) != null, "sizes at the edge");
        var secret = Png(8, 8, Chunk("tEXt", Encoding.ASCII.GetBytes("Comment\0<script>alert(1)</script>")));
        check(PngPicture.Clean(secret) is { } bare && !Encoding.Latin1.GetString(bare).Contains("script"), "texts left out");
        foreach (var (what, bytes) in new (string, byte[])[] {
                     ("nothing", []), ("only the start", Start), ("html", Encoding.ASCII.GetBytes("<html><script>alert(1)</script></html>")),
                     ("svg", Encoding.ASCII.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' onload='alert(1)'/>")),
                     ("jpeg", [0xff, 0xd8, 0xff, 0xe0, 0, 16, 74, 70, 73, 70]), ("gif", Encoding.ASCII.GetBytes("GIF89a<script>")),
                     ("too wide", Png(257, 1)), ("too high", Png(1, 257)), ("no width", [..Start, ..Header(0, 4), ..Chunk("IDAT", Zip([])), ..Chunk("IEND", [])]),
                     ("giant by its header", [..Start, ..Header(uint.MaxValue, uint.MaxValue), ..Chunk("IDAT", Zip([0])), ..Chunk("IEND", [])]),
                     ("bomb", [..Start, ..Header(4, 4), ..Chunk("IDAT", Zip(new byte[30_000_000])), ..Chunk("IEND", [])]),
                     ("too few pixels", [..Start, ..Header(4, 4), ..Chunk("IDAT", Zip(new byte[67])), ..Chunk("IEND", [])]),
                     ("no zip", [..Start, ..Header(4, 4), ..Chunk("IDAT", new byte[68]), ..Chunk("IEND", [])]),
                     ("wrong filter", [..Start, ..Header(1, 1), ..Chunk("IDAT", Zip([9, 0, 0, 0, 0])), ..Chunk("IEND", [])]),
                     ("16 bits", [..Start, ..Header(1, 1, 16), ..Chunk("IDAT", Zip(new byte[9])), ..Chunk("IEND", [])]),
                     ("palette", [..Start, ..Header(1, 1, 8, 3), ..Chunk("PLTE", new byte[3]), ..Chunk("IDAT", Zip(new byte[2])), ..Chunk("IEND", [])]),
                     ("interlaced", [..Start, ..Header(1, 1, 8, 6, 1), ..Chunk("IDAT", Zip(new byte[5])), ..Chunk("IEND", [])]),
                     ("two headers", Png(4, 4, Header(4, 4))), ("unknown important part", Png(4, 4, Chunk("EVIL", [1]))),
                     ("header not first", [..Start, ..Chunk("tEXt", []), ..good[8..]]),
                     ("something behind", [..good, ..Encoding.ASCII.GetBytes("<script>")]), ("cut off", good[..^5]), ("no end", good[..^12]),
                     ("wrong checksum", good.Select((b, i) => i == 30 ? (byte) (b ^ 1) : b).ToArray()),
                     ("length beyond the end", [..Start, 0xff, 0xff, 0xff, 0xff, ..good[12..]]), ("other start", [0, ..good[1..]])
                 }) {
            check(PngPicture.Clean(bytes) == null, "refused: " + what);
        }

        var random = new Random(5);
        for (var i = 0; i < 3000; i++) {
            var broken = good.ToArray();
            for (var k = random.Next(1, 5); k > 0; k--) broken[random.Next(broken.Length)] = (byte) random.Next(256);
            var result = PngPicture.Clean(broken[..random.Next(1, broken.Length + 1)]);
            if (result != null && !result.AsSpan().SequenceEqual(clean)) check(false, "broken picture taken");
        }

        // The packets
        var sent = new ServerUpdatePacket { Sequence = 5 };
        sent.SetSendingPacketData(ServerUpdatePacketId.PicturePart, new PicturePart { Total = 900, Offset = 800, Data = [1, 2, 3] });
        var raw = new Packet();
        sent.CreatePacket(raw);
        var got = new ServerUpdatePacket();
        check(got.ReadPacket(new Packet(raw.ToArray()[2..])) &&
              got.GetPacketData()[ServerUpdatePacketId.PicturePart] is PicturePart { Total: 900, Offset: 800, Data: [1, 2, 3] }, "part arrives");
        var cut = raw.ToArray()[2..];
        var count = Array.IndexOf(cut, (byte) 3, 10);
        check(count > 0 && !new ServerUpdatePacket().ReadPacket(new Packet(cut[..count])), "part longer than its packet");

        // The transfer
        var asked = new List<(ushort Id, int Offset)>();
        var now = DateTime.UtcNow;
        var collector = new PictureCollector((id, offset) => asked.Add((id, offset))) { Now = () => now };
        ServerPlayerData Player(ushort id, bool ready = true) {
            var player = new ServerPlayerData(id, "127.0.0.1", "P" + id, "picture" + id, authorized);
            if (ready) player.SetWhereabouts(new WhereaboutsUpdate { Scene = "Bonetown" });
            return player;
        }

        var (a, b, c) = (Player(1), Player(2), Player(3, false));
        collector.Want([a, b, c]);
        check(asked.Count == 0, "nobody asked without a web page");
        collector.Check = PngPicture.Clean;
        collector.Want([c]);
        check(asked.Count == 0, "nobody asked who is not in the game yet");
        void Part(ServerPlayerData from, byte[] all, int offset, int? total = null, int length = 800) => collector.Receive(from,
            new PicturePart { Total = total ?? all.Length, Offset = offset, Data = all[offset..System.Math.Min(all.Length, offset + length)] });
        Part(a, good, 0);
        check(collector.Picture == null && asked.Count == 0, "not asked: not taken");
        collector.Want([a, b, c]);
        collector.Want([a, b, c]);
        check(asked.Count == 1 && asked[0] == (1, 0), "one player asked, once");
        Part(b, good, 0);
        check(asked.Count == 1 && collector.Picture == null, "from somebody else");
        var noise = new byte[2000];
        random.NextBytes(noise);
        Part(a, noise, 0);
        check(asked[^1] == (1, 800), "asks for the next part");
        Part(a, noise, 0);
        Part(a, noise, 1600);
        check(asked.Count == 2, "the same again or out of turn: ignored");
        Part(a, noise, 800);
        Part(a, noise, 1600);
        check(collector.Picture == null && asked.Count == 3, "no picture: refused");
        collector.Want([a, c]);
        check(asked.Count == 3, "not asked again who sent a bad one");
        collector.Want([a, b]);
        check(asked[^1] == (2, 0), "but somebody else is");
        now += TimeSpan.FromSeconds(16);
        collector.Want([a, b]);
        check(asked.Count == 5 && asked[^1] == (2, 0), "no answer: once more");
        now += TimeSpan.FromSeconds(16);
        collector.Want([a, b]);
        now += TimeSpan.FromSeconds(16);
        collector.Want([a, b]);
        check(asked.Count == 6, "but not for ever");
        ushort next = 10;
        foreach (var (what, total, length) in new[] {
                     ("too big", 64 * 1024 + 1, 800), ("negative", -5, 800), ("none", 0, 0), ("empty part", 900, 0),
                     ("huge part", 2000, 801), ("more than announced", 100, 800)
                 }) {
            var player = Player(next++);
            collector.Want([player]);
            var before = asked.Count;
            Part(player, noise, 0, total, length);
            collector.Want([player]);
            check(collector.Picture == null && asked.Count == before, "refused: " + what);
        }

        var changing = Player(30);
        collector.Want([changing]);
        Part(changing, noise, 0);
        Part(changing, noise, 800, 1999);
        check(collector.Picture == null, "refused: other length half way");
        var (plain, admin) = (Player(31), Player(32));
        authorized.Add("picture32");
        collector.Want([plain, admin]);
        check(asked[^1] == (32, 0), "admins first");
        authorized.Remove("picture32");
        var leaver = asked.Count;
        collector.Want([plain]);
        check(asked.Count == leaver + 1 && asked[^1] == (31, 0), "the one asked left: the next");
        Part(plain, good, 0);
        check(collector.Picture is { Version: 1 } picture && picture.Bytes.SequenceEqual(clean!), "taken");
        var had = asked.Count;
        collector.Want([a, b, plain, admin]);
        check(asked.Count == had, "nobody asked any more");
        collector.Distrust("picture2");
        check(collector.Picture != null, "somebody else thrown out");
        collector.Distrust("picture31");
        check(collector.Picture == null, "who sent it was thrown out");

        // The web page
        check(get("/api/picture", "").Item1 == 401, "only after login");
        check(get("/api/picture", null).Item1 == 404 && get("/api/state", null).Item2["picture"]!.Type == JTokenType.Null, "none yet");
        list[60] = Player(60);
        check(Give(manager, 60, secret), "given to the server");
        var answer = get("/api/picture", null).Item3;
        var body = answer.Content.ReadAsByteArrayAsync().Result;
        check(body.AsSpan().StartsWith(Start) && answer.Content.Headers.ContentType!.ToString() == "image/png" &&
              answer.Headers.GetValues("X-Content-Type-Options").Single() == "nosniff" && !Encoding.Latin1.GetString(body).Contains("script"), "served as a picture");
        check((int) get("/api/state", null).Item2["picture"]! == 1, "the page is told");
        manager.Picture.Distrust("picture60");
        list.TryRemove(60, out _);
    }
}
