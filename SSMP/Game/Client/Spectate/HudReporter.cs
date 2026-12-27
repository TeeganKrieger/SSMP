// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changed 2026-12-27: nothing is told while the display shows somebody else in a boss fight either.

using System;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Spectate;

/// <summary>Tells those who watch the local player what the own display shows, only while the server asks.</summary>
internal class HudReporter(NetClient netClient, WatchHud display) {
    /// <summary>Seconds between two looks at the values.</summary>
    private const float LookSeconds = 0.1f;

    private bool _wanted;
    private HudValues? _sent;
    private float _next;

    public void OnWanted(SpectateHudWantedData data) {
        _wanted = data.Wanted;
        // Everything at once for a new watch
        _sent = null;
        _next = 0f;
    }

    public void Update() {
        if (!_wanted) return;

        if (!netClient.IsConnected) {
            _wanted = false;
            return;
        }

        // While watching, the values are those of somebody else
        if (WorldSpectator.IsSpectating || display.Watching || Time.unscaledTime < _next) return;

        _next = Time.unscaledTime + LookSeconds;
        if (HeroController.SilentInstance == null || PlayerData.instance is not { } pd ||
            SceneUtil.IsNonGameplayScene(SceneUtil.GetCurrentSceneName())) {
            return;
        }

        var values = Read(pd);
        if (values == _sent) return;

        _sent = values;
        netClient.UpdateManager.SetPacketData(
            ServerUpdatePacketId.SpectateHud, new SpectateHudData { Values = values }
        );
    }

    public static HudValues Read(PlayerData pd) => new(
        Short(pd.health),
        Short(pd.CurrentMaxHealth),
        Short(pd.healthBlue),
        // The endings fill the spool far beyond its end
        Short(System.Math.Min(pd.silk, pd.UnlockSilkFinalCutscene ? pd.silkMax : pd.silk)),
        Short(pd.silkParts),
        Short(pd.silkMax),
        pd.IsSilkSpoolBroken,
        pd.CurrentCrestID ?? ""
    );

    private static ushort Short(int value) => (ushort) System.Math.Max(0, System.Math.Min(value, ushort.MaxValue));
}
