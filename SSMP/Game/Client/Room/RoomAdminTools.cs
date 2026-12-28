// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Arena;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Save;
using SSMP.Game.World;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;
using PmFsm = HutongGames.PlayMaker.Fsm;

namespace SSMP.Game.Client.Room;

/// <summary>This game's part of /door and /flags: the room is only here.</summary>
internal class RoomAdminTools {
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>How deep the fields of a component are searched for names of PlayerData.</summary>
    private const int SearchDepth = 3;

    private readonly ArenaSync _arenaSync;
    private readonly EntityManager _entityManager;
    private readonly SaveManager _saveManager;

    private record Door(string Path, string Name, string Kind, GameObject Object, Func<bool> IsShut, Action<bool> Force);

    public RoomAdminTools(ArenaSync arenaSync, EntityManager entityManager, SaveManager saveManager) {
        _arenaSync = arenaSync;
        _entityManager = entityManager;
        _saveManager = saveManager;
    }

    public void OnRequest(SceneEffectData data) {
        if (RoomAdminRequest.Decode(data.Key) is not { } request ||
            SceneUtil.GetCurrentSceneName() != data.Scene) return;

        try {
            if (request.Verb == "flags") {
                Flags(data.Scene, request);
            } else {
                Doors(data.Scene, request, data.Flag);
            }
        } catch (Exception e) {
            Logger.Error($"The room command '{request.Verb}' failed:\n{e}");
            Reply("That did not work, see the log.");
        }
    }

    private static void Reply(string line) => UiManager.InternalChatBox.AddMessage(line);

    private static T[] InRoom<T>() where T : Component =>
        Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None)
              .Where(c => c.gameObject.scene.name != "DontDestroyOnLoad")
              .ToArray();

    private static string PathOf(Transform transform) =>
        transform.parent == null ? transform.name : PathOf(transform.parent) + "/" + transform.name;

    #region Doors

    private void Doors(string scene, RoomAdminRequest request, bool answer) {
        // The same order in every game of the room
        var doors = FindDoors()
                    .OrderBy(d => d.Path, StringComparer.Ordinal)
                    .ThenBy(d => d.Object.transform.position.x)
                    .ThenBy(d => d.Object.transform.position.y)
                    .ToList();
        var lines = doors.Select((d, i) => {
            var at = d.Object.transform.position;
            return $"{i + 1} {d.Name} [{d.Kind}] {(d.IsShut() ? "shut" : "open")} at {at.x:0},{at.y:0}";
        }).ToList();

        if (request.Verb == "list") {
            foreach (var door in doors) Logger.Info($"Door of {scene}: {door.Kind} {door.Path}");
            TestEventLog.Log("admin_doors", ("scene", scene), ("doors", lines));
            foreach (var line in RoomAdmin.Page($"Doors of {scene}", lines, request.Page, "/door list")) Reply(line);
            return;
        }

        var picked = RoomAdmin.Pick(doors.Select(d => d.Name).ToList(), request.Selector);
        var shut = request.Verb == "close";
        var done = new List<string>();
        foreach (var index in picked) {
            var door = doors[index];
            try {
                if (!request.Save) {
                    foreach (var item in door.Object.GetComponentsInParent<PersistentBoolItem>(true)
                                             .Concat(door.Object.GetComponentsInChildren<PersistentBoolItem>(true))) {
                        _saveManager.StopSaving(item);
                    }
                }

                door.Force(shut);
                done.Add(door.Name);
            } catch (Exception e) {
                Logger.Warn($"Could not force {door.Path}: {e}");
            }
        }

        TestEventLog.Log(
            "admin_door", ("scene", scene), ("shut", shut), ("save", request.Save), ("doors", done)
        );
        if (!answer) return;

        if (picked.Count == 0) {
            Reply($"No door '{request.Selector}' here, see /door list.");
            return;
        }

        Reply($"Forced {(shut ? "shut" : "open")}: {string.Join(", ", done)}.");
        Reply(
            request.Save
                ? "--save: doors with a saved value of their own keep this. Arena gates have none."
                : "Not saved: the room is as before when it is loaded again. Add --save to keep it."
        );
    }

    private IEnumerable<Door> FindDoors() {
        var taken = new HashSet<GameObject>();

        // Arena gates, also those of a BattleScene
        foreach (var fsm in InRoom<PlayMakerFSM>()) {
            if (!ArenaSync.IsGateFsm(fsm.Fsm) || !taken.Add(fsm.gameObject)) continue;

            yield return new Door(
                PathOf(fsm.transform), fsm.name, "gate", fsm.gameObject,
                () => fsm.ActiveStateName is "Close 1" or "Close 2" or "Quick Close" or "Double Close" or "Closed",
                shut => _arenaSync.ForceGate(fsm, shut)
            );
        }

        // What levers and toll machines open
        foreach (var gate in InRoom<Gate>()) {
            if (!taken.Add(gate.gameObject)) continue;

            yield return new Door(
                PathOf(gate.transform), gate.name, "door", gate.gameObject,
                () => RoomLiveState.Get(gate, "startState")?.ToString() == "StartOpen"
                    ? RoomLiveState.Get(gate, "isClosed") is true
                    : gate.gameObject.activeSelf && RoomLiveState.Get(gate, "activated") is not true,
                shut => {
                    if (!shut) {
                        gate.Open();
                        return;
                    }

                    gate.gameObject.SetActive(true);
                    gate.Close();
                }
            );
        }

        foreach (var gate in InRoom<TimelineGate>()) {
            if (!taken.Add(gate.gameObject)) continue;

            yield return new Door(
                PathOf(gate.transform), gate.name, "door, open only", gate.gameObject,
                () => RoomLiveState.Get(gate, "activated") is not true,
                shut => {
                    if (shut) throw new NotSupportedException("It cannot be shut again");

                    gate.Open();
                }
            );
        }

        // Doors that are paid for and close again by themselves once nobody is at them
        foreach (var fsm in InRoom<PlayMakerFSM>()) {
            if (!IsDoorName(fsm.name) || !HasState(fsm, "Dish Toll") || !HasState(fsm, "Open") ||
                !taken.Add(fsm.gameObject)) continue;

            yield return new Door(
                PathOf(fsm.transform), fsm.name, "toll door", fsm.gameObject,
                () => fsm.ActiveStateName is not ("Sequence Animation" or "Open"),
                shut => ForceTollDoor(fsm, shut)
            );
        }

        // Walls that only break, as at the end of some arenas
        foreach (var fsm in InRoom<PlayMakerFSM>()) {
            if (!IsDoorName(fsm.name) || !Listens(fsm.Fsm, "BREAK") || Listens(fsm.Fsm, "OPEN") ||
                !taken.Add(fsm.gameObject)) continue;

            yield return new Door(
                PathOf(fsm.transform), fsm.name, "script door, open only", fsm.gameObject,
                () => fsm.Fsm.GetState(fsm.ActiveStateName)?.Transitions.Any(t => t.EventName == "BREAK") == true,
                shut => {
                    if (shut) throw new NotSupportedException("It cannot be shut again");

                    fsm.SendEvent("BREAK");
                }
            );
        }

        // Doors that only a script drives
        foreach (var fsm in InRoom<PlayMakerFSM>()) {
            if (!IsDoorName(fsm.name) || fsm.GetComponent<TransitionPoint>() || !Listens(fsm.Fsm, "OPEN") ||
                !taken.Add(fsm.gameObject)) continue;

            yield return new Door(
                PathOf(fsm.transform), fsm.name, "script door", fsm.gameObject,
                () => WaitsShut(fsm),
                shut => fsm.SendEvent(shut ? "CLOSE" : "OPEN")
            );
        }

        // Spikes and vines that come up when somebody passes, as Sister Splinter's
        foreach (var trigger in InRoom<ActivateChildrenOnContact>()) {
            var children = trigger.transform.Cast<Transform>().Select(t => t.gameObject).ToList();
            if (!children.Any(c => IsDoorName(c.name))) continue;

            yield return new Door(
                PathOf(trigger.transform), trigger.name, "spikes", trigger.gameObject,
                () => children.Any(c => c && c.activeInHierarchy) ||
                      _entityManager.ActiveEntities.Any(
                          e => children.Contains(e.Object.Host) && e.Object.Client && e.Object.Client.activeInHierarchy
                      ),
                shut => ForceSpikes(trigger, children, shut)
            );
        }
    }

    /// <summary>
    /// Whether a door of a script is still shut. Its states are named after what they do, so it is shut while the state
    /// it is in waits for OPEN; one that can be opened from every state tells by the name alone.
    /// </summary>
    private static bool WaitsShut(PlayMakerFSM fsm) {
        var name = fsm.ActiveStateName ?? "";
        if (fsm.Fsm.GlobalTransitions.Any(t => t.EventName == "OPEN")) {
            return name.IndexOf("open", StringComparison.OrdinalIgnoreCase) < 0;
        }

        return fsm.Fsm.GetState(name)?.Transitions.Any(t => t.EventName == "OPEN") == true ||
               name.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0 ||
               name.IndexOf("shut", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool HasState(PlayMakerFSM fsm, string name) => fsm.Fsm.States.Any(s => s.Name == name);

    /// <summary>Its open state closes it as soon as nobody is at it: not while it is forced open.</summary>
    private static void ForceTollDoor(PlayMakerFSM fsm, bool shut) {
        var open = fsm.Fsm.GetState("Open");
        foreach (var action in open.Actions) {
            if (action.GetType().Name == "CheckTrackTriggerCount") action.Enabled = shut;
        }

        if (shut) {
            fsm.SendEvent("CLOSE");
        } else if (fsm.ActiveStateName is not ("Sequence Animation" or "Open")) {
            fsm.SetState("Sequence Animation");
        }
    }

    private static bool IsDoorName(string name) =>
        name.IndexOf("gate", StringComparison.OrdinalIgnoreCase) >= 0 ||
        name.IndexOf("door", StringComparison.OrdinalIgnoreCase) >= 0;

    private static bool Listens(PmFsm fsm, string eventName) =>
        fsm.GlobalTransitions.Any(t => t.EventName == eventName) ||
        fsm.States.Any(s => s.Transitions.Any(t => t.EventName == eventName));

    private void ForceSpikes(ActivateChildrenOnContact trigger, List<GameObject> children, bool shut) {
        // Passing it must not bring up what was taken away
        if (trigger.circleCollider) trigger.circleCollider.enabled = false;
        if (trigger.boxCollider) trigger.boxCollider.enabled = false;
        typeof(ActivateChildrenOnContact).GetField("activated", Members)?.SetValue(trigger, true);

        foreach (var child in children) {
            // Of an entity, only the scene host's counts, and the others follow it
            if (!_entityManager.IsSceneHost && _entityManager.ActiveEntities.Any(e => e.Object.Host == child)) continue;

            child.SetActive(shut);
        }
    }

    #endregion

    #region Flags

    private void Flags(string scene, RoomAdminRequest request) {
        var mapping = SaveDataMapping.Instance;
        var lines = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var item in InRoom<PersistentBoolItem>()) {
            var key = SceneItemKeys.Of(item);
            bool? world = mapping.PersistentBoolVarProperties.TryGetValue(key, out var props)
                ? props.Class == SaveDataMapping.SaveClass.World
                : null;
            lines.Add(RoomAdmin.ItemLine(key.SceneName, key.Id, false, Read(() => item.GetCurrentValue()), world));
        }

        foreach (var item in InRoom<PersistentIntItem>()) {
            var key = SceneItemKeys.Of(item);
            bool? world = mapping.PersistentIntVarProperties.TryGetValue(key, out var props)
                ? props.Class == SaveDataMapping.SaveClass.World
                : null;
            lines.Add(RoomAdmin.ItemLine(key.SceneName, key.Id, true, Read(() => item.GetCurrentValue()), world));
        }

        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var fsm in InRoom<PlayMakerFSM>()) {
            try {
                foreach (var text in fsm.FsmVariables.StringVariables) Note(text.Value, names);
                foreach (var state in fsm.FsmStates) {
                    foreach (var action in state.Actions) Search(action, SearchDepth, names);
                }
            } catch (Exception e) {
                Logger.Debug($"Could not read the script {fsm.name}/{fsm.FsmName}: {e.Message}");
            }
        }

        foreach (var component in InRoom<MonoBehaviour>()) {
            // A script that is missing in the game
            if (component == null || component is PlayMakerFSM) continue;

            Search(component, SearchDepth, names);
        }

        foreach (var name in names) {
            var props = mapping.PlayerDataVarProperties[name];
            var value = Read(() => typeof(PlayerData).GetField(name, Members)?.GetValue(PlayerData.instance));
            lines.Add(
                RoomAdmin.DataLine(
                    name, value, props.Class == SaveDataMapping.SaveClass.World,
                    props.SyncType == SaveDataMapping.SyncType.Player
                )
            );
        }

        var shown = lines.Where(
            l => l.IndexOf(request.Selector, StringComparison.OrdinalIgnoreCase) >= 0
        ).ToList();
        foreach (var line in shown) Logger.Info($"Flag of {scene}: {line}");
        TestEventLog.Log("admin_flags", ("scene", scene), ("filter", request.Selector), ("lines", shown));

        var next = request.Selector.Length > 0 ? $"/flags {request.Selector}" : "/flags";
        foreach (var line in RoomAdmin.Page($"Flags of {scene}", shown, request.Page, next)) Reply(line);
    }

    private static string Read(Func<object?> value) {
        try {
            return value() switch {
                null => "unset",
                bool b => b ? "true" : "false",
                string s => s,
                ICollection c => $"{c.Count} entries",
                IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
                var other => other.ToString() ?? ""
            };
        } catch (Exception) {
            return "?";
        }
    }

    private static void Note(string? text, ISet<string> names) {
        if (!string.IsNullOrEmpty(text) && SaveDataMapping.Instance.PlayerDataVarProperties.ContainsKey(text)) {
            names.Add(text!);
        }
    }

    /// <summary>Every text in the fields of a component or an action that names a value of PlayerData.</summary>
    private static void Search(object? value, int depth, ISet<string> names) {
        switch (value) {
            case null:
                return;
            case string text:
                Note(text, names);
                return;
            case FsmString text:
                Note(text.Value, names);
                return;
            // Other parts of the room are looked at by themselves
            case Object when depth < SearchDepth:
                return;
        }

        if (depth <= 0) return;

        if (value is IEnumerable many) {
            foreach (var one in many) Search(one, depth - 1, names);
            return;
        }

        var type = value.GetType();
        if (type.IsPrimitive || type.IsEnum) return;

        for (; type != null && type != typeof(MonoBehaviour) && type != typeof(FsmStateAction) && type != typeof(object);
             type = type.BaseType) {
            foreach (var field in type.GetFields(Members | BindingFlags.DeclaredOnly)) {
                try {
                    Search(field.GetValue(value), depth - 1, names);
                } catch (Exception) {
                    // A field that cannot be read says nothing
                }
            }
        }
    }

    #endregion
}
