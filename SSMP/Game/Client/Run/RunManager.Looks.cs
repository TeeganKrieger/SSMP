// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>What is seen of carried cocoons: the aura of the carrier and the infested bar.</summary>
internal partial class RunManager {
    private readonly CarrierAura _aura = new();

    private void RegisterLooks() => Infestation.Register();

    private void DeregisterLooks() {
        Infestation.Deregister();
        _aura.Clear();
    }

    /// <summary>What is drawn anew every frame: shine, auras, the infestation and the hint.</summary>
    private void UpdateLooks() {
        foreach (var visual in _visuals.Values) visual.Shine(Time.unscaledTime);

        var running = Active && _loaded && _status != null && global::GameManager.SilentInstance != null;
        var carriers = new List<(ushort Player, Transform At, float Fill, bool Full)>();
        if (running) {
            foreach (var carrier in _status!.Cocoons.Where(c => c.Carrier != null).Select(c => c.Carrier!.Value)
                                            .Distinct().ToList()) {
                // Not before the threads of the cocoon are there
                if (TakeShow.HidesFor(carrier) || carrier == OwnPlayer && TakeShow.Hides) continue;
                if (CarrierTransform(carrier) is not { } at) continue;

                var fills = FillsOf(carrier);
                carriers.Add((carrier, at, fills.Max(), fills.Any(f => f >= 1f)));
            }
        }

        if (Looking) {
            foreach (var group in _sights!.Cocoons.Where(c => c.Carrier != null).GroupBy(c => c.Carrier!.Value)) {
                if (CarrierTransform(group.Key) is not { } at) continue;

                var fills = group.Select(c => c.Needed <= 0 ? 1f : (float) c.Silk / c.Needed).ToList();
                carriers.Add((group.Key, at, fills.Max(), fills.Any(f => f >= 1f)));
            }
        }

        _aura.Update(carriers);
        UpdateInfestation(running);
        UpdateHint();
    }

    private void UpdateInfestation(bool running) {
        var hero = HeroController.SilentInstance;
        var alive = hero != null && !hero.cState.dead;
        var watching = Spectator is { IsActive: true };
        var real = running && !Rules.CarrierCanBind && !_status!.Over;
        // Until the cocoon is gone, also when it is full
        var own = real && alive && !IsOut && !TakeShow.Hides && Carried.Count > 0;
        var watched = real && Spectator?.Target is { } target && !TakeShow.HidesFor(target) &&
                      CarriedBy(target).Count > 0;
        Infestation.Update(own, watching, watched, running);
    }

    /// <summary>How full each of a player's carried cocoons is, from 0 to 1.</summary>
    private List<float> FillsOf(ushort player) =>
        WithPending(CarriedBy(player), player == OwnPlayer ? _filling + _fill : 0)
            .Select(c => c.Cocoon.Needed <= 0 ? 1f : (float) c.Silk / c.Cocoon.Needed)
            .ToList();
}
