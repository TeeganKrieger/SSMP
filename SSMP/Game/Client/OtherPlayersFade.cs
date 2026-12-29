// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client;

/// <summary>
/// Makes the other players and their attacks see-through during a boss fight, as far as the own player wants it, so
/// that he finds himself in the crowd. Only the alpha of their sprites and new particles is scaled, in <c>LateUpdate</c>
/// after animations and effects have set it: materials, skins and name tags are not touched. What their hits make at
/// the enemy is <see cref="HitEffectFade"/>'s.
/// </summary>
internal class OtherPlayersFade : MonoBehaviour {
    /// <summary>Seconds for a fade from solid to gone.</summary>
    private const float FadeSeconds = 0.6f;

    /// <summary>How often it is asked whether a fight runs.</summary>
    private const float AskSeconds = 0.25f;

    private Func<int> _percent = null!;
    private Func<bool> _inFight = null!;
    private Func<bool> _isDown = null!;
    private Func<ushort, bool> _keepSolid = null!;
    private Dictionary<ushort, ClientPlayerData> _players = null!;

    /// <summary>How solid the effects of another player's hit are right now, 1 outside of fights and for the downed.</summary>
    public static float HitFactor { get; private set; } = 1f;

    private readonly AlphaFade _fade = new();

    /// <summary>How solid each player is shown right now.</summary>
    private readonly Dictionary<ushort, float> _shown = new();

    /// <summary>How solid the attacks are that are not part of a player object.</summary>
    private float _loose = 1f;

    private bool _fight;
    private float _nextAsk;
    private bool _active;

    private static readonly RateLimitedEventLog Failed = new("others_opacity_failed", 20);

    /// <summary>
    /// Create the object that does the fading.
    /// </summary>
    /// <param name="players">The other players.</param>
    /// <param name="percent">How solid the own player wants to see them in a fight, 100 is not faded.</param>
    /// <param name="inFight">Whether a boss fight runs where the own player is.</param>
    /// <param name="isDown">Whether the own player is down and watching.</param>
    /// <param name="keepSolid">Whether a player must stay solid: the watched one, or a body to be found.</param>
    public static void Create(
        Dictionary<ushort, ClientPlayerData> players, Func<int> percent, Func<bool> inFight, Func<bool> isDown,
        Func<ushort, bool> keepSolid
    ) {
        var holder = new GameObject("SSMP_OtherPlayersFade");
        Object.DontDestroyOnLoad(holder);
        var fade = holder.AddComponent<OtherPlayersFade>();
        fade._players = players;
        fade._percent = percent;
        fade._inFight = inFight;
        fade._isDown = isDown;
        fade._keepSolid = keepSolid;
        HitEffectFade.Register();
    }

    private void LateUpdate() {
        try {
            Step();
        } catch (Exception e) {
            Failed.Log(("error", e.ToString()));
        }
    }

    private void Step() {
        var percent = _percent();
        if (percent >= 100 && !_active) {
            HitFactor = 1f;
            return;
        }

        if (Time.unscaledTime >= _nextAsk) {
            _nextAsk = Time.unscaledTime + AskSeconds;
            _fight = percent < 100 && _inFight();
        }

        var wanted = _fight && percent < 100 ? Mathf.Clamp(percent, 0, 100) / 100f : 1f;
        HitFactor = _isDown() ? 1f : wanted;
        if (!_active) {
            if (wanted >= 1f) return;

            _active = true;
            TestEventLog.Log("others_opacity", ("faded", true), ("percent", percent));
        }

        // A frame that hangs must not do the whole fade at once
        var step = Mathf.Min(Time.unscaledDeltaTime, 1f / 30f) / FadeSeconds;
        var solid = wanted >= 1f;

        // Attacks apart from their player cannot be told apart, so none is faded while one of them is watched
        var loose = _isDown() ? 1f : wanted;
        _loose = Mathf.MoveTowards(_loose, loose, step);
        solid &= _loose >= 1f;
        foreach (var attack in RemoteAttackComponent.Live) {
            if (attack == null) continue;

            // With PvP an attack can hurt: what has to be dodged stays solid
            var hurts = _loose < 1f && attack.GetComponentInChildren<DamageHero>(true) != null;
            _fade.Apply(attack.gameObject, hurts ? 1f : _loose);
        }

        // After the attacks: what is part of a player object goes with that player
        foreach (var player in _players.Values) {
            var container = player.PlayerContainer;
            if (container == null || !player.IsInLocalScene) {
                _shown.Remove(player.Id);
                continue;
            }

            if (!_shown.TryGetValue(player.Id, out var shown)) shown = 1f;
            shown = Mathf.MoveTowards(shown, _keepSolid(player.Id) ? 1f : wanted, step);
            _shown[player.Id] = shown;
            _fade.Apply(container, shown);
            solid &= shown >= 1f;
        }

        if (solid) Restore();
    }

    /// <summary>
    /// Give every touched sprite its own alpha again, also the ones that are inactive by now.
    /// </summary>
    private void Restore() {
        TestEventLog.Log("others_opacity", ("faded", false), ("sprites", _fade.Count));
        _fade.Restore();
        _shown.Clear();
        _loose = 1f;
        _active = false;
    }
}
