// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using UnityEngine;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Where a boss has been seen in its fight, and the last place at which it stood with its collider on: what a new scene
/// host measures "out of the arena" by, and where it puts a boss that it cannot get going again.
/// </summary>
internal class BossGoodSpot {
    private const float SampleInterval = 0.5f;

    /// <summary>Samples before the seen area says anything about the arena.</summary>
    private const int Enough = 20;

    private const float SideMargin = 10f;
    private const float BelowMargin = 4f;

    /// <summary>Terrain layers that <c>CheckCollisionSide</c> checks (layers 8 and 25).</summary>
    private const int TerrainMask = 33554688;

    private float _next;
    private bool _stood;
    private int _samples;
    private float _minX;
    private float _maxX;
    private float _minY;

    /// <summary>
    /// The place to put it: where it last stood, for one that never stands (it flies) where it was last seen, and its
    /// start spot, which may be off the stage, only until then.
    /// </summary>
    public Vector3 Spot { get; private set; }

    public float Gravity { get; private set; }

    public BossGoodSpot(GameObject original) {
        Spot = original.transform.position;
        Gravity = original.TryGetComponent<Rigidbody2D>(out var body) ? body.gravityScale : 0f;
    }

    public void Observe(GameObject shown) {
        if (shown == null || !shown.activeInHierarchy || Time.unscaledTime < _next) return;

        _next = Time.unscaledTime + SampleInterval;
        var collider = shown.GetComponent<Collider2D>();
        // Off the stage the collider is off (Trobbio below it)
        if (collider == null || !collider.enabled) return;

        var position = shown.transform.position;
        _minX = _samples == 0 ? position.x : Mathf.Min(_minX, position.x);
        _maxX = _samples == 0 ? position.x : Mathf.Max(_maxX, position.x);
        _minY = _samples == 0 ? position.y : Mathf.Min(_minY, position.y);
        _samples++;

        var bounds = collider.bounds;
        if (Physics2D.Raycast(new Vector2(bounds.center.x, bounds.min.y + 0.05f), Vector2.down, 0.3f, TerrainMask)
                .collider != null) {
            _stood = true;
            Spot = position;
        } else if (!_stood) {
            Spot = position;
        }
    }

    /// <summary>Whether it was seen, with its collider on, anywhere between these two x.</summary>
    public bool SeenBetween(float left, float right) => _samples > 0 && _maxX >= left && _minX <= right;

    public bool IsOutside(Vector3 position) =>
        _samples >= Enough &&
        (position.x < _minX - SideMargin || position.x > _maxX + SideMargin || position.y < _minY - BelowMargin);
}
