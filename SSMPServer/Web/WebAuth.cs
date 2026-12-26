// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using SSMP.Logging;

namespace SSMPServer.Web;

internal enum LoginResult { Ok, Wrong, TooMany, Busy }

/// <summary>A logged-in browser.</summary>
internal class WebSession {
    public required string Csrf { get; init; }
    public DateTime Created { get; init; }
    public DateTime LastSeen { get; set; }
}

/// <summary>
/// The password of the web page (only a salted slow hash of it is kept, in its own file), the sessions and the limit on
/// login attempts. Safe to use from several threads.
/// </summary>
internal class WebAuth(string file) {
    public const int MinPasswordLength = 12;
    public const int MaxPasswordLength = 200;

    private const int Iterations = 600_000;
    private const int MaxSessions = 16;
    private const int TriesPerAddress = 5;
    private const int TriesInAll = 30;

    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan IdleLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan TryWindow = TimeSpan.FromMinutes(5);

    private class Stored {
        public string Salt { get; set; } = "";
        public string Hash { get; set; } = "";
        public int Iterations { get; set; }
    }

    private readonly object _lock = new();
    private readonly SemaphoreSlim _hashing = new(1);
    private readonly Dictionary<string, WebSession> _sessions = new();
    private readonly List<(DateTime At, string Address)> _tries = [];
    private Stored? _stored;

    /// <summary>For tests.</summary>
    internal Func<DateTime> Now = () => DateTime.UtcNow;

    public bool HasFile => File.Exists(file);

    /// <returns>False if there is no usable password.</returns>
    public bool Load() {
        lock (_lock) {
            try {
                var stored = JsonConvert.DeserializeObject<Stored>(File.ReadAllText(file));
                if (stored is not { Iterations: > 0 } || Convert.FromBase64String(stored.Salt).Length < 8 ||
                    Convert.FromBase64String(stored.Hash).Length != 32) {
                    return false;
                }

                _stored = stored;
                return true;
            } catch (Exception e) when (e is IOException or JsonException or FormatException or
                                            UnauthorizedAccessException or ArgumentNullException) {
                return false;
            }
        }
    }

    /// <summary>A random password of about 100 bits, without signs that look alike.</summary>
    public static string Generate() {
        const string signs = "abcdefghijkmnpqrstuvwxyzACDEFGHJKLMNPQRSTUVWXYZ2345679";
        var text = new StringBuilder();
        for (var i = 0; i < 18; i++) {
            if (i > 0 && i % 6 == 0) text.Append('-');
            text.Append(signs[RandomNumberGenerator.GetInt32(signs.Length)]);
        }

        return text.ToString();
    }

    /// <summary>Store a new password; everybody has to log in again.</summary>
    /// <returns>False if it could not be written. The old one then stays.</returns>
    public bool SetPassword(string password) {
        var salt = RandomNumberGenerator.GetBytes(16);
        var stored = new Stored {
            Salt = Convert.ToBase64String(salt),
            Hash = Convert.ToBase64String(Hash(password, salt, Iterations)),
            Iterations = Iterations
        };

        lock (_lock) {
            try {
                var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
                if (!OperatingSystem.IsWindows()) {
                    File.Delete(file);
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                using var writer = new StreamWriter(new FileStream(file, options));
                writer.Write(JsonConvert.SerializeObject(stored, Formatting.Indented));
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                Logger.Error($"Web page: could not store the password: {e.Message}");
                return false;
            }

            _stored = stored;
            _sessions.Clear();
            _tries.Clear();
            return true;
        }
    }

    private static byte[] Hash(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);

    /// <param name="password">What was typed.</param>
    /// <param name="address">Where it came from.</param>
    /// <param name="token">The token of the new session.</param>
    public LoginResult Login(string password, string address, out string token) {
        token = "";
        Stored? stored;
        lock (_lock) {
            var now = Now();
            _tries.RemoveAll(t => now - t.At > TryWindow);
            if (_tries.Count >= TriesInAll || _tries.Count(t => t.Address == address) >= TriesPerAddress) {
                return LoginResult.TooMany;
            }

            // Counted before it is checked, so that attempts at the same time count too
            _tries.Add((now, address));
            stored = _stored;
        }

        if (stored == null || password.Length > MaxPasswordLength) return LoginResult.Wrong;

        // One at a time: guessing must not take the processor from the game
        if (!_hashing.Wait(TimeSpan.FromSeconds(5))) return LoginResult.Busy;

        bool right;
        try {
            var hash = Hash(password, Convert.FromBase64String(stored.Salt), stored.Iterations);
            right = CryptographicOperations.FixedTimeEquals(hash, Convert.FromBase64String(stored.Hash));
        } finally {
            _hashing.Release();
        }

        if (!right) return LoginResult.Wrong;

        lock (_lock) {
            // Changed while it was checked
            if (stored != _stored) return LoginResult.Wrong;

            _tries.RemoveAll(t => t.Address == address);
            while (_sessions.Count >= MaxSessions) {
                _sessions.Remove(_sessions.MinBy(s => s.Value.LastSeen).Key);
            }

            token = Random();
            _sessions[KeyOf(token)] = new WebSession { Csrf = Random(), Created = Now(), LastSeen = Now() };
            return LoginResult.Ok;
        }
    }

    /// <summary>The session of this token, null if there is none or it has run out.</summary>
    public WebSession? Find(string token) {
        if (token.Length is 0 or > 100) return null;

        lock (_lock) {
            var key = KeyOf(token);
            if (!_sessions.TryGetValue(key, out var session)) return null;

            var now = Now();
            if (now - session.Created > SessionLifetime || now - session.LastSeen > IdleLifetime) {
                _sessions.Remove(key);
                return null;
            }

            session.LastSeen = now;
            return session;
        }
    }

    public void Logout(string token) {
        lock (_lock) _sessions.Remove(KeyOf(token));
    }

    public static bool Same(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static string Random() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>Sessions are looked up by the hash of their token, so the time of a look-up says nothing.</summary>
    private static string KeyOf(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
