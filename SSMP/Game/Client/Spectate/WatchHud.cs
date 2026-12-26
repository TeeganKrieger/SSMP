// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SSMP.Game.Client.Run;
using SSMP.Networking.Packet.Data;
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
    private float _againAt;
    private float _nextSlide;

    public void OnValues(SpectateHudViewData data) {
        if (_own != null) _latest = data;
    }

    public void Begin() {
        var pd = PlayerData.instance;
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
        if (target == null || _latest == null || _latest.Target != target) {
            Slide(false);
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
        if (_own is not { } own) return;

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
        var crest = values.Crest.Length > 0 && pd.CurrentCrestID != values.Crest;
        var max = pd.maxHealth != values.MaxHealth;
        var health = values.Health - pd.health;
        var blue = pd.healthBlue != values.Blue;
        var spool = pd.silkMax != values.SilkMax || pd.IsSilkSpoolBroken != values.SpoolBroken ||
                    pd.UnlockSilkFinalCutscene != final;
        var silk = pd.silk != values.Silk || pd.silkParts != values.SilkParts;
        var mended = pd.IsSilkSpoolBroken && !values.SpoolBroken;

        if (crest) pd.CurrentCrestID = values.Crest;
        pd.maxHealth = values.MaxHealth;
        pd.health = values.Health;
        pd.healthBlue = values.Blue;
        pd.silkMax = values.SilkMax;
        pd.IsSilkSpoolBroken = values.SpoolBroken;
        pd.UnlockSilkFinalCutscene = final;
        pd.silk = values.Silk;
        pd.silkParts = values.SilkParts;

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
