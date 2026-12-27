// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using SSMP.Networking.Packet;

namespace SSMP.Game.World;

/// <summary>The life of a character in a Steel Soul world (docs/design/gamemodes-and-settings.md, 4.1).</summary>
internal enum LifeState : byte {
    Alive = 0,
    /// <summary>Dead, but can be brought back.</summary>
    Bound = 1,
    /// <summary>Dead for good.</summary>
    Fallen = 2
}

/// <summary>The cocoon of a Bound character. Stored in the world by the ID of that character.</summary>
internal class CocoonState {
    [JsonProperty("scene")]
    public string Scene { get; set; } = "";
    [JsonProperty("x")]
    public float X { get; set; }
    [JsonProperty("y")]
    public float Y { get; set; }
    /// <summary>The map zone of the death, as the game names it.</summary>
    [JsonProperty("area")]
    public string Area { get; set; } = "";
    /// <summary>
    /// Where the character itself lies, which the full cocoon has to be brought to. It stays there however far the cocoon
    /// is carried. Null in a world from before there were bodies: then it is where the cocoon is.
    /// </summary>
    [JsonProperty("body", NullValueHandling = NullValueHandling.Ignore)]
    public BodyPlace? Body { get; set; }
    [JsonProperty("silk")]
    public int Silk { get; set; }
    [JsonProperty("needed")]
    public int Needed { get; set; }
    /// <summary>The character that carries it, null while it lies. Never survives a restart of the server.</summary>
    [JsonIgnore]
    public string? Carrier { get; set; }
    /// <summary>
    /// The character that has taken it and did not lose it since: it carries the cocoon again when its player is back,
    /// if nobody else took it. Otherwise leaving the game would be a way to put it down.
    /// </summary>
    [JsonProperty("takenBy", NullValueHandling = NullValueHandling.Ignore)]
    public string? TakenBy { get; set; }
    /// <summary>The order in which the cocoons were taken.</summary>
    [JsonIgnore]
    public long PickedUp { get; set; }
    [JsonIgnore]
    public bool IsFull => Silk >= Needed;
}

/// <summary>The place in a room where a dead character lies.</summary>
internal class BodyPlace {
    [JsonProperty("scene")]
    public string Scene { get; set; } = "";
    [JsonProperty("x")]
    public float X { get; set; }
    [JsonProperty("y")]
    public float Y { get; set; }
}

/// <summary>
/// Where a character wakes that was revived: at a bench, or where its body lay. Applied by its own game, also if that is
/// much later.
/// </summary>
internal class WakePlace {
    [JsonProperty("scene")]
    public string Scene { get; set; } = "";
    [JsonProperty("marker")]
    public string Marker { get; set; } = "";
    [JsonProperty("type")]
    public int Type { get; set; }
    [JsonProperty("area")]
    public int MapZone { get; set; }
    /// <summary>Set where a body lay, which has no marker; the respawn point of the character stays as it is.</summary>
    [JsonProperty("x", NullValueHandling = NullValueHandling.Ignore)]
    public float? X { get; set; }
    [JsonProperty("y", NullValueHandling = NullValueHandling.Ignore)]
    public float? Y { get; set; }
    [JsonIgnore]
    public bool AtBody => X != null && Y != null;
}

/// <summary>S: the whole state of a run, sent to everybody with every change and to who has picked a character.</summary>
internal class RunStatus {
    /// <summary>Goes up with every change; an older one that arrives late is ignored.</summary>
    public long Number { get; set; }
    /// <summary>
    /// What a hunter of a match can see in <see cref="Scene"/>, and no more: they look on and take no part.
    /// </summary>
    public bool Onlooking { get; set; }
    /// <summary>The room this is the view of, only with <see cref="Onlooking"/>.</summary>
    public string Scene { get; set; } = "";
    public bool Over { get; set; }
    /// <summary>Everybody online is dead, but these characters, whose players are away, still live.</summary>
    public List<string> WaitingFor { get; set; } = [];
    public List<RunCharacter> Characters { get; set; } = [];
    /// <summary>Those of one carrier in the order they were taken, in which they are filled too.</summary>
    public List<RunCocoon> Cocoons { get; set; } = [];
}

internal class RunCharacter {
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The player who plays it now, null if nobody does.</summary>
    public ushort? Player { get; set; }
    public LifeState Life { get; set; }
    public int Deaths { get; set; }
    public int Revivals { get; set; }
    /// <summary>Maximum masks lost so far. The game of the player keeps at least WorldRules.LeastMasks.</summary>
    public int LostMasks { get; set; }
    /// <summary>Set until the player's game says that they woke there.</summary>
    public WakePlace? Wake { get; set; }
}

internal class RunCocoon {
    /// <summary>The character inside.</summary>
    public string Character { get; set; } = "";
    public string Name { get; set; } = "";
    public string Scene { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public string Area { get; set; } = "";
    public int Silk { get; set; }
    public int Needed { get; set; }
    public ushort? Carrier { get; set; }
    /// <summary>Where the character itself lies, always known.</summary>
    public string BodyScene { get; set; } = "";
    public float BodyX { get; set; }
    public float BodyY { get; set; }
}

internal enum RunActionKind : byte {
    /// <summary>The own character died: Scene, X, Y, Area of the cocoon.</summary>
    Died = 0,
    /// <summary>Take the cocoon of Character: it was hit. One player can carry several.</summary>
    PickUp = 1,
    /// <summary>Lay the cocoon taken last down: Scene, X, Y.</summary>
    PutDown = 2,
    /// <summary>Needle hits put Amount silk into the carried cocoons, one after the other; Area is where.</summary>
    Fill = 3,
    /// <summary>The carrier was hit.</summary>
    Hit = 4,
    /// <summary>The carrier rests at the bench in Wake: the others spill, and with WorldRules.BenchRevives the full ones revive.</summary>
    Rest = 5,
    /// <summary>The own character woke up again at its wake place.</summary>
    Woke = 6,
    /// <summary>The own Bound character gives up and becomes Fallen.</summary>
    GiveUp = 7,
    /// <summary>The host ends a run that waits for somebody who does not come.</summary>
    EndRun = 8,
    /// <summary>The carrier has bound the full cocoon of Character into its body, in Scene: it wakes there.</summary>
    Bind = 9
}

/// <summary>C: something that a player did in the run. The server checks it and answers with the state.</summary>
internal class RunAction {
    public RunActionKind Kind { get; set; }
    /// <summary>Counts the actions of a connection: one that arrives twice is ignored. 0 is never ignored.</summary>
    public int Number { get; set; }
    public string? Character { get; set; }
    public string? Scene { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public string? Area { get; set; }
    public int Amount { get; set; }
    public WakePlace? Wake { get; set; }
}

/// <summary>A <see cref="RunStatus"/> or a <see cref="RunAction"/> on the way, as JSON: small and rare.</summary>
internal class RunData : IPacketData {
    private const int MaxLength = 60000;

    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    private string _json = "";

    public static RunData Of(object content) => new() { _json = JsonConvert.SerializeObject(content) };

    public T Read<T>() where T : class =>
        JsonConvert.DeserializeObject<T>(_json) ?? throw new InvalidDataException("Run data is empty");

    public void WriteData(IPacket packet) {
        var bytes = System.Text.Encoding.UTF8.GetBytes(_json);
        if (bytes.Length > MaxLength) throw new InvalidDataException("Run data is too large");

        packet.Write((ushort) bytes.Length);
        foreach (var b in bytes) packet.Write(b);
    }

    public void ReadData(IPacket packet) {
        var bytes = new byte[packet.ReadUShort()];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = packet.ReadByte();
        _json = System.Text.Encoding.UTF8.GetString(bytes);
    }
}
