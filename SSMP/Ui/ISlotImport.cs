// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Game.World;

namespace SSMP.Ui;

/// <summary>What the import on the game's save selection needs from whoever reads and writes the saves.</summary>
internal interface ISlotImport {
    /// <summary>The worlds of this computer, or null if their folder cannot be used.</summary>
    WorldStore? OpenStore();

    /// <summary>What the disk says about a single-player slot, whatever the game shows.</summary>
    SlotContent Look(int slot);

    /// <summary>Copy a character into an empty slot. Null when it is written, else a reason for the player.</summary>
    string? Import(ImportChoice choice, int slot);
}

internal enum SlotContent {
    /// <summary>It could not be read, or no import is possible now.</summary>
    Unknown,
    /// <summary>Some file of the slot is left, also if it is only a backup.</summary>
    Files,
    /// <summary>Nothing at all of the slot is there: the only one that can be written.</summary>
    Nothing
}

internal record ImportChoice(string WorldFolder, string CharacterId);
