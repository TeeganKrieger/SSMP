// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using GlobalEnums;
using UnityEngine;

namespace SSMP.Game.Client.Spectate;

/// <summary>
/// Where the own hero is while its player watches someone anywhere: far outside every room, where the game itself puts
/// a hero that has no entrance, without physics, so that it touches no trigger, enemy, hazard, gate or camera zone,
/// and without control. It is not switched off: the game and its rooms keep using the object.
/// </summary>
internal class SpectatorHero {
    public static readonly Vector2 Spot = new(-20000f, 20000f);

    private GameObject? _protected;

    /// <summary>Put the hero away. Every frame, as loading a room gives the hero much of it back.</summary>
    public void Hold() {
        var hero = HeroController.SilentInstance;
        if (hero == null) return;

        if (_protected != hero.gameObject) {
            Unprotect();
            _protected = hero.gameObject;
            // Against damage that a script deals without any contact
            HeroInvincibilitySource.Add((Object) _protected);
        }

        hero.IgnoreInput();
        hero.controlReqlinquished = true;
        hero.AffectedByGravity(false);
        hero.SetDamageMode(DamageMode.NO_DAMAGE);
        // The check for a hero that fell out of the room
        hero.tilemapTestActive = false;
        hero.rb2d.linearVelocity = Vector2.zero;
        hero.rb2d.simulated = false;
        var at = hero.transform.position;
        hero.transform.position = new Vector3(Spot.x, Spot.y, at.z);
    }

    /// <summary>
    /// Give the hero its physics back. It stays where it is, without gravity and control, until the room that is loaded
    /// next puts it somewhere.
    /// </summary>
    public void Release() {
        var hero = HeroController.SilentInstance;
        if (hero != null) {
            hero.rb2d.simulated = true;
            hero.SetDamageMode(DamageMode.FULL_DAMAGE);
        }

        Unprotect();
    }

    private void Unprotect() {
        if (_protected is not null) HeroInvincibilitySource.Remove((Object) _protected);
        _protected = null;
    }
}
