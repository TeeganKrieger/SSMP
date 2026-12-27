// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changed 2026-12-27: also shown to who watches in a boss fight, with the own values put back for every save.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SSMP.Game.Client.Run;
using SSMP.Networking.Packet.Data;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Spectate;

/// <summary>
/// The display of the watched player: the game's own display, which draws what is in PlayerData, so their values are
/// written there for as long as they are watched. Saving is held while watching (see <see cref="WorldSpectator"/>),
/// and the own values come back at the end. The tools of the watched player are not known; the own ones are moved out
/// of sight, so that nobody takes them for theirs.
/// </summary>
internal class WatchHud {
    /// <summary>Seconds after a change for masks that were busy to be told again.</summary>
    private const float AgainSeconds = 1f;

    /// <summary>Seconds after which a save that never says it is written is given up on.</summary>
    private const float SaveSeconds = 5f;

    private static readonly FieldInfo? RegenBlocked = typeof(HeroController).GetField(
        "isSilkRegenBlocked", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
    );

    private readonly List<(Transform Icon, Vector3 Home)> _tools = [];

    private SpectateHudViewData? _latest;

    /// <summary>The own values and the data they were taken from, null outside of watching.</summary>
    private (PlayerData Data, HudValues Values, bool Final)? _own;

    /// <summary>Whether values of somebody else have been written.</summary>
    private bool _written;

    private ushort? _shown;

    /// <summary>
    /// Watching in a boss fight: the game goes on saving, so every save gets the own values, and what the game adds to
    /// the own maximum meanwhile is kept. A watcher of the world has saving held instead and is put back as a whole.
    /// </summary>
    private bool _saving;

    private HudValues? _last;
    private Hook? _saveHook;
    private Hook? _restorePointHook;

    /// <summary>Saves under way; until they are written the own values stay.</summary>
    private int _saves;

    private float _savesUntil;
    private float _againAt;
    private float _nextSlide;

    /// <summary>Whether the display is, or may be, that of somebody else.</summary>
    public bool Watching => _own != null;

    public void OnValues(SpectateHudViewData data) {
        if (_own != null) _latest = data;
    }

    /// <param name="saving">The game goes on saving while this lasts.</param>
    public void Begin(bool saving = false) {
        if (_own != null) return;

        var pd = PlayerData.instance;
        _saving = saving;
        _saves = 0;
        _last = null;
        if (saving) Guarded(HookSaves);
        _own = (pd, HudReporter.Read(pd), pd.UnlockSilkFinalCutscene);
        _latest = null;
        _written = false;
        _shown = null;
        _againAt = _nextSlide = 0f;
        Guarded(MoveTools);
    }

    /// <summary>Once a frame while watching.</summary>
    /// <param name="target">The watched player, null for a place or nobody.</param>
    public void Update(ushort? target) => Guarded(() => {
        if (_own == null) return;

        HoldSilkRegen(true);
        if (_saves > 0 && Time.unscaledTime < _savesUntil) return;

        // A save that never reported: the watched values go back all the same
        if (_saves > 0 && _last is { } held) Put(PlayerData.instance, held, false);
        _saves = 0;
        if (target == null || _latest == null || _latest.Target != target) {
            // In a boss fight the display stays until the values arrive, or it would slide out on every switch
            if (!_saving) Slide(false);
            return;
        }

        Write(_latest.Values, false, !_written || _shown != target);
        _written = true;
        _shown = target;
        Slide(true);

        if (_againAt <= 0f || Time.unscaledTime < _againAt) return;

        _againAt = 0f;
        EventRegister.SendEvent(EventRegisterEvents.HeroHealed);
        EventRegister.SendEvent(EventRegisterEvents.HealthUpdate);
    });

    /// <summary>The own values and the own display again.</summary>
    public void Restore() {
        _saveHook?.Dispose();
        _restorePointHook?.Dispose();
        _saveHook = _restorePointHook = null;
        if (_own == null) return;

        Guarded(Absorb);
        var own = _own.Value;

        _own = null;
        _latest = null;
        foreach (var (icon, home) in _tools) {
            if (icon != null) icon.localPosition = home;
        }

        _tools.Clear();
        // Another data object means another character was loaded meanwhile
        if (_written && ReferenceEquals(PlayerData.instance, own.Data)) Guarded(() => Write(own.Values, own.Final, true));
        Guarded(() => HoldSilkRegen(false));
    }

    /// <param name="values">What the display is to show.</param>
    /// <param name="final">Whether the spool is in the state of an ending.</param>
    /// <param name="all">Draw everything, also what seems not to have changed.</param>
    private void Write(HudValues values, bool final, bool all) {
        var pd = PlayerData.instance;
        if (_saving) {
            Absorb();
            // The crest stays: the lying hero is seen, and a crest changes more than the display
            values = values with { Crest = "" };
        }

        var crest = values.Crest.Length > 0 && pd.CurrentCrestID != values.Crest;
        var max = pd.maxHealth != values.MaxHealth;
        var health = values.Health - pd.health;
        var blue = pd.healthBlue != values.Blue;
        var spool = pd.silkMax != values.SilkMax || pd.IsSilkSpoolBroken != values.SpoolBroken ||
                    pd.UnlockSilkFinalCutscene != final;
        var silk = pd.silk != values.Silk || pd.silkParts != values.SilkParts;
        var mended = pd.IsSilkSpoolBroken && !values.SpoolBroken;

        if (crest) pd.CurrentCrestID = values.Crest;
        Put(pd, values, final);
        _last = values;

        if (all || crest || max) {
            HealthDisplay.Refresh();
            // The frame of the crest changes on this one
            if (all || crest) EventRegister.SendEvent(EventRegisterEvents.EquipsChangedPostEvent);
            EventRegister.SendEvent(EventRegisterEvents.UpdateBlueHealth);
            _againAt = Time.unscaledTime + AgainSeconds;
        } else {
            if (health < 0) EventRegister.SendEvent(EventRegisterEvents.HealthUpdate);
            if (health > 0) EventRegister.SendEvent(EventRegisterEvents.HeroHealed);
            if (blue) EventRegister.SendEvent(EventRegisterEvents.UpdateBlueHealth);
            if (health != 0) _againAt = Time.unscaledTime + AgainSeconds;
        }

        var cameras = GameCameras.SilentInstance;
        if (cameras == null || cameras.silkSpool == null) return;

        if (all || spool || crest) {
            cameras.silkSpool.DrawSpool();
            // As the game does when a cocoon is taken back: the end of the spool returns
            if (mended) EventRegister.SendEvent(EventRegisterEvents.SpoolUnbroken);
        } else if (silk) {
            cameras.silkSpool.RefreshSilk();
        }
    }

    private static void Put(PlayerData pd, HudValues values, bool final) {
        pd.maxHealth = values.MaxHealth;
        pd.health = values.Health;
        pd.healthBlue = values.Blue;
        pd.silkMax = values.SilkMax;
        pd.IsSilkSpoolBroken = values.SpoolBroken;
        pd.UnlockSilkFinalCutscene = final;
        pd.silk = values.Silk;
        pd.silkParts = values.SilkParts;
    }

    /// <summary>A mask or spool piece that came while the values of somebody else were written stays the own one.</summary>
    private void Absorb() {
        if (!_saving || _saves > 0 || _own is not { } own || _last is not { } last) return;

        var pd = PlayerData.instance;
        if (!ReferenceEquals(pd, own.Data)) return;

        var health = pd.maxHealth - last.MaxHealth;
        var silk = pd.silkMax - last.SilkMax;
        if (health == 0 && silk == 0) return;

        var values = own.Values with {
            MaxHealth = (ushort) Mathf.Max(0, own.Values.MaxHealth + health),
            SilkMax = (ushort) Mathf.Max(0, own.Values.SilkMax + silk)
        };
        _own = (own.Data, values, own.Final);
        _last = last with { MaxHealth = (ushort) pd.maxHealth, SilkMax = (ushort) pd.silkMax };
        TestEventLog.Log("watch_display_kept", ("maxHealth", health), ("silkMax", silk));
    }

    private void HookSaves() {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = typeof(global::GameManager);
        _saveHook = new Hook(
            type.GetMethod("SaveGame", flags, null, [
                typeof(int), typeof(Action<bool>), typeof(bool), typeof(AutoSaveName)
            ], null),
            (Action<Action<global::GameManager, int, Action<bool>, bool, AutoSaveName>, global::GameManager, int,
                Action<bool>, bool, AutoSaveName>) ((orig, self, slot, done, auto, name) =>
                WithOwn(written => orig(self, slot, written, auto, name), done))
        );
        _restorePointHook = new Hook(
            type.GetMethod("CreateRestorePoint", flags, null, [
                typeof(int), typeof(AutoSaveName), typeof(Action<bool>)
            ], null),
            (Action<Action<global::GameManager, int, AutoSaveName, Action<bool>>, global::GameManager, int,
                AutoSaveName, Action<bool>>) ((orig, self, slot, name, done) =>
                WithOwn(written => orig(self, slot, name, written), done))
        );
    }

    /// <summary>
    /// Run a save with the own values in the player data. The game reads the data on another thread later, so they stay
    /// until it says that the save is written. Nothing is drawn anew: the display keeps what it shows.
    /// </summary>
    private void WithOwn(Action<Action<bool>> save, Action<bool>? done) {
        if (_own is not { } own || !ReferenceEquals(PlayerData.instance, own.Data) || _last == null) {
            save(ok => done?.Invoke(ok));
            return;
        }

        Guarded(Absorb);
        own = _own.Value;
        Put(own.Data, own.Values, own.Final);
        _saves++;
        _savesUntil = Time.unscaledTime + SaveSeconds;
        TestEventLog.Log("watch_display_save", ("health", own.Data.health), ("silk", own.Data.silk));
        save(ok => {
            // The watched values again, for what reads them before the next look
            if (_saves > 0 && --_saves == 0 && _own != null && _last is { } shown) Put(own.Data, shown, false);
            done?.Invoke(ok);
        });
    }

    private void Slide(bool shown) {
        var cameras = GameCameras.SilentInstance;
        if (cameras == null || Time.unscaledTime < _nextSlide || cameras.IsHudVisible == shown) return;

        _nextSlide = Time.unscaledTime + 0.5f;
        if (!shown) cameras.HUDOut();
        // Before the first bind of a new game there is no display
        else if (_own?.Data.bindCutscenePlayed == true) cameras.HUDIn();
    }

    /// <summary>A parked hero would still gain silk, into the values that are shown.</summary>
    private static void HoldSilkRegen(bool hold) {
        var hero = HeroController.SilentInstance;
        if (hero == null || hold && RegenBlocked?.GetValue(hero) is true) return;

        hero.SetSilkRegenBlocked(hold);
    }

    private void MoveTools() {
        var cameras = GameCameras.SilentInstance;
        if (cameras == null) return;

        foreach (var icon in cameras.GetComponentsInChildren<ToolHudIcon>(true).Select(i => i.transform)) {
            _tools.Add((icon, icon.localPosition));
            icon.localPosition += new Vector3(1000f, 0f, 0f);
        }
    }

    private static void Guarded(Action action) {
        try {
            action();
        } catch (Exception e) {
            Logger.Warn($"Could not draw the display while watching: {e.Message}");
        }
    }
}
