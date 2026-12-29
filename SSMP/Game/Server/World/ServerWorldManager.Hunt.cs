// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Save;
using SSMP.Game.Server.Arena;
using SSMP.Game.Server.Hunt;
using SSMP.Game.Server.Run;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Game.Server.World;

/// <summary>The part of a Manhunt world: its lobby and match are a <see cref="ServerHuntManager"/>.</summary>
internal partial class ServerWorldManager : IHuntWorld, IHuntAdmin {
    /// <summary>How many numbers of the actions of a player are remembered.</summary>
    private const int RememberedNumbers = 256;

    private volatile ServerHuntManager? _hunt;

    /// <summary>The rules of the runners of the running match.</summary>
    private WorldRules? _runnerRules;

    private Action<ushort, HuntMessage>? _sendHunt;

    /// <summary>Send the state of a match to the players.</summary>
    public Action<ushort, HuntMessage> SendHunt {
        set => _sendHunt = value;
    }

    /// <summary>Who is inside which boss area, as the games report it.</summary>
    public ServerHuntArenas? Arenas { get; set; }

    /// <summary>What is shut for hunters may have changed. From any thread.</summary>
    public void OnHuntArenas() {
        if (InMatch) Post(() => _hunt?.UpdateArenas());
    }

    /// <summary>A player came into the boss area of a room, or left it. From any thread.</summary>
    public void OnHuntPresence(ushort id, string scene, bool inside) {
        if (InMatch) Post(() => _hunt?.OnPresence(id, scene, inside));
    }

    List<string> IHuntWorld.ClosedFor(ushort id, WorldRules rules, List<string> early, List<string> full) =>
        Arenas?.ClosedFor(id, rules, ((IHuntWorld) this).IsSet, early, full) ?? [];

    /// <summary>The map zone of a player's room and of the map that has it.</summary>
    public Func<ushort, (string Zone, string MapZone)>? Zones { get; set; }

    /// <summary>The world was emptied for a new match: what the server holds of the old one has to go.</summary>
    public event Action? NewGameStarted;

    /// <summary>Who is on which side changed.</summary>
    public event Action? HuntSidesChanged;

    /// <summary>A server setting was changed in the lobby.</summary>
    public event Action? SettingsChanged;

    /// <summary>The team in the running match, None outside of one. From any thread, without waiting.</summary>
    public HuntTeam HuntTeamOf(ushort id) => _hunt?.TeamOf(id) ?? HuntTeam.None;

    /// <summary>Whether a match is being played (or paused).</summary>
    public bool InMatch => _hunt is { } hunt && hunt.Phase != HuntPhase.Lobby;

    /// <summary>The rules of the running match, null outside of one.</summary>
    public WorldRules? MatchRules => InMatch ? _save?.Rules : null;

    /// <summary>The number of the running or latest match of the open world.</summary>
    public int HuntMatch => _save?.Hunt?.Match ?? 0;

    /// <summary>Whether what this player does in the room they are in counts for nobody (a closed boss room).</summary>
    public bool IsRefused(ushort id) => _hunt?.IsRefused(id) == true;

    public void OnHuntAction(ushort id, HuntAction action) => InHunt(hunt => {
        if (_peers.TryGetValue(id, out var peer) && !peer.HuntNumbers.IsNew(action.Number)) return;

        hunt.OnAction(id, action);
    });

    /// <summary>A boss was beaten with these players there.</summary>
    public void OnHuntBoss(string flag, IReadOnlyCollection<ushort> players) {
        if (InMatch) Post(() => _hunt?.OnBossBeaten(flag, players));
    }

    /// <summary>A boss is past losing with these players there, its flag still to come.</summary>
    public void OnHuntBossFelled(string flag, IReadOnlyCollection<ushort> players) {
        if (InMatch) Post(() => _hunt?.OnBossFelled(flag, players));
    }

    /// <summary>A player opened something of the world, described by <paramref name="what"/>.</summary>
    public void OnHuntOpened(ushort id, string what) {
        if (InMatch) Post(() => _hunt?.OnOpened(id, what));
    }

    public HuntStatus? AdminHuntStatus() {
        lock (_gate) return _hunt?.AdminStatus();
    }

    public string? AdminHuntAction(HuntAction action, string by) {
        string? refusal = Texts.Get("manhunt.answers.no_manhunt_world");
        InHunt(hunt => refusal = hunt.Manage(action, by));
        return refusal;
    }

    private void InHunt(Action<ServerHuntManager> action) {
        if (_hunt == null) return;

        lock (_gate) {
            if (_hunt is { } hunt) action(hunt);
        }

        RaiseEffects();
    }

    /// <summary>The numbers of the actions that were handled, so that one that is sent again counts once.</summary>
    private class Numbers {
        private readonly HashSet<int> _seen = [];
        private readonly Queue<int> _order = new();

        /// <summary>Note a number. An action without one (0) is always new.</summary>
        public bool IsNew(int number) {
            if (number == 0) return true;
            if (!_seen.Add(number)) return false;

            _order.Enqueue(number);
            if (_order.Count > RememberedNumbers) _seen.Remove(_order.Dequeue());
            return true;
        }
    }

    /// <summary>The character that the match has for this player, null if they may not pick one now.</summary>
    private string? HuntCharacterOf(Peer peer) =>
        InMatch && _save!.Hunt!.Members.TryGetValue(KeyOf(peer), out var member) ? member.Character : null;

    WorldSave IHuntWorld.Save => _save!;

    IReadOnlyList<HuntPeer> IHuntWorld.Peers => _peers.Values.Select(
        p => new HuntPeer(p.Id, KeyOf(p), p.Name, p.IsHost, MayEdit(p), p.Ready, p.Character)
    ).ToList();

    RunPlace? IHuntWorld.Locate(ushort id) => Locate?.Invoke(id);

    (string Zone, string MapZone) IHuntWorld.Zones(ushort id) => Zones?.Invoke(id) ?? ("", "");

    bool IHuntWorld.IsSet(string playerData) {
        if (!SaveDataMapping.Instance.PlayerDataIndices.TryGetValue(playerData, out var index)) return false;

        lock (_saveData.Lock) {
            return _saveData.GlobalSaveData.TryGetValue(index, out var value) && value is [1];
        }
    }

    ServerRunManager? IHuntWorld.Run => _run;

    void IHuntWorld.SetRun(bool on) {
        _runnerRules = on ? (_save!.Rules ?? new WorldRules()).ForRunners() : null;
        _run = on ? new ServerRunManager(this) { ReturnTime = FightReturnTime, DeathGrace = DeathGrace } : null;
    }

    void IHuntWorld.NewGame(bool characters) {
        // What is about to be emptied is kept in a backup
        Save();
        _store!.BackUp(_folder);

        lock (_saveData.Lock) {
            _saveData.GlobalSaveData = new Dictionary<ushort, byte[]>();
            _saveData.SemiPersistentIndices = [];
            _saveData.Touch();
        }

        lock (_saveData.BossRewards) _saveData.BossRewards.Clear();
        lock (_saveData.Quests) _saveData.Quests.Clear();

        _mirror = null;
        _forceProgress = true;
        if (characters) {
            _save!.Characters.Clear();
            _save.Cocoons = null;
            _save.Meta.RunOver = false;
            _heldDifficulties.Clear();
            _pending.Clear();
            foreach (var peer in _peers.Values) {
                peer.Character = null;
                peer.UploadNumber = int.MinValue;
                peer.MirrorCounter = -1;
            }
        }

        _effects.Enqueue(() => NewGameStarted?.Invoke());
    }

    Dictionary<string, string>? IHuntWorld.Settings => Settings == null ? _save!.Settings : RuleCatalog.Store(Settings);

    string? IHuntWorld.SetSetting(string id, string value) {
        if (Settings == null || SettingCatalog.Find(id) is not { } info) return "unknown";
        if (RuleCatalog.LockOf(Gamemode.Manhunt, id, true) != SettingLock.Open) return "locked";
        if (info.Write(Settings, value) is { } error) return error;

        _save!.Settings = RuleCatalog.Store(Settings);
        _effects.Enqueue(() => SettingsChanged?.Invoke());
        return null;
    }

    void IHuntWorld.WriteRecap(HuntRecap recap) {
        try {
            _store!.SaveRecap(_folder, recap);
        } catch (Exception e) {
            Logging.Logger.Warn($"Could not write the recap of the match: {e.Message}");
        }
    }

    void IHuntWorld.Changed(bool now) => ((IRunWorld) this).Changed(now);

    void IHuntWorld.Send(ushort id, HuntMessage message) => _sendHunt?.Invoke(id, message);

    void IHuntWorld.Died(ushort id) => _effects.Enqueue(() => RunDeath?.Invoke(id));

    void IHuntWorld.Woke(ushort id) => _effects.Enqueue(() => RunWake?.Invoke(id));

    void IHuntWorld.SidesChanged() => _effects.Enqueue(() => HuntSidesChanged?.Invoke());
}
