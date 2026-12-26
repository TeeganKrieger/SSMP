// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Run;

/// <summary>
/// How carried cocoons look on this computer, chosen with <c>/debug looks</c> and kept in a small file next to the mod's
/// settings. Purely what is seen here: nothing of it is sent or saved in a world.
/// </summary>
internal class LooksSettings {
    private const string FileName = "looks.json";

    public static readonly string[] Auras = [
        "ribbon", "outline-fill", "tornado", "tornado-tight", "brew", "brew-dense", "brew-poison", "none", "charge-faint", "charge-strong", "silk-threads", "silk-long", "wisps", "wisps-dense", "thread",
        "thread-pulse", "thread-pooled"
    ];

    public static readonly string[] Indicators = [
        "icons", "ring", "second bar", "hanging", "at the hero", "aura only", "masks"
    ];

    public static readonly string[] CarryColours = ["black", "white", "steel", "own", "game"];
    public static readonly string[] FullColours = ["white", "gold", "green", "own", "game"];
    /// <summary>The game's cursed silk bar and Bind for a carrier whose cocoon is not full.</summary>
    public static readonly string[] InfestColours = [
        "steel", "silver", "dark steel", "bronze", "black", "white", "game", "off"
    ];

    /// <summary>A file of an older version is started fresh: its choices were made among other looks.</summary>
    private const int NewestVersion = 5;

    /// <summary>Files from here on keep their sliders; what was since decided is set in them once.</summary>
    private const int KeptVersion = 4;

    /// <summary>Set the try of the Bind in the window, by who makes the Bind.</summary>
    public static Action? TryBind;

    /// <summary>The version of the file; none in the first ones.</summary>
    public int FileVersion;

    public string CarryAura = "outline-fill";
    public string FullAura = "outline-fill";
    public string CarryColour = "black";
    public string FullColour = "white";
    public string InfestColour = "dark steel";
    public float[] CarryOwn = [0.1f, 0.1f, 0.15f];
    public float[] FullOwn = [1f, 0.5f, 0.2f];
    public float Amount = 1f, Size = 1f, Opacity = 1f, Speed = 1f, Rim = 1f;
    /// <summary>How thick the threads of the whirl are.</summary>
    public float Thick = 1.4f;
    /// <summary>How wide the outline is.</summary>
    public float OutlineWidth = 1f;
    /// <summary>The brew: how long its particles live, how far they spread, and whether they stay behind her.</summary>
    public float BrewLength = 1f, BrewSpread = 1f;
    /// <summary>None for what the game's effect does.</summary>
    public bool? BrewTrails;
    /// <summary>The whirl of silk threads beside the brew, and how many threads it has.</summary>
    public bool BrewThreads;
    public float ThreadCount = 1f;
    /// <summary>The game's flash of her sprite, with the brew.</summary>
    public bool FlashCarrying, FlashFull = true;
    /// <summary>The aura changes to the full one as the cocoon fills, instead of at once.</summary>
    public bool MixOver = true;
    /// <summary>1 to 7, as listed in <see cref="Indicators"/>.</summary>
    public int Indicator = 6;
    /// <summary>
    /// Size and place of each indicator, in the order of <see cref="Indicators"/>: 1 and 0 are its own start place.
    /// </summary>
    public float[] Sizes = Each(1f), Rights = Each(0f), Ups = Each(0f);

    private static float[] Each(float value) => Enumerable.Repeat(value, Indicators.Length).ToArray();

    private static LooksSettings? _current;
    private static float _storeAt;

    /// <summary>Goes up with every change: what is drawn is made anew.</summary>
    public static int Version { get; private set; }

    public static LooksSettings Current => _current ??= Load();

    [JsonIgnore]
    public Color Carry => CarryColour switch {
        "steel" => new Color(0.24f, 0.28f, 0.34f),
        "own" => Own(CarryOwn),
        "white" => new Color(0.96f, 0.97f, 1f),
        // The brew's own colour, for what has none of the game's
        "game" => new Color(1f, 0.85f, 0.47f),
        _ => Color.black
    };

    [JsonIgnore]
    public Color Full => FullColour switch {
        // Clear and cool, far from the yellowish green of the poison tools
        "green" => new Color(0.3f, 1f, 0.62f),
        "own" => Own(FullOwn),
        "gold" => new Color(1f, 0.76f, 0.2f),
        "game" => new Color(1f, 0.85f, 0.47f),
        _ => new Color(0.96f, 0.97f, 1f)
    };

    private static Color Own(float[]? rgb) => rgb is { Length: 3 } ? new Color(rgb[0], rgb[1], rgb[2]) : Color.gray;

    private static string FilePath => Path.Combine(FileUtil.GetConfigPath(), FileName);

    private static LooksSettings Load() {
        try {
            if (File.Exists(FilePath) && FileUtil.LoadObjectFromJsonFile<LooksSettings>(FilePath) is { FileVersion: >= KeptVersion } read) {
                if (read.FileVersion < NewestVersion) read.TakeDecided();
                if (read.Sizes?.Length != Indicators.Length) read.Sizes = Each(1f);
                if (read.Rights?.Length != Indicators.Length) read.Rights = Each(0f);
                if (read.Ups?.Length != Indicators.Length) read.Ups = Each(0f);
                // The loose threads became the ribbon
                if (read.CarryAura == "threads-loose") read.CarryAura = "ribbon";
                if (read.FullAura == "threads-loose") read.FullAura = "ribbon";
                read.Indicator = System.Math.Max(1, System.Math.Min(Indicators.Length, read.Indicator));
                return read;
            }
        } catch (Exception e) {
            Logger.Warn($"Could not read the chosen looks: {e.Message}");
        }

        return new LooksSettings();
    }

    /// <summary>The looks that were decided for everyone.</summary>
    private void TakeDecided() {
        CarryAura = FullAura = "outline-fill";
        CarryColour = "black";
        FullColour = "white";
        InfestColour = "dark steel";
    }

    /// <summary>Something was changed: it shows at once and is written a moment later.</summary>
    public static void Changed() {
        Version++;
        _storeAt = Time.unscaledTime + 0.6f;
    }

    public static void Reset() {
        _current = new LooksSettings();
        Changed();
    }

    public string Describe() => JsonConvert.SerializeObject(this);

    /// <summary>Once a frame: writes a change that has come to rest, and says it in the log.</summary>
    public static void Store() {
        if (_storeAt <= 0f || Time.unscaledTime < _storeAt) return;

        _storeAt = 0f;
        Current.FileVersion = NewestVersion;
        TestEventLog.Log("looks_choice", ("values", Current.Describe()));
        try {
            File.WriteAllText(FilePath, JsonConvert.SerializeObject(Current, Formatting.Indented));
        } catch (Exception e) {
            Logger.Warn($"Could not keep the chosen looks: {e.Message}");
        }
    }
}
