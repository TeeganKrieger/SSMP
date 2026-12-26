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
/// death that would cost the save. In a boss fight with others alive the player goes down as always; what is left is
/// reported to the run.
/// </summary>
internal partial class BossDeathManager {
    /// <summary>Whether the loaded character belongs to a Steel Soul world.</summary>
    public Func<bool>? SteelSoulWorld;

    /// <summary>The rule of the world: a won boss fight gets the downed up.</summary>
    public Func<bool>? SteelGetsUp;

    /// <summary>The player is dead in the run: place of the cocoon and why, for the log.</summary>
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

    /// <summary>Dead at once: the fall as when going down, then the run watches.</summary>
    private IEnumerator DieForTheRun(HeroController hero) {
        _heldFrame = Time.frameCount;
        _placed = false;
        SteelDeathPlace place;
        try {
            Lie(hero);
            place = CocoonPlace(hero);
        } catch (Exception e) {
            Logger.Error($"Could not lay down a dead player:\n{e}");
            var at = hero.transform.position;
            place = new SteelDeathPlace(SceneUtil.GetCurrentSceneName(), at.x, at.y, "");
        }

        var run = ++_show;
        var manager = global::GameManager.instance;
        var start = Time.unscaledTime;
        bool GoOn() {
            _heldFrame = Time.frameCount;
            return run == _show && !manager.isPaused && Time.unscaledTime - start < ShowLimit;
        }

        // Reported and saved before the show: a quit during the fall must not find a living character
        SteelDied?.Invoke(place, "died");

        TestEventLog.Log("run_fall", ("scene", place.Scene));
        if (_dropping) MonoBehaviourUtil.Instance.StartCoroutine(Drop(hero, GoOn));
        var fall = FallDown(hero, DownShow.Used, GoOn);
        while (fall.MoveNext()) yield return fall.Current;
        while (_dropping && GoOn()) yield return null;
        if (run == _show && hero != null) {
            hero.transform.position = _lyingSpot;
            hero.GetComponent<HeroAnimationController>().PlayClipForced("Prostrate");
            for (var time = 0f; time < LyingSeconds && GoOn(); time += Time.deltaTime) yield return null;
        }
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

    /// <summary>
    /// Where the game would leave its cocoon: at a marker of the room, so that a death in a pit or lava does not put it
    /// out of reach (as <c>HeroController.Die</c> chooses it).
    /// </summary>
    private SteelDeathPlace CocoonPlace(HeroController hero) {
        var gameManager = global::GameManager.instance;
        var area = gameManager.GetCurrentMapZone();
        var proxy = HeroCorpseMarkerProxy.Instance;
        if (proxy != null) {
            var target = proxy.TargetScenePos;
            return new SteelDeathPlace(proxy.TargetSceneName, target.x, target.y, area);
        }

        var closest = HeroCorpseMarker.GetClosest(hero.transform.position);
        var at = closest != null ? closest.Position : (Vector2) _lyingSpot;
        return new SteelDeathPlace(gameManager.GetSceneNameString(), at.x, at.y, area);
    }
}
