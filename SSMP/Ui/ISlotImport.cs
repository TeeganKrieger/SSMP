using SSMP.Game.World;

namespace SSMP.Ui;

/// <summary>What the import on the game's save selection needs from whoever reads and writes the saves.</summary>
internal interface ISlotImport {
    /// <summary>The worlds of this computer, or null if their folder cannot be used.</summary>
    WorldStore? OpenStore();

    /// <summary>Whether nothing at all of this single-player slot is on disk and an import is possible now.</summary>
    bool IsFree(int slot);

    /// <summary>Copy a character into an empty slot. Null when it is written, else a reason for the player.</summary>
    string? Import(ImportChoice choice, int slot);
}

internal record ImportChoice(string WorldFolder, string CharacterId);
