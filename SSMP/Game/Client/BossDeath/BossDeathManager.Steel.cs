// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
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

    /// <summary>
    /// Where the cocoon lies. In an ordinary room, on solid ground, that is where the player died. Elsewhere it is where
    /// the game would leave its own (as <c>HeroController.Die</c> chooses it): at a marker of the room, so that a death
    /// in a pit, on spikes or in an arena does not put it out of reach.
    /// </summary>
    private SteelDeathPlace CocoonPlace(HeroController hero) {
        var gameManager = global::GameManager.instance;
        var area = gameManager.GetCurrentMapZone();
        var proxy = HeroCorpseMarkerProxy.Instance;
        if (proxy != null) {
            var target = proxy.TargetScenePos;
            return new SteelDeathPlace(proxy.TargetSceneName, target.x, target.y, area);
        }

        var scene = gameManager.GetSceneNameString();
        var fighting = _fightArea != null || _teleportManager.IsInBossFight;
        if (!fighting && !hero.cState.hazardDeath && !hero.cState.swimming &&
            SafeStandBelow(hero, hero.transform.position, CocoonReach) is { } spot) {
            TestEventLog.Log("run_cocoon_place", ("way", "death"), ("x", spot.x), ("y", spot.y));
            return new SteelDeathPlace(scene, spot.x, spot.y, area);
        }

        var closest = HeroCorpseMarker.GetClosest(hero.transform.position);
        var at = closest != null ? closest.Position : (Vector2) _lyingSpot;
        TestEventLog.Log(
            "run_cocoon_place", ("way", closest != null ? "marker" : "lying"), ("fighting", fighting), ("x", at.x),
            ("y", at.y)
        );
        return new SteelDeathPlace(scene, at.x, at.y, area);
    }
}
