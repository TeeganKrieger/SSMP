// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Game.Client.Ending;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// Sequences hide the hero (an arrival by lift shows a stand-in) and count on reaching their end. In a session one can
/// be left mid-way, so a player who has had full control for <see cref="StuckSeconds"/> with a hidden hero sees her
/// again. Everything that hides her on purpose (benches, rides, watching, cutscenes, endings) is left alone: those
/// also take the control.
/// </summary>
internal static class HeroShownGuard {
    private const float StuckSeconds = 2f;

    private static float _since = -1f;
    private static float _nextCheck;

    public static void Register() {
        _since = -1f;
        MonoBehaviourUtil.Instance.OnUpdateEvent += Tick;
    }

    public static void Deregister() => MonoBehaviourUtil.Instance.OnUpdateEvent -= Tick;

    private static void Tick() {
        if (Time.unscaledTime < _nextCheck) return;

        _nextCheck = Time.unscaledTime + 0.25f;

        var hero = HeroController.SilentInstance;
        var renderer = hero == null ? null : hero.GetComponent<MeshRenderer>();
        if (renderer == null || renderer.enabled || !InvulnerabilityWatch.HasFullControl(hero!) ||
            PlayerData.instance.atBench || EndingSync.InSequence || InGameCutsceneInfo.IsInCutscene) {
            _since = -1f;
            return;
        }

        if (_since < 0f) {
            _since = Time.unscaledTime;
            return;
        }

        if (Time.unscaledTime - _since < StuckSeconds) return;

        _since = -1f;
        renderer.enabled = true;
        TestEventLog.Log("hero_shown_again", ("scene", SceneUtil.GetCurrentSceneName()));
    }
}
