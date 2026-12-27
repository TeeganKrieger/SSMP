// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Linq;
using GlobalEnums;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossDeath;

/// <summary>Where the cocoon of a death in a Steel Soul world lies.</summary>
internal record SteelDeathPlace(string Scene, float X, float Y, string Area);

/// <summary>
/// Deaths in a Steel Soul world (docs/design/gamemodes-and-settings.md, 4.2). The game's own death never runs for a
/// death that would cost the save. In a boss fight with others alive the player goes down as always if the world gets the
/// downed up after a won fight; else, and as a runner of a match, the death is shown at once. What is left is reported to
/// the run.
/// </summary>
internal partial class BossDeathManager {
    /// <summary>Whether the loaded character belongs to a Steel Soul world.</summary>
    public Func<bool>? SteelSoulWorld;

    /// <summary>The rule of the world: a won boss fight gets the downed up.</summary>
    public Func<bool>? SteelGetsUp;

    /// <summary>Why, for a death that no fight and no going down came before.</summary>
    public const string DiedAtOnce = "died";

    /// <summary>The player is dead in the run: place of the cocoon and why.</summary>
    public Action<SteelDeathPlace, string>? SteelDied;

    /// <summary>Whether the player is dead in the run.</summary>
    public Func<bool>? OutOfTheRun;

    /// <summary>The place of the death of who is down in a Steel Soul world, while they are.</summary>
    private SteelDeathPlace? _steelDown;

    /// <summary>What becomes a death if the player leaves now, null if nothing does.</summary>
    public SteelDeathPlace? PendingSteelDeath =>
        _steelDown != null && _undoDeath != null &&
        !(SteelGetsUp?.Invoke() == true && _fights.TryGetValue(_downScene, out var fight) && IsBeaten(fight))
            ? _steelDown
            : null;

    private bool IsSteel => SteelSoulWorld?.Invoke() == true;

    /// <summary>Whether this death is the run's: not one that the game itself treats as harmless.</summary>
    private bool RunTakes(bool nonLethal) {
        var gameManager = global::GameManager.instance;
        return IsSteel && !nonLethal && gameManager != null && !gameManager.IsMemoryScene();
    }

    /// <summary>Dead at once: the game's death animation, then the run watches.</summary>
    private IEnumerator DieForTheRun(HeroController hero, HeroController.DeathTypes type) {
        _heldFrame = Time.frameCount;
        _placed = false;
        _deathShown = false;
        var deathAt = hero.transform.position;
        SteelDeathPlace place;
        try {
            Lie(hero);
            place = CocoonPlace(hero);
        } catch (Exception e) {
            Logger.Error($"Could not lay down a dead player:\n{e}");
            var at = hero.transform.position;
            place = new SteelDeathPlace(SceneUtil.GetCurrentSceneName(), at.x, at.y, "");
        }

        _dropping = false;
        var run = ++_show;
        var scene = SceneUtil.GetCurrentSceneName();
        bool GoOn() {
            _heldFrame = Time.frameCount;
            return run == _show && SceneUtil.GetCurrentSceneName() == scene;
        }

        // Reported and saved before the show: a quit during it must not find a living character
        SteelDied?.Invoke(place, DiedAtOnce);

        var death = PlayDeath(hero, type, deathAt, GoOn);
        while (death.MoveNext()) yield return death.Current;
        if (run == _show && hero != null) hero.transform.position = _lyingSpot;
    }

    /// <summary>Lie down and stay there: for a dead character that somebody has picked.</summary>
    public void LieAway(HeroController hero) {
        Lie(hero);
        hero.transform.position = _lyingSpot;
        _dropping = false;
    }

    /// <summary>
    /// Physics and hit box as of a living hero, still flagged as dead: the game's respawn takes it from here.
    /// </summary>
    public void RiseForRespawn(HeroController hero) {
        Stand(hero);
        hero.cState.dead = true;
    }

    /// <summary>How far below a death in the air the ground may be for the cocoon to stay with it.</summary>
    private const float CocoonReach = 12f;

    /// <summary>How far below a marker in the air its ground may be.</summary>
    private const float MarkerReach = 30f;

    /// <summary>
    /// Where the body and its cocoon lie: ground on which somebody can stand beside them, as the cocoon has to be
    /// brought back there. In an ordinary room that is where the player died. Elsewhere it is below a marker of the
    /// room, so that a death in a pit, on spikes or in an arena does not put it out of reach.
    /// </summary>
    private SteelDeathPlace CocoonPlace(HeroController hero) {
        var gameManager = global::GameManager.instance;
        var area = gameManager.GetCurrentMapZone();
        var scene = gameManager.GetSceneNameString();
        var proxy = HeroCorpseMarkerProxy.Instance;
        if (proxy != null) {
            var target = (Vector2) proxy.TargetScenePos;
            // Of another room nothing is known here: who wakes there looks again
            if (proxy.TargetSceneName == scene && BodyGround(hero, target, CocoonReach) is { } under) target = under;
            return new SteelDeathPlace(proxy.TargetSceneName, target.x, target.y, area);
        }

        var fighting = _fightArea != null || InRealFight;
        Vector3? spot = null;
        var way = "death";
        if (!fighting && !hero.cState.hazardDeath && !hero.cState.swimming) {
            spot = BodyGround(hero, hero.transform.position, CocoonReach);
        }

        // On spikes, in water and the like: the safe ground she was last on, where the game would have put her back
        var before = PlayerData.instance.hazardRespawnLocation;
        if (spot == null && before != Vector3.zero && (!fighting || hero.cState.hazardDeath)) {
            way = "before_hazard";
            spot = BodyGround(hero, before, CocoonReach);
        }

        // The game's markers, the closest first; they often hang in the air
        if (spot == null) {
            way = "marker";
            var markers = UnityEngine.Object.FindObjectsByType<HeroCorpseMarker>(FindObjectsSortMode.None)
                                     .Select(m => m.Position)
                                     .OrderBy(p => Vector2.Distance(p, hero.transform.position));
            foreach (var marker in markers) {
                spot = BodyGround(hero, marker, MarkerReach);
                if (spot != null) break;
            }
        }

        if (spot == null) {
            way = "lying";
            spot = BodyGround(hero, _lyingSpot, CocoonReach) ?? RespawnSpot(hero);
        }

        var at = (Vector2) (spot ?? _lyingSpot);
        TestEventLog.Log("run_cocoon_place", ("way", way), ("fighting", fighting), ("x", at.x), ("y", at.y));
        return new SteelDeathPlace(scene, at.x, at.y, area);
    }

    /// <summary>
    /// The safe ground below a point, outside an arena that closes, if possible with room to stand beside it, so that
    /// it is not at an edge.
    /// </summary>
    private Vector3? BodyGround(HeroController hero, Vector2 from, float reach) {
        Vector3? first = null;
        foreach (var shift in new[] { 0f, -1f, 1f, -2f, 2f }) {
            var point = new Vector3(from.x + shift, from.y + 0.2f, hero.transform.position.z);
            if (SafeStandBelow(hero, point, reach) is not { } spot || !InRoom(spot) ||
                _fightArea is { } arena && arena.Contains(spot)) continue;

            first ??= spot;
            if (IsSafeStand(hero, spot + Vector3.left) || IsSafeStand(hero, spot + Vector3.right)) return spot;
        }

        return first;
    }
}
