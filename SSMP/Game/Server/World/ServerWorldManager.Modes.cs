// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SSMP.Game.Server.Hunt;
using SSMP.Game.Server.Run;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Game.Server.World;

/// <summary>
/// What belongs to the gamemode of a world: its server settings and their locks, the difficulty of the characters and
/// the Steel Soul run (<see cref="ServerRunManager"/>).
/// </summary>
internal partial class ServerWorldManager : IRunWorld {
    /// <summary>The most entries of <see cref="WorldCharacter.DifficultyLog"/>.</summary>
    private const int DifficultyLogLength = 20;

    /// <summary>The settings of the running server, which an opened world sets. Null in tests without any.</summary>
    public ServerSettings? Settings { get; set; }

    /// <summary>
    /// What <see cref="Settings"/> was before the open world set it: the server's own, which come back when the world is
    /// closed. Changes made while it is open belong to the world only.
    /// </summary>
    private ServerSettings? _ownSettings;

    /// <summary>Where a player is.</summary>
    public Func<ushort, RunPlace?>? Locate { get; set; }

    /// <summary>The room a player looks at: that of who they watch, else their own.</summary>
    public Func<ushort, string?>? Viewed { get; set; }

    /// <summary>Whether a player is in a boss fight right now.</summary>
    public Func<ushort, bool>? InBossFight { get; set; }

    /// <summary>Like <see cref="InBossFight"/>, but not for a sleeping boss; without it that one counts.</summary>
    public Func<ushort, bool>? InRealFight { get; set; }

    /// <summary>The difficulty that counts for a player now.</summary>
    public event Action<ushort, DifficultyProfile>? DifficultyChosen;

    /// <summary>The server noted the death of a player's character, without a message of their game.</summary>
    public event Action<ushort>? RunDeath;

    /// <summary>A revived player is awake.</summary>
    public event Action<ushort>? RunWake;

    internal TimeSpan FightReturnTime = TimeSpan.FromMinutes(5);
    internal TimeSpan DeathGrace = TimeSpan.FromSeconds(10);

    private volatile ServerRunManager? _run;

    /// <summary>Changes of an admin that wait for the end of a boss fight.</summary>
    private readonly Dictionary<string, (DifficultyProfile Profile, string By)> _heldDifficulties = new();

    /// <summary>What has to be called without the lock of the world.</summary>
    private readonly ConcurrentQueue<Action> _effects = new();

    /// <summary>Whether the character of the player is out of the game (Steel Soul). From any thread, without waiting.</summary>
    public bool IsDead(ushort id) => _run?.IsDead(id) == true || _hunt?.IsDead(id) == true;

    public bool IsCarrying(ushort id) => _run?.IsCarrying(id) == true;

    /// <summary>Whether the cocoon of the player's own character lies in the room.</summary>
    public bool IsOwnCocoonIn(ushort id, string scene) {
        lock (_gate) {
            return CharacterOf(id) is { } character && _save?.Cocoons?.TryGetValue(character, out var cocoon) == true &&
                   cocoon.Carrier == null && cocoon.Scene == scene;
        }
    }

    /// <summary>Why a setting cannot be changed in the open world, null if it can.</summary>
    public string? SettingRefusal(string id) {
        lock (_gate) {
            if (_save == null) return null;

            return RuleCatalog.LockOf(_save.Meta.Gamemode, id, InLobby) switch {
                SettingLock.Locked => Texts.Get("server_settings.answers.set_at_creation"),
                SettingLock.Fixed => Texts.Get("server_settings.answers.gamemode_decides"),
                _ => null
            };
        }
    }

    /// <summary>
    /// Call after any change of <see cref="Settings"/>: what is locked goes back to the value of the world, the rest is
    /// stored in it.
    /// </summary>
    public void StoreSettings() {
        lock (_gate) {
            if (_save?.Settings == null || Settings == null) return;

            foreach (var info in SettingCatalog.All) {
                if (RuleCatalog.LockOf(_save.Meta.Gamemode, info.Id, InLobby) != SettingLock.Open &&
                    _save.Settings.TryGetValue(info.Id, out var stored)) {
                    info.Write(Settings, stored);
                }
            }

            RuleCatalog.ApplyFixed(_save.Meta.Gamemode, Settings);
            var now = RuleCatalog.Store(Settings);
            if (now.Count == _save.Settings.Count &&
                now.All(s => _save.Settings.TryGetValue(s.Key, out var value) && value == s.Value)) return;

            _save.Settings = now;
            _changedSince ??= DateTime.UtcNow;
        }
    }

    private bool InLobby => _hunt?.Phase == HuntPhase.Lobby;

    /// <summary>Called inside the lock when a world is opened.</summary>
    private void OpenModes(WorldSave save) {
        _heldDifficulties.Clear();
        if (save.Meta.Gamemode != Gamemode.Standard) {
            save.Rules ??= new WorldRules();
            RuleCatalog.Sanitize(save.Rules);
        }

        _run = save.Meta.Gamemode == Gamemode.SteelSoul
            ? new ServerRunManager(this) { ReturnTime = FightReturnTime, DeathGrace = DeathGrace }
            : null;
        _hunt = null;
        if (save.Meta.Gamemode == Gamemode.Manhunt) {
            save.Hunt ??= new HuntState();
            _hunt = new ServerHuntManager(this);
        }

        _hunt?.Opened();
        if (Settings == null) return;

        _ownSettings = Settings.GetCopy();
        // A world from before takes those the server has
        if (save.Settings != null) RuleCatalog.Restore(save.Settings, save.Meta.Gamemode, Settings);
        else RuleCatalog.ApplyFixed(save.Meta.Gamemode, Settings);
        save.Settings = RuleCatalog.Store(Settings);
        // Adopting them is no progress
        _savedProgress = SaveProgress.Of(save);
    }

    /// <summary>Called inside the lock when the world is closed, after it was written.</summary>
    private void CloseModes() {
        _heldDifficulties.Clear();
        if (_ownSettings != null) Settings?.SetAllProperties(_ownSettings);
        _ownSettings = null;
    }

    /// <summary>Whether two copies have the same gamemode and rules.</summary>
    private static bool SameModes(WorldSave save, WorldSave other) =>
        save.Meta.Gamemode == other.Meta.Gamemode &&
        RuleCatalog.Of(save.Meta.Gamemode).All(
            r => r.Read(save.Rules ?? new WorldRules()) == r.Read(other.Rules ?? new WorldRules())
        );

    /// <summary>The settings and the run of a copy whose world is taken (see <see cref="TakesWorldOfJoiners"/>).</summary>
    private void TakeModes(WorldSave offer) {
        _save!.Cocoons = offer.Cocoons;
        _save.Meta.RunOver = offer.Meta.RunOver;
        if (offer.Settings == null) return;

        if (Settings != null) RuleCatalog.Restore(offer.Settings, _save.Meta.Gamemode, Settings);
        _save.Settings = Settings == null ? offer.Settings : RuleCatalog.Store(Settings);
    }

    /// <summary>A character that was taken from a copy brings its cocoon, or has none any more.</summary>
    private void TakeCocoon(WorldSave offer, string id) {
        if (_save!.Characters[id].Life != LifeState.Bound) {
            _save.Cocoons?.Remove(id);
            if (_save.Cocoons?.Count == 0) _save.Cocoons = null;
        } else if (_save.Cocoons?.ContainsKey(id) != true && offer.Cocoons?.TryGetValue(id, out var cocoon) == true) {
            (_save.Cocoons ??= new Dictionary<string, CocoonState>())[id] = cocoon;
        }
    }

    private bool CreatedBy(WorldCharacter character, Peer peer, string key) =>
        !string.IsNullOrEmpty(character.CreatorKey) ? character.CreatorKey == key
        // From before the creator was noted
        : character.SavedBy.Length > 0 ? character.SavedBy == key
        : string.Equals(character.CreatedBy, peer.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>The difficulty of a pick that needs one, or a refusal.</summary>
    private bool TryTakeDifficulty(Peer peer, DifficultyProfile? picked, out DifficultyProfile? difficulty) {
        difficulty = picked?.Clone();
        if (difficulty == null) {
            Refuse(peer, CharacterPickError.NoDifficulty);
            return false;
        }

        difficulty.Sanitize();
        difficulty.UpdatePresetName();
        if (_save!.Rules is { } rules && RuleCatalog.Refuses(rules, difficulty) != null) {
            Refuse(peer, CharacterPickError.DifficultyNotAllowed);
            return false;
        }

        return true;
    }

    private void OnDifficultyEdit(Peer peer, DifficultyEdit edit) {
        if (!MayEdit(peer)) {
            TestEventLog.Log(
                "world_difficulty_set", ("player", peer.Name), ("character", edit.Id), ("result", "not_allowed")
            );
            return;
        }

        SetDifficulty(edit.Id, edit.Difficulty, peer.Name);
        SendList(peer);
    }

    /// <summary>See <see cref="WorldAdmin.SetDifficulty"/>.</summary>
    public AdminResult SetDifficulty(string id, DifficultyProfile profile, string by) {
        AdminResult result;
        lock (_gate) {
            if (_save == null) return AdminResult.NoWorld;

            var held = false;
            if (_save.Meta.Gamemode != Gamemode.Standard) {
                result = AdminResult.NotAllowed;
            } else if (!_save.Characters.ContainsKey(id)) {
                result = AdminResult.NotFound;
            } else {
                var own = profile.Clone();
                own.Sanitize();
                own.UpdatePresetName();
                _heldDifficulties[id] = (own, by);
                ApplyHeldDifficulties(false);
                held = _heldDifficulties.ContainsKey(id);
                result = !held && _diskError != null ? AdminResult.NotSaved : AdminResult.Ok;
            }

            TestEventLog.Log(
                "world_difficulty_set",
                ("player", by), ("character", id), ("result", result.ToString()), ("held", held)
            );
        }

        RaiseEffects();
        return result;
    }

    /// <summary>Called inside the lock.</summary>
    private void ApplyHeldDifficulties(bool all) {
        if (_save == null || _heldDifficulties.Count == 0) return;

        foreach (var (id, change) in _heldDifficulties.ToList()) {
            var holder = HolderOf(id);
            if (!all && holder != null && InBossFight?.Invoke(holder.Id) == true) continue;

            _heldDifficulties.Remove(id);
            if (!_save.Characters.TryGetValue(id, out var character)) continue;

            var old = character.Difficulty;
            if (change.Profile.Equals(old)) continue;

            character.Difficulty = change.Profile;
            var log = character.DifficultyLog ??= [];
            log.Add(
                $"{DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC {change.By}: {old?.Preset ?? "none"} -> {change.Profile.Preset}"
            );
            if (log.Count > DifficultyLogLength) log.RemoveRange(0, log.Count - DifficultyLogLength);

            foreach (var peer in _peers.Values.Where(p => p.Ready)) {
                _notify(peer.Id, Texts.Get("chat_news.difficulty_set", ("by", change.By), ("character", character.Name), ("preset", change.Profile.Preset)));
            }

            if (holder != null) {
                var profile = change.Profile.Clone();
                Send(holder, WorldMessageKind.Difficulty, profile);
                _effects.Enqueue(() => DifficultyChosen?.Invoke(holder.Id, profile));
            }

            _changedSince ??= DateTime.UtcNow;
            Save();
            SendListToPickers();
        }
    }

    #region The Steel Soul run

    /// <summary>A message of a player's game. Handled at once, so that a death is noted before what follows it.</summary>
    public void OnRunAction(ushort id, RunAction action) => InRun(run => {
        if (_peers.TryGetValue(id, out var peer) && !peer.RunNumbers.IsNew(action.Number)) return;
        // A match is ended from its own menu
        if (_hunt != null && action.Kind == RunActionKind.EndRun) return;

        run.OnAction(id, action);
        _hunt?.SyncRunners();
    });

    /// <summary>Called before the player is taken out of the server, with what it still knows of them.</summary>
    public void OnLeaving(ushort id, RunLeaving leaving) => Post(() => _run?.OnLeaving(id, leaving));

    public void OnPlayerDown(ushort id, string scene) => InRun(run => run.OnDown(id, scene));

    public void OnPlayerUp(ushort id) => InRun(run => run.OnUp(id));

    public void OnPlayerMoved(ushort id) {
        if (_run != null || _hunt != null) {
            Post(() => {
                _run?.OnMoved(id);
                _hunt?.OnMoved(id);
            });
        }
    }

    public void OnBossWin(IReadOnlyCollection<ushort> players) {
        if (_run != null) Post(() => _run?.OnBossWin(players));
    }

    /// <summary>Does not wait: it is called while the fight is locked.</summary>
    public void OnFightOver(string scene, bool won, IReadOnlyCollection<ushort> members) {
        if (_run != null) Post(() => _run?.OnFightOver(scene, won, members));
    }

    /// <summary>The server is about to stop, with the players still there.</summary>
    public void OnStopping(IReadOnlyDictionary<ushort, RunLeaving> players) {
        Flush();
        InRun(run => run.OnStopping(players));
    }

    private void InRun(Action<ServerRunManager> action) {
        if (_run == null) return;

        lock (_gate) {
            if (_run is { } run) action(run);
        }

        RaiseEffects();
    }

    private void RaiseEffects() {
        if (Monitor.IsEntered(_gate)) return;

        while (_effects.TryDequeue(out var effect)) effect();
    }

    WorldSave IRunWorld.Save => _save!;

    WorldRules IRunWorld.Rules => _hunt == null ? _save!.Rules ??= new WorldRules() : _runnerRules!;

    bool IRunWorld.Takes(string character) => _hunt == null || _save!.Hunt!.Members.Values.Any(
        m => m.Team == HuntTeam.Runner && m.Character == character
    );

    IReadOnlyList<RunPeer> IRunWorld.Peers => _peers.Values.Where(
        p => _hunt == null ||
             _save!.Hunt!.Members.TryGetValue(KeyOf(p), out var member) && member.Team == HuntTeam.Runner
    ).Select(
        p => new RunPeer(p.Id, p.Character, p.IsHost, p.IsAdmin?.Invoke() == true, p.Ready)
    ).ToList();

    IReadOnlyList<(ushort Id, string Scene)> IRunWorld.Onlookers => _hunt == null
        ? []
        : _peers.Values.Where(
            p => p.Ready && _save!.Hunt!.Members.TryGetValue(KeyOf(p), out var member) && member.Team == HuntTeam.Hunter
        ).Select(
            p => (p.Id, _hunt.Phase is HuntPhase.Running or HuntPhase.Paused
                // Who watches somebody sees that room
                ? (Viewed == null ? Locate?.Invoke(p.Id)?.Scene : Viewed(p.Id)) ?? ""
                : "")
        ).ToList();

    RunPlace? IRunWorld.Locate(ushort id) => Locate?.Invoke(id);

    bool IRunWorld.IsFighting(ushort id) => (InRealFight ?? InBossFight)?.Invoke(id) == true;

    void IRunWorld.Changed(bool now) {
        _changedSince ??= DateTime.UtcNow;
        if (!now) return;

        // On the world's own thread: writing a large world would hold up the packets
        Post(() => {
            if (_save == null || !IsDirty) return;

            Save();
            SendListToPickers();
        });
    }

    void IRunWorld.Send(ushort id, RunStatus status) => _sendRun?.Invoke(id, status);

    void IRunWorld.Died(ushort id) => _effects.Enqueue(() => RunDeath?.Invoke(id));

    void IRunWorld.Woke(ushort id) => _effects.Enqueue(() => RunWake?.Invoke(id));

    #endregion
}
