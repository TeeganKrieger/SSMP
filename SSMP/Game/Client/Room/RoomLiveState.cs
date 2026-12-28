// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-27: a bought station is called for too when shown built, and waits for a machine at its prompt

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Shows a change of the shared world, made by another player, on the objects of the current room. The game only reads
/// a saved value when an object starts, so without this a wall the other player broke stays standing (and can no
/// longer be hit, since it counts as broken), a lever stays up and its door closed. Just after the room loaded the
/// change is applied silently, as the game loads it; later with the game's own animation and sound where it has one.
/// Only ever goes forward (broken, opened, activated), never back.
/// </summary>
internal class RoomLiveState {
    /// <summary>Changes this soon after entering the room happened before: no animation or sound.</summary>
    private const float QuietSeconds = 3f;

    /// <summary>A sliding platform closer than this to the hero is not moved, the hero may be riding it.</summary>
    private const float RideDistance = 8f;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// Where an FSM's own break or unlock begins, as the player who did it saw it (FSM name, state): breakable wall,
    /// blast wall and wind rock, collapsing floor, moss vines, jail door, pay machine of a bench or station. The first
    /// state the FSM has counts.
    /// </summary>
    private static readonly (string Fsm, string State)[] LiveStarts = [
        ("breakable_wall_v2", "PD Bool?"),
        ("Control", "Set PD 2"),
        ("Control", "Antic Type"),
        ("Control", "PD Bool"),
        ("Control", "Break"),
        ("Unlock Behaviour", "Retract Animation")
    ];

    private float _sceneLoadedAt;

    private readonly LockTalk _lockTalk = new();

    /// <summary>A world object was opened by another player, see <see cref="PayGuard"/>.</summary>
    public static Action<string>? Opened;

    /// <summary>Whether the local player has just paid for this herself, see <see cref="PayGuard"/>.</summary>
    public static Func<string, bool>? PaidHere;

    /// <summary>
    /// Things of a room that an FSM sets up from a world flag when it starts: the flag (null for an FSM that names
    /// it in its variable "Unlocked PD Bool"), the object, the FSM, and the event that opens it while the player is
    /// there (null to run the FSM again from its start).
    /// </summary>
    private static readonly (string? Flag, string Object, string Fsm, string? Event)[] FlagFsms = [
        ("OpenedCrowSummonsDoor", "court_door", "Door", null),
        ("libraryStatueWoken", "Library Statue NPC", "Interaction", null),
        ("summonedLakeOrbs", "Plinth Inspect", "Sequence", null),
        // Green Prince's cell: the key's receptacle is set above, the door waits for its event, as the key sends it
        ("UnlockedDustCage", "Prince Cell Door", "Cell Door", "UNLOCK"),
        // City Travel: the toll machine, and the tube behind it. Run again from its start, the tube would stay
        // without its prompt, which only "Wait For Unlock" switches off and "Unlock" on again, and it would make a
        // second travel map
        (null, "tube_toll_machine", "Unlock Behaviour", null),
        (null, "City Travel Tube", "Tube Travel", "UNLOCK")
    ];

    /// <summary>Locks that wait, like <see cref="_waiting"/>.</summary>
    private readonly List<(string Name, bool Overlay)> _waitingFlags = [];

    /// <summary>Stations whose machine stood at its prompt when they were bought.</summary>
    private readonly HashSet<string> _stationsAtPrompt = [];

    /// <summary>The devices of the room, collected when first needed.</summary>
    private Component[]? _devices;
    private int _deviceScenes;

    /// <summary>Items that wait until the local player has finished talking or paying.</summary>
    private readonly List<(PersistentBoolItem Item, bool Overlay)> _waiting = [];

    /// <summary>Sliding platforms that are moved once the hero is away from them.</summary>
    private readonly List<(HitSlidePlatform Platform, PersistentIntItem Item, int Value)> _waitingPlatforms = [];

    public void OnSceneChanged() {
        _waitingPlatforms.Clear();
        _waiting.Clear();
        _waitingFlags.Clear();
        _stationsAtPrompt.Clear();
        _sceneLoadedAt = Time.unscaledTime;
        _devices = null;
        _lockTalk.Clear();
    }

    /// <summary>
    /// The door of the Halfway House has no animation on its outer side, where it is only switched off. A picture of it
    /// slides up and fades in its place; the door itself is switched off at once as always.
    /// </summary>
    private static bool ShowDoorOpening(PersistentBoolItem item) {
        if (item.name != "Grey Door" || !item.gameObject.activeInHierarchy ||
            !item.TryGetComponent<SpriteRenderer>(out var door) || door.sprite == null) return false;

        var picture = new GameObject("SSMP Door Picture").AddComponent<SpriteRenderer>();
        picture.sprite = door.sprite;
        picture.sharedMaterial = door.sharedMaterial;
        picture.color = door.color;
        picture.flipX = door.flipX;
        picture.sortingLayerID = door.sortingLayerID;
        picture.sortingOrder = door.sortingOrder;
        picture.gameObject.layer = door.gameObject.layer;
        picture.transform.SetPositionAndRotation(door.transform.position, door.transform.rotation);
        picture.transform.localScale = door.transform.lossyScale;
        MonoBehaviourUtil.Instance.StartCoroutine(SlideUp(picture, door.bounds.size.y));
        PlayDoorSound(door.transform.position);
        return true;
    }

    /// <summary>The sound of the inner side of that door, quieter with distance.</summary>
    private const string DoorSound = "gg_rush_entrance_door_close";

    private static AudioClip? _doorSound;

    private static void PlayDoorSound(Vector3 at) {
        if (_doorSound == null) _doorSound = FindDoorSound();
        TestEventLog.Log("door_opening_sound", ("found", _doorSound != null));
        if (_doorSound == null) return;

        // Its own object: the sound is longer than the picture of the door
        var source = new GameObject("SSMP Door Sound");
        source.transform.position = at;
        Animation.RemoteSound.Play(source, _doorSound, volume: 0.6f);
        Object.Destroy(source, _doorSound.length + 0.5f);
    }

    /// <summary>
    /// The clip belongs to the inner room. Where it is not in memory it is taken from a bundle the game has loaded;
    /// nothing else is loaded for it.
    /// </summary>
    private static AudioClip? FindDoorSound() {
        foreach (var clip in Resources.FindObjectsOfTypeAll<AudioClip>()) {
            if (clip.name == DoorSound) return clip;
        }

        foreach (var bundle in AssetBundle.GetAllLoadedAssetBundles()) {
            if (bundle.isStreamedSceneAssetBundle) continue;

            var path = bundle.GetAllAssetNames().FirstOrDefault(
                p => string.Equals(
                    System.IO.Path.GetFileNameWithoutExtension(p), DoorSound, StringComparison.OrdinalIgnoreCase
                )
            );
            if (path != null) return bundle.LoadAsset<AudioClip>(path);
        }

        return null;
    }

    private static System.Collections.IEnumerator SlideUp(SpriteRenderer picture, float height) {
        const float seconds = 1.2f;
        var from = picture != null ? picture.transform.position : default;
        var color = picture != null ? picture.color : default;
        // A change of room takes the picture with it
        for (var time = 0f; time < seconds && picture != null; time += Time.deltaTime) {
            var part = time / seconds;
            picture.transform.position = from + new Vector3(0f, height * part * part, 0f);
            picture.color = new Color(color.r, color.g, color.b, color.a * (1f - part * part));
            yield return null;
        }

        if (picture != null) UnityEngine.Object.Destroy(picture.gameObject);
    }

    private bool IsQuiet(bool overlay) => overlay || Time.unscaledTime - _sceneLoadedAt < QuietSeconds;

    /// <summary>Show what had to wait.</summary>
    public void Update() {
        if (_waitingPlatforms.Count > 0) MoveWaitingPlatforms();

        // A box or question of a lock that somebody else opened meanwhile
        foreach (var (item, _) in _waiting) {
            if (item) _lockTalk.Close(item);
        }

        if (_waiting.Count == 0 && _waitingFlags.Count == 0 || IsHeroBusy()) return;

        var flags = _waitingFlags.ToArray();
        _waitingFlags.Clear();
        foreach (var (name, overlay) in flags) ApplyPlayerDataBool(name, overlay);

        var waiting = _waiting.ToArray();
        _waiting.Clear();
        foreach (var (item, overlay) in waiting) ApplyBool(item, overlay);
    }

    private static bool IsHeroBusy() {
        var hero = HeroController.instance;
        // A spectator's hero is nowhere near: the watched room is brought up to date at once
        return !hero || hero.controlReqlinquished && !Spectate.WorldSpectator.IsSpectating;
    }

    #region Persistent items

    /// <summary>
    /// A persistent bool of the room became true in another player's world. Call before the value is written to the
    /// item, since e.g. a breakable that already counts as broken cannot be broken anymore.
    /// </summary>
    public void ApplyBool(Object owner, bool overlay) {
        // An item that did not start yet reads the value from the scene data by itself
        if (owner is not PersistentBoolItem item || !item || !HasStarted(item)) return;
        if (item.GetComponent<BattleScene>()) return;

        var health = item.GetComponent<HealthManager>();
        if (health) {
            // Enemies follow their entity or arena synchronisation, these are things of the room with hit points
            if (IsBreakableWithHealth(item)) BreakWithHealth(item, health, overlay);
            return;
        }

        Opened?.Invoke(PayGuard.ItemKey(item.transform));

        // A lock or toll must not change under a player who is just paying: she would pay without seeing an effect
        if (IsHeroBusy() && (item.GetComponent<ItemReceptacle>() ||
                             FSMUtility.FindFSMWithPersistentBool(item.GetComponents<PlayMakerFSM>())) ||
            _lockTalk.Close(item)) {
            _waiting.Add((item, overlay));
            Log("item", item.name, "waiting");
            return;
        }

        var how = "loaded";
        try {
            if (!IsQuiet(overlay) && item.gameObject.activeInHierarchy && PlayActivation(item)) {
                how = "live";
            } else {
                if (!IsQuiet(overlay) && ShowDoorOpening(item)) how = "opening";
                Raise(item, true);
                // A breakable with silk only tells the item about the silk
                var silk = Find<Breakable>(b => ReferenceEquals(Get(b, "silkDropsPersistent"), item));
                if (silk && !silk!.IsBroken) silk.SetAlreadyBroken();
            }

            if (how != "live") how = ShowOnFsm(item, !IsQuiet(overlay)) ?? how;
        } catch (Exception e) {
            Logger.Warn($"Could not show the activation of '{item.name}':\n{e}");
            how = "failed";
        }

        Log("item", item.name, how);
    }

    /// <summary>
    /// A persistent int of the room (stop of a lift, position of a sliding platform, step of a sequence) changed in
    /// another player's world. Only for items without an FSM, an FSM keeps its own value.
    /// </summary>
    public void ApplyInt(PersistentIntItem item, int value, bool overlay) {
        if (!item || !HasStarted(item) || item.GetComponent<HealthManager>()) return;

        var how = "loaded";
        try {
            var lift = Find<LiftControl>(l => ReferenceEquals(Get(l, "persistentStopState"), item));
            var hero = HeroController.instance;
            if (lift && hero && hero.transform.IsChildOf(lift!.transform)) {
                // The local player rides it: it goes where she sends it
                how = "riding";
            } else if (lift && !IsQuiet(overlay) && lift!.gameObject.activeInHierarchy &&
                       Get(lift, "isUnlocked") is true) {
                // The ride itself, not a jump to the other stop
                RideTo(lift, value, false);
                how = "live";
            } else if (!IsQuiet(overlay) && item.gameObject.activeInHierarchy &&
                       item.TryGetComponent<StateChangeSequence>(out var sequence)) {
                // Steps of a shrine, as who sets it off sees them. Told as a saved value it would jump to its end
                // without them, since its flag of being done arrives first: the gate then stays shut
                sequence.SetState(value);
                how = "live";
            } else if (item.TryGetComponent<HitSlidePlatform>(out var platform) && IsHeroNear(platform, value)) {
                HoldBack(platform, item, value);
                how = "hero_near";
            } else {
                Raise(item, value);
            }
        } catch (Exception e) {
            Logger.Warn($"Could not show the new value of '{item.name}':\n{e}");
            how = "failed";
        }

        Log("item_int", item.name, how);
    }

    /// <summary>
    /// Not moved under or into the hero. The platform already counts as being there, so that leaving the room saves
    /// the new place and not the one it is still shown at.
    /// </summary>
    private void HoldBack(HitSlidePlatform platform, PersistentIntItem item, int value) {
        _waitingPlatforms.RemoveAll(w => w.Platform == platform);
        // Below zero means its first node, which the script resolves itself once the hero is away
        if (value >= 0 && Get(platform, "nodes") is ICollection nodes && value < nodes.Count) {
            Set(platform, "currentNodeIndex", value);
        }

        _waitingPlatforms.Add((platform, item, value));
    }

    private void MoveWaitingPlatforms() {
        for (var i = _waitingPlatforms.Count - 1; i >= 0; i--) {
            var (platform, item, value) = _waitingPlatforms[i];
            // Hit by the local player in the meantime: that move is the newer one
            if (!platform || !item || value >= 0 && Get(platform, "currentNodeIndex") is int index && index != value) {
                _waitingPlatforms.RemoveAt(i);
                continue;
            }

            if (Get(platform, "moveRoutine") != null || IsHeroNear(platform, value)) continue;

            _waitingPlatforms.RemoveAt(i);
            try {
                Raise(item, value);
                Log("item_int", item.name, "hero_left");
            } catch (Exception e) {
                Logger.Warn($"Could not move '{item.name}' to its new place:\n{e}");
            }
        }
    }

    /// <summary>Next to the platform, or where it would appear.</summary>
    private static bool IsHeroNear(HitSlidePlatform platform, int value) =>
        IsHeroNear(platform.transform.position) ||
        value >= 0 && Get(platform, "nodes") is IList nodes && value < nodes.Count &&
        nodes[value] is Component node && node && IsHeroNear(node.transform.position);

    /// <summary>
    /// Move a lift as another player did. A lift with a button keeps it locked after a ride until the rider steps off
    /// it, which a player who was not on it never does.
    /// </summary>
    public static void RideTo(LiftControl lift, int stop, bool isRiding) {
        lift.MoveToStop(stop, isRiding);
        if (!isRiding && Get(lift, "moveRoutine") != null) lift.StartCoroutine(ReleaseButton(lift));
    }

    private static IEnumerator ReleaseButton(LiftControl lift) {
        while (lift && Get(lift, "moveRoutine") != null) yield return null;

        var hero = HeroController.instance;
        if (lift && hero && !hero.transform.IsChildOf(lift.transform) &&
            Get(lift, "doorCloseButton") is SimpleButton button && button) {
            button.SetLocked(false);
        }
    }

    private static bool IsBreakableWithHealth(PersistentBoolItem item) =>
        item.GetComponent<BlackThreadCore>() || item.name.StartsWith("MossBone Cocoon", StringComparison.Ordinal);

    /// <summary>
    /// A moss cocoon or black thread core that another player broke: it dies as from a hit, with what it drops for
    /// this player too. Without the animation if it happened before this player came.
    /// </summary>
    private void BreakWithHealth(PersistentBoolItem item, HealthManager health, bool overlay) {
        if (health.GetIsDead()) return;

        var how = "loaded";
        try {
            if (!IsQuiet(overlay) && item.gameObject.activeInHierarchy) {
                health.Die(null, AttackTypes.Generic, true);
                how = "live";
            }

            if (!health.GetIsDead()) Raise(item, true);
        } catch (Exception e) {
            Logger.Warn($"Could not break '{item.name}':\n{e}");
            how = "failed";
        }

        Log("item", item.name, how);
    }

    /// <summary>
    /// Play the activation as the player who did it saw it. False if the object has no known animated form.
    /// </summary>
    private bool PlayActivation(PersistentBoolItem item) {
        var breakable = Find<Breakable>(b => ReferenceEquals(Get(b, "persistent"), item) ||
                                             ReferenceEquals(Get(b, "silkDropsPersistent"), item));
        if (breakable && !breakable!.IsBroken) {
            RemoveDrops(breakable);
            breakable.BreakSelf();
            return true;
        }

        var lever = Find<Lever>(l => ReferenceEquals(Get(l, "persistent"), item));
        if (lever) {
            PullLever(lever!);
            return true;
        }

        var plate = Find<PersistentPressurePlate>(p => ReferenceEquals(Get(p, "persistent"), item));
        if (plate) {
            PressPlate(plate!);
            return true;
        }

        if (item.TryGetComponent<Lever_tk2d>(out var oldLever)) {
            PullLever(oldLever);
            return true;
        }

        if (item.TryGetComponent<Gate>(out var gate)) {
            gate.Open();
            // Without an animation (a gate that only ever opens from another room, as below the church) that moves
            // nothing: it is gone at once, as when the room loads
            if (Get(gate, "deactivateIfOpened") is true && !(Get(gate, "animator") as Animator)) gate.Opened();
            return true;
        }

        var trapdoor = Find<Trapdoor>(t => ReferenceEquals(Get(t, "persistent"), item));
        if (trapdoor) {
            trapdoor!.OpenDoor(Get(trapdoor, "startOpenSign") is < 0f ? -1 : 1);
            return true;
        }

        var suspended = Find<SuspendedPlatformBase>(p => ReferenceEquals(Get(p, "persistent"), item));
        if (suspended) {
            suspended!.CutDown();
            return true;
        }

        var lift = Find<LiftControl>(l => ReferenceEquals(Get(l, "persistentUnlocked"), item));
        if (lift) {
            lift!.Unlock();
            return true;
        }

        return false;
    }

    /// <summary>What the lever does when hit, without the recoil and hit freeze of the player who hit it.</summary>
    private static void PullLever(Lever lever) {
        if (Get(lever, "activated") is true) return;

        PlayHit(lever);
    }

    /// <summary>A hit on the lever as the player who did it saw it.</summary>
    public static void PlayHit(Lever lever) {
        lever.OnHit?.Invoke();
        if (Get(lever, "doesNotActivate") is not true) {
            Set(lever, "activated", true);
            lever.HitBlocked = true;
        } else if (Get(lever, "setHitBlocked") is true) {
            lever.HitBlocked = true;
        }

        if (Get(lever, "animator") is Animator animator && animator) {
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.SetTrigger("Hit");
            if (Get(lever, "retractAfterHit") is true) animator.SetBool("Retracted", true);
        }

        if (Get(lever, "hitSound") is AudioEvent sound) sound.SpawnAndPlayOneShot(lever.transform.position);
        Execute(lever);
    }

    public static void PullLever(Lever_tk2d lever) {
        if (Get(lever, "activated") is true) return;

        Set(lever, "activated", true);
        if (Get(lever, "activeCollider") is Collider2D collider && collider) collider.enabled = false;
        lever.PlaySound();
        Execute(lever);
    }

    /// <summary>Run the lever's coroutine that opens its gates after a moment.</summary>
    private static void Execute(MonoBehaviour lever) {
        if (lever.GetType().GetMethod("Execute", Members)?.Invoke(lever, null) is System.Collections.IEnumerator run) {
            lever.StartCoroutine(run);
        }
    }

    /// <summary>The plate sinks and then opens its gates, without the wait for somebody standing on it.</summary>
    private static void PressPlate(PersistentPressurePlate plate) {
        if (Get(plate, "activated") is true) return;

        typeof(PressurePlateBase).GetMethod("StartDrop", Members)?.Invoke(plate, [true]);
    }

    /// <summary>The plate as the game loads it when it was pressed before.</summary>
    private static void PressPlateSilently(PersistentPressurePlate plate) {
        if (Get(plate, "activated") is true) return;

        Set(plate, "activated", true);
        typeof(PersistentPressurePlate).GetMethod("StartActivated", Members)?.Invoke(plate, null);
    }

    /// <summary>
    /// The drops belong to the player who broke it: a player who enters later finds only the broken object.
    /// </summary>
    private static void RemoveDrops(Breakable breakable) {
        for (var type = breakable.GetType(); type != null && type != typeof(MonoBehaviour); type = type.BaseType) {
            foreach (var field in type.GetFields(Members | BindingFlags.DeclaredOnly)) {
                if (field.Name.EndsWith("Drops", StringComparison.Ordinal) && field.FieldType.IsValueType) {
                    field.SetValue(breakable, Activator.CreateInstance(field.FieldType));
                } else if (field.Name == "itemDropGroups" && field.FieldType.IsArray) {
                    field.SetValue(breakable, Array.CreateInstance(field.FieldType.GetElementType()!, 0));
                }
            }
        }
    }

    /// <summary>
    /// An object that only an FSM drives reads 'Activated' in its first states. They are not run again: they look up
    /// parts of the object that they then move out of it (the cover behind a breakable wall, its camera lock), which a
    /// second run no longer finds. The FSM goes on from where it is: to the start of its own break or unlock while the
    /// player watches, else to the state it takes when it finds itself activated.
    /// </summary>
    /// <returns>What was done, null if there is no such FSM to bring up to date now.</returns>
    /// <remarks>Not while the local player talks or pays: <see cref="ApplyBool"/> holds such an item back until then.</remarks>
    private static string? ShowOnFsm(PersistentBoolItem item, bool watched) {
        var fsm = FSMUtility.FindFSMWithPersistentBool(item.GetComponents<PlayMakerFSM>());
        // An FSM that did not start yet reads the value by itself
        if (!fsm || !fsm.isActiveAndEnabled || string.IsNullOrEmpty(fsm.ActiveStateName)) return null;

        var activated = fsm.FsmVariables.FindFsmBool("Activated");
        if (activated == null) return null;

        var done = DoneState(fsm, out var checking);
        // Still setting up: it comes to its check by itself
        var settingUp = fsm.ActiveStateName == fsm.Fsm.StartState && checking != fsm.Fsm.StartState;

        if (watched && !settingUp && item.gameObject.activeInHierarchy) {
            foreach (var (name, state) in LiveStarts) {
                if (name != fsm.FsmName || fsm.FsmStates.All(s => s.Name != state)) continue;

                // Flung shards are currency: they belong to the player who broke it
                foreach (var variable in fsm.FsmVariables.IntVariables) {
                    if (variable.Name.StartsWith("Shards Fling", StringComparison.Ordinal)) variable.Value = 0;
                }

                fsm.SetState(state);
                return "fsm_live";
            }
        }

        activated.Value = true;
        if (settingUp) return "fsm_setting_up";

        if (done == null) {
            fsm.SetState(fsm.Fsm.StartState);
            return "fsm_restart";
        }

        fsm.SetState(done);
        return "fsm_done";
    }

    /// <summary>
    /// The state an FSM takes when it finds itself already activated: where its check of 'Activated' leads, else what
    /// it does on an event of that name.
    /// </summary>
    private static string? DoneState(PlayMakerFSM fsm, out string? checking) {
        foreach (var state in fsm.FsmStates) {
            foreach (var test in state.Actions.OfType<BoolTest>()) {
                if (test.boolVariable?.Name != "Activated" || test.isTrue == null) continue;

                var target = state.Transitions.FirstOrDefault(t => t.EventName == test.isTrue.Name)?.ToState;
                if (string.IsNullOrEmpty(target)) continue;

                checking = state.Name;
                return target;
            }
        }

        checking = null;
        return fsm.FsmStates.SelectMany(s => s.Transitions)
                  .Concat(fsm.FsmGlobalTransitions)
                  .FirstOrDefault(t => t.EventName is "ACTIVATED" or "ACTIVATE")?.ToState;
    }

    private static bool HasStarted<T>(PersistentItem<T> item) where T : IEquatable<T> =>
        typeof(PersistentItem<T>).GetField("started", Members)?.GetValue(item) is true;

    /// <summary>Tell the object's scripts the saved value, as the game does when it loads the room.</summary>
    private static void Raise<T>(PersistentItem<T> item, T value) where T : IEquatable<T> {
        if (typeof(PersistentItem<T>).GetField("OnSetSaveState", Members)?.GetValue(item) is
            PersistentItem<T>.SetValueEvent handler) {
            handler(value);
        }
    }

    #endregion

    #region PlayerData

    /// <summary>
    /// A world flag became true in another player's world: levers, plates, locks and temporary gates of the room that
    /// save to that flag only read it when they start.
    /// </summary>
    public void ApplyPlayerDataBool(string name, bool overlay) {
        Opened?.Invoke(PayGuard.FlagKey(name));
        // Scenes that are loaded on top of the room (boss parts) bring their own devices
        if (_devices == null || _deviceScenes != SceneManager.sceneCount) {
            _devices = CollectDevices();
            _deviceScenes = SceneManager.sceneCount;
        }
        var quiet = IsQuiet(overlay);

        ApplyFlagFsms(name, overlay);
        ApplyBellwayMachine(name, overlay, quiet);
        ApplyMemoryOrbs(name);
        if (quiet) OpenFlagGates(name);

        foreach (var device in _devices) {
            if (!device || !device.gameObject.activeInHierarchy) continue;

            var field = device switch {
                TempGate => "brokenPDBool",
                Lever_tk2d => "setPlayerDataBool",
                _ => "playerDataBool"
            };
            if (Get(device, field) as string != name) continue;

            try {
                switch (device) {
                    case Lever lever:
                        if (quiet) lever.SetActivated(true);
                        else PullLever(lever);
                        break;
                    case Lever_tk2d oldLever:
                        PullLever(oldLever);
                        break;
                    case PersistentPressurePlate plate:
                        if (quiet) PressPlateSilently(plate);
                        else PressPlate(plate);
                        break;
                    case ItemReceptacle receptacle:
                        if (Get(receptacle, "isActivated") is true) continue;
                        // Not under a player who is just using it
                        if (IsHeroBusy()) {
                            _waitingFlags.Add((name, overlay));
                            continue;
                        }

                        Set(receptacle, "isActivated", true);
                        typeof(ItemReceptacle).GetMethod("StartedActivated", Members)?.Invoke(receptacle, null);
                        break;
                    case TempGate gate:
                        gate.SetBroken();
                        break;
                }

                Log("flag", device.name, quiet ? "loaded" : "live");
            } catch (Exception e) {
                Logger.Warn($"Could not show the flag '{name}' on '{device.name}':\n{e}");
                Log("flag", device.name, "failed");
            }
        }
    }

    /// <summary>
    /// Open the things of <see cref="FlagFsms"/>: by their own event, or by running the FSM again from its start,
    /// so that with the flag set it chooses its open state as for a player who enters now. No scene of the player who
    /// opened it is played.
    /// </summary>
    private void ApplyFlagFsms(string name, bool overlay) {
        // The player's own payment is on its way through the same FSM
        if (PaidHere?.Invoke(PayGuard.FlagKey(name)) == true) return;

        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(
                     FindObjectsInactive.Exclude, FindObjectsSortMode.None
                 )) {
            // One that did not start yet reads the flag by itself
            if (!fsm.isActiveAndEnabled || string.IsNullOrEmpty(fsm.ActiveStateName)) continue;
            var row = FlagFsms.FirstOrDefault(
                r => r.Fsm == fsm.FsmName && fsm.name.StartsWith(r.Object, StringComparison.Ordinal) &&
                     name == (r.Flag ?? fsm.FsmVariables.FindFsmString("Unlocked PD Bool")?.Value)
            );
            if (row.Fsm == null) continue;

            // Not under a player who is talking or paying
            if (IsHeroBusy()) {
                _waitingFlags.Add((name, overlay));
                return;
            }

            try {
                if (row.Event != null) fsm.SendEvent(row.Event);
                else fsm.SetState(fsm.Fsm.StartState);
                Log("flag_fsm", fsm.name, row.Event ?? "fsm_restart");
            } catch (Exception e) {
                Logger.Warn($"Could not show the flag '{name}' on '{fsm.name}':\n{e}");
                Log("flag_fsm", fsm.name, "failed");
            }
        }
    }

    /// <summary>
    /// A station that another player bought. The machine plays as for them from where the payment is done, which also
    /// opens the floor and tells the beast that it may be called; a player who has just come in gets it as built.
    /// </summary>
    private void ApplyBellwayMachine(string name, bool overlay, bool quiet) {
        if (PaidHere?.Invoke(PayGuard.FlagKey(name)) == true) return;

        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(
                     FindObjectsInactive.Exclude, FindObjectsSortMode.None
                 )) {
            if (fsm.FsmName != "Unlock Behaviour" ||
                fsm.FsmVariables.FindFsmString("Pickup PlayerData Bool")?.Value != name) continue;

            var current = fsm.ActiveStateName;
            // At its question, which the payment guard closes: it is looked at again once the hero is free
            if (current is "Prompt" or "End Interaction") {
                _stationsAtPrompt.Add(name);
                _waitingFlags.Add((name, overlay));
                return;
            }

            // Built already: after the question the machine finds the value set and builds itself, without the rise
            var built = current == "Map Up";
            if (!built && current != "Inert") continue;

            if (IsHeroBusy()) {
                _waitingFlags.Add((name, overlay));
                return;
            }

            try {
                var show = _stationsAtPrompt.Remove(name) && !quiet;
                if (!built || show) {
                    var state = quiet ? "Map Up" : "Sequence Animation";
                    if (fsm.FsmStates.All(s => s.Name != state)) continue;

                    // Its prompt is switched off by the states of the payment, which are left out
                    if (fsm.TryGetComponent<InteractableBase>(out var prompt)) prompt.Deactivate(false);
                    fsm.SetState(state);
                    Log("flag_fsm", fsm.name, state);
                    built = state == "Map Up";
                }

                // "Map Up" leads nowhere: the beast waits for this and would not come until the room is entered again
                if (built && fsm.FsmStates.Any(s => s.Name == "Allow Bellbeast Call")) {
                    EventRegister.SendEvent("BELLWAY UNLOCKED");
                    Log("flag_fsm", fsm.name, "beast_told");
                }
            } catch (Exception e) {
                Logger.Warn($"Could not show the station '{name}' on '{fsm.name}':\n{e}");
                Log("flag_fsm", fsm.name, "failed");
            }
        }
    }

    /// <summary>
    /// Gates that are gone once their flag is set, which they only look at when they appear. Only for a player who has
    /// just come in: one who watches it happen gets the gate's own opening from the room.
    /// </summary>
    private static void OpenFlagGates(string name) {
        foreach (var gone in Object.FindObjectsByType<DeactivateIfPlayerdataTrue>(
                     FindObjectsInactive.Exclude, FindObjectsSortMode.None
                 )) {
            if (gone.boolName != name || !gone.GetComponent<Gate>()) continue;

            var target = gone.objectToDeactivate ? gone.objectToDeactivate : gone.gameObject;
            target.SetActive(false);
            Log("flag", gone.name, "loaded");
        }
    }

    /// <summary>
    /// Memory orbs that a flag brings up. Only those appear that this player has not collected herself.
    /// </summary>
    private static void ApplyMemoryOrbs(string name) {
        foreach (var group in Object.FindObjectsByType<MemoryOrbGroup>(
                     FindObjectsInactive.Exclude, FindObjectsSortMode.None
                 )) {
            if (Get(group, "readPdBool") as string != name) continue;

            group.Appear();
            Log("flag", group.name, "live");
        }
    }

    private static Component[] CollectDevices() {
        var devices = new List<Component>();
        Add<Lever>();
        Add<Lever_tk2d>();
        Add<PersistentPressurePlate>();
        Add<ItemReceptacle>();
        Add<TempGate>();
        return devices.ToArray();

        void Add<T>() where T : Component =>
            devices.AddRange(Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None));
    }

    #endregion

    /// <summary>The component of the room that matches, or null.</summary>
    private static T? Find<T>(Predicate<T> matches) where T : Component {
        foreach (var component in Object.FindObjectsByType<T>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            if (matches(component)) return component;
        }

        return null;
    }

    public static object? Get(object target, string field) => FindField(target.GetType(), field)?.GetValue(target);

    public static void Set(object target, string field, object value) =>
        FindField(target.GetType(), field)?.SetValue(target, value);

    /// <summary>Private fields of base classes are not returned for the derived class.</summary>
    private static FieldInfo? FindField(Type? type, string name) {
        for (; type != null; type = type.BaseType) {
            var field = type.GetField(name, Members | BindingFlags.DeclaredOnly);
            if (field != null) return field;
        }

        return null;
    }

    private static bool IsHeroNear(Vector3 position) {
        var hero = HeroController.instance;
        return hero && Vector2.Distance(hero.transform.position, position) < RideDistance;
    }

    private static void Log(string kind, string name, string how) => TestEventLog.Log(
        "room_state_applied",
        ("scene", SceneUtil.GetCurrentSceneName()), ("kind", kind), ("object", name), ("how", how)
    );
}
