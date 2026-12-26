// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Globalization;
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
    private const float AskSeconds = 0.4f;

    /// <summary>How long the own opening waits for an answer, and for one that is under way for another player.</summary>
    private const float AnswerSeconds = 2f;

    /// <summary>A slow connection gets longer: this many round trips on top, up to so many seconds.</summary>
    private const float AnswerRoundTrips = 4f;

    private const float MaxExtraSeconds = 6f;
    private const float UnderWaySeconds = 25f;

    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;
    private readonly Func<float> _roundTripSeconds;

    private bool _told;
    private bool _announced;
    private float _openedAt = -1f;

    /// <summary>The room FSM waits, switched off, for what the others say about the room.</summary>
    private bool _held;
    private bool _answered;
    private float _heldUntil;
    private float _nextAsk;
    private float _aloneSince = -1f;
    private float _nextTick;
    private float _nextSend;

    private float AnswerWait =>
        AnswerSeconds + Mathf.Min(AnswerRoundTrips * _roundTripSeconds(), MaxExtraSeconds);

    protected SharedRoomOpening(Func<bool> othersInScene, Action<string> send, Func<float> roundTripSeconds) {
        _roundTripSeconds = roundTripSeconds;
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

    /// <summary>
    /// The states of a room FSM that starts by itself soon after the player came in. Who enters while others are there
    /// waits in them until they said whether the room is open.
    /// </summary>
    protected virtual string[] EntryStates => [];

    /// <summary>Whether the room is still as this player found it.</summary>
    protected virtual bool IsUntouched => _held || Room!.ActiveStateName == "Idle" || EntryStates.Contains(Room.ActiveStateName);

    /// <summary>The room FSM, once found.</summary>
    protected PlayMakerFSM? Room { get; private set; }

    /// <summary>Whether somebody else is in the room.</summary>
    protected bool OthersInScene => _othersInScene();

    /// <summary>Another player opened the room.</summary>
    protected bool Opened { get; private set; }

    /// <summary>Change the room, which began to open this many seconds ago for the other player.</summary>
    protected abstract void Open(float seconds);

    /// <summary>Something later in the room of who opened it, sent with <see cref="SendPart"/>.</summary>
    protected virtual void OnPart(string part) {
    }

    /// <summary>Tell everybody else about something later in the own room.</summary>
    protected void SendPart(string part) {
        if (_othersInScene()) _send($"{PulseType}|part|{part}");
    }

    /// <summary>Whether the room FSM of this player opened the room.</summary>
    protected bool OwnOpen => Room != null && Room.ActiveStateName.Length > 0 &&
                              !BeforeOpen.Contains(Room.ActiveStateName);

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
        // The room FSM belongs to the room that is left
        _held = false;
        _answered = false;
        _nextAsk = 0f;
        _aloneSince = -1f;
        Room = null;
        Opened = false;
        _told = false;
        _announced = false;
        _openedAt = -1f;
        _nextSend = 0f;
    }

    public void Update() {
        Frame();
        if (_openedAt < 0f && OwnOpen) {
            _openedAt = Time.unscaledTime;
            _nextTick = 0f;
        }

        if (Time.unscaledTime < _nextTick) return;

        _nextTick = Time.unscaledTime + Interval;
        if (SceneUtil.GetCurrentSceneName() != Scene || !Find()) return;

        Hold();
        Tick();

        if (!_announced && !Opened && _othersInScene() && Announce() is { } announcement) {
            _announced = true;
            _send($"{PulseType}|soon|{announcement}");
        }

        var own = OwnOpen;
        if (!own && !Opened || !_othersInScene() || Time.unscaledTime < _nextSend) return;

        _nextSend = Time.unscaledTime + RepeatSeconds;
        // With how long ago, for who enters while it still opens
        var seconds = _openedAt < 0f ? 0f : Time.unscaledTime - _openedAt;
        _send($"{PulseType}|{(own && !_told ? "start" : "open")}|{seconds.ToString("0.###", CultureInfo.InvariantCulture)}");
        _told = true;
    }

    private void Hold() {
        if (_held) {
            if (Opened) return;

            if (_answered || Time.unscaledTime > _heldUntil || !_othersInScene()) {
                // Starts again from its first state
                _held = false;
                _answered = true;
                Room!.enabled = true;
                TestEventLog.Log("shared_room_released", ("scene", Scene));
                return;
            }
        } else {
            if (_answered || Opened) return;

            if (!_othersInScene()) {
                // Who was here first has nobody to ask, also not once others come in
                if (_aloneSince < 0f) _aloneSince = Time.unscaledTime;
                if (Time.unscaledTime - _aloneSince > AnswerWait) _answered = true;
                return;
            }

            if (!EntryStates.Contains(Room!.ActiveStateName)) return;

            _held = true;
            _heldUntil = Time.unscaledTime + AnswerWait;
            Room.enabled = false;
            TestEventLog.Log("shared_room_held", ("scene", Scene), ("wait", System.Math.Round(AnswerWait, 1)));
        }

        if (Time.unscaledTime < _nextAsk) return;

        _nextAsk = Time.unscaledTime + AskSeconds;
        _send($"{PulseType}|ask");
    }

    /// <summary>Another player came in and asks whether the room is open.</summary>
    private void Answer() {
        if (OwnOpen || Opened) {
            _nextSend = _nextTick = 0f;
        } else if (!_held) {
            // One who waits too knows nothing
            _send($"{PulseType}|{(IsUntouched ? "closed" : "underway")}");
        }
    }

    /// <summary>"type|start|seconds" in the moment it happens, "type|open|seconds" from then on.</summary>
    public void OnPulse(string[] parts) {
        if (parts.Length > 2 && parts[1] == "part") {
            if (!Opened || SceneUtil.GetCurrentSceneName() != Scene || !Find()) return;

            try {
                OnPart(parts[2]);
            } catch (Exception e) {
                Logger.Warn($"Could not show '{parts[2]}' in the room of {Scene}: {e.Message}");
            }

            TestEventLog.Log("shared_room_part", ("scene", Scene), ("part", parts[2]));
            return;
        }

        if (parts.Length < 2 || SceneUtil.GetCurrentSceneName() != Scene || !Find()) return;

        switch (parts[1]) {
            case "ask":
                Answer();
                return;
            case "closed":
                _answered = true;
                return;
            case "underway":
                if (_held) _heldUntil = Time.unscaledTime + UnderWaySeconds;
                return;
        }

        if (Opened || !IsUntouched) return;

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
        if (EntryStates.Contains(Room!.ActiveStateName)) {
            // It would start by itself
            _held = true;
            Room.enabled = false;
        }

        if (parts.Length < 3 ||
            !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)) seconds = 0f;
        _openedAt = Time.unscaledTime - seconds;
        try {
            Open(seconds);
        } catch (Exception e) {
            Logger.Warn($"Could not open the room of {Scene}: {e.Message}");
        }

        TestEventLog.Log("shared_room_opened", ("scene", Scene), ("seconds", System.Math.Round(seconds, 2)));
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
