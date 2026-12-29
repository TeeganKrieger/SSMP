// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-24: Can open a named world with full synchronisation, and exits if it cannot be opened
// 2026-12-24: Starts the web page and its password command; console commands run under the control lock
// 2026-12-24: Start message shows the full version and the UDP port
// 2026-12-25: Pass the gamemode settings of a new world on
// 2026-12-29: The texts that players read come from texts.json

using SSMP.Game.Settings;
using SSMP.Logging;
using SSMP.Networking.Packet;
using SSMP.Networking.Server;
using SSMP.Networking.Transport.UDP;
using SSMP.Util;
using SSMPServer.Command;
using SSMPServer.Logging;
using SSMPServer.Web;

namespace SSMPServer;

/// <summary>
/// Launcher class with the entry point for the program.
/// </summary>
// ReSharper disable once ClassNeverInstantiated.Global
public class Launcher {
    /// <summary>
    /// Main entry point for the SSMP Server program.
    /// </summary>
    /// <param name="args">Command line arguments for the server.</param>
    public static void Main(string[] args) {
        var consoleInputManager = new ConsoleInputManager();
        var consoleLogger = new ConsoleLogger(consoleInputManager);
        Logger.AddLogger(consoleLogger);
        Logger.AddLogger(new RollingFileLogger());
        Texts.Reload();

        var hasPortArg = false;
        var port = -1;

        if (args.Length > 0) {
            if (string.IsNullOrEmpty(args[0]) || !ParsePort(args[0], out port)) {
                Logger.Info("Invalid port, should be an integer between 0 and 65535");
                return;
            }

            hasPortArg = true;
        }

        var loadedServerSettings = ConfigManager.LoadServerSettings(out var serverSettings);
        serverSettings ??= new ServerSettings();

        if (!loadedServerSettings) {
            Logger.Info("Server settings did not exist yet, creating new server settings file");

            ConfigManager.SaveServerSettings(serverSettings);
        }

        // Load the console settings and note whether they existed or not
        var consoleSettingsExisted = ConfigManager.LoadConsoleSettings(out var consoleSettings);
        consoleSettings ??= new ConsoleSettings();

        // If the user supplied a port on the arguments to the program, we override the loaded settings with
        // the port
        if (hasPortArg) {
            consoleSettings.Port = port;
        }

        // If the settings did not yet exist, we now save the settings possibly with the argument provided port
        if (!consoleSettingsExisted) {
            Logger.Info("Console settings did not exist yet, creating new console settings file");

            ConfigManager.SaveConsoleSettings(consoleSettings);
        }

        StartServer(consoleSettings, serverSettings, consoleInputManager, consoleLogger);
    }

    /// <summary>
    /// Will start the server with the given port and server settings.
    /// </summary>
    /// <param name="consoleSettings">The console settings for the program.</param>
    /// <param name="serverSettings">The server settings for the server.</param>
    /// <param name="consoleInputManager">The input manager for command-line input.</param>
    /// <param name="consoleLogger">The logging class for logging to console.</param>
    private static void StartServer(
        ConsoleSettings consoleSettings,
        ServerSettings serverSettings,
        ConsoleInputManager consoleInputManager,
        ConsoleLogger consoleLogger
    ) {
        // The full version with the commit: exactly what players are compared with when they join
        Logger.Info($"Starting server v{SSMP.Util.VersionInfo.Current} on UDP port {consoleSettings.Port}");

        var packetManager = new PacketManager();

        var netServer = new NetServer(packetManager);

        var serverManager = new ConsoleServerManager(netServer, packetManager, serverSettings, consoleLogger);
        serverManager.Initialize();

        var webAuth = WebApp.CreateAuth();
        serverManager.AddCommand(new WebPasswordCommand(webAuth, consoleInputManager.WriteLine));

        var fullSynchronisation = consoleSettings.FullSynchronisation;
        if (!string.IsNullOrWhiteSpace(consoleSettings.World)) {
            try {
                serverManager.OpenWorld(
                    Path.Combine(FileUtil.GetCurrentPath(), "worlds"), consoleSettings.World, consoleSettings
                );
            } catch (Exception e) {
                // Better no server than one that plays without saving
                Logger.Error($"Could not open the world '{consoleSettings.World}', not starting: {e.Message}");
                Environment.Exit(1);
            }

            fullSynchronisation = true;
        }

        serverManager.Start(consoleSettings.Port, fullSynchronisation, new UdpEncryptedTransportServer());

        var web = WebApp.TryStart(serverManager, consoleSettings, webAuth, consoleInputManager.WriteLine);
        serverManager.ServerShutdownEvent += () => web?.Dispose();

        // Stop reading console input when the server shuts down
        serverManager.ServerShutdownEvent += () => {
            Logger.Info("Server shutdown detected. Stopping console input manager.");
            consoleInputManager.Stop();
        };
        // Console input -> server commands
        consoleInputManager.ConsoleInputEvent += input => {
            lock (serverManager.ControlLock) {
                if (!serverManager.TryProcessCommand(new ConsoleCommandSender(), "/" + input)) {
                    Logger.Info($"&cUnknown command: {input}");
                }
            }
        };
        consoleInputManager.Start();
    }

    /// <summary>
    /// Try to parse the given input as a networking port.
    /// </summary>
    /// <param name="input">The string to parse.</param>
    /// <param name="port">Will be set to the parsed port if this method returns true, or 0 if the method
    /// returns false.</param>
    /// <returns>True if the given input was parsed as a valid port, false otherwise.</returns>
    private static bool ParsePort(string input, out int port) {
        if (!int.TryParse(input, out port)) {
            return false;
        }

        if (!IsValidPort(port)) {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Returns true if the given port is a valid networking port.
    /// </summary>
    /// <param name="port">The port to check.</param>
    /// <returns>True if the port is valid, false otherwise.</returns>
    private static bool IsValidPort(int port) {
        return port is >= 0 and <= 65535;
    }
}
