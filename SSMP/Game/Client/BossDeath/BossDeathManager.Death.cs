// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Animation;
using SSMP.Game.Client.Spectate;
using SSMP.Util;
using UnityEngine;
using AnimationClip = SSMP.Animation.AnimationClip;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// The game's own death animation and sound on the own hero, without the death: only the object of the death sequence is
/// shown. Everything a death costs is done by <c>HeroController.Die</c> and <c>GameManager.PlayerDead</c>, which do not
/// run.
/// </summary>
internal partial class BossDeathManager {
    /// <summary>The bounds of how long the sequence is shown before the screen goes dark.</summary>
    private const float LeastDeathSeconds = 2f, MostDeathSeconds = 5f;

    private static bool _deathLogged;

    /// <summary>The own death has been shown already: the game's death of a lost fight needs no second one.</summary>
    private bool _deathShown;

    /// <summary>The object of the own death sequence, while it is there.</summary>
    private GameObject? _deathBody;

    /// <summary>Whether the body of the own death is still to be seen.</summary>
    public bool DeathBodyThere => _deathBody != null;

    /// <summary>How long a death is seen: from the blow until the body is gone.</summary>
    public static float DeathSeconds() {
        var hero = HeroController.SilentInstance;
        var sequence = hero == null || hero.heroDeathPrefab == null
            ? null
            : hero.heroDeathPrefab.GetComponent<HeroDeathSequence>();
        var shown = sequence == null ? MostDeathSeconds
            : Mathf.Clamp(sequence.DeathWait, LeastDeathSeconds, MostDeathSeconds);
        // And the fade to black after it
        return shown + 0.8f;
    }

    /// <summary>Whether the death of now has been shown, once.</summary>
    public bool TakeDeathShown() {
        var shown = _deathShown;
        _deathShown = false;
        return shown;
    }

    /// <summary>Play the death sequence at a place. The hero is not drawn from then on.</summary>
    public IEnumerator PlayDeath(HeroController hero, HeroController.DeathTypes type, Vector3 at, Func<bool> goOn) {
        GameObject? shown = null;
        var seconds = MostDeathSeconds;
        try {
            shown = SpawnDeath(hero, type, at);
            _deathBody = shown;
            if (shown != null) {
                hero.GetComponent<MeshRenderer>().enabled = false;
                var sequence = shown.GetComponent<HeroDeathSequence>();
                if (sequence != null) seconds = Mathf.Clamp(sequence.DeathWait, LeastDeathSeconds, MostDeathSeconds);
                if (hero.vibrationCtrl) hero.vibrationCtrl.PlayHeroDeath();
            }
        } catch (Exception e) {
            Logger.Error($"Could not show the death:\n{e}");
        }

        TestEventLog.Log("death_shown", ("object", shown == null ? null : shown.name), ("seconds", seconds));
        if (shown == null) yield break;

        // The sequence ends in black of its own, which goes away with its object: the screen's black takes over while
        // that still covers everything. Its own fades of the screen are off (see Defuse)
        var anim = shown.GetComponentsInChildren<PlayMakerFSM>(true).FirstOrDefault(f => f.FsmName == "Hero Death Anim");
        var covered = false;
        var longest = anim == null ? seconds : MostDeathSeconds;
        for (var time = 0f; time < longest && !covered && goOn(); time += Time.deltaTime) {
            covered = shown == null || !shown.activeInHierarchy ||
                      anim != null && anim.ActiveStateName is "Fade Down" or "Ended";
            if (!covered) yield return null;
        }

        if (covered && goOn()) Watching.Fade(Color.black, 0f);

        // What the sequence may have done to the camera and the display
        try {
            global::GameManager.instance.cameraCtrl.StopFreeze(true);
            GameCameras.instance.HUDIn();
        } catch (Exception e) {
            Logger.Warn($"Could not restore the view after the death: {e.Message}");
        }

        // Still there while the screen goes dark
        if (shown != null) Object.Destroy(shown, 1f);
    }

    private static GameObject? SpawnDeath(HeroController hero, HeroController.DeathTypes type, Vector3 at) {
        var prefab = type switch {
            HeroController.DeathTypes.Frost => hero.heroDeathFrostPrefab,
            HeroController.DeathTypes.Salt => hero.heroDeathSaltPrefab,
            _ => PlayerData.instance.IsAnyCursed && hero.heroDeathCursedPrefab
                ? hero.heroDeathCursedPrefab
                : hero.heroDeathPrefab
        };
        if (!prefab) return null;

        var holder = new GameObject("SSMP Death Holder");
        holder.SetActive(false);
        try {
            var made = Object.Instantiate(prefab, holder.transform);
            made.name = "SSMP " + prefab.name;
            // Before anything of it wakes up
            Defuse(made);
            made.transform.SetParent(null, false);
            made.transform.position = at;
            made.transform.localScale = hero.transform.localScale.MultiplyElements(prefab.transform.localScale);
            made.SetActive(true);
            var animator = made.GetComponent<tk2dSpriteAnimator>();
            if (animator) animator.Library = hero.GetComponent<HeroAnimationController>().animator.Library;
            return made;
        } finally {
            Object.Destroy(holder);
        }
    }

    /// <summary>
    /// Switch off the actions of the sequence that would reach past what it shows: player data, saving, scenes and fades
    /// of the whole screen (the run fades itself, and nothing would lift the game's). Logged once, with what is off.
    /// </summary>
    private static void Defuse(GameObject made) {
        var described = new List<string>();
        foreach (var fsm in made.GetComponentsInChildren<PlayMakerFSM>(true)) {
            try {
                foreach (var state in fsm.FsmStates) {
                    var names = new List<string>();
                    foreach (var action in state.Actions) {
                        var name = action.GetType().Name;
                        var said = action switch {
                            SendEventByName send => send.sendEvent?.Value,
                            _ => null
                        };
                        var off = name.StartsWith("SetPlayerData") || name.StartsWith("PlayerDataIntAdd") ||
                                  name.StartsWith("IncrementPlayerData") || name.Contains("SaveGame") ||
                                  name.Contains("SceneTransition") || name.Contains("LoadScene") ||
                                  name.Contains("ScreenFade") ||
                                  said?.IndexOf("FADE", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (off) action.Enabled = false;
                        names.Add(name + (said == null ? "" : $"({said})") + (off ? " OFF" : ""));
                    }

                    described.Add($"{fsm.FsmName}/{state.Name}: {string.Join(", ", names)}");
                }
            } catch (Exception e) {
                Logger.Warn($"Could not look at the death sequence: {e.Message}");
            }
        }

        if (_deathLogged) return;

        _deathLogged = true;
        foreach (var line in described) TestEventLog.Log("death_fsm", ("state", line));
    }

    /// <summary>
    /// Dying at once while others fight on: the game's death animation, then watching them under a short black.
    /// </summary>
    private IEnumerator ShowDying(HeroController hero, string scene, HeroController.DeathTypes type, Vector3 at) {
        var run = ++_show;
        _deathShown = true;
        bool GoOn() => run == _show && !IsAtMenu();

        if (_netClient.IsConnected) {
            _netClient.UpdateManager.UpdatePlayerAnimation(AnimationClip.Death, 0, [(byte) type]);
        }

        var death = PlayDeath(hero, type, at, GoOn);
        while (death.MoveNext()) yield return death.Current;
        if (!GoOn()) yield break;

        TestEventLog.Log("downed_show", ("step", "black"));
        Darken();
        for (var time = 0f; time < FadeSeconds && GoOn(); time += Time.deltaTime) yield return null;
        if (!GoOn()) yield break;

        Place();
        hero.GetComponent<MeshRenderer>().enabled = false;
        _snapCamera = true;
        _watchNow = true;
        yield return null;
        if (!GoOn()) yield break;

        TestEventLog.Log("downed_show", ("step", "watch"), ("scene", scene));
        Lighten();
    }
}
