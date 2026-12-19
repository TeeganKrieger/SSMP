using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using SSMP.Game.Settings;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Server.Difficulty;

/// <summary>
/// Persistent store of per-player difficulty profiles, keyed by authentication key. Stored as JSON next to the other
/// server files (whitelist, authorized list, etc.) so that profiles survive server restarts.
/// Thread-safe: all access is guarded by a lock, since server code runs on networking threads.
/// </summary>
internal class DifficultyStore {
    /// <summary>
    /// The name of the file that stores the profiles.
    /// </summary>
    private const string FileName = "difficulty.json";

    /// <summary>
    /// Dictionary mapping authentication keys to profiles. Only non-default profiles are stored.
    /// </summary>
    [JsonProperty("profiles")]
    private readonly Dictionary<string, DifficultyProfile> _profiles = new();

    /// <summary>
    /// Lock for thread-safe access to the dictionary and file.
    /// </summary>
    private readonly object _lock = new();

    /// <summary>
    /// Get a copy of the profile for the given authentication key, or a default profile if none is stored.
    /// </summary>
    /// <param name="authKey">The authentication key of the player.</param>
    /// <returns>A copy of the stored profile or a new default profile.</returns>
    public DifficultyProfile Get(string authKey) {
        lock (_lock) {
            return _profiles.TryGetValue(authKey, out var profile) ? profile.Clone() : new DifficultyProfile();
        }
    }

    /// <summary>
    /// Store the given profile for the given authentication key and write the store to file. Default profiles are
    /// removed from the store instead.
    /// </summary>
    /// <param name="authKey">The authentication key of the player.</param>
    /// <param name="profile">The profile to store.</param>
    public void Set(string authKey, DifficultyProfile profile) {
        lock (_lock) {
            if (profile.IsDefault && !profile.AllowTeleport) {
                _profiles.Remove(authKey);
            } else {
                _profiles[authKey] = profile.Clone();
            }

            WriteToFile();
        }
    }

    /// <summary>
    /// Write the store to file. Must be called while holding the lock.
    /// </summary>
    private void WriteToFile() {
        FileUtil.WriteObjectToJsonFile(this, Path.Combine(FileUtil.GetCurrentPath(), FileName));
    }

    /// <summary>
    /// Load the store from file, or create a new empty store if the file does not exist or cannot be read.
    /// </summary>
    /// <returns>The loaded or new store.</returns>
    public static DifficultyStore LoadFromFile() {
        var path = Path.Combine(FileUtil.GetCurrentPath(), FileName);
        if (File.Exists(path)) {
            var loaded = FileUtil.LoadObjectFromJsonFile<DifficultyStore>(path);
            if (loaded != null) {
                foreach (var profile in loaded._profiles.Values) {
                    profile.Sanitize();
                }

                Logger.Info($"Loaded {loaded._profiles.Count} difficulty profile(s) from file");
                return loaded;
            }
        }

        return new DifficultyStore();
    }
}
