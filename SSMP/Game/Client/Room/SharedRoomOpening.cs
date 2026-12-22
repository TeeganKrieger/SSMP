using System;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Room;

/// <summary>
/// A room that changes when a player starts the boss, by a room FSM that also takes that player's hero and camera.
/// Everybody else gets only the part about the room. Who has the room open says so again and again, for players who
/// enter later.
/// </summary>
internal abstract class SharedRoomOpening {
    private const float Interval = 0.2f;
    private const float RepeatSeconds = 4f;

    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    private bool _told;
    private bool _announced;
    private float _nextTick;
    private float _nextSend;

    protected SharedRoomOpening(Func<bool> othersInScene, Action<string> send) {
        _othersInScene = othersInScene;
        _send = send;
    }

    /// <summary>The first part of the message about this room.</summary>
    public abstract string PulseType { get; }

    protected abstract string Scene { get; }

    /// <summary>The path and name of the room FSM.</summary>
    protected abstract (string Path, string Fsm) RoomFsm { get; }

    /// <summary>The states of the room FSM in which the room is still closed.</summary>
    protected abstract string[] BeforeOpen { get; }

    /// <summary>The room FSM, once found.</summary>
    protected PlayMakerFSM? Room { get; private set; }

    /// <summary>Another player opened the room.</summary>
    protected bool Opened { get; private set; }

    /// <summary>Change the room, in the moment the other player's does, or at once for one who comes later.</summary>
    protected abstract void Open(bool animate);

    /// <summary>
    /// What everybody else sees shortly before the room opens: the message about it in the moment it begins, else null.
    /// </summary>
    protected virtual string? Announce() => null;

    /// <summary>Another player's room is about to open.</summary>
    protected virtual void OnAnnounced(string message) {
    }

    /// <summary>Every frame.</summary>
    protected virtual void Frame() {
    }

    /// <summary>Every tick in the room.</summary>
    protected virtual void Tick() {
    }

    public virtual void Clear() {
        Room = null;
        Opened = false;
        _told = false;
        _announced = false;
        _nextSend = 0f;
    }

    public void Update() {
        Frame();
        if (Time.unscaledTime < _nextTick) return;

        _nextTick = Time.unscaledTime + Interval;
        if (SceneUtil.GetCurrentSceneName() != Scene || !Find()) return;

        Tick();

        if (!_announced && !Opened && _othersInScene() && Announce() is { } announcement) {
            _announced = true;
            _send($"{PulseType}|soon|{announcement}");
        }

        var own = !BeforeOpen.Contains(Room!.ActiveStateName) && Room.ActiveStateName.Length > 0;
        if (!own && !Opened || !_othersInScene() || Time.unscaledTime < _nextSend) return;

        _nextSend = Time.unscaledTime + RepeatSeconds;
        _send($"{PulseType}|{(own && !_told ? "start" : "open")}");
        _told = true;
    }

    /// <summary>"type|start" in the moment it happens, "type|open" from then on.</summary>
    public void OnPulse(string[] parts) {
        if (parts.Length < 2 || Opened || SceneUtil.GetCurrentSceneName() != Scene || !Find() ||
            Room!.ActiveStateName != "Idle") return;

        if (parts[1] == "soon") {
            if (parts.Length < 3) return;

            try {
                OnAnnounced(parts[2]);
            } catch (Exception e) {
                Logger.Warn($"Could not show what comes before the room of {Scene} opens: {e.Message}");
            }

            TestEventLog.Log("shared_room_announced", ("scene", Scene), ("message", parts[2]));
            return;
        }

        Opened = true;
        var animate = parts[1] == "start";
        try {
            Open(animate);
        } catch (Exception e) {
            Logger.Warn($"Could not open the room of {Scene}: {e.Message}");
        }

        TestEventLog.Log("shared_room_opened", ("scene", Scene), ("animated", animate));
    }

    private bool Find() {
        if (Room != null) return true;

        var found = GameObject.Find(RoomFsm.Path);
        Room = found == null
            ? null
            : found.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == RoomFsm.Fsm);
        return Room != null;
    }

    /// <summary>An object next to the room FSM.</summary>
    protected Transform? Part(string name) => Room!.transform.parent.Find(name);

    /// <summary>Do what the actions of the given type in a state of the room FSM do, without entering the state.</summary>
    protected void Run<T>(string stateName) where T : FsmStateAction {
        var state = Room!.FsmStates.FirstOrDefault(s => s.Name == stateName);
        foreach (var action in state?.Actions.OfType<T>().Where(a => a.Enabled) ?? []) {
            try {
                action.OnEnter();
            } catch (Exception e) {
                Logger.Debug($"Could not run {typeof(T).Name} of '{stateName}': {e.Message}");
            }
        }
    }
}
