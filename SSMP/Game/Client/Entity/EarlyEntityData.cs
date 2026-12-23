using System;
using System.Collections.Generic;
using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Entity data that arrived while the scene host was not known yet. It is acknowledged and counted as the newest, so it
/// is kept and applied after the scene snapshot.
/// </summary>
internal class EarlyEntityData {
    private const int Max = 4096;

    private readonly Queue<EntityUpdate> _updates = new();
    private readonly Queue<ReliableEntityUpdate> _reliableUpdates = new();

    public void Add(EntityUpdate update) => Add(_updates, update);

    public void Add(ReliableEntityUpdate update) => Add(_reliableUpdates, update);

    private static void Add<T>(Queue<T> queue, T update) {
        if (queue.Count >= Max) {
            queue.Dequeue();
        }

        queue.Enqueue(update);
    }

    /// <summary>
    /// Hands out what was sent after the snapshot; older data is in the snapshot, or belongs to the previous scene.
    /// </summary>
    public void Drain(long snapshotOrder, Action<EntityUpdate> apply, Action<ReliableEntityUpdate> applyReliable) {
        while (_reliableUpdates.Count > 0) {
            var update = _reliableUpdates.Dequeue();
            if (update.ReceivedOrder >= snapshotOrder) {
                applyReliable(update);
            }
        }

        while (_updates.Count > 0) {
            var update = _updates.Dequeue();
            if (update.ReceivedOrder >= snapshotOrder) {
                apply(update);
            }
        }
    }

    public void Clear() {
        _updates.Clear();
        _reliableUpdates.Clear();
    }
}
