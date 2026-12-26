// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Game.Client.Entity.Component;
using SSMP.Game.Client.Save;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Networking.Packet.Update;

/// <summary>
/// The order in which the other side sent what arrives over one connection. Packets arrive late, twice, or their data
/// arrives again in a resend, so for every value that replaces an older one the order of the newest one applied is
/// kept, and anything older is taken out of the packet before the handlers see it. Events, and values sent as a
/// difference (health, additive save data), are left alone.
/// </summary>
internal class ReceiveOrder {
    /// <summary>
    /// How many packets back a repeat is recognised: over two minutes at 60 packets a second, while a connection ends
    /// after 5 s of silence. Anything older counts as new: an event could then come twice, which is better than never,
    /// and values are still kept in order by <see cref="Newest"/>.
    /// </summary>
    private const int History = 8192;

    /// <summary>What arrived of the packet with one order.</summary>
    private struct Arrival {
        public long Order;

        /// <summary>The packet itself arrived.</summary>
        public bool Seen;

        /// <summary>Its data was handled, so that none of it is wanted from a resend.</summary>
        public bool Packet;

        /// <summary>The parts of its data that arrived in a resend, one bit each.</summary>
        public ulong Parts;
    }

    private enum Field : byte {
        PlayerPosition, PlayerScale, PlayerMap, PlayerAnimation, PlayerPresence, PlayerConnection, PlayerMapIcon,
        PlayerSetting, EntityPosition, EntityScale, EntityAnimation, EntityActive, EntityData, HostFsm, Save,
        SemiReset, AlreadyInScene, HostTransfer, SelfEnter, ServerSettings, Difficulty, PlayerStatus, Teleport,
        SettingsAccess, Whereabouts, PictureRequest, PicturePart
    }

    /// <summary>Whether a save value is sent as a difference to the last one.</summary>
    public static Func<ushort, bool> IsAdditiveSave = index =>
        SaveDataMapping.Instance.PlayerDataIndices.TryGetValue(index, out var name) &&
        SaveDataMapping.Instance.PlayerDataVarProperties.TryGetValue(name, out var properties) &&
        properties.Additive;

    private const int DropLogMillis = 5000;

    /// <summary>Values dropped as out of date since the last test event, and when that was.</summary>
    private int _dropped;

    private int _dropLogTick = Environment.TickCount - DropLogMillis;

    private void Drop(string field, long behind) {
        _dropped++;
        if (unchecked(Environment.TickCount - _dropLogTick) < DropLogMillis) {
            return;
        }

        TestEventLog.Log("net_stale_dropped", ("field", field), ("behind", behind), ("count", _dropped));
        _dropped = 0;
        _dropLogTick = Environment.TickCount;
    }

    private readonly Dictionary<ulong, long> _newest = new();
    private readonly Dictionary<(ArenaDataKind, string, string), long> _newestArena = new();
    private readonly Dictionary<string, long> _leftScenes = new();
    private readonly Dictionary<string, long> _newestSettingChange = new();
    private readonly Arrival[] _arrivals = new Arrival[History];

    /// <summary>The newest semi-persistent value of each index, in case a bench reset from before it comes late.</summary>
    private readonly Dictionary<ushort, (long Order, SaveUpdate Value)> _semiValues = new();

    private string? _enteredScene;
    private HostTransfer? _hostTransfer;

    private long _highest;
    private ushort _highestSequence;

    /// <summary>A packet has arrived: the first one sets where the other end counts from.</summary>
    private bool _started;

    public ReceiveOrder() => Reset();

    public void Reset() {
        _newest.Clear();
        _newestArena.Clear();
        _leftScenes.Clear();
        _newestSettingChange.Clear();
        Array.Clear(_arrivals, 0, _arrivals.Length);
        _semiValues.Clear();
        _enteredScene = null;
        _hostTransfer = null;
        _highest = 1L << 32;
        _highestSequence = 0;
        _started = false;
    }

    /// <summary>The sequence number of an arrived packet as a number that does not wrap around.</summary>
    public long Order(ushort sequence) {
        if (!_started) {
            _started = true;
            _highestSequence = sequence;
        }

        var order = _highest + (short) (sequence - _highestSequence);
        if (order > _highest) {
            _highest = order;
            _highestSequence = sequence;
        }

        return order;
    }

    /// <summary>Notes an arrived packet; false if it had arrived before.</summary>
    public bool AddPacket(long order) {
        ref var arrival = ref _arrivals[order % History];
        if (arrival.Order > order) {
            return true;
        }

        if (arrival.Order < order) {
            arrival = new Arrival { Order = order };
        } else if (arrival.Seen) {
            return false;
        }

        arrival.Seen = true;
        // With a resend here already the reliable data comes from the resends, the rest of which are still to come
        arrival.Packet = arrival.Parts == 0;
        return true;
    }

    /// <summary>Whether data of the packet with the given order arrived in a resend before the packet itself.</summary>
    public bool WasResent(long order) {
        var arrival = _arrivals[order % History];
        if (arrival.Order != order || arrival.Parts == 0) {
            return false;
        }

        TestEventLog.Log("net_late_original");
        return true;
    }

    /// <summary>
    /// Notes resent data from the packet with the given order; false if that packet or this data arrived before.
    /// </summary>
    public bool AddResend(long order, byte part) {
        ref var arrival = ref _arrivals[order % History];
        if (arrival.Order > order) {
            return true;
        }

        if (arrival.Order < order) {
            arrival = new Arrival { Order = order };
        }

        var bit = part < 64 ? 1UL << part : 0;
        if (arrival.Packet || (arrival.Parts & bit) != 0) {
            return false;
        }

        arrival.Parts |= bit;
        return true;
    }

    private static ulong Key(Field field, ushort id = 0, ushort sub = 0, ushort sub2 = 0) =>
        ((ulong) field << 48) | ((ulong) id << 32) | ((ulong) sub << 16) | sub2;

    /// <summary>Whether nothing newer was applied for this value; notes the order if so.</summary>
    private bool Newest(Field field, long order, ushort id = 0, ushort sub = 0, ushort sub2 = 0) {
        var key = Key(field, id, sub, sub2);
        if (_newest.TryGetValue(key, out var newest) && newest > order) {
            Drop(field.ToString(), newest - order);
            return false;
        }

        _newest[key] = order;
        return true;
    }

    /// <summary>
    /// Removes everything older than what was applied already from one piece of packet data. Returns false if nothing
    /// of it may be used.
    /// </summary>
    public bool Filter(IPacketData data, long order) {
        if (data is RawPacketDataCollection collection) {
            var instances = collection.DataInstances;
            for (var i = instances.Count - 1; i >= 0; i--) {
                if (!Filter(instances[i], order)) {
                    instances.RemoveAt(i);
                }
            }

            return true;
        }

        switch (data) {
            case PlayerUpdate update:
                FilterPlayer(update, order);
                return true;
            case EntityUpdate update:
                FilterEntity(update, order);
                return true;
            case ReliableEntityUpdate update:
                FilterReliableEntity(update, order);
                return true;
            case SaveUpdate save:
                if (IsAdditiveSave(save.SaveDataIndex)) {
                    return true;
                }

                // A value from before a bench must not come back after it
                if (save.IsSemiPersistent && _newest.TryGetValue(Key(Field.SemiReset), out var reset) &&
                    reset > order) {
                    Drop("SemiReset", reset - order);
                    return false;
                }

                if (!Newest(Field.Save, order, save.SaveDataIndex)) {
                    return false;
                }

                if (save.IsSemiPersistent) {
                    _semiValues[save.SaveDataIndex] = (order, save);
                }

                return true;
            case SemiResetData semiReset:
                // One from before a reset that was applied already would put back what that one removed
                if (!Newest(Field.SemiReset, order)) {
                    return false;
                }

                // The reset removes all semi-persistent values, also newer ones that overtook it: the handler puts
                // those back
                semiReset.Newer.Clear();
                foreach (var (value, save) in _semiValues.Values) {
                    if (value >= order) {
                        semiReset.Newer.Add(save);
                    }
                }

                return true;
            case ClientPlayerEnterScene enter:
                return FilterEnter(enter, order);
            case ClientPlayerLeaveScene leave:
                return Newest(Field.PlayerPresence, order, leave.Id);
            case ClientPlayerDisconnect disconnect:
                Newest(Field.PlayerPresence, order, disconnect.Id);
                return Newest(Field.PlayerConnection, order, disconnect.Id);
            case PlayerConnect connect:
                return Newest(Field.PlayerConnection, order, connect.Id);
            case PlayerMapUpdate map:
                // A position that came meanwhile is newer than the one in here
                if (map.HasPosition && !Newest(Field.PlayerMap, order, map.Id)) {
                    map.HasPosition = false;
                }

                return Newest(Field.PlayerMapIcon, order, map.Id);
            case ClientPlayerAlreadyInScene already:
                return FilterAlreadyInScene(already, order);
            case HostTransfer transfer:
                if (!Newest(Field.HostTransfer, order)) {
                    return false;
                }

                _hostTransfer = transfer;
                return true;
            case ServerPlayerEnterScene enter:
                // Not if the player left that scene later
                if (_leftScenes.TryGetValue(enter.NewSceneName, out var left) && left > order) {
                    return false;
                }

                if (!Newest(Field.SelfEnter, order)) {
                    return false;
                }

                _enteredScene = enter.NewSceneName;
                return true;
            case ServerPlayerLeaveScene leave:
                // Leaving an old scene is still news to the players in it, unless the player is back in it
                if (leave.SceneName == _enteredScene && _newest[Key(Field.SelfEnter)] > order) {
                    return false;
                }

                if (!_leftScenes.TryGetValue(leave.SceneName, out var last) || order > last) {
                    _leftScenes[leave.SceneName] = order;
                }

                return true;
            case ServerSettingsUpdate:
                return Newest(Field.ServerSettings, order);
            case SettingsAccessData:
                return Newest(Field.SettingsAccess, order);
            case SettingChangeData change:
                // Per setting: a resent older value must not undo a newer one
                if (_newestSettingChange.TryGetValue(change.Id, out var newestChange) && newestChange > order) {
                    Drop("SettingChange", newestChange - order);
                    return false;
                }

                _newestSettingChange[change.Id] = order;
                return true;
            case DifficultyProfileUpdate:
                return Newest(Field.Difficulty, order);
            case PictureRequest:
                return Newest(Field.PictureRequest, order);
            case PicturePart:
                return Newest(Field.PicturePart, order);
            case WhereaboutsUpdate:
                return Newest(Field.Whereabouts, order);
            case PlayerStatusUpdate:
                return Newest(Field.PlayerStatus, order);
            case TeleportData:
                return Newest(Field.Teleport, order);
            case ServerPlayerSettingUpdate setting:
                FilterSettings(setting.UpdateTypes, order, 0, 0);
                return setting.UpdateTypes.Count > 0;
            case ClientPlayerSettingUpdate setting:
                FilterSettings(setting.UpdateTypes, order, setting.Id, (ushort) (setting.Self ? 1 : 0));
                return setting.UpdateTypes.Count > 0;
            case ArenaData arena:
                if (arena.Kind is not (ArenaDataKind.Battle or ArenaDataKind.Gate or ArenaDataKind.Membership)) {
                    return true;
                }

                var arenaKey = (arena.Kind, arena.Scene, arena.Key);
                if (_newestArena.TryGetValue(arenaKey, out var newestArena) && newestArena > order) {
                    Drop("Arena", newestArena - order);
                    return false;
                }

                _newestArena[arenaKey] = order;
                return true;
            default:
                return true;
        }
    }

    private void FilterPlayer(PlayerUpdate update, long order) {
        var types = update.UpdateTypes;
        if (types.Contains(PlayerUpdateType.Position) && !Newest(Field.PlayerPosition, order, update.Id)) {
            types.Remove(PlayerUpdateType.Position);
        }

        if (types.Contains(PlayerUpdateType.Scale) && !Newest(Field.PlayerScale, order, update.Id)) {
            types.Remove(PlayerUpdateType.Scale);
        }

        if (types.Contains(PlayerUpdateType.MapPosition) && !Newest(Field.PlayerMap, order, update.Id)) {
            types.Remove(PlayerUpdateType.MapPosition);
        }

        if (types.Contains(PlayerUpdateType.Animation) && !Newest(Field.PlayerAnimation, order, update.Id)) {
            types.Remove(PlayerUpdateType.Animation);
            update.AnimationInfos.Clear();
        }
    }

    private void FilterEntity(EntityUpdate update, long order) {
        update.ReceivedOrder = order;

        var types = update.UpdateTypes;
        if (types.Contains(EntityUpdateType.Position) && !Newest(Field.EntityPosition, order, update.Id)) {
            types.Remove(EntityUpdateType.Position);
        }

        if (types.Contains(EntityUpdateType.Scale) && !Newest(Field.EntityScale, order, update.Id)) {
            types.Remove(EntityUpdateType.Scale);
        }

        if (types.Contains(EntityUpdateType.Animation) && !Newest(Field.EntityAnimation, order, update.Id)) {
            types.Remove(EntityUpdateType.Animation);
        }
    }

    private void FilterReliableEntity(ReliableEntityUpdate update, long order) {
        update.ReceivedOrder = order;

        var types = update.UpdateTypes;
        if (types.Contains(EntityUpdateType.Active) && !Newest(Field.EntityActive, order, update.Id)) {
            types.Remove(EntityUpdateType.Active);
        }

        var data = update.GenericData;
        for (var i = data.Count - 1; i >= 0; i--) {
            if (ComponentDataKinds.Of(data[i].Type) == ComponentDataKind.State && !Newest(Field.EntityData, order, update.Id, (ushort) data[i].Type)) {
                data.RemoveAt(i);
            }
        }

        if (!types.Contains(EntityUpdateType.HostFsm)) {
            return;
        }

        foreach (var pair in update.HostFsmData) {
            var fsm = pair.Value;
            var index = pair.Key;
            if (fsm.Types.Contains(EntityHostFsmData.Type.State) &&
                !Newest(Field.HostFsm, order, update.Id, index)) {
                fsm.Types.Remove(EntityHostFsmData.Type.State);
            }

            FilterVariables(fsm.Floats, EntityHostFsmData.Type.Floats, order, update.Id, index);
            FilterVariables(fsm.Ints, EntityHostFsmData.Type.Ints, order, update.Id, index);
            FilterVariables(fsm.Bools, EntityHostFsmData.Type.Bools, order, update.Id, index);
            FilterVariables(fsm.Strings, EntityHostFsmData.Type.Strings, order, update.Id, index);
            FilterVariables(fsm.Vec2s, EntityHostFsmData.Type.Vector2s, order, update.Id, index);
            FilterVariables(fsm.Vec3s, EntityHostFsmData.Type.Vector3s, order, update.Id, index);
        }
    }

    private void FilterVariables<T>(
        Dictionary<byte, T> variables,
        EntityHostFsmData.Type type,
        long order,
        ushort id,
        byte fsm
    ) {
        if (variables.Count == 0) {
            return;
        }

        List<byte>? old = null;
        foreach (var pair in variables) {
            var variable = (ushort) ((((int) type + 1) << 8) | pair.Key);
            if (!Newest(Field.HostFsm, order, id, fsm, variable)) {
                (old ??= []).Add(pair.Key);
            }
        }

        if (old == null) {
            return;
        }

        foreach (var key in old) {
            variables.Remove(key);
        }
    }

    private void FilterSettings(ISet<PlayerSettingUpdateType> types, long order, ushort id, ushort self) {
        foreach (var type in SettingTypes) {
            if (types.Contains(type) && !Newest(Field.PlayerSetting, order, id, self, (ushort) type)) {
                types.Remove(type);
            }
        }
    }

    private static readonly PlayerSettingUpdateType[] SettingTypes =
        (PlayerSettingUpdateType[]) Enum.GetValues(typeof(PlayerSettingUpdateType));

    private bool FilterEnter(ClientPlayerEnterScene enter, long order) {
        if (!Newest(Field.PlayerPresence, order, enter.Id)) {
            return false;
        }

        // Positions from before the player entered belong to an earlier visit
        Newest(Field.PlayerPosition, order, enter.Id);
        Newest(Field.PlayerScale, order, enter.Id);
        Newest(Field.PlayerAnimation, order, enter.Id);
        return true;
    }

    private bool FilterAlreadyInScene(ClientPlayerAlreadyInScene already, long order) {
        if (!Newest(Field.AlreadyInScene, order)) {
            return false;
        }

        already.ReceivedOrder = order;

        // A host transfer that was sent after this but arrived before it still counts
        if (!Newest(Field.HostTransfer, order) && _hostTransfer != null) {
            already.SceneHost = !_hostTransfer.Demote;
            already.SceneHostEpoch = _hostTransfer.SceneHostEpoch;
        }

        already.PlayerEnterSceneList.RemoveAll(enter => !FilterEnter(enter, order));
        foreach (var update in already.EntityUpdateList) {
            FilterEntity(update, order);
        }

        foreach (var update in already.ReliableEntityUpdateList) {
            FilterReliableEntity(update, order);
        }

        return true;
    }
}
