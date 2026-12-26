// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01: Syncs damage and active state of every damager in the entity, driven by the entity update loop
// 2026-12-21: The enabled state of damagers is synced too
// 2026-12-22: Damager updates no longer switch on the hidden original enemy or the client's enemy copy

using System.Linq;
using SSMP.Util;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// This component manages the damage that an entity deals to the player.
internal class DamageHeroComponent : EntityComponent {
    /// <summary>
    /// Damage components on the host object, in hierarchy order.
    /// </summary>
    private readonly DamageHero[] _hostDamageHeroes;

    /// <summary>
    /// Damage components on the client clone, in hierarchy order.
    /// </summary>
    private readonly DamageHero[] _clientDamageHeroes;

    /// <summary>
    /// Last replicated damage values, in hierarchy order.
    /// </summary>
    private readonly int[] _lastDamageDealt;

    /// <summary>
    /// Last replicated active states, in hierarchy order.
    /// </summary>
    private readonly bool[] _lastActive;

    /// <summary>
    /// Last replicated enabled states: FSMs switch the component off and on (burrowed, stunned, dashing).
    /// </summary>
    private readonly bool[] _lastEnabled;

    public DamageHeroComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject,
        DamageHero[]? hostDamageHeroes,
        DamageHero[]? clientDamageHeroes
    ) : base(netClient, entityId, gameObject) {
        _hostDamageHeroes = hostDamageHeroes ?? [];
        _clientDamageHeroes = clientDamageHeroes ?? [];
        _lastDamageDealt = _hostDamageHeroes.Select(damageHero => damageHero != null ? damageHero.damageDealt : 0)
                                            .ToArray();
        _lastActive = _hostDamageHeroes.Select(damageHero =>
            damageHero != null && damageHero.gameObject != null && damageHero.gameObject.activeSelf
        ).ToArray();
        _lastEnabled = _hostDamageHeroes.Select(damageHero => damageHero != null && damageHero.enabled).ToArray();
    }

    /// <summary>
    /// Callback method to check for damage hero updates.
    /// </summary>
    /// <inheritdoc />
    public override void OnUpdate() {
        if (IsControlled) {
            return;
        }

        if (GameObject.Host == null) {
            return;
        }

        var changed = false;
        for (var i = 0; i < _hostDamageHeroes.Length; i++) {
            var damageHero = _hostDamageHeroes[i];
            if (damageHero == null || damageHero.gameObject == null) {
                continue;
            }

            if (damageHero.enabled != _lastEnabled[i]) {
                _lastEnabled[i] = damageHero.enabled;
                changed = true;
                TestEventLog.Log(
                    "entity_damage_hero_enabled_sent",
                    ("ssmpId", EntityId), ("object", damageHero.name), ("enabled", damageHero.enabled)
                );
            }

            var damageDealt = damageHero.damageDealt;
            if (damageDealt == _lastDamageDealt[i]) {
                var active = damageHero.gameObject.activeSelf;
                if (active == _lastActive[i]) {
                    continue;
                }

                _lastActive[i] = active;
                changed = true;
                continue;
            }

            _lastDamageDealt[i] = damageDealt;
            _lastActive[i] = damageHero.gameObject.activeSelf;
            changed = true;
        }

        if (!changed) {
            return;
        }

        var data = new EntityNetworkData {
            Type = EntityComponentType.DamageHero
        };
        data.Packet.Write((byte) _hostDamageHeroes.Length);
        foreach (var damageHero in _hostDamageHeroes) {
            data.Packet.Write((byte) (damageHero != null ? damageHero.damageDealt : 0));
            data.Packet.Write(damageHero != null && damageHero.gameObject != null && damageHero.gameObject.activeSelf);
            data.Packet.Write(damageHero != null && damageHero.enabled);
        }

        SendData(data);
    }

    /// <inheritdoc />
    protected override void InitializeHost() {
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        var length = data.Packet.ReadByte();
        for (var i = 0; i < length; i++) {
            var damageDealt = data.Packet.ReadByte();
            var active = data.Packet.ReadBool();
            var enabled = data.Packet.ReadBool();
            if (i < _hostDamageHeroes.Length && _hostDamageHeroes[i] != null &&
                _hostDamageHeroes[i].gameObject != null) {
                _hostDamageHeroes[i].damageDealt = damageDealt;
                _hostDamageHeroes[i].enabled = enabled;
                SetOriginalActive(_hostDamageHeroes[i].gameObject, active);
            }

            if (i < _clientDamageHeroes.Length && _clientDamageHeroes[i] != null &&
                _clientDamageHeroes[i].gameObject != null) {
                _clientDamageHeroes[i].damageDealt = damageDealt;
                _clientDamageHeroes[i].enabled = enabled;
                // Not the copy itself: an enemy in a finished wave is on by itself and off through its parent, which
                // the copy does not have. Whether the copy shows is what the entity's own active updates say
                if (_clientDamageHeroes[i].gameObject != GameObject.Client) {
                    _clientDamageHeroes[i].gameObject.SetActive(active);
                }
            }
        }
    }

    /// <summary>
    /// Mirror the active state of a damager on the original. Never of the original itself: switching it on restarts
    /// its FSMs, which move and restyle it and draw it next to the copy (Karmelita in the background).
    /// </summary>
    private void SetOriginalActive(GameObject damager, bool active) {
        if (damager != GameObject.Host) {
            damager.SetActive(active);
            return;
        }

        if (active && !_originalKeptOffLogged) {
            _originalKeptOffLogged = true;
            TestEventLog.Log("entity_original_kept_off", ("ssmpId", EntityId), ("object", damager.name));
        }
    }

    /// <summary>Whether the kept off original was logged, so it is logged once.</summary>
    private bool _originalKeptOffLogged;

    /// <inheritdoc />
    public override void Destroy() {
    }
}
