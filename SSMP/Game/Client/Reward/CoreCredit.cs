// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Save;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// "Dark Hearts" counts the black thread cores in the own journal, but a core that anyone broke is gone for everyone.
/// So the own journal follows the world: it has at least as many of them as the world has broken cores. Whether the
/// wish is taken does not matter, the game counts them before as well. The count never goes down, and nothing is shown.
/// </summary>
internal class CoreCredit {
    /// <summary>The journal entry that the wish counts.</summary>
    private const string Record = "Black Thread Core";

    /// <summary>Seconds between two checks.</summary>
    private const float Interval = 2f;

    private float _next;
    private PersistentItemKey[]? _cores;

    /// <summary>The save data entries of the cores; some rooms have two, and those of the Citadel look different.</summary>
    public static IEnumerable<PersistentItemKey> Cores() =>
        SaveDataMapping.Instance.PersistentBoolVarProperties.Where(p =>
            p.Key.Id.StartsWith("Black_Thread_Core", StringComparison.Ordinal) &&
            p.Value.Class == SaveDataMapping.SaveClass.World
        ).Select(p => p.Key);

    /// <summary>
    /// How many cores the own journal owes to the world. The room that the player is in does not count: the game
    /// writes down a core that breaks in front of them by itself, and it must not be written down twice.
    /// </summary>
    /// <param name="cores">The entries of all cores.</param>
    /// <param name="broken">Whether the world has the core of an entry as broken.</param>
    /// <param name="room">The room that the player is in.</param>
    /// <param name="noted">How many the own journal has.</param>
    public static int Owed(
        IEnumerable<PersistentItemKey> cores, Func<PersistentItemKey, bool> broken, string room, int noted
    ) => System.Math.Max(0, cores.Count(core => core.SceneName != room && broken(core)) - noted);

    /// <summary>Called a few times a second while the game is played in a session.</summary>
    public void Update() {
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + Interval;

        var sceneData = SceneData.instance;
        var record = EnemyJournalManager.GetRecord(Record);
        if (sceneData == null || record == null) return;

        var room = global::GameManager.GetBaseSceneName(SceneManager.GetActiveScene().name);
        _cores ??= Cores().ToArray();
        var owed = Owed(
            _cores,
            core => sceneData.PersistentBools.TryGetValue(core.SceneName, core.Id, out var b) && b.Value,
            room, record.KillCount
        );
        if (owed == 0) return;

        for (var i = 0; i < owed; i++) {
            EnemyJournalManager.RecordKill(record, false);
        }

        TestEventLog.Log("cores_credited", ("added", owed), ("count", record.KillCount), ("scene", room));
    }
}
