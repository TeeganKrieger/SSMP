// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// Keeps how the sound sources of a boss and of its children stand: on, playing, looping, clip, volume and pitch. The
/// replayed FSM actions only reach the players that are in the scene at that moment, so a player who enters a running
/// fight had the copy as the room made it (Karmelita's dance and blade loops play, the wings of the Moss Mother are
/// faded out). The scene host records the sources and sends the whole record when a value has changed; the server keeps
/// the last one for later entrants. Only loops are started or stopped, so no one-shot sound is played late. Of other
/// enemies only the looping sources are kept (the wings of a Bone Flyer were heard by the scene host only).
internal class AudioComponent : EntityComponent {
    /// <summary>The state of one source.</summary>
    private record struct Sound(bool Enabled, bool Playing, bool Loop, float Volume, float Pitch, string Clip);

    /// <summary>A received state that still has to be written to the copy.</summary>
    private class Pending {
        public float Expires;
        public float AppliedUntil = -1f;
        public bool Started;
    }

    private const float SampleInterval = 0.25f;

    /// <summary>
    /// Least time between two records. Voice loops start and stop with every bark, several times in a second, and the
    /// players who are here hear that from the replayed actions anyway.
    /// </summary>
    private const float SendInterval = 1.5f;

    /// <summary>A smaller change of volume or pitch is no reason to send (the random pitch of each voice line).</summary>
    private const float Audible = 0.1f;

    /// <summary>Most sources per entity.</summary>
    private const int MaxSources = 32;

    /// <summary>How long to wait for a source of the copy to be switched on.</summary>
    private const float WaitForSource = 5f;

    /// <summary>How long a state is written again, over what the copy does itself as it comes on.</summary>
    private const float HoldTime = 1f;

    /// <summary>A volume or pitch that moves more than this between two samples is still fading.</summary>
    private const float Settled = 0.001f;

    /// <summary>
    /// A loop counts as stopped after so many samples with a silent source. A bark stops the loop on its own source and
    /// the boss starts it again moments later (Moorwing), so one sample says nothing.
    /// </summary>
    private const int SilentSamples = 2;

    /// <summary>
    /// The same while the source still plays something (one-shots on a stopped loop): longer than a voice line and the
    /// wait for the next start.
    /// </summary>
    private const int StalledSamples = 12;

    /// <summary>
    /// Scene client: how long the copy of a running loop may be silent before it is started again. Longer than the
    /// scene host needs to report a stop.
    /// </summary>
    private const float ResumeAfter = 0.75f;

    private readonly Dictionary<string, AudioSource> _hostSources;
    private readonly Dictionary<string, AudioSource> _clientSources;

    /// <summary>The last sent (scene host) or received (client) states.</summary>
    private readonly Dictionary<string, Sound> _record = new();

    /// <summary>Scene host: the previous sample, to tell a fade from a value that stays.</summary>
    private readonly Dictionary<string, Sound> _sampled = new();

    private readonly Dictionary<string, Pending> _pending = new();

    /// <summary>Scene host: where each loop was at the previous sample, see <see cref="Read"/>.</summary>
    private readonly Dictionary<string, int> _positions = new();
    /// <summary>Scene host: the loops that count as running, with the samples since they were last seen to.</summary>
    private readonly Dictionary<string, (int Stalled, int Silent)> _running = new();

    /// <summary>Scene client: since when the copy of a running loop is silent.</summary>
    private readonly Dictionary<string, float> _silentSince = new();

    private readonly List<string> _done = [];
    private float _nextSample;
    private float _nextSend;

    public AudioComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject,
        bool loopsOnly
    ) : base(netClient, entityId, gameObject) {
        _hostSources = Find(gameObject.Host, loopsOnly);
        _clientSources = Find(gameObject.Client, loopsOnly);
    }

    /// <summary>Whether the object or a child has a source that is made to run a clip in a loop.</summary>
    public static bool HasLoop(GameObject root) => Find(root, true).Count > 0;

    /// <summary>The sources of the object and its children as they are at the start, by their path.</summary>
    private static Dictionary<string, AudioSource> Find(GameObject root, bool loopsOnly) {
        var sources = new Dictionary<string, AudioSource>();
        foreach (var source in root.GetComponentsInChildren<AudioSource>(true)) {
            if (loopsOnly && (!source.loop || source.clip == null)) continue;

            var path = "";
            var current = source.transform;
            // Other entities below this one have their own sync
            var other = false;
            while (current != root.transform && !other) {
                other = EntityRegistry.TryGetEntry(current.gameObject, out _);
                var parent = current.parent;
                var index = 0;
                for (var i = 0; i < parent.childCount && parent.GetChild(i) != current; i++) {
                    if (parent.GetChild(i).name == current.name) index++;
                }

                path = current.name + "#" + index + "/" + path;
                current = parent;
            }

            if (!other && sources.Count < MaxSources && !sources.ContainsKey(path)) {
                sources[path] = source;
            }
        }

        return sources;
    }

    /// <inheritdoc />
    public override void OnUpdate() {
        var host = GameObject.Host;
        if (IsControlled || host == null || !host.activeInHierarchy || Time.unscaledTime < _nextSample) {
            return;
        }

        // No sound plays while the game is paused, which ends none of them; a scene that is torn down is no state
        if (AudioListener.pause || Time.timeScale <= 0f ||
            SSMP.Game.Client.Teleport.TeleportRecovery.IsTransitionState()) {
            return;
        }

        _nextSample = Time.unscaledTime + SampleInterval;

        var changed = new List<string>();
        foreach (var (path, source) in _hostSources) {
            if (source == null) continue;

            // Without a clip (a random container) there is no position, and Unity warns about every look at it
            var position = source.loop && source.clip != null ? source.timeSamples : 0;
            var now = Read(source, position, _positions.TryGetValue(path, out var before) ? before : null);
            _positions[path] = position;
            now.Playing = StillPlaying(path, source, now.Playing);
            var value = now;
            var known = _record.TryGetValue(path, out var last);
            // A fade is sent when it has arrived, so the others are told its end only
            if (known && _sampled.TryGetValue(path, out var previous)) {
                if (Mathf.Abs(now.Volume - previous.Volume) > Settled) value.Volume = last.Volume;
                if (Mathf.Abs(now.Pitch - previous.Pitch) > Settled) value.Pitch = last.Pitch;
            }

            _sampled[path] = now;
            // What is left out here is looked at again with the next sample, so the last change always gets through
            // A stop does not wait: the others would start the loop again meanwhile. Nor does a start: a bark has
            // stopped the loop for them too
            var flipped = known && last.Playing != value.Playing;
            if (Time.unscaledTime < _nextSend && !flipped || known && !Differs(value, last)) continue;

            _record[path] = value;
            changed.Add(Describe(path, value));
        }

        if (changed.Count == 0) return;

        _nextSend = Time.unscaledTime + SendInterval;
        var data = new EntityNetworkData {
            Type = EntityComponentType.Audio
        };
        data.Packet.Write((byte) _record.Count);
        foreach (var (path, sound) in _record) {
            data.Packet.Write(path);
            data.Packet.Write(sound.Enabled);
            data.Packet.Write(sound.Playing);
            data.Packet.Write(sound.Loop);
            data.Packet.Write(sound.Volume);
            data.Packet.Write(sound.Pitch);
            data.Packet.Write(sound.Clip);
        }

        SendData(data);
        TestEventLog.Log(
            "entity_audio_sent",
            ("ssmpId", EntityId), ("object", host.name), ("changed", string.Join(", ", changed))
        );
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        // The scene host is the source of these values
        if (!IsControlled) return;

        var count = data.Packet.ReadByte();
        var changed = new List<string>();
        for (var i = 0; i < count; i++) {
            var path = data.Packet.ReadString();
            var sound = new Sound(
                data.Packet.ReadBool(), data.Packet.ReadBool(), data.Packet.ReadBool(),
                data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadString()
            );

            // Only what the scene host changed: the copy's own replayed actions are not undone on every send
            if (_record.TryGetValue(path, out var last) && last == sound) continue;

            _record[path] = sound;
            _pending[path] = new Pending { Expires = Time.unscaledTime + WaitForSource };
            changed.Add(Describe(path, sound));
        }

        if (changed.Count > 0) {
            TestEventLog.Log(
                "entity_audio_applied",
                ("ssmpId", EntityId), ("object", GameObject.Client != null ? GameObject.Client.name : null),
                ("onEntry", alreadyInSceneUpdate), ("changed", string.Join(", ", changed))
            );
        }

        ClientTick();
    }

    /// <summary>
    /// Scene client: write what is still pending. A source only takes it once its object is on.
    /// </summary>
    public void ClientTick() {
        Resume();
        if (_pending.Count == 0) return;

        var time = Time.unscaledTime;
        foreach (var (path, pending) in _pending) {
            if (!_clientSources.TryGetValue(path, out var source) || source == null) {
                _done.Add(path);
                continue;
            }

            if (!source.gameObject.activeInHierarchy) {
                if (time > pending.Expires) _done.Add(path);
                continue;
            }

            Write(source, _record[path], GameObject.Client, ref pending.Started);
            if (pending.AppliedUntil < 0f) pending.AppliedUntil = time + HoldTime;
            if (time >= pending.AppliedUntil) _done.Add(path);
        }

        foreach (var path in _done) {
            _pending.Remove(path);
        }

        _done.Clear();
    }

    /// <summary>
    /// The replayed voice actions stop the loop on the copy as they do at the scene host, but what starts it again there
    /// does not always reach the copy, and the record stays "playing". So a copy that does not run its loop is started,
    /// also while it still plays one-shots: barks that follow each other would otherwise keep the loop off.
    /// </summary>
    private void Resume() {
        if (!IsControlled || AudioListener.pause || Time.timeScale <= 0f) return;

        var copy = GameObject.Client;
        foreach (var (path, sound) in _record) {
            if (!sound.Loop || !sound.Playing || _pending.ContainsKey(path) ||
                !_clientSources.TryGetValue(path, out var source) || source == null ||
                !source.isActiveAndEnabled || source.clip == null || RunsClip(source)) {
                _silentSince.Remove(path);
                continue;
            }

            if (!_silentSince.TryGetValue(path, out var since)) {
                _silentSince[path] = Time.unscaledTime;
                continue;
            }

            if (Time.unscaledTime - since < ResumeAfter || IsDead(copy)) continue;

            _silentSince.Remove(path);
            source.volume = sound.Volume;
            source.pitch = sound.Pitch;
            var oneShot = source.isPlaying;
            source.Play();
            TestEventLog.Log(
                "entity_audio_resumed",
                ("ssmpId", EntityId), ("object", copy.name), ("source", Describe(path, sound)), ("oneShot", oneShot)
            );
        }
    }

    private bool StillPlaying(string path, AudioSource source, bool moved) {
        if (moved) {
            _running[path] = (0, 0);
            return true;
        }

        if (!source.loop || !_running.TryGetValue(path, out var count)) return false;

        count = (count.Stalled + 1, source.isPlaying ? 0 : count.Silent + 1);
        if (count.Silent >= SilentSamples || count.Stalled >= StalledSamples) {
            _running.Remove(path);
            return false;
        }

        _running[path] = count;
        return true;
    }

    /// <summary>Whether the source runs its own clip. One-shots make isPlaying true, but do not move the position.</summary>
    private static bool RunsClip(AudioSource source) =>
        source.isPlaying && source.clip != null && source.timeSamples > 0;

    private static bool IsDead(GameObject? owner) =>
        owner != null && owner.TryGetComponent<HealthManager>(out var health) && health.isDead;

    /// <summary>
    /// This player was the scene host and is a client now: the client copy gets what changed meanwhile.
    /// </summary>
    public void ApplyToClientCopy() {
        _sampled.Clear();
        _positions.Clear();
        _running.Clear();
        _silentSince.Clear();
        foreach (var path in _record.Keys) {
            _pending[path] = new Pending { Expires = Time.unscaledTime + WaitForSource };
        }
    }

    /// <summary>
    /// Taking over as scene host: the original object never got the replayed actions.
    /// </summary>
    protected override void InitializeHost() {
        _pending.Clear();
        _sampled.Clear();
        _positions.Clear();
        _running.Clear();
        _silentSince.Clear();
        _nextSample = Time.unscaledTime + SampleInterval;
        if (_record.Count == 0) return;

        var written = new List<string>();
        foreach (var (path, sound) in _record) {
            var started = false;
            if (_hostSources.TryGetValue(path, out var source) && source != null &&
                Write(source, sound, GameObject.Host, ref started)) {
                written.Add(Describe(path, sound));
            }
        }

        TestEventLog.Log(
            "entity_audio_taken_over",
            ("ssmpId", EntityId), ("object", GameObject.Host != null ? GameObject.Host.name : null),
            ("changed", string.Join(", ", written))
        );
    }

    /// <inheritdoc />
    public override void Destroy() {
    }

    private static bool Differs(Sound now, Sound last) =>
        now.Enabled != last.Enabled || now.Playing != last.Playing || now.Loop != last.Loop || now.Clip != last.Clip ||
        Differs(now.Volume, last.Volume) || Differs(now.Pitch, last.Pitch);

    /// <summary>Silence is told apart from a low volume: a source that has faded out stays out.</summary>
    private static bool Differs(float now, float last) =>
        Mathf.Abs(now - last) >= Audible || now <= Settled != last <= Settled;

    /// <summary>
    /// isPlaying is also true while the source only plays a one-shot (the voice lines of Lace, on the source that keeps
    /// her stun loop). Its own clip runs only if its position is past the start and moves.
    /// </summary>
    private static Sound Read(AudioSource source, int position, int? before) => new(
        source.enabled, source.loop && source.isPlaying && position > 0 && position != before, source.loop,
        source.volume, source.pitch, source.loop && source.clip != null ? source.clip.name : ""
    );

    /// <returns>Whether anything had to be changed.</returns>
    private static bool Write(AudioSource source, Sound sound, GameObject? owner, ref bool started) {
        var changed = false;
        if (source.enabled != sound.Enabled) {
            source.enabled = sound.Enabled;
            changed = true;
        }

        if (source.loop != sound.Loop) {
            source.loop = sound.Loop;
            changed = true;
        }

        if (Mathf.Abs(source.volume - sound.Volume) > Settled) {
            source.volume = sound.Volume;
            changed = true;
        }

        if (Mathf.Abs(source.pitch - sound.Pitch) > Settled) {
            source.pitch = sound.Pitch;
            changed = true;
        }

        // A source without loop plays one-shots: those are never started or cut off here
        if (!sound.Loop) return changed;

        if (sound.Clip.Length > 0 && (source.clip == null || source.clip.name != sound.Clip) &&
            FindClip(sound.Clip) is { } clip) {
            source.clip = clip;
            changed = true;
        }

        // Its own clip, not a one-shot: Stop would cut a voice line off, and a voice line is no reason not to start
        var running = RunsClip(source);
        if (!sound.Playing) {
            if (!running) return changed;

            source.Stop();
            return true;
        }

        // Nothing of a dead boss is started again
        // Started once per state: the position of a loop that was just started still reads as not running
        if (started || running || !source.isActiveAndEnabled || source.clip == null || IsDead(owner)) {
            return changed;
        }

        source.Play();
        started = true;
        return true;
    }

    private static readonly Dictionary<string, AudioClip?> Clips = new();

    /// <summary>A loaded clip by name, for a clip that the scene host's FSM put on the source.</summary>
    private static AudioClip? FindClip(string name) {
        // A clip of an unloaded boss room is destroyed and searched again
        if (Clips.TryGetValue(name, out var known) && (known != null || ReferenceEquals(known, null))) {
            return known;
        }

        AudioClip? found = null;
        foreach (var clip in Resources.FindObjectsOfTypeAll<AudioClip>()) {
            if (clip.name != name) continue;

            found = clip;
            break;
        }

        Clips[name] = found;
        return found;
    }

    private static string Describe(string path, Sound sound) =>
        $"{path.Replace("#0", "").TrimEnd('/')}:{(sound.Enabled ? "" : "off ")}{(sound.Playing ? "playing " : "")}" +
        $"{(sound.Loop ? "loop " : "")}v={sound.Volume:0.##} p={sound.Pitch:0.##}";
}
