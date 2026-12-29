// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;
using SSMP.Game.Settings;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;

namespace SSMP.Game.World;

/// <summary>What a <see cref="WorldMessage"/> carries. C = sent by the client, S = sent by the server.</summary>
internal enum WorldMessageKind : byte {
    /// <summary>S: <see cref="CharacterList"/>, after the server info and whenever it changes while the client picks.</summary>
    CharacterList = 0,
    /// <summary>C: <see cref="CharacterPick"/>.</summary>
    CharacterPick = 1,
    /// <summary>S: <see cref="CharacterPickResult"/>.</summary>
    CharacterPickResult = 2,
    /// <summary>C: <see cref="CharacterUpload"/>, with every save of the player's game.</summary>
    CharacterUpload = 3,
    /// <summary>S: <see cref="CharacterStored"/>, once the upload is on the server's disk.</summary>
    CharacterStored = 4,
    /// <summary>S: the whole <see cref="WorldSave"/>, for the copy of the player.</summary>
    Mirror = 5,
    /// <summary>C: <see cref="CharacterEdit"/>, only from the host.</summary>
    CharacterEdit = 6,
    /// <summary>
    /// C: the player's own <see cref="WorldSave"/> of this world, which has something the server's has not. Before the pick.
    /// </summary>
    CopyOffer = 7,
    /// <summary>S: <see cref="CopyAnswer"/>, after a new <see cref="CharacterList"/> if anything was taken.</summary>
    CopyAnswer = 8,
    /// <summary>S: the <see cref="DifficultyProfile"/> of the receiver's character, after an admin changed it.</summary>
    Difficulty = 9,
    /// <summary>C: <see cref="DifficultyEdit"/>, only from admins and the host, only in a Standard world.</summary>
    DifficultyEdit = 10,
    /// <summary>C: an empty object: an admin asks for the characters while playing. The answer is <see cref="CharacterList"/>.</summary>
    ListRequest = 11,
    /// <summary>S: <see cref="World.PersonalRequest"/>, an admin command for the receiver's character.</summary>
    PersonalRequest = 12,
    /// <summary>C: <see cref="World.PersonalAnswer"/> to a <see cref="PersonalRequest"/>.</summary>
    PersonalAnswer = 13
}

/// <summary>A character in the list a player picks from.</summary>
internal class CharacterInfo {
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string LastPlayedBy { get; set; } = "";
    public DateTime LastPlayed { get; set; }
    public bool InUse { get; set; }
    public CharacterSummary Summary { get; set; } = new();
    /// <summary>Null: none yet, the player is asked when they pick this character.</summary>
    public DifficultyProfile? Difficulty { get; set; }
    public LifeState Life { get; set; }
    public int Deaths { get; set; }
    public int Revivals { get; set; }
}

internal class CharacterList {
    public WorldMeta World { get; set; } = new();
    /// <summary>Null in a Standard world.</summary>
    public WorldRules? Rules { get; set; }
    public List<CharacterInfo> Characters { get; set; } = [];
    /// <summary>Whether the receiver may rename and delete characters.</summary>
    public bool CanEdit { get; set; }
}

/// <summary>Either an existing character or the name of a new one.</summary>
internal class CharacterPick {
    public string? Id { get; set; }
    public string? NewName { get; set; }
    /// <summary>For a new character, and for one that has none yet. Ignored for any other.</summary>
    public DifficultyProfile? Difficulty { get; set; }
}

internal enum CharacterPickError : byte { None, InUse, Unknown, BadName, NoWorld,
    /// <summary>The character has no difficulty and the pick brought none.</summary>
    NoDifficulty,
    /// <summary>The rules of the world do not allow this difficulty.</summary>
    DifficultyNotAllowed,
    /// <summary>Steel Soul: a new character while one this player created is dead.</summary>
    OwnCharacterDead
}

internal class CharacterPickResult {
    public CharacterPickError Error { get; set; }
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public Gamemode Gamemode { get; set; }
    /// <summary>Null in a Standard world.</summary>
    public WorldRules? Rules { get; set; }
    /// <summary>What counts for the character, whatever the pick said.</summary>
    public DifficultyProfile Difficulty { get; set; } = new();
    /// <summary>The state of the character in the run (Steel Soul).</summary>
    public RunCharacter? Run { get; set; }
    /// <summary>What the character gets after loading to catch up with the others, null for nothing (see CatchUp).</summary>
    public List<string>? CatchUp { get; set; }
    /// <summary>The game's own save JSON, null for a character that starts a new game.</summary>
    public string? Save { get; set; }
    // A null Save is also the hook for a new character: its client grants it what a newcomer to the world gets (the
    // NPC story items). The boss rewards of the world arrive by themselves with the first room.
    /// <summary>The version of the character, to be kept beside the cached save (see CharacterUpload.BasedOn).</summary>
    public long SaveCounter { get; set; }
}

internal class CharacterUpload {
    public string Id { get; set; } = "";
    /// <summary>Counts the uploads of a session, for <see cref="CharacterStored"/>.</summary>
    public int Number { get; set; }
    public string Save { get; set; } = "";
    public CharacterSummary Summary { get; set; } = new();

    /// <summary>
    /// Set only for a cached save that never arrived (offered right after the pick): the version it was made from, the
    /// last SaveCounter of <see cref="CharacterPickResult"/> or <see cref="CharacterStored"/> before it.
    /// </summary>
    public long? BasedOn { get; set; }

    /// <summary>The last upload before the player leaves: a copy of the world is sent before the answer.</summary>
    public bool Final { get; set; }
}

internal class CharacterStored {
    public int Number { get; set; }
    public long SaveCounter { get; set; }

    /// <summary>The upload was not taken (somebody saved the character since, or it is not this player's).</summary>
    public bool Refused { get; set; }
}

internal class CopyAnswer {
    /// <summary>The server's world has everything of the offered copy now. Otherwise the two stay apart.</summary>
    public bool Taken { get; set; }
}

internal class DifficultyEdit {
    public string Id { get; set; } = "";
    public DifficultyProfile Difficulty { get; set; } = new();
}

internal class CharacterEdit {
    public string Id { get; set; } = "";
    /// <summary>The new name, null to delete the character.</summary>
    public string? NewName { get; set; }
}

/// <summary>
/// A message about worlds and characters. Always sent over the chunk path, because a save is much larger than a normal
/// packet; compressed JSON, so that old and new fields can be told apart.
/// </summary>
internal class WorldMessage : IPacketData {
    /// <summary>More than any save has, so that a broken or hostile message cannot fill the memory.</summary>
    private const int MaxJsonBytes = 64 * 1024 * 1024;

    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public WorldMessageKind Kind { get; private set; }
    private byte[] _data = [];

    public static WorldMessage Of(WorldMessageKind kind, object content) {
        using var output = new MemoryStream();
        using (var zip = new GZipStream(output, CompressionLevel.Fastest, true)) {
            var json = Encoding.UTF8.GetBytes(
                content is WorldSave save ? WorldStore.Serialize(save) : JsonConvert.SerializeObject(content)
            );
            zip.Write(json, 0, json.Length);
        }

        return new WorldMessage { Kind = kind, _data = output.ToArray() };
    }

    /// <summary>The JSON of the content. Throws an <see cref="InvalidDataException"/> for a broken message.</summary>
    public string ReadJson() {
        using var zip = new GZipStream(new MemoryStream(_data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = zip.Read(buffer, 0, buffer.Length)) > 0) {
            output.Write(buffer, 0, read);
            if (output.Length > MaxJsonBytes) throw new InvalidDataException("World message is too large");
        }

        return Encoding.UTF8.GetString(output.ToArray());
    }

    public T Read<T>() where T : class =>
        JsonConvert.DeserializeObject<T>(ReadJson()) ?? throw new InvalidDataException("World message is empty");

    public void WriteData(IPacket packet) {
        packet.Write((byte) Kind);
        packet.Write((uint) _data.Length);
        packet.Write(_data);
    }

    public void ReadData(IPacket packet) {
        Kind = (WorldMessageKind) packet.ReadByte();
        var length = packet.ReadUInt();
        if (length > MaxJsonBytes) throw new InvalidDataException("World message is too large");

        _data = packet.ReadBytes((int) length);
    }
}
