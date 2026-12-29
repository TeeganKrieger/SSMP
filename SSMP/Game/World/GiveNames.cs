// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;

namespace SSMP.Game.World;

/// <summary>The names of /give and what each stands for, as grants of <see cref="CatchUp"/>.</summary>
internal static class GiveNames {
    public static readonly IReadOnlyDictionary<string, string[]> Named = Build();

    private static Dictionary<string, string[]> Build() {
        var names = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        void Add(string name, params string[] grants) => names[name] = grants;

        void Skill(string name, string flag, string tool) =>
            Add(name, "pd:" + flag, "tool:" + tool, "pd:hasSilkSpecial");

        Add("dash", "pd:hasDash");
        Add("cloak", "pd:hasBrolly");
        Add("walljump", "pd:hasWalljump");
        Add("doublejump", "pd:hasDoubleJump");
        Add("clawline", "pd:hasHarpoonDash");
        Add("silksoar", "pd:hasSuperJump");
        Add("needlestrike", "pd:hasChargeSlash");
        Add("needolin", "pd:hasNeedolin");
        Add("elegy", "pd:hasNeedolinMemoryPowerup");
        Skill("silkspear", "hasNeedleThrow", "Silk Spear");
        Skill("threadstorm", "hasThreadSphere", "Thread Sphere");
        Skill("crossstitch", "hasParry", "Parry");
        Skill("sharpdart", "hasSilkCharge", "Silk Charge");
        Skill("runerage", "hasSilkBomb", "Silk Bomb");
        Skill("palenails", "hasSilkBossNeedle", "Silk Boss Needle");

        Add("shard", "shard:");
        Add("mask", "shard:", "shard:", "shard:", "shard:");
        Add("fragment", "spool:");
        Add("spool", "spool:", "spool:");
        Add("needle", "int:nailUpgrades:+1");
        Add("silkheart", "int:silkRegenMax:+1");
        Add("kit", "kit:");
        Add("pouch", "pouch:");
        Add("quill", "pd:hasQuill", "int:QuillState:1");
        Add("maps", CatchUp.Progress.Where(p => p.StartsWith("Has") && p.EndsWith("Map")).Select(p => "pd:" + p).ToArray());
        Add("pins", CatchUp.Progress.Where(p => p.StartsWith("hasPin")).Select(p => "pd:" + p).ToArray());

        // By their names in the game's menus; the values are the game's own names of them
        foreach (var (name, crest) in new[] {
                     ("reaper", "Reaper"), ("wanderer", "Wanderer"), ("beast", "Warrior"), ("witch", "Witch"),
                     ("architect", "Toolmaster"), ("shaman", "Spell"), ("hunter2", "Hunter_v2"),
                     ("hunter3", "Hunter_v3")
                 }) {
            Add(name, "crest:" + crest);
        }

        Add("crests", names.Values.SelectMany(g => g).Where(g => g.StartsWith("crest:")).ToArray());
        return names;
    }

    /// <summary>
    /// The grants a text stands for: a name of the list, a PlayerData bool of a player's own, or tool:, crest: or item:
    /// with the game's name of the thing. Null where it is none of these.
    /// </summary>
    public static string[]? Resolve(string text, IEnumerable<string> ownBools) {
        text = text.Trim();
        if (Named.TryGetValue(text, out var grants)) return grants;

        foreach (var kind in new[] { "tool:", "crest:", "item:" }) {
            if (text.StartsWith(kind, StringComparison.OrdinalIgnoreCase) && text.Length > kind.Length) {
                return [kind + text.Substring(kind.Length)];
            }
        }

        var field = ownBools.FirstOrDefault(f => f.Equals(text, StringComparison.OrdinalIgnoreCase));
        return field == null ? null : ["pd:" + field];
    }

    /// <summary>The names and fields that contain the filter, without one the names.</summary>
    public static List<string> List(string filter, IEnumerable<string> ownBools) {
        if (filter.Length == 0) return Named.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

        return Named.Keys.Concat(ownBools)
                    .Where(n => n.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList();
    }
}
