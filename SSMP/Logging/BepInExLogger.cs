// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-29: The name in the log does not follow the name of the plugin

using SSMP;

namespace SSMP.Logging;

/// <summary>
/// Logger class for logging to BepInEx.
/// </summary>
public class BepInExLogger : BaseLogger {
    /// <summary>
    /// The BepInEx manual log source to log information to.
    /// </summary>
    private readonly BepInEx.Logging.ManualLogSource _logSource;

    public BepInExLogger() {
        _logSource = BepInEx.Logging.Logger.CreateLogSource("SSMP");
    }
    
    /// <inheritdoc />
    public override void Info(string message) {
        if (!ShouldLogMessage(message)) {
            return;
        }
        _logSource.LogInfo($"[{GetOriginClassName()}] {message}");
    }

    /// <inheritdoc />
    public override void Message(string message) {
        if (!ShouldLogMessage(message)) {
            return;
        }
        _logSource.LogMessage($"[{GetOriginClassName()}] {message}");
    }

    /// <inheritdoc />
    public override void Debug(string message) {
        if (!ShouldLogMessage(message)) {
            return;
        }
        _logSource.LogDebug($"[{GetOriginClassName()}] {message}");
    }

    /// <inheritdoc />
    public override void Warn(string message) {
        if (!ShouldLogMessage(message)) {
            return;
        }
        _logSource.LogWarning($"[{GetOriginClassName()}] {message}");
    }

    /// <inheritdoc />
    public override void Error(string message) {
        if (!ShouldLogMessage(message)) {
            return;
        }
        _logSource.LogError($"[{GetOriginClassName()}] {message}");
    }
}
