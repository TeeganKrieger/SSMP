// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Fsm;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Diagnostics for a client copy that stays away from the position the scene host sent last (Lost Lace in
/// 'Tendril A Whip': 6 to 8 units too low). Tells apart "the position never arrived" (last received position equals the
/// copy position) from "something on the client moved the copy after it arrived" (last received position differs).
/// Logs the test event <c>entity_client_position_deviation</c>, once per episode and at most
/// <see cref="MaxEventsPerEntity"/> times per entity.
/// </summary>
internal class ClientPositionWatch {
    private const float CheckInterval = 0.2f, DeviationDistance = 1.5f, DeviationSeconds = 0.4f;
    private const int MaxEventsPerEntity = 5;

    private readonly ushort _id;
    private readonly string _type;
    private readonly GameObject _client;
    private readonly PredictiveInterpolation _interpolation;

    private Vector3? _lastReceived;
    private float _lastReceivedAt, _nextCheck, _deviationSince = -1f;
    private int _received, _logged;
    private bool _episodeLogged;

    public ClientPositionWatch(ushort id, string type, GameObject client, PredictiveInterpolation interpolation) {
        _id = id;
        _type = type;
        _client = client;
        _interpolation = interpolation;
    }

    /// <summary>
    /// A position update of the scene host was passed to the interpolation.
    /// </summary>
    public void NoteReceived(Vector3 position) {
        _lastReceived = position;
        _lastReceivedAt = Time.unscaledTime;
        _received++;
    }

    /// <summary>
    /// Called every frame while the entity is controlled (client).
    /// </summary>
    public void Tick() {
        var now = Time.unscaledTime;
        if (now < _nextCheck || _lastReceived == null || _client == null || !_client.activeInHierarchy) {
            return;
        }

        _nextCheck = now + CheckInterval;

        var position = _client.transform.localPosition;
        var target = _lastReceived.Value;
        var distance = Vector2.Distance(position, target);
        if (distance < DeviationDistance) {
            _deviationSince = -1f;
            _episodeLogged = false;
            return;
        }

        if (_deviationSince < 0f) {
            _deviationSince = now;
        }

        if (_episodeLogged || _logged >= MaxEventsPerEntity || now - _deviationSince < DeviationSeconds) {
            return;
        }

        _episodeLogged = true;
        _logged++;

        var body = _client.GetComponent<Rigidbody2D>();
        TestEventLog.Log(
            "entity_client_position_deviation",
            ("ssmpId", _id), ("type", _type), ("object", _client.name),
            ("x", System.Math.Round(position.x, 2)), ("y", System.Math.Round(position.y, 2)),
            ("lastReceivedX", System.Math.Round(target.x, 2)), ("lastReceivedY", System.Math.Round(target.y, 2)),
            ("distance", System.Math.Round(distance, 2)),
            ("lastReceivedAge", System.Math.Round(now - _lastReceivedAt, 2)),
            ("receivedTotal", _received),
            ("interpolation", _interpolation != null ? _interpolation.DebugState : null),
            ("bodyType", body != null ? body.bodyType.ToString() : null),
            ("parent", _client.transform.parent != null ? _client.transform.parent.name : null),
            ("enabledBehaviours", string.Join(",",
                _client.GetComponents<Behaviour>().Where(b => b != null && b.enabled).Select(b => b.GetType().Name)))
        );
    }
}
