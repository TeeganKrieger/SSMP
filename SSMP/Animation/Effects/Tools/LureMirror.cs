// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// The Linecaster of another player. Its lure, thread and reelbug only exist in the thrower's game, so that game
/// reports what they look like and the others draw a picture of them: sprites and a line without colliders or FSMs,
/// so nobody else can catch or pick up anything through it.
/// </summary>
internal class LureMirror : AnimationEffect {
    /// <summary>
    /// The sprites that are mirrored, as bits of the first byte of a report and in this order.
    /// </summary>
    private enum Piece {
        Lure,
        Reelbug,
        TautThread,
        Silk
    }

    private const int PieceCount = 4;

    /// <summary>
    /// Bit of the first byte for the loose thread, which is a curve instead of a sprite.
    /// </summary>
    private const int LooseThreadBit = 1 << PieceCount;

    /// <summary>
    /// Seconds between two reports while things move, and while they lie still.
    /// </summary>
    private const float MoveSeconds = 0.066f;

    private const float RepeatSeconds = 0.5f;

    private static float _nextReport;
    private static float _nextRepeat;
    private static byte[] _sent = [0];

    /// <summary>The prefabs of the lure and the reelbug, once looked up.</summary>
    private static readonly Dictionary<string, GameObject?> Prefabs = [];

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() => null;

    /// <summary>
    /// Report the lure of the own game while there is one.
    /// </summary>
    /// <param name="hero">The local hero.</param>
    /// <param name="send">Sends the effect info to the others.</param>
    public static void Tick(HeroController hero, Action<byte[]> send) {
        if (Time.unscaledTime < _nextReport) return;
        _nextReport = Time.unscaledTime + MoveSeconds;

        var info = Capture(hero);
        if (info.SequenceEqual(_sent) && (info[0] == 0 || Time.unscaledTime < _nextRepeat)) return;

        if (info[0] != _sent[0]) {
            TestEventLog.Log("tool_lure", ("pieces", (int) info[0]));
        }

        _sent = info;
        _nextRepeat = Time.unscaledTime + RepeatSeconds;
        send(info);
    }

    /// <summary>
    /// Forget what was sent, the players of a new room know nothing of it.
    /// </summary>
    public static void Reset() {
        _sent = [0];
        _nextReport = 0f;
    }

    private static GameObject? Variable(HeroController hero, string name) =>
        hero.toolsFSM ? hero.toolsFSM.FsmVariables.FindFsmGameObject(name)?.Value : null;

    private static tk2dSprite? Shown(GameObject? obj) {
        if (!obj || !obj!.activeInHierarchy) return null;

        var sprite = obj.GetComponentInChildren<tk2dSprite>();
        return sprite && sprite!.GetComponent<MeshRenderer>().enabled ? sprite : null;
    }

    /// <summary>
    /// The lure of the own hero, which stays in the variable after the pool took it back.
    /// </summary>
    private static GameObject? OwnLure(HeroController hero) {
        var lure = Variable(hero, "Linecaster Lure");
        return lure && lure!.activeInHierarchy && lure.name.StartsWith("Linecaster Lure") ? lure : null;
    }

    private static byte[] Capture(HeroController hero) {
        var lure = OwnLure(hero);
        var sprites = new tk2dSprite?[PieceCount];
        if (lure) {
            var renderer = lure!.GetComponent<MeshRenderer>();
            sprites[(int) Piece.Lure] = renderer && renderer.enabled ? lure.GetComponent<tk2dSprite>() : null;
            foreach (Transform child in lure.transform) {
                if (child.name.StartsWith("Reelbug")) {
                    sprites[(int) Piece.Reelbug] = Shown(child.gameObject);
                }
            }
        }

        sprites[(int) Piece.TautThread] = Shown(Variable(hero, "Linecaster Thread Taut"));
        sprites[(int) Piece.Silk] = Shown(Variable(hero, "Linecaster Silk"));

        var loose = Variable(hero, "Linecaster Thread Loose");
        var spline = loose && loose!.activeInHierarchy
            ? loose.GetComponent<TeamCherry.Splines.CubicBezierSpline>()
            : null;

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var flags = 0;
        writer.Write((byte) 0);

        for (var i = 0; i < PieceCount; i++) {
            var sprite = sprites[i];
            if (!sprite) continue;

            flags |= 1 << i;
            var transform = sprite!.transform;
            writer.Write(transform.position.x);
            writer.Write(transform.position.y);
            writer.Write(transform.eulerAngles.z);
            writer.Write(transform.lossyScale.x);
            writer.Write(transform.lossyScale.y);
            writer.Write((ushort) sprite.spriteId);
        }

        if (spline) {
            flags |= LooseThreadBit;
            foreach (var point in new[] { spline!.startPoint, spline.midPoint1, spline.midPoint2, spline.endPoint }) {
                writer.Write(point.position.x);
                writer.Write(point.position.y);
            }
        }

        writer.Flush();
        var info = stream.ToArray();
        info[0] = (byte) flags;
        return info;
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (effectInfo is not { Length: >= 1 }) return;

        var view = View.Of(playerObject);
        if (effectInfo[0] == 0) {
            if (view) view!.Remove();
            return;
        }

        if (!view) view = View.Create(playerObject);
        view!.Show(effectInfo);
    }

    /// <summary>
    /// The object from which the sprites of a piece are taken: a prefab or a child of the watcher's own hero.
    /// </summary>
    private static GameObject? Source(Piece piece) {
        var hero = HeroController.instance;
        if (!hero || !hero.toolsFSM) return null;

        switch (piece) {
            case Piece.TautThread:
                return Variable(hero, "Linecaster Thread Taut");
            case Piece.Silk:
                return Variable(hero, "Linecaster Silk");
            case Piece.Lure:
                return Spawned(hero.toolsFSM, "Linecaster Lure");
            default:
                var lure = Spawned(hero.toolsFSM, "Linecaster Lure");
                var fsm = lure ? lure!.GetComponent<PlayMakerFSM>() : null;
                return fsm ? Spawned(fsm!, "Reelbug") : null;
        }
    }

    /// <summary>
    /// Find the prefab with the given name start that an FSM spawns.
    /// </summary>
    private static GameObject? Spawned(PlayMakerFSM fsm, string name) {
        if (Prefabs.TryGetValue(name, out var cached) && cached) return cached;
        // A failed search is not repeated with every report
        if (Prefabs.ContainsKey(name) && ReferenceEquals(cached, null)) return null;

        try {
            return Prefabs[name] = fsm.FsmStates
                      .SelectMany(state => state.Actions)
                      .OfType<SpawnObjectFromGlobalPool>()
                      .Select(action => action.gameObject.Value)
                      .FirstOrDefault(prefab => prefab && prefab.name.StartsWith(name));
        } catch (Exception e) {
            Logging.Logger.Warn($"Could not read the '{name}' prefab of an FSM:\n{e}");
            return Prefabs[name] = null;
        }
    }

    /// <summary>
    /// The picture of one other player's lure. It goes away by itself when that player leaves the room or
    /// disconnects, and with the own room.
    /// </summary>
    private class View : MonoBehaviour {
        /// <summary>
        /// Without a report for this long the picture is removed.
        /// </summary>
        private const float TimeoutSeconds = 1.5f;

        /// <summary>Number of segments of the drawn thread.</summary>
        private const int Segments = 16;

        /// <summary>The width of the game's own thread.</summary>
        private const float ThreadWidth = 0.1f;

        private static readonly List<View> All = [];

        private readonly tk2dSprite?[] _sprites = new tk2dSprite?[PieceCount];
        private readonly Vector3[] _targets = new Vector3[PieceCount];
        private readonly Vector2[] _points = new Vector2[4];
        private readonly Vector2[] _pointTargets = new Vector2[4];

        private GameObject _player = null!;
        private LineRenderer? _line;
        private float _lastReport;
        private int _flags;

        public static View? Of(GameObject player) {
            All.RemoveAll(view => !view);
            return All.FirstOrDefault(view => view._player == player);
        }

        public static View Create(GameObject player) {
            var view = new GameObject("REMOTE LINECASTER").AddComponent<View>();
            view._player = player;
            All.Add(view);
            return view;
        }

        public void Show(byte[] info) {
            _lastReport = Time.unscaledTime;
            var shownBefore = _flags;
            _flags = info[0];

            using var reader = new BinaryReader(new MemoryStream(info, 1, info.Length - 1));
            for (var i = 0; i < PieceCount; i++) {
                if ((_flags & (1 << i)) == 0) {
                    if (_sprites[i]) _sprites[i]!.gameObject.SetActive(false);
                    continue;
                }

                var x = reader.ReadSingle();
                var y = reader.ReadSingle();
                var angle = reader.ReadSingle();
                var scale = new Vector3(reader.ReadSingle(), reader.ReadSingle(), 1f);
                var spriteId = reader.ReadUInt16();

                var source = Source((Piece) i);
                var own = source ? source!.GetComponentInChildren<tk2dSprite>(true) : null;
                if (!own) continue;

                var sprite = _sprites[i];
                if (!sprite) {
                    var obj = new GameObject("REMOTE LINECASTER " + (Piece) i) { layer = own!.gameObject.layer };
                    obj.transform.SetParent(transform);
                    sprite = tk2dBaseSprite.AddComponent<tk2dSprite>(obj, own.Collection, spriteId);
                    _sprites[i] = sprite;
                    shownBefore &= ~(1 << i);
                }

                sprite!.gameObject.SetActive(true);
                sprite.SetSprite(own!.Collection, spriteId);
                sprite.transform.localScale = scale;
                sprite.transform.eulerAngles = new Vector3(0f, 0f, angle);
                _targets[i] = new Vector3(x, y, own.transform.position.z);
                // Something that just appeared is not moved there from where it was last
                if ((shownBefore & (1 << i)) == 0) sprite.transform.position = _targets[i];
            }

            if ((_flags & LooseThreadBit) == 0) {
                if (_line) _line!.enabled = false;
                return;
            }

            for (var i = 0; i < _points.Length; i++) {
                _pointTargets[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                if ((shownBefore & LooseThreadBit) == 0) _points[i] = _pointTargets[i];
            }

            if (!_line) _line = CreateLine();
            _line!.enabled = true;
            DrawLine();
        }

        private LineRenderer CreateLine() {
            var line = gameObject.AddComponent<LineRenderer>();
            line.positionCount = Segments + 1;
            line.widthMultiplier = ThreadWidth;
            line.useWorldSpace = true;
            line.textureMode = LineTextureMode.Tile;

            var hero = HeroController.instance;
            var loose = hero ? Variable(hero, "Linecaster Thread Loose") : null;
            var renderer = loose ? loose!.GetComponent<MeshRenderer>() : null;
            if (renderer) line.sharedMaterial = renderer!.sharedMaterial;
            return line;
        }

        private void DrawLine() {
            var z = HeroController.instance ? HeroController.instance.transform.position.z : 0f;
            for (var i = 0; i <= Segments; i++) {
                var t = i / (float) Segments;
                var u = 1f - t;
                var point = u * u * u * _points[0] + 3f * u * u * t * _points[1] + 3f * u * t * t * _points[2] +
                            t * t * t * _points[3];
                _line!.SetPosition(i, new Vector3(point.x, point.y, z));
            }
        }

        public void Remove() {
            All.Remove(this);
            Object.Destroy(gameObject);
            TestEventLog.Log("remote_tool_lure", ("shown", false));
        }

        private void Start() => TestEventLog.Log("remote_tool_lure", ("shown", true));

        private void LateUpdate() {
            if (!_player || !_player.activeInHierarchy || Time.unscaledTime - _lastReport > TimeoutSeconds) {
                Remove();
                return;
            }

            var step = Mathf.Clamp01(Time.deltaTime / MoveSeconds);
            for (var i = 0; i < PieceCount; i++) {
                var sprite = _sprites[i];
                if (!sprite) continue;
                sprite!.transform.position = Vector3.Lerp(sprite.transform.position, _targets[i], step);
            }

            if (!_line || !_line!.enabled) return;

            for (var i = 0; i < _points.Length; i++) {
                _points[i] = Vector2.Lerp(_points[i], _pointTargets[i], step);
            }

            DrawLine();
        }
    }
}
