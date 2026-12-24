using System;
using System.Collections.Generic;
using System.IO;
using SSMP.Util;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The openings of Act 3 that this player was promised and has not seen yet (see <c>EndingSync.Act3</c>). Kept in the
/// mod's own file in the config folder, not in a save and not by the server: the server keeps nothing of a player beyond
/// its own run, and the own save of a guest stays in Act 2. An entry is for one world and one save slot, so it can never
/// come up in single player or in another host's world.
/// </summary>
internal static class OwedOpening {
    private const string FileName = "owed-openings.json";

    private static string FilePath => Path.Combine(FileUtil.GetConfigPath(), FileName);

    private static string Key(string world, int slot) => world + "/" + slot;

    private static HashSet<string> Load() =>
        File.Exists(FilePath) ? FileUtil.LoadObjectFromJsonFile<HashSet<string>>(FilePath) ?? [] : [];

    public static bool Has(string world, int slot) => world != "" && Load().Contains(Key(world, slot));

    public static void Set(string world, int slot, bool owed) {
        if (world == "") return;

        try {
            var all = Load();
            if (!(owed ? all.Add(Key(world, slot)) : all.Remove(Key(world, slot)))) return;

            Directory.CreateDirectory(FileUtil.GetConfigPath());
            FileUtil.WriteObjectToJsonFile(all, FilePath);
            TestEventLog.Log("act3_opening_owed", ("owed", owed), ("slot", slot));
        } catch (Exception e) {
            Logging.Logger.Warn($"Could not note the owed opening of Act 3:\n{e}");
        }
    }
}
