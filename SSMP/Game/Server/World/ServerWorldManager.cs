// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SSMP.Game.Client.Save;
using SSMP.Game.Server.Hunt;
using SSMP.Game.Server.Run;
using SSMP.Game.Server.Save;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Logging;
using SSMP.Util;

namespace SSMP.Game.Server.World;

/// <summary>
/// The world a server plays (see docs/design/world-bound-saves.md): keeps <see cref="ServerSaveData"/> and the
/// characters on disk, hands out the characters and sends every player a copy. Without an opened world it does nothing.
/// Everything that comes from the network is handled on an own thread, one thing after the other, so that neither the
/// disk nor a large save holds up the network. Knows nothing of the game, the console or a settings file.
/// </summary>
internal partial class ServerWorldManager : IDisposable {
    /// <summary>The length limit of a character name.</summary>
    public const int MaxNameLength = 32;

    /// <summary>The largest save of a character that is taken, in characters of JSON.</summary>
    public const int MaxSaveLength = 8 * 1024 * 1024;

    /// <summary>A save is nested three levels deep in the world file, which is read to a depth of 64.</summary>
    private const int MaxSaveDepth = 60;

    /// <summary>A character with less play time than this has nothing to lose by an empty save.</summary>
    private const float EmptySaveSeconds = 120f;

    /// <summary>
    /// The largest copy (compressed) that is sent ahead of the answer to a final upload. A larger one would hold the
    /// answer back for longer than the leaving client waits for it (5 s), so it follows the answer.
    /// </summary>
    private const int MirrorAheadLimit = 1024 * 1024;

    /// <summary>
    /// How long a change of the world waits for more before it is written. Short: players load their world values from
    /// here, what a crash takes with it is gone for everybody.
    /// </summary>
    internal TimeSpan SaveDelay = TimeSpan.FromSeconds(1);

    /// <summary>How long after a failed write the next try is made.</summary>
    internal TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The least time between two copies of the world to the same player, for one of up to
    /// <see cref="MirrorAheadLimit"/>: larger ones wait longer, in proportion.
    /// </summary>
    internal TimeSpan MirrorInterval = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Whether the world part and the characters of others are taken too if only a joining player's copy went on with them
    /// (see <see cref="WorldMerge"/>). OFF: the decided rule is that the save the host selects is used, whatever its
    /// counter. Whether the owner wants it is an open question, see docs/design/world-bound-saves.md.
    /// </summary>
    internal bool TakesWorldOfJoiners = false;

    /// <summary>The host chose a copy although there is a newer one on this computer. Then nobody else's world counts.</summary>
    private bool _olderChosen;

    /// <summary>How long the end of a session waits for the last copies to arrive.</summary>
    internal TimeSpan EndTimeout = TimeSpan.FromSeconds(6);

    private readonly ServerSaveData _saveData;
    private readonly Action<ushort, WorldMessage, Action?> _send;
    private readonly Action<ushort, string> _notify;
    private readonly Action<ushort, RunStatus>? _sendRun;

    private readonly BlockingCollection<Action> _jobs = new();
    private readonly Thread _worker;
    private readonly object _gate = new();
    private readonly Dictionary<ushort, Peer> _peers = new();
    private readonly List<PendingAnswer> _pending = [];

    private WorldStore? _store;

    /// <summary>Keeps other games and servers on this computer out of the open world.</summary>
    private IDisposable? _hold;

    private WorldSave? _save;
    private string _folder = "";
    private long _savedVersion;
    /// <summary>The progress in the file.</summary>
    private SaveProgress.Parts? _savedProgress;
    /// <summary>The next write counts as progress in any case.</summary>
    private bool _forceProgress;
    private DateTime? _changedSince;
    private DateTime _retryAt;
    private string? _diskError;
    private bool _fromBackup;
    /// <summary>When the players were last told that the world is not being saved.</summary>
    private DateTime _diskWarnedAt;
    /// <summary>Whether that warning still stands: the players are then told when saving works again.</summary>
    private bool _diskWarned;
    /// <summary>The players that know already that the world came from a backup.</summary>
    private readonly HashSet<string> _toldBackup = [];

    /// <summary>The least time between two warnings of a disk that fails again and again.</summary>
    internal TimeSpan WarningInterval = TimeSpan.FromMinutes(5);
    private (long Counter, WorldMessage Message, int Size)? _mirror;

    /// <summary>A world was opened: the 16 bytes that identify it.</summary>
    public event Action<byte[]>? Opened;

    /// <summary>
    /// The world of a joining player's copy was taken over (only with <see cref="TakesWorldOfJoiners"/>): these values changed, and maybe quests and boss rewards.
    /// </summary>
    public event Action<IReadOnlyCollection<KeyValuePair<ushort, byte[]>>>? WorldTaken;

    /// <summary>A world is to be opened while the server may still run: it has to stop first.</summary>
    public event Action? StopRequired;

    private class Peer {
        public ushort Id;
        public string Name = "";
        public string Key = "";
        public bool IsHost;
        /// <summary>Whether this player is authorized on the server right now, null for never.</summary>
        public Func<bool>? IsAdmin;
        public bool Ready;
        /// <summary>The ID of the character this player holds.</summary>
        public string? Character;
        /// <summary>The highest number of an upload of this player that was taken.</summary>
        public int UploadNumber = int.MinValue;
        public DateTime MirrorAt = DateTime.MinValue;
        public long MirrorCounter = -1;
        public readonly Numbers RunNumbers = new();
        public readonly Numbers HuntNumbers = new();
    }

    private record PendingAnswer(ushort Id, int Number, long SavedAt, bool Final);

    /// <param name="saveData">The world of the running server.</param>
    /// <param name="send">Send a message to a player; the callback is called once it has arrived.</param>
    /// <param name="notify">Show a line of text to a player.</param>
    /// <param name="sendRun">Send the state of a Steel Soul run to a player.</param>
    public ServerWorldManager(
        ServerSaveData saveData,
        Action<ushort, WorldMessage, Action?> send,
        Action<ushort, string> notify,
        Action<ushort, RunStatus>? sendRun = null
    ) {
        _saveData = saveData;
        _sendRun = sendRun;
        _send = send;
        _notify = notify;
        _worker = new Thread(Run) { IsBackground = true, Name = "SSMP World Thread" };
        _worker.Start();
    }

    /// <summary>The ID of the character this player holds, null without one.</summary>
    public string? CharacterOf(ushort id) {
        lock (_gate) return _peers.TryGetValue(id, out var peer) ? peer.Character : null;
    }

    /// <summary>The gamemode of the open world, Standard without one.</summary>
    public Gamemode Gamemode {
        get {
            lock (_gate) return _save?.Meta.Gamemode ?? Gamemode.Standard;
        }
    }

    /// <summary>A copy of the rules of the open world, null without one or in a Standard world.</summary>
    public WorldRules? Rules {
        get {
            lock (_gate) return _save?.Rules?.Clone();
        }
    }

    public bool IsOpen {
        get {
            lock (_gate) return _save != null;
        }
    }

    /// <summary>The folder of the open world in its store, empty without one.</summary>
    public string Folder {
        get {
            lock (_gate) return _folder;
        }
    }

    /// <summary>Why the world could not be written the last time, null if all is well.</summary>
    public string? DiskError {
        get {
            lock (_gate) return _diskError;
        }
    }

    /// <summary>
    /// The folder of the world with this folder or world name, which is created if there is none.
    /// </summary>
    public static string OpenOrCreate(WorldStore store, string name) => OpenOrCreate(store, name, null, out _);

    /// <param name="store">The worlds.</param>
    /// <param name="name">The folder or name of the world.</param>
    /// <param name="create">Makes the new world from its name, null for a Standard one without settings.</param>
    /// <param name="created">Whether there was none yet.</param>
    public static string OpenOrCreate(
        WorldStore store, string name, Func<string, WorldSave>? create, out bool created
    ) {
        created = false;
        name = name.Trim();
        var worlds = store.List();
        var found = worlds.FirstOrDefault(w => w.Folder.Equals(name, StringComparison.OrdinalIgnoreCase)) ??
                    worlds.FirstOrDefault(w => w.Meta.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (found != null) return found.Folder;

        // A new world in place of one that is only broken would look like lost progress
        if (store.Unreadable().Any(f => f.Equals(name, StringComparison.OrdinalIgnoreCase))) {
            throw new InvalidDataException($"The world '{name}' exists, but none of its files can be read");
        }

        var folder = store.Create(create?.Invoke(name) ?? WorldSave.Create(name));
        created = true;
        TestEventLog.Log("world_created", ("folder", folder), ("name", name));
        return folder;
    }

    /// <summary>
    /// Load a world into the server. Call before the server starts.
    /// </summary>
    /// <exception cref="InvalidDataException">The world cannot be read.</exception>
    public void Open(WorldStore store, string folder) {
        StopRequired?.Invoke();
        Close();

        lock (_gate) {
            var hold = store.Hold(folder);
            WorldSave save;
            bool fromBackup;
            try {
                save = store.Load(folder, out fromBackup) ??
                       throw new InvalidDataException($"The world '{folder}' cannot be read");
            } catch {
                hold.Dispose();
                throw;
            }

            _hold = hold;
            _olderChosen = TakesWorldOfJoiners && store.List().Any(w => w.Folder == folder && w.Age == CopyAge.Older);
            WorldMerge.Complete(save);
            _savedProgress = SaveProgress.Of(save);
            _forceProgress = fromBackup;
            // Set again when a hosting player joins; a standalone server has none
            save.Meta.HostName = "";

            var values = EncodeUtil.ConvertToServerSaveData(save.World, out var semi);
            lock (_saveData.Lock) {
                _saveData.GlobalSaveData = values;
                _saveData.SemiPersistentIndices = semi;
            }

            lock (_saveData.BossRewards) {
                _saveData.BossRewards.Clear();
                foreach (var reward in save.BossRewards) _saveData.BossRewards[reward.Key] = [..reward.Value];
            }

            lock (_saveData.Quests) {
                _saveData.Quests.Clear();
                foreach (var quest in save.Quests) _saveData.Quests[quest.Key] = quest.Value.Clone();
            }

            _store = store;
            _save = save;
            _folder = folder;
            _fromBackup = fromBackup;
            _savedVersion = _saveData.Version;
            _changedSince = null;
            _retryAt = DateTime.MinValue;
            _diskError = null;
            _diskWarned = false;
            _diskWarnedAt = DateTime.MinValue;
            _toldBackup.Clear();
            _mirror = null;
            OpenModes(save);

            TestEventLog.Log(
                "world_opened",
                ("folder", folder), ("world", save.Meta.WorldId), ("name", save.Meta.Name),
                ("counter", save.Meta.SaveCounter), ("values", values.Count),
                ("characters", save.Characters.Count), ("bossRewards", save.BossRewards.Count),
                ("fromBackup", fromBackup)
            );
        }

        Opened?.Invoke(Guid.TryParse(_save!.Meta.WorldId, out var id) ? id.ToByteArray() : Guid.NewGuid().ToByteArray());
    }

    /// <summary>
    /// The session is about to end, with the players still connected: save, and give them the last copy.
    /// </summary>
    public void EndSession() {
        if (!IsOpen) return;

        Flush();
        var arrived = new CountdownEvent(1);
        var sent = 0;
        lock (_gate) {
            if (_save == null) return;

            if (IsDirty) Save();
            foreach (var peer in _peers.Values.Where(NeedsMirror).ToList()) {
                arrived.AddCount();
                sent++;
                SendMirror(peer, () => {
                    // May come after the wait gave up
                    if (!arrived.IsSet) arrived.Signal();
                });
            }
        }

        arrived.Signal();
        var all = arrived.Wait(EndTimeout);
        TestEventLog.Log("world_session_end", ("copies", sent), ("allArrived", all));
    }

    /// <summary>Save what is not on disk yet and let go of the world.</summary>
    public void Close() {
        Flush();
        lock (_gate) {
            // Before the players are forgotten: nobody is in a fight any more
            ApplyHeldDifficulties(true);
            _peers.Clear();
            _pending.Clear();
            _asked.Clear();
            if (_save == null) return;

            var saved = !IsDirty || Save();
            if (!saved) Logger.Error($"World '{_save.Meta.Name}' was closed with changes that are NOT on disk");

            TestEventLog.Log("world_closed", ("folder", _folder), ("saved", saved));
            _save = null;
            _run = null;
            _hunt = null;
            _store = null;
            _hold?.Dispose();
            _hold = null;
            _folder = "";
            _mirror = null;
            CloseModes();

            lock (_saveData.Lock) {
                _saveData.GlobalSaveData = new Dictionary<ushort, byte[]>();
                _saveData.SemiPersistentIndices = [];
            }
        }
    }

    /// <summary>Write the world now.</summary>
    /// <returns>False if there is no world or it could not be written.</returns>
    public bool SaveNow() {
        Flush();
        lock (_gate) return _save != null && Save();
    }

    public void OnPlayerConnect(ushort id, string name, string authKey, bool isHost, Func<bool>? isAdmin = null) =>
        Post(() => {
            _peers[id] = new Peer { Id = id, Name = name, Key = authKey, IsHost = isHost, IsAdmin = isAdmin };
        });

    /// <summary>A connected player has another name from now on.</summary>
    public void OnPlayerRenamed(ushort id, string name) => Post(() => {
        if (!_peers.TryGetValue(id, out var peer)) return;

        peer.Name = name;
        if (_save == null || !peer.Ready) return;

        if (peer.IsHost) _save.Meta.HostName = name;
        if (peer.Character != null && _save.Characters.TryGetValue(peer.Character, out var character)) {
            character.LastPlayedBy = name;
        }

        _hunt?.OnRenamed(KeyOf(peer), name);
        _changedSince ??= DateTime.UtcNow;
    });

    /// <summary>The player has everything of the login: the choice of a character starts.</summary>
    public void OnPlayerReady(ushort id) => Post(() => {
        if (_save == null || !_peers.TryGetValue(id, out var peer)) return;

        peer.Ready = true;
        // A match sends its state first, so that the game shows the lobby and not the list of characters
        _hunt?.OnReady(
            new HuntPeer(peer.Id, KeyOf(peer), peer.Name, peer.IsHost, MayEdit(peer), true, peer.Character)
        );
        SendList(peer);
        if (peer.IsHost) _save.Meta.HostName = peer.Name;

        // Everybody is told: on a dedicated server there is no host who could pass it on
        if (_fromBackup && _toldBackup.Add(peer.Key)) {
            _notify(id, "The world file was damaged, so an older version was loaded. Recent progress may be missing.");
        }

        if (_diskError != null) NotifyDiskError(peer);
    });

    public void OnPlayerLeave(ushort id) => Post(() => {
        if (!_peers.TryGetValue(id, out var peer)) return;

        _peers.Remove(id);
        _pending.RemoveAll(p => p.Id == id);
        ForgetAsked(id);
        if (_hunt != null && _peers.Values.All(p => p.Key != peer.Key)) _hunt.OnLeft(KeyOf(peer));
        if (peer.Character == null) return;

        TestEventLog.Log("world_character_released", ("player", peer.Name), ("character", peer.Character));
        _run?.OnLeft();
        _run?.Refresh();
        _hunt?.SyncRunners();
        ApplyHeldDifficulties(false);
        SendListToPickers();
    });

    public void OnMessage(ushort id, WorldMessage message) => Post(() => {
        if (!_peers.TryGetValue(id, out var peer)) return;

        switch (message.Kind) {
            case WorldMessageKind.CharacterPick:
                OnPick(peer, message.Read<CharacterPick>());
                break;
            case WorldMessageKind.CharacterUpload:
                OnUpload(peer, message.Read<CharacterUpload>());
                break;
            case WorldMessageKind.CharacterEdit:
                OnEdit(peer, message.Read<CharacterEdit>());
                break;
            case WorldMessageKind.CopyOffer:
                OnCopyOffer(peer, message.ReadJson());
                break;
            case WorldMessageKind.DifficultyEdit:
                OnDifficultyEdit(peer, message.Read<DifficultyEdit>());
                break;
            case WorldMessageKind.PersonalAnswer:
                OnPersonalAnswer(peer, message.Read<PersonalAnswer>());
                break;
            case WorldMessageKind.ListRequest:
                if (MayEdit(peer)) SendList(peer);
                break;
            default:
                Logger.Warn($"Unexpected world message {message.Kind} from {peer.Name}");
                break;
        }
    });

    /// <summary>Wait until everything that has come in is handled.</summary>
    internal void Flush() {
        if (Thread.CurrentThread == _worker || _jobs.IsAddingCompleted) return;

        using var done = new ManualResetEventSlim();
        // ReSharper disable once AccessToDisposedClosure
        Post(() => done.Set());
        if (!done.Wait(TimeSpan.FromSeconds(30))) Logger.Error("The world thread does not answer");
    }

    public void Dispose() {
        _jobs.CompleteAdding();
        _worker.Join(5000);
    }

    private void Post(Action job) {
        if (!_jobs.IsAddingCompleted) _jobs.Add(job);
    }

    private void Run() {
        while (!_jobs.IsCompleted) {
            try {
                if (_jobs.TryTake(out var job, 200)) {
                    lock (_gate) job();
                }

                lock (_gate) Tick();
                RaiseEffects();
            } catch (Exception e) {
                Logger.Error($"Error while handling the world:\n{e}");
            }
        }
    }

    private bool IsDirty => _changedSince != null || _saveData.Version != _savedVersion;

    private void Tick() {
        if (_save == null) return;

        // The waits of a run stand while a match is paused
        if (_hunt?.Phase != HuntPhase.Paused) _run?.Tick();
        _hunt?.Tick();
        // Hunters change rooms without the run hearing of it
        _run?.Look();
        ApplyHeldDifficulties(false);

        var now = DateTime.UtcNow;
        if (IsDirty) {
            _changedSince ??= now;
            if (now - _changedSince >= SaveDelay && now >= _retryAt) Save();
        }

        if (_diskError != null) return;

        var interval = MirrorInterval * System.Math.Max(1.0, (_mirror?.Size ?? 0) / (double) MirrorAheadLimit);
        var due = _peers.Values.Where(p => NeedsMirror(p) && now - p.MirrorAt >= interval).ToList();
        // A copy is never older than what its player was already told
        if (due.Count == 0 || IsDirty && !Save()) return;

        foreach (var peer in due.Where(NeedsMirror)) SendMirror(peer, null);
    }

    /// <summary>The host needs no copy: the world is on its computer.</summary>
    private bool NeedsMirror(Peer peer) =>
        // A copy has the saves of both teams, so there is none while a match runs
        !InMatch && peer is { IsHost: false, Character: not null } && peer.MirrorCounter < _save!.Meta.SaveCounter;

    private (long Counter, WorldMessage Message, int Size) CurrentMirror() {
        var counter = _save!.Meta.SaveCounter;
        if (_mirror is not { } mirror || mirror.Counter != counter) {
            var message = WorldMessage.Of(WorldMessageKind.Mirror, _save);
            var packet = new Networking.Packet.Packet();
            message.WriteData(packet);
            _mirror = mirror = (counter, message, packet.Length);
        }

        return mirror;
    }

    private void SendMirror(Peer peer, Action? arrived) {
        var watch = Stopwatch.StartNew();
        var (counter, content, size) = CurrentMirror();
        peer.MirrorAt = DateTime.UtcNow;
        peer.MirrorCounter = counter;
        _send(peer.Id, content, arrived);
        TestEventLog.Log(
            "world_mirror_sent",
            ("player", peer.Name), ("counter", counter), ("bytes", size),
            ("ms", watch.ElapsedMilliseconds)
        );
    }

    /// <summary>Write the world and answer the uploads that are on disk with that.</summary>
    private bool Save() {
        var version = _saveData.Version;
        try {
            var watch = Stopwatch.StartNew();
            CopyWorld();
            _run?.BeforeSave();
            var content = SaveProgress.Of(_save!);
            var progress = _forceProgress || !content.Same(_savedProgress!);
            _store!.Save(_folder, _save!, progress, saved => {
                if (!content.SameWorld(_savedProgress!)) _save!.Meta.WorldVersion = saved;
                foreach (var (id, character) in _save!.Characters.Select(c => (c.Key, c.Value))) {
                    if (!content.SameCharacter(_savedProgress!, id)) character.Version = saved;
                }
            });
            _savedProgress = content;
            _forceProgress = false;
            // Written without a new counter, the copy made for that counter is no longer the same
            if (!progress && _mirror is { } mirror) _mirror = mirror with { Counter = -1 };
            TestEventLog.Log(
                "world_written",
                ("counter", _save!.Meta.SaveCounter), ("progress", progress), ("ms", watch.ElapsedMilliseconds)
            );
        } catch (Exception e) {
            _changedSince ??= DateTime.UtcNow;
            _retryAt = DateTime.UtcNow + RetryDelay;
            var first = _diskError == null;
            _diskError = e.Message;
            Logger.Error($"The world '{_save!.Meta.Name}' could NOT be saved: {e.Message}");
            TestEventLog.Log("world_save_failed", ("folder", _folder), ("error", e.Message));
            if (first && DateTime.UtcNow - _diskWarnedAt >= WarningInterval) {
                _diskWarnedAt = DateTime.UtcNow;
                _diskWarned = true;
                foreach (var peer in _peers.Values.Where(p => p.Ready)) NotifyDiskError(peer);
            }

            return false;
        }

        _savedVersion = version;
        _changedSince = null;
        if (_diskError != null) {
            _diskError = null;
            Logger.Info("The world is saved again");
            TestEventLog.Log("world_save_recovered", ("folder", _folder));
            if (_diskWarned) {
                _diskWarned = false;
                foreach (var peer in _peers.Values.Where(p => p.Ready)) _notify(peer.Id, "The world is saved again.");
            }
        }

        foreach (var answer in _pending) {
            if (!_peers.TryGetValue(answer.Id, out var peer)) continue;

            // The last copy goes first, so that the player has it when the answer lets them leave
            var copy = answer.Final && NeedsMirror(peer);
            var ahead = copy && CurrentMirror().Size <= MirrorAheadLimit;
            if (ahead) SendMirror(peer, null);

            Send(peer, WorldMessageKind.CharacterStored, new CharacterStored {
                Number = answer.Number, SaveCounter = answer.SavedAt
            });
            if (copy && !ahead) SendMirror(peer, null);
        }

        _pending.Clear();
        return true;
    }

    private void NotifyDiskError(Peer peer) =>
        _notify(peer.Id, peer.IsHost || peer.IsAdmin?.Invoke() == true
            ? "Warning: the world is not being saved! Check the server's disk space; its log says why."
            : "Warning: the world is not being saved! Tell whoever runs the server.");

    /// <summary>Take the world of the running server into the file.</summary>
    private void CopyWorld() {
        var mapping = SaveDataMapping.Instance;
        Dictionary<ushort, byte[]> values;
        HashSet<ushort> semi;
        lock (_saveData.Lock) {
            values = _saveData.GlobalSaveData
                              .Where(v => mapping.IsWorldIndex(v.Key))
                              .ToDictionary(v => v.Key, v => v.Value);
            semi = [.._saveData.SemiPersistentIndices];
        }

        _save!.World = EncodeUtil.ConvertFromServerSaveData(values, semi);
        lock (_saveData.BossRewards) {
            _save.BossRewards = _saveData.BossRewards.ToDictionary(r => r.Key, r => r.Value.ToList());
        }

        lock (_saveData.Quests) {
            _save.Quests = _saveData.Quests.ToDictionary(q => q.Key, q => q.Value.Clone());
        }

        _save.Meta.Act = IsSet("blackThreadWorld") ? 3 : IsSet("act2Started") ? 2 : 1;

        bool IsSet(string name) => mapping.PlayerDataIndices.TryGetValue(name, out var index) &&
                                   values.TryGetValue(index, out var value) && value is [1];
    }

    private void Send(Peer peer, WorldMessageKind kind, object content) =>
        _send(peer.Id, WorldMessage.Of(kind, content), null);

    /// <summary>The characters of the open world, the last played first. Null without a world.</summary>
    public List<CharacterInfo>? Characters() {
        lock (_gate) return _save == null ? null : CharacterInfos();
    }

    /// <summary>The store of the open world, null without one.</summary>
    public WorldStore? Store {
        get {
            lock (_gate) return _store;
        }
    }

    /// <summary>
    /// Rename (or with a null name delete) a character nobody plays.
    /// </summary>
    /// <param name="id">The ID of the character.</param>
    /// <param name="newName">The new name, or null to delete.</param>
    /// <param name="by">Who asked for it, for the log.</param>
    public AdminResult EditCharacter(string id, string? newName, string by) {
        lock (_gate) {
            if (_save == null) return AdminResult.NoWorld;

            var name = CleanName(newName);
            var result = InMatch ? AdminResult.NotAllowed
                : !_save.Characters.ContainsKey(id) ? AdminResult.NotFound
                : HolderOf(id) != null ? AdminResult.InUse
                : newName != null && name == null ? AdminResult.BadName
                : AdminResult.Ok;
            TestEventLog.Log(
                "world_character_edited",
                ("player", by), ("character", id), ("delete", newName == null),
                ("refused", result == AdminResult.Ok ? null : result.ToString())
            );
            if (result != AdminResult.Ok) return result;

            if (name == null) {
                // The backups of the world still have it
                _save.Characters.Remove(id);
                _heldDifficulties.Remove(id);
                _run?.OnDeleted(id);
            } else {
                _save.Characters[id].Name = name;
            }

            _changedSince ??= DateTime.UtcNow;
            var saved = Save();
            SendListToPickers();
            return saved ? AdminResult.Ok : AdminResult.NotSaved;
        }
    }

    /// <param name="only">The only character to list, for a player of a Manhunt world.</param>
    private List<CharacterInfo> CharacterInfos(Func<string, bool>? only = null) => _save!.Characters.Where(
        c => only == null || only(c.Key)
    ).Select(c => new CharacterInfo {
        Id = c.Key,
        Name = c.Value.Name,
        LastPlayedBy = c.Value.LastPlayedBy,
        LastPlayed = c.Value.LastPlayed,
        InUse = HolderOf(c.Key) != null,
        Summary = c.Value.Summary,
        Difficulty = c.Value.Difficulty?.Clone(),
        Life = c.Value.Life,
        Deaths = c.Value.Deaths,
        Revivals = c.Value.Revivals
    }).OrderByDescending(c => c.LastPlayed).ToList();

    private void SendList(Peer peer) {
        // In a match nobody learns of the characters of others
        var own = _hunt == null ? null : HuntCharacterOf(peer);
        var list = new CharacterList {
            World = _save!.Meta,
            Rules = _save.Rules,
            Characters = CharacterInfos(_hunt == null ? null : id => id == own),
            CanEdit = MayEdit(peer)
        };
        Send(peer, WorldMessageKind.CharacterList, list);
        TestEventLog.Log(
            "world_list_sent",
            ("player", peer.Name), ("characters", list.Characters.Count),
            ("inUse", list.Characters.Count(c => c.InUse))
        );
    }

    private void SendListToPickers() {
        if (_save == null) return;

        foreach (var peer in _peers.Values.Where(p => p is { Ready: true, Character: null })) SendList(peer);
    }

    private Peer? HolderOf(string character) => _peers.Values.FirstOrDefault(p => p.Character == character);

    private static string? CleanName(string? name) {
        name = name?.Trim();
        return name is { Length: > 0 and <= MaxNameLength } && !name.Any(char.IsControl) ? name : null;
    }

    private void Refuse(Peer peer, CharacterPickError error) {
        TestEventLog.Log("world_character_refused", ("player", peer.Name), ("error", error.ToString()));
        Send(peer, WorldMessageKind.CharacterPickResult, new CharacterPickResult { Error = error });
        if (_save != null) SendList(peer);
    }

    private void OnPick(Peer peer, CharacterPick pick) {
        if (_save == null) {
            Refuse(peer, CharacterPickError.NoWorld);
            return;
        }

        // A match gives each player their character
        if (_hunt != null && (pick.Id == null || HuntCharacterOf(peer) != pick.Id)) {
            Refuse(peer, CharacterPickError.Unknown);
            return;
        }

        // Somebody who picks again gives the first one back
        if (peer.Character != null) {
            if (_hunt == null) _run?.OnLeaving(peer.Id, new RunLeaving(null));
            peer.Character = null;
            _run?.OnLeft();
        }

        string id;
        WorldCharacter? character;
        DifficultyProfile? difficulty = null;
        if (pick.Id != null) {
            id = pick.Id;
            if (!_save.Characters.TryGetValue(id, out character)) {
                Refuse(peer, CharacterPickError.Unknown);
                return;
            }

            if (HolderOf(id) != null) {
                Refuse(peer, CharacterPickError.InUse);
                return;
            }

            if (character.Difficulty == null && !TryTakeDifficulty(peer, pick.Difficulty, out difficulty)) return;
        } else {
            if (CleanName(pick.NewName) is not { } name) {
                Refuse(peer, CharacterPickError.BadName);
                return;
            }

            var key = KeyOf(peer);
            if (_run != null && !_save.Meta.RunOver && _save.Characters.Values.Any(
                    c => c.Life != LifeState.Alive && CreatedBy(c, peer, key)
                )) {
                Refuse(peer, CharacterPickError.OwnCharacterDead);
                return;
            }

            if (!TryTakeDifficulty(peer, pick.Difficulty, out difficulty)) return;

            id = Guid.NewGuid().ToString("N");
            character = new WorldCharacter {
                Name = name, CreatedBy = peer.Name, CreatorKey = key,
                // A run that is over can only be looked at
                Life = _run != null && _save.Meta.RunOver ? LifeState.Fallen : LifeState.Alive
            };
            _save.Characters[id] = character;
            TestEventLog.Log("world_new_character", ("player", peer.Name), ("character", id), ("name", name));
        }

        if (difficulty != null) character.Difficulty = difficulty;

        peer.Character = id;
        peer.UploadNumber = int.MinValue;
        character.LastPlayedBy = peer.Name;
        character.LastPlayed = DateTime.UtcNow;
        ApplyHeldDifficulties(false);
        _run?.Refresh();
        Save();

        var own = character.Difficulty!.Clone();
        _effects.Enqueue(() => DifficultyChosen?.Invoke(peer.Id, own));
        var runs = _run != null && ((IRunWorld) this).Takes(id);
        Send(peer, WorldMessageKind.CharacterPickResult, new CharacterPickResult {
            Id = id, Name = character.Name, Save = character.Save?.ToString(), SaveCounter = character.SavedAt,
            // The runners of a match play their run by the rules that hold for them
            Gamemode = _save.Meta.Gamemode, Rules = runs && _hunt != null ? _runnerRules : _save.Rules, Difficulty = own,
            Run = runs ? _run!.Describe(id) : null,
            CatchUp = CatchUpOnPick(id, character)
        });
        TestEventLog.Log(
            "world_character_picked",
            ("player", peer.Name), ("character", id), ("name", character.Name), ("new", character.Save == null),
            ("savedAt", character.SavedAt), ("difficulty", own.Preset)
        );
        if (runs) _run!.OnPicked(id);
        _run?.ForgetLook(peer.Id);
        _hunt?.SyncRunners();
        _hunt?.Publish();
        SendListToPickers();
        if (NeedsMirror(peer)) SendMirror(peer, null);
    }

    /// <summary>
    /// A joining player has a copy that knows more than this one, usually because they left after the last player who
    /// hosts now. Their own character goes on from there if nothing else is newer in it; see <see cref="WorldMerge"/>.
    /// </summary>
    private void OnCopyOffer(Peer peer, string json) {
        var refusal = TakeCopy(peer, json, out var plan);
        TestEventLog.Log(
            "world_copy_offered",
            ("player", peer.Name), ("taken", refusal == null), ("refused", refusal), ("world", plan?.World),
            ("characters", plan?.Characters), ("counter", _save?.Meta.SaveCounter)
        );
        if (refusal == null) {
            SendList(peer);
            SendListToPickers();
        }

        Send(peer, WorldMessageKind.CopyAnswer, new CopyAnswer { Taken = refusal == null });
    }

    /// <summary>Null if everything of the copy is in the world of the server now, or why nothing was taken.</summary>
    private string? TakeCopy(Peer peer, string json, out MergePlan? plan) {
        plan = null;
        if (_save == null || !peer.Ready || peer.Character != null || _hunt != null) return "not_now";
        WorldSave? offer;
        try {
            offer = WorldStore.Deserialize(json);
        } catch (JsonException e) {
            Logger.Warn($"The copy of {peer.Name} cannot be read: {e.Message}");
            return "invalid";
        }

        if (offer == null || offer.Meta.WorldId != _save.Meta.WorldId) return "invalid";

        // What the players did meanwhile counts too
        if (IsDirty && !Save()) return "not_saved";

        // What was chosen when the world was created stays
        if (!SameModes(_save, offer)) return "fork:rules";

        WorldMerge.Complete(offer);
        var key = KeyOf(peer);
        // On a dedicated server nobody invited the others, so there only those who run it may bring a world
        var everything = TakesWorldOfJoiners && !_olderChosen && (_peers.Values.Any(p => p.IsHost) || MayEdit(peer));
        plan = WorldMerge.Plan(
            _save, offer, _peers.Values.Where(p => p.Character != null).Select(p => p.Character!).ToList(),
            character => character.SavedBy == key, everything
        );
        if (plan.Conflict != null) return "fork:" + plan.Conflict;

        foreach (var id in plan.Characters) {
            var character = offer.Characters[id];
            var save = character.Save?.ToString();
            if (CleanName(character.Name) == null || save != null && (save.Length > MaxSaveLength || !IsSave(save))) {
                return "invalid";
            }
        }

        if (plan.World || plan.Characters.Count > 0) _store!.BackUp(_folder);
        if (plan.World && !TakeWorld(offer)) return "changed_meanwhile";

        foreach (var id in plan.Characters) {
            _save.Characters[id] = offer.Characters[id];
            TakeCocoon(offer, id);
        }

        foreach (var host in offer.Meta.Hosts) {
            if (!_save.Meta.Hosts.TryGetValue(host.Key, out var known) || known < host.Value) {
                _save.Meta.Hosts[host.Key] = host.Value;
            }
        }

        _save.Meta.SaveCounter = System.Math.Max(_save.Meta.SaveCounter, offer.Meta.SaveCounter);
        // What was taken keeps the versions it has
        CopyWorld();
        _run?.Refresh();
        _savedProgress = SaveProgress.Of(_save);
        _forceProgress = true;
        _changedSince ??= DateTime.UtcNow;
        Save();
        return null;
    }

    /// <summary>
    /// Go on with the world part of a copy (only with <see cref="TakesWorldOfJoiners"/>). Players who are in the world already get it like a change that another player
    /// made. Values the copy lacks are only what a rest has brought back since, so they stay until the next one.
    /// </summary>
    private bool TakeWorld(WorldSave offer) {
        var mapping = SaveDataMapping.Instance;
        var values = EncodeUtil.ConvertToServerSaveData(offer.World, out var semi);
        var changed = new List<KeyValuePair<ushort, byte[]>>();
        lock (_saveData.Lock) {
            if (_saveData.Version != _savedVersion) return false;

            foreach (var value in values) {
                // Who stands around stays as those in the world see it
                if (!mapping.IsWorldIndex(value.Key) || semi.Contains(value.Key) ||
                    mapping.PlayerDataIndices.TryGetValue(value.Key, out var name) && SaveProgress.IsPassing(name) ||
                    _saveData.GlobalSaveData.TryGetValue(value.Key, out var own) && own.SequenceEqual(value.Value)) {
                    continue;
                }

                _saveData.GlobalSaveData[value.Key] = value.Value;
                changed.Add(value);
            }

            lock (_saveData.BossRewards) {
                _saveData.BossRewards.Clear();
                foreach (var reward in offer.BossRewards) _saveData.BossRewards[reward.Key] = [..reward.Value];
            }

            lock (_saveData.Quests) {
                _saveData.Quests.Clear();
                foreach (var quest in offer.Quests) _saveData.Quests[quest.Key] = quest.Value.Clone();
            }

            _saveData.Touch();
        }

        _save!.Meta.WorldVersion = offer.Meta.WorldVersion;
        TakeModes(offer);
        WorldTaken?.Invoke(changed);
        return true;
    }

    private void OnUpload(Peer peer, CharacterUpload upload) {
        WorldCharacter? character = null;
        string? refusal = null;
        if (_save == null || peer.Character != upload.Id ||
            !_save.Characters.TryGetValue(upload.Id, out character)) {
            refusal = "not_held";
        } else if (upload.Save.Length > MaxSaveLength) {
            refusal = "too_large";
        } else if (!IsSave(upload.Save)) {
            refusal = "invalid";
        } else if (upload.BasedOn is { } based && based != character.SavedAt &&
                   !(character.SavedBy == KeyOf(peer) && based >= character.OwnSince && based < character.SavedAt)) {
            refusal = "outdated";
        } else if (character.Save != null && character.Summary.PlayTime > EmptySaveSeconds &&
                   upload.Summary.PlayTime < character.Summary.PlayTime / 2) {
            // Play time only ever rises: this is no save of this character, but an empty or a foreign one
            refusal = "play_time_lost";
        }

        if (refusal != null) {
            Logger.Warn($"Did not take the save of {peer.Name}: {refusal}");
            TestEventLog.Log(
                "world_upload_refused",
                ("player", peer.Name), ("character", upload.Id), ("reason", refusal), ("length", upload.Save.Length),
                ("basedOn", upload.BasedOn), ("savedAt", character?.SavedAt)
            );
            Send(peer, WorldMessageKind.CharacterStored, new CharacterStored {
                Number = upload.Number, SaveCounter = character?.SavedAt ?? 0, Refused = true
            });
            return;
        }

        // An older save never replaces a newer one: what the newer one holds covers it, so it counts as stored with it
        if (upload.Number <= peer.UploadNumber) {
            TestEventLog.Log(
                "world_upload_superseded",
                ("player", peer.Name), ("number", upload.Number), ("newest", peer.UploadNumber)
            );
            _pending.Add(new PendingAnswer(peer.Id, upload.Number, character!.SavedAt, upload.Final));
            _changedSince ??= DateTime.UtcNow;
            Save();
            return;
        }

        peer.UploadNumber = upload.Number;
        var key = KeyOf(peer);
        var progress = character!.SavedBy != key || character.Save is not { } known ||
                       !SaveProgress.Same(known.ToString(), upload.Save);
        if (character.SavedBy != key) {
            character.SavedBy = key;
            character.OwnSince = character.SavedAt;
        }

        // The number the write below gives the world. Without progress it is still the same version of the character
        if (progress) character.SavedAt = _save!.Meta.SaveCounter + 1;
        character.Save = new JRaw(upload.Save);
        character.Summary = upload.Summary;
        character.LastPlayed = DateTime.UtcNow;
        character.LastPlayedBy = peer.Name;
        TestEventLog.Log(
            "world_upload_stored",
            ("player", peer.Name), ("character", upload.Id), ("number", upload.Number),
            ("length", upload.Save.Length), ("offline", upload.BasedOn != null), ("final", upload.Final),
            ("progress", progress)
        );

        _pending.Add(new PendingAnswer(peer.Id, upload.Number, character.SavedAt, upload.Final));
        _changedSince ??= DateTime.UtcNow;
        Save();
    }

    /// <summary>Which computer a save came from. The file is copied to every player, so not the key itself.</summary>
    private string KeyOf(Peer peer) {
        using var hash = SHA256.Create();
        var bytes = hash.ComputeHash(Encoding.UTF8.GetBytes($"{_save!.Meta.WorldId}/{peer.Key}"));
        return Convert.ToBase64String(bytes, 0, 12);
    }

    /// <summary>
    /// Whether the text is one complete JSON object that can be read back as part of the world file. Anything else would
    /// make the whole file unreadable.
    /// </summary>
    private static bool IsSave(string json) {
        try {
            using var reader = new JsonTextReader(new StringReader(json)) {
                DateParseHandling = DateParseHandling.None, MaxDepth = MaxSaveDepth
            };
            if (!reader.Read() || reader.TokenType != JsonToken.StartObject) return false;

            var depth = 1;
            while (depth > 0) {
                if (!reader.Read()) return false;

                if (reader.TokenType is JsonToken.StartObject or JsonToken.StartArray) {
                    depth++;
                } else if (reader.TokenType is JsonToken.EndObject or JsonToken.EndArray) {
                    depth--;
                } else if (reader.TokenType is JsonToken.Comment or JsonToken.StartConstructor) {
                    return false;
                }
            }

            return !reader.Read();
        } catch (JsonException) {
            return false;
        }
    }

    private static bool MayEdit(Peer peer) => peer.IsHost || peer.IsAdmin?.Invoke() == true;

    private void OnEdit(Peer peer, CharacterEdit edit) {
        if (_save == null) return;

        if (!MayEdit(peer)) {
            TestEventLog.Log(
                "world_character_edited",
                ("player", peer.Name), ("character", edit.Id), ("delete", edit.NewName == null),
                ("refused", "not_allowed")
            );
            SendList(peer);
            return;
        }

        // A change that went through has sent the list already
        if (EditCharacter(edit.Id, edit.NewName, peer.Name) != AdminResult.Ok) SendList(peer);
    }
}
