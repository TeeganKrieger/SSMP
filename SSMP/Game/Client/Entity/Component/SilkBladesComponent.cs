// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// The hands and finger blades of Grand Mother Silk. They leave her hierarchy and aim at the hero with their own FSMs,
/// so each game had them somewhere else while the damage stayed local. Only the scene host's FSMs run: it sends where
/// everything is, and the other players' copies only show that.
internal class SilkBladesComponent : EntityComponent {
    /// <summary>The hands first: the order is the order in the packet.</summary>
    private static readonly string[] Paths = [
        "Hand L", "Hand R",
        "Hand L/Finger Blade L", "Hand L/Finger Blade M", "Hand L/Finger Blade R",
        "Hand R/Finger Blade L", "Hand R/Finger Blade M", "Hand R/Finger Blade R"
    ];

    /// <summary>The children of a blade that its FSM switches. The first one does the damage.</summary>
    private static readonly string[] Switched = [
        "Damager", "silk_boss_finger_antic", "Thunk Effect", "Antic Thread"
    ];

    private const float SendInterval = 0.05f;

    /// <summary>A move further than this in one step is a teleport.</summary>
    private const float SnapDistance = 15f;

    private const float TakeoverSeconds = 5f;

    /// <summary>What one part looks like.</summary>
    private struct Snapshot {
        public bool Active, Renderer, Collider;
        public byte Children, Clip, State;
        public Vector3 Position;
        public float Rotation;
        public Vector2 Scale;
        public Color32 Color;
    }

    private class Part {
        public GameObject Object = null!;
        public MeshRenderer? Renderer;
        public PolygonCollider2D? Collider;
        public tk2dSprite? Sprite;
        public tk2dSpriteAnimator? Animator;
        public Rigidbody2D? Body;
        public PlayMakerFSM? Fsm;
        public readonly GameObject?[] Children = new GameObject?[4];
    }

    private readonly Part?[] _host;
    private readonly Part?[] _client;

    private readonly Snapshot[] _latest = new Snapshot[Paths.Length];
    private readonly Vector3[] _from = new Vector3[Paths.Length];
    private readonly float[] _fromRotation = new float[Paths.Length];
    private bool _received;
    private bool _applied;
    private float _receivedAt;
    private ushort _receivedSequence;
    private ushort _receivedFrom;

    private byte[] _sent = [];
    private ushort _sequence;
    private float _nextSend;

    public SilkBladesComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject
    ) : base(netClient, entityId, gameObject) {
        // Before any of their FSMs ran: they are still below the boss
        _host = Paths.Select(path => Bind(gameObject.Host, path)).ToArray();
        _client = Paths.Select(path => Bind(gameObject.Client, path)).ToArray();

        // The copy's parts stand for themselves like the originals, hidden until the scene host has said where
        foreach (var part in _client) {
            if (part == null) continue;

            part.Object.transform.SetParent(null, true);
            part.Object.SetActive(false);
            Stop(part);
        }

        MonoBehaviourUtil.Instance.OnUpdateEvent += Drive;
        TestEventLog.Log(
            "silk_blades_bound", ("ssmpId", entityId), ("host", _host.Count(p => p != null)),
            ("client", _client.Count(p => p != null))
        );
    }

    private static Part? Bind(GameObject? boss, string path) {
        var transform = boss == null ? null : boss.transform.Find(path);
        if (transform == null) {
            Logger.Warn($"Silk: no part '{path}' under the boss");
            return null;
        }

        var gameObject = transform.gameObject;
        var part = new Part {
            Object = gameObject,
            Renderer = gameObject.GetComponent<MeshRenderer>(),
            Collider = gameObject.GetComponent<PolygonCollider2D>(),
            Sprite = gameObject.GetComponent<tk2dSprite>(),
            Animator = gameObject.GetComponent<tk2dSpriteAnimator>(),
            Body = gameObject.GetComponent<Rigidbody2D>(),
            // The tink FSM stays: it only answers the local hero's hits
            Fsm = gameObject.GetComponents<PlayMakerFSM>()
                            .FirstOrDefault(f => f.FsmName is "Control" or "Hand Control")
        };
        for (var i = 0; i < Switched.Length; i++) {
            part.Children[i] = transform.Find(Switched[i])?.gameObject;
        }

        return part;
    }

    /// <summary>The copy decides and moves nothing on its own.</summary>
    private static void Stop(Part part) {
        if (part.Fsm != null) {
            EntityInitializer.InitializeFsm(part.Fsm);
            part.Fsm.enabled = false;
        }

        if (part.Body != null) part.Body.bodyType = RigidbodyType2D.Kinematic;
    }

    public override void OnUpdate() {
        if (IsControlled || Time.unscaledTime < _nextSend) return;

        _nextSend = Time.unscaledTime + SendInterval;

        var data = new EntityNetworkData {
            Type = EntityComponentType.SilkBlades
        };
        var body = new SSMP.Networking.Packet.Packet();
        foreach (var part in _host) Write(body, part);

        var bytes = body.ToArray();
        if (bytes.SequenceEqual(_sent)) return;

        _sent = bytes;
        // All parts every time: the server keeps the last one for players who enter later
        data.Packet.Write(++_sequence);
        data.Packet.Write(bytes);
        SendData(data);
    }

    private static void Write(SSMP.Networking.Packet.Packet packet, Part? part) {
        var shown = part != null && part.Object != null;
        var transform = shown ? part!.Object.transform : null;

        var flags = 0;
        if (shown) {
            if (part!.Object.activeInHierarchy) flags |= 1;
            if (part.Renderer != null && part.Renderer.enabled) flags |= 2;
            if (part.Collider != null && part.Collider.enabled) flags |= 4;
            for (var i = 0; i < part.Children.Length; i++) {
                if (part.Children[i] != null && part.Children[i]!.activeSelf) flags |= 8 << i;
            }
        }

        var position = shown ? transform!.position : Vector3.zero;
        var scale = shown ? transform!.lossyScale : Vector3.one;
        var color = shown && part!.Sprite != null ? (Color32) part.Sprite.color : (Color32) Color.white;

        packet.Write((byte) flags);
        packet.Write((short) Mathf.RoundToInt(position.x * 100f));
        packet.Write((short) Mathf.RoundToInt(position.y * 100f));
        packet.Write(position.z);
        packet.Write((ushort) Mathf.RoundToInt(Mathf.Repeat(shown ? transform!.eulerAngles.z : 0f, 360f) * 100f));
        packet.Write((short) Mathf.RoundToInt(scale.x * 1000f));
        packet.Write((short) Mathf.RoundToInt(scale.y * 1000f));
        packet.Write(ClipIndex(part));
        packet.Write(color.r);
        packet.Write(color.g);
        packet.Write(color.b);
        packet.Write(color.a);
        packet.Write(StateIndex(part));
    }

    private static byte ClipIndex(Part? part) {
        var animator = part?.Animator;
        if (animator == null || animator.Library == null || animator.CurrentClip == null) return byte.MaxValue;

        var index = Array.IndexOf(animator.Library.clips, animator.CurrentClip);
        return index is >= 0 and < byte.MaxValue ? (byte) index : byte.MaxValue;
    }

    private static byte StateIndex(Part? part) {
        var fsm = part?.Fsm;
        if (fsm == null) return byte.MaxValue;

        var index = Array.FindIndex(fsm.FsmStates, s => s.Name == fsm.ActiveStateName);
        return index is >= 0 and < byte.MaxValue ? (byte) index : byte.MaxValue;
    }

    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        if (!IsControlled) return;

        var sequence = data.Packet.ReadUShort();
        // A resent old packet must not move the blades back. A new scene host counts from the start
        if (_received && data.SenderId == _receivedFrom && (short) (sequence - _receivedSequence) <= 0) return;

        var first = !_received || alreadyInSceneUpdate;
        _receivedSequence = sequence;
        _receivedFrom = data.SenderId;

        for (var i = 0; i < Paths.Length; i++) {
            var previous = _latest[i];
            var next = Read(data.Packet);
            _latest[i] = next;

            var part = _client[i];
            if (part == null || part.Object == null) continue;

            var transform = part.Object.transform;
            var snap = first || !previous.Active || Vector2.Distance(previous.Position, next.Position) > SnapDistance;
            _from[i] = snap ? next.Position : transform.position;
            _fromRotation[i] = snap ? next.Rotation : transform.eulerAngles.z;

            SwitchChildren(part, previous.Children, next.Children, first);
            if (!first && previous.State != next.State) EnteredState(i, part, next);
        }

        _received = true;
        _receivedAt = Time.unscaledTime;
        Drive();
    }

    private static Snapshot Read(SSMP.Networking.Packet.IPacket packet) {
        var flags = packet.ReadByte();
        return new Snapshot {
            Active = (flags & 1) != 0,
            Renderer = (flags & 2) != 0,
            Collider = (flags & 4) != 0,
            Children = (byte) (flags >> 3),
            Position = new Vector3(packet.ReadShort() / 100f, packet.ReadShort() / 100f, packet.ReadFloat()),
            Rotation = packet.ReadUShort() / 100f,
            Scale = new Vector2(packet.ReadShort() / 1000f, packet.ReadShort() / 1000f),
            Clip = packet.ReadByte(),
            Color = new Color32(packet.ReadByte(), packet.ReadByte(), packet.ReadByte(), packet.ReadByte()),
            State = packet.ReadByte()
        };
    }

    /// <summary>
    /// Effects are switched when the host's are (they may end themselves). The damage is set every frame instead.
    /// </summary>
    private static void SwitchChildren(Part part, byte previous, byte next, bool first) {
        for (var i = 1; i < part.Children.Length; i++) {
            var child = part.Children[i];
            var on = (next & 1 << i) != 0;
            if (child != null && (first || (previous & 1 << i) != (next & 1 << i))) child.SetActive(on);
        }
    }

    /// <summary>The sounds and shakes of the state that the scene host's part entered.</summary>
    private void EnteredState(int index, Part part, Snapshot snapshot) {
        var fsm = part.Fsm;
        if (fsm == null || snapshot.State >= fsm.FsmStates.Length) return;

        var state = fsm.FsmStates[snapshot.State];
        foreach (var action in state.Actions) {
            if (!action.Enabled) continue;

            try {
                if (action is PlayRandomAudioClipTable { Table.Value: RandomAudioClipTable table }) {
                    table.SpawnAndPlayOneShot(snapshot.Position);
                } else if (action is DoCameraShake shake) {
                    shake.OnEnter();
                }
            } catch (Exception e) {
                Logger.Debug($"Silk: could not play an effect of '{state.Name}': {e.Message}");
            }
        }

        if (part.Children[0] != null) {
            TestEventLog.Log(
                "silk_blade_state", ("ssmpId", EntityId), ("part", Paths[index]), ("state", state.Name),
                ("x", snapshot.Position.x), ("y", snapshot.Position.y), ("damage", (snapshot.Children & 1) != 0),
                ("renderer", snapshot.Renderer)
            );
        }
    }

    /// <summary>Scene client: show the parts as the scene host last had them, moving between two packets.</summary>
    private void Drive() {
        if (!IsControlled) return;

        // After a demotion the originals are left outside the switched off boss
        foreach (var part in _host) {
            if (part?.Object != null && part.Object.transform.parent == null && part.Object.activeSelf) {
                // Back as they were if this player takes over again, not from the start without their hand
                if (part.Fsm != null) part.Fsm.Fsm.RestartOnEnable = false;
                part.Object.SetActive(false);
            }
        }

        if (!_received) return;

        // Nothing more is sent once the boss is gone: the last blades would stay, with their damage
        if (GameObject.Client == null || !GameObject.Client.activeInHierarchy) {
            foreach (var part in _client) {
                if (part?.Object != null && part.Object.activeSelf) part.Object.SetActive(false);
            }

            return;
        }

        var step = Mathf.Clamp01((Time.unscaledTime - _receivedAt) / SendInterval);
        for (var i = 0; i < Paths.Length; i++) {
            var part = _client[i];
            if (part == null || part.Object == null) continue;

            var snapshot = _latest[i];
            if (part.Object.activeSelf != snapshot.Active) part.Object.SetActive(snapshot.Active);
            if (part.Fsm != null && part.Fsm.enabled) part.Fsm.enabled = false;

            var transform = part.Object.transform;
            var position = Vector3.Lerp(_from[i], snapshot.Position, step);
            position.z = snapshot.Position.z;
            transform.position = position;
            transform.rotation = Quaternion.Euler(0f, 0f, Mathf.LerpAngle(_fromRotation[i], snapshot.Rotation, step));
            transform.localScale = new Vector3(snapshot.Scale.x, snapshot.Scale.y, transform.localScale.z);

            if (part.Renderer != null) part.Renderer.enabled = snapshot.Renderer;
            if (part.Collider != null) part.Collider.enabled = snapshot.Collider;

            var damager = part.Children[0];
            var damage = (snapshot.Children & 1) != 0;
            if (damager != null && damager.activeSelf != damage) damager.SetActive(damage);

            if (part.Sprite != null && !((Color32) part.Sprite.color).Equals(snapshot.Color)) {
                part.Sprite.color = snapshot.Color;
            }

            PlayClip(part, snapshot.Clip);
        }

        if (!_applied) {
            _applied = true;
            TestEventLog.Log("silk_blades_driven", ("ssmpId", EntityId));
        }
    }

    private static void PlayClip(Part part, byte index) {
        var animator = part.Animator;
        if (animator == null || animator.Library == null || !part.Object.activeInHierarchy ||
            index >= animator.Library.clips.Length) return;

        var clip = animator.Library.clips[index];
        if (animator.CurrentClip != clip) animator.Play(clip);
    }

    /// <summary>This player runs the fight now.</summary>
    protected override void InitializeHost() {
        _sent = [];
        foreach (var part in _client) {
            if (part?.Object != null) part.Object.SetActive(false);
        }

        foreach (var part in _host) {
            if (part?.Object != null && part.Object.transform.parent == null) part.Object.SetActive(true);
        }

        // The originals never ran: blades that the others saw would stay hidden and still attack on the next event
        if (_received) MonoBehaviourUtil.Instance.StartCoroutine(TakeOver((Snapshot[]) _latest.Clone()));
        _received = false;
    }

    private IEnumerator TakeOver(Snapshot[] last) {
        var open = Enumerable.Range(0, Paths.Length)
                             .Where(i => last[i].Active && last[i].Renderer && _host[i]?.Children[0] != null)
                             .ToList();
        var until = Time.unscaledTime + TakeoverSeconds;
        while (open.Count > 0 && Time.unscaledTime < until && !IsControlled) {
            for (var n = open.Count - 1; n >= 0; n--) {
                var i = open[n];
                var part = _host[i]!;
                if (part.Object == null || part.Fsm == null) {
                    open.RemoveAt(n);
                    continue;
                }

                if (!part.Object.activeInHierarchy || part.Fsm.ActiveStateName != "Dormant") continue;

                var states = part.Fsm.FsmStates;
                var was = last[i].State < states.Length ? states[last[i].State].Name : "";
                var next = was.StartsWith("Stagger") ? "Stagger Finish" : "Begin";
                part.Object.transform.position = last[i].Position;
                part.Object.transform.rotation = Quaternion.Euler(0f, 0f, last[i].Rotation);
                if (part.Renderer != null) part.Renderer.enabled = true;
                part.Fsm.SetState(next);
                open.RemoveAt(n);
                TestEventLog.Log(
                    "silk_blades_takeover", ("ssmpId", EntityId), ("part", Paths[i]), ("was", was), ("state", next)
                );
            }

            yield return null;
        }
    }

    public override void InitializeClient(uint sceneHostEpoch) {
        _received = false;
    }

    public override void Destroy() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= Drive;
        foreach (var part in _client) {
            if (part?.Object != null) Object.Destroy(part.Object);
        }
    }
}
