namespace SSMPServer;

/// <summary>
/// Class that houses settings for the console program specifically. Settings that should be known upon starting
/// the console program specifically.
/// </summary>
internal class ConsoleSettings {
    /// <summary>
    /// The port that the console program should run on.
    /// </summary>
    public int Port { get; set; } = 26960;
        
    /// <summary>
    /// Whether full synchronisation of bosses, enemies, worlds, and saves is enabled.
    /// </summary>
    public bool FullSynchronisation { get; set; }

    /// <summary>
    /// The name of the world to play, in the folder "worlds" beside the program; created if there is none. A world means
    /// full synchronisation. Empty: no world, nothing is saved.
    /// </summary>
    public string World { get; set; } = "world";
}
