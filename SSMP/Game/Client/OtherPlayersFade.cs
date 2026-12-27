// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client;

/// <summary>
/// Makes the other players and their attacks see-through during a boss fight, as far as the own player wants it, so
/// that he finds himself in the crowd. Only the alpha of their sprites is scaled, in <c>LateUpdate</c> after animations
/// and effects have set it: materials, skins, flashes and name tags are not touched.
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

    /// <summary>The alpha each touched sprite has by itself, and the one that was last written to it.</summary>
    private readonly Dictionary<Component, (float Own, float Written)> _touched = new();

    /// <summary>How solid each player is shown right now.</summary>
    private readonly Dictionary<ushort, float> _shown = new();

    private readonly List<tk2dBaseSprite> _sprites = [];
    private readonly List<SpriteRenderer> _pictures = [];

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
        if (percent >= 100 && !_active) return;

        if (Time.unscaledTime >= _nextAsk) {
            _nextAsk = Time.unscaledTime + AskSeconds;
            _fight = percent < 100 && _inFight();
        }

        var wanted = _fight && percent < 100 ? Mathf.Clamp(percent, 0, 100) / 100f : 1f;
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
            if (attack != null) Apply(attack.gameObject, _loose);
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
            Apply(container, shown);
            solid &= shown >= 1f;
        }

        if (solid) Restore();
    }

    private void Apply(GameObject root, float factor) {
        root.GetComponentsInChildren(false, _sprites);
        foreach (var sprite in _sprites) {
            var color = sprite.color;
            if (Scale(sprite, ref color.a, factor)) sprite.color = color;
        }

        root.GetComponentsInChildren(false, _pictures);
        foreach (var picture in _pictures) {
            var color = picture.color;
            if (Scale(picture, ref color.a, factor)) picture.color = color;
        }
    }

    /// <summary>
    /// Scale the alpha of a sprite. An alpha that differs from the written one was set by the game and is its own.
    /// </summary>
    /// <returns>Whether the alpha has to be written.</returns>
    private bool Scale(Component sprite, ref float alpha, float factor) {
        var known = _touched.TryGetValue(sprite, out var state);
        // Colours of tk2d sprites may be kept with 8 bits
        var own = known && Mathf.Abs(alpha - state.Written) < 0.005f ? state.Own : alpha;
        if (!known && factor >= 1f) return false;

        var wanted = own * Mathf.Min(factor, 1f);
        _touched[sprite] = (own, wanted);
        if (Mathf.Approximately(alpha, wanted)) return false;

        alpha = wanted;
        return true;
    }

    /// <summary>
    /// Give every touched sprite its own alpha again, also the ones that are inactive by now.
    /// </summary>
    private void Restore() {
        foreach (var pair in _touched) {
            var (own, written) = pair.Value;
            switch (pair.Key) {
                case tk2dBaseSprite sprite when sprite != null && Mathf.Abs(sprite.color.a - written) < 0.005f:
                    sprite.color = new Color(sprite.color.r, sprite.color.g, sprite.color.b, own);
                    break;
                case SpriteRenderer picture when picture != null && Mathf.Abs(picture.color.a - written) < 0.005f:
                    picture.color = new Color(picture.color.r, picture.color.g, picture.color.b, own);
                    break;
            }
        }

        TestEventLog.Log("others_opacity", ("faded", false), ("sprites", _touched.Count));
        _touched.Clear();
        _shown.Clear();
        _loose = 1f;
        _active = false;
    }
}
