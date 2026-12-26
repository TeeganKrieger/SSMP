// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;

namespace SSMP.Ui.World;

/// <summary>Where the world menus get their worlds: the store, or made-up ones for pictures.</summary>
internal interface IWorldSource {
    List<WorldEntry> List();
    bool HostedHere(WorldMeta meta);
    IReadOnlyList<KeyValuePair<string, WorldCharacter>> Characters(string folder);
    string Create(string name);
    bool Rename(string folder, string name);
    bool Delete(string folder);
}

internal class StoreWorldSource(WorldStore store) : IWorldSource {
    public List<WorldEntry> List() => store.List();

    public bool HostedHere(WorldMeta meta) => store.HostedHere(meta);

    public IReadOnlyList<KeyValuePair<string, WorldCharacter>> Characters(string folder) =>
        store.Load(folder, out _) is { } save ? save.Characters.ToList() : [];

    public string Create(string name) => store.Create(WorldSave.Create(name));

    public bool Rename(string folder, string name) => store.Rename(folder, name);

    public bool Delete(string folder) => store.Delete(folder);
}
