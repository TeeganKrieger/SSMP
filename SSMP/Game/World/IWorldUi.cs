using System;
using System.Collections.Generic;

namespace SSMP.Game.World;

/// <summary>
/// The menus around worlds and characters. Everything is called on the main thread, in the main menu. A callback with
/// null means that the player went back. No limit on the number of entries anywhere.
/// </summary>
internal interface IWorldUi {
    /// <summary>
    /// Host: choose one of the worlds (its folder) or create one. Rename and delete happen inside, through the store.
    /// </summary>
    void PickWorld(WorldStore store, Action<string?> onPicked);

    /// <summary>
    /// Choose a character or name a new one. Shown until <see cref="CloseCharacters"/>, as the server can still refuse.
    /// </summary>
    /// <param name="list">The characters as the server has them.</param>
    /// <param name="lastUsedId">The character this player used last in this world: selected from the start.</param>
    /// <param name="username">The own name: proposed for a new character, and no question if it played last.</param>
    /// <param name="canEdit">Whether to offer renaming and deleting (the host).</param>
    /// <param name="notice">A line to show above, such as the one about an older version of the world.</param>
    /// <param name="onPicked">The choice, or null for going back.</param>
    /// <param name="onEdit">A rename or a delete that was confirmed.</param>
    void PickCharacter(
        CharacterList list, string? lastUsedId, string username, bool canEdit, string? notice,
        Action<CharacterPick?> onPicked, Action<CharacterEdit> onEdit
    );

    /// <summary>The server sent a new list while the choice is open.</summary>
    void UpdateCharacters(CharacterList list);

    /// <summary>The choice was refused: say why and let the player choose again.</summary>
    void ShowPickError(CharacterPickError error);

    void CloseCharacters();

    /// <summary>
    /// Export to single player: world, character, slot, question before a used slot. The slots come from the caller,
    /// who also writes; the menu itself never touches a save. After a choice the menu waits, taking no input, for
    /// <see cref="ShowExportResult"/>.
    /// </summary>
    void PickExport(
        WorldStore store, IReadOnlyList<ExportSlot> slots, Action<ExportChoice?> onPicked
    );

    /// <summary>
    /// How the export of the last choice went: null when it is written, else a reason for the player. After a reason
    /// the slots are shown again, so <c>onPicked</c> of <see cref="PickExport"/> may be called once more.
    /// </summary>
    void ShowExportResult(string? error);
}

/// <summary>A single-player slot as the export shows it.</summary>
internal record ExportSlot(int Slot, bool IsUsed, string Description);

internal record ExportChoice(string WorldFolder, string CharacterId, int Slot);
