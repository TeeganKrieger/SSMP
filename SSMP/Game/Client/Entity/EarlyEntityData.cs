// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using SSMP.Game.Client.Entity.Component;
using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Entity data that arrived while the scene host was not known yet. It is acknowledged and counted as the newest, so it
/// is kept and applied after the scene snapshot. Bounded by the number of entities: a value that replaces another takes
/// its place, so that many moving entities never push out what an idle one sent once.
/// </summary>
internal class EarlyEntityData {
    /// <summary>The most events and differences kept for one entity.</summary>
    private const int MaxPerEntity = 256;

    /// <summary>The newest unreliable values of an entity and when each was sent.</summary>
    private class Latest {
        public readonly EntityUpdate Update = new();
        public long Position;
        public long Scale;
        public long Animation;
    }

    private readonly Dictionary<ushort, Latest> _latest = new();

    /// <summary>The reliable updates in the order they arrived, without what a later one replaces.</summary>
    private readonly LinkedList<ReliableEntityUpdate> _reliable = new();

    private readonly Dictionary<ushort, List<LinkedListNode<ReliableEntityUpdate>>> _reliableOf = new();

    public void Add(EntityUpdate update) {
        if (!_latest.TryGetValue(update.Id, out var latest)) {
            latest = new Latest { Update = { Id = update.Id } };
            _latest.Add(update.Id, latest);
        }

        var kept = latest.Update;
        if (update.UpdateTypes.Contains(EntityUpdateType.Position)) {
            kept.UpdateTypes.Add(EntityUpdateType.Position);
            kept.Position = update.Position;
            latest.Position = update.ReceivedOrder;
        }

        if (update.UpdateTypes.Contains(EntityUpdateType.Scale)) {
            kept.UpdateTypes.Add(EntityUpdateType.Scale);
            kept.Scale.Merge(update.Scale);
            latest.Scale = update.ReceivedOrder;
        }

        if (update.UpdateTypes.Contains(EntityUpdateType.Animation)) {
            kept.UpdateTypes.Add(EntityUpdateType.Animation);
            kept.AnimationId = update.AnimationId;
            kept.AnimationWrapMode = update.AnimationWrapMode;
            latest.Animation = update.ReceivedOrder;
        }
    }

    public void Add(ReliableEntityUpdate update) {
        if (!_reliableOf.TryGetValue(update.Id, out var nodes)) {
            _reliableOf.Add(update.Id, nodes = []);
        }

        for (var i = nodes.Count - 1; i >= 0; i--) {
            var older = nodes[i].Value;
            Supersede(older, update);
            if (older.UpdateTypes.Count == 0) {
                _reliable.Remove(nodes[i]);
                nodes.RemoveAt(i);
            }
        }

        if (nodes.Count >= MaxPerEntity) {
            _reliable.Remove(nodes[0]);
            nodes.RemoveAt(0);
        }

        nodes.Add(_reliable.AddLast(update));
    }

    /// <summary>Takes the state out of an older update that the newer one holds again.</summary>
    private static void Supersede(ReliableEntityUpdate older, ReliableEntityUpdate newer) {
        if (newer.UpdateTypes.Contains(EntityUpdateType.Active)) {
            older.UpdateTypes.Remove(EntityUpdateType.Active);
        }

        foreach (var data in newer.GenericData) {
            if (ComponentDataKinds.Of(data.Type) == ComponentDataKind.State) {
                older.GenericData.RemoveAll(previous => previous.Type == data.Type);
            }
        }

        if (older.GenericData.Count == 0) {
            older.UpdateTypes.Remove(EntityUpdateType.Data);
        }
    }

    /// <summary>
    /// Hands out what was sent after the snapshot; older data is in the snapshot, or belongs to the previous scene.
    /// </summary>
    public void Drain(long snapshotOrder, System.Action<EntityUpdate> apply,
        System.Action<ReliableEntityUpdate> applyReliable) {
        foreach (var update in _reliable) {
            if (update.ReceivedOrder >= snapshotOrder) {
                applyReliable(update);
            }
        }

        foreach (var latest in _latest.Values) {
            var types = latest.Update.UpdateTypes;
            if (latest.Position < snapshotOrder) {
                types.Remove(EntityUpdateType.Position);
            }

            if (latest.Scale < snapshotOrder) {
                types.Remove(EntityUpdateType.Scale);
            }

            if (latest.Animation < snapshotOrder) {
                types.Remove(EntityUpdateType.Animation);
            }

            if (types.Count > 0) {
                latest.Update.ReceivedOrder = snapshotOrder;
                apply(latest.Update);
            }
        }

        Clear();
    }

    public void Clear() {
        _latest.Clear();
        _reliable.Clear();
        _reliableOf.Clear();
    }
}
