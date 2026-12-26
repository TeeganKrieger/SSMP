// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The husks of The Unravelled leave a folder of the room to fight and come back to it, over and over. The room script
/// goes on once enough of them are back. Each must therefore be either out and hittable, or back home: a husk that is
/// neither holds the fight for good.
/// </summary>
internal class HuskWatch {
    /// <summary>The names of the husks in their folders.</summary>
    private static readonly string[] Names = ["Slasher 1", "Slasher 2", "Slammer 1", "Slammer 2"];

    /// <summary>The states of the fight's script that wait for husks.</summary>
    private static readonly string[] CountingStates = [
        "First Slasher", "P2", "Slammer Battle", "Enemy Phase", "Enemy Phase 2"
    ];

    /// <summary>
    /// The script of the fight. The husk gauntlet beside it counts husks as well, but sends new ones for as long as a
    /// player is there: nothing waits for it.
    /// </summary>
    private const string FightScript = "Boss Scene";

    private const string FolderName = "Husks";
    private const string Fsm = "Control";

    /// <summary>A dormant husk waits far above the room.</summary>
    private const float DormantHeight = 100f;

    /// <summary>How long a script waits with no husk to hit before they are sent home.</summary>
    private const float StuckSeconds = 12f;

    private const float Interval = 1f;

    private sealed class Folder(Transform transform, PlayMakerFSM script) {
        public readonly Transform Transform = transform;
        public readonly PlayMakerFSM Script = script;
        public readonly List<HealthManager> Husks = [];
        public float Waited;
    }

    private readonly List<Folder> _folders = [];
    private float _nextCheck;

    public void Clear() {
        _folders.Clear();
        _nextCheck = 0f;
    }

    /// <summary>
    /// A husk that was killed once can be noted as killed for good in a save, as its death is read between the kill and
    /// its return. Loading the room then switches it off before it ever fought: it must never read that note.
    /// </summary>
    public static void Revive(HealthManager health) {
        health.ignorePersistence = true;
        // A husk that was really killed has no health left
        if (!health.isDead || health.hp <= 0) return;

        health.SetIsDead(false);
        TestEventLog.Log("husk_revived", ("object", health.gameObject.name), ("hp", health.hp));
    }

    public void Update(bool sceneHost) {
        if (Time.unscaledTime < _nextCheck) return;

        _nextCheck = Time.unscaledTime + Interval;
        Find();

        foreach (var folder in _folders) {
            if (folder.Transform == null || folder.Script == null) continue;

            foreach (var husk in folder.Husks) {
                if (husk == null) continue;

                var killed = husk.isDead;
                Revive(husk);
                // The originals of the other players are off on purpose: their copies are what they see
                if (sceneHost && killed && !husk.isDead && !husk.gameObject.activeSelf) SendHome(folder, husk);
            }

            Watch(folder, sceneHost);
        }
    }

    private void Find() {
        _folders.RemoveAll(f => f.Transform == null);
        if (_folders.Count >= 2) return;

        var all = Object.FindObjectsByType<HealthManager>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                        .Where(h => Names.Contains(h.name)).ToArray();
        foreach (var husk in all) {
            var parent = husk.transform.parent;
            if (parent == null || parent.name != FolderName || parent.parent == null ||
                _folders.Any(f => f.Transform == parent)) {
                continue;
            }

            var script = parent.parent.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == Fsm);
            if (script == null) continue;

            // One that is out has no parent, but stays in the scene of its folder
            var folder = new Folder(parent, script);
            folder.Husks.AddRange(all.Where(h => h.gameObject.scene == parent.gameObject.scene));
            _folders.Add(folder);
        }
    }

    private void Watch(Folder folder, bool sceneHost) {
        var script = folder.Script;
        var fighting = folder.Husks.Any(
            h => h != null && h.gameObject.activeInHierarchy && !h.isDead && h.hp > 0 &&
                 h.transform.parent != folder.Transform && h.transform.position.y < DormantHeight
        );
        // Nothing to bring back while all are home
        var away = folder.Husks.Where(
            h => h != null && (h.transform.parent != folder.Transform || !h.gameObject.activeSelf || h.isDead)
        ).ToArray();
        if (!sceneHost || fighting || away.Length == 0 || script.name != FightScript || !script.isActiveAndEnabled ||
            !CountingStates.Contains(script.ActiveStateName)) {
            folder.Waited = 0f;
            return;
        }

        // Not while the game stands still
        if (Time.timeScale > 0f) folder.Waited += Interval;
        if (folder.Waited < StuckSeconds) return;

        folder.Waited = 0f;
        var state = script.ActiveStateName;
        foreach (var husk in away) SendHome(folder, husk);

        TestEventLog.Log(
            "husks_stuck", ("state", state), ("sentHome", away.Length), ("home", folder.Transform.childCount)
        );

        // The first husk is asked for on entry only
        if (state == "First Slasher") script.SetState(state);
    }

    private static void SendHome(Folder folder, HealthManager husk) {
        var control = husk.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == Fsm);
        var name = folder.Transform.parent.name;
        husk.transform.SetParent(folder.Transform, true);
        husk.RefillHP();
        husk.gameObject.SetActive(true);
        if (control != null && control.isActiveAndEnabled) {
            if (control.FsmVariables.FindFsmGameObject("Husk Folder") is { } home) {
                home.Value = folder.Transform.gameObject;
            }

            // Its own way back, which also tells the others that it is home
            var state = control.FsmStates.Any(s => s.Name == "Reset") ? "Reset" : "Dormant";
            control.SetState(state);
        }

        TestEventLog.Log("husk_sent_home", ("object", husk.name), ("script", name));
    }
}
