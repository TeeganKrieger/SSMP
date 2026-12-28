// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-20: Pick the dash stab config by crest instead of fixed indices and handle a missing config
// 2026-12-27: The copied dash stab is made under an inactive parent, so that its attack script never subscribes

using SSMP.Internals;
using SSMP.Networking.Packet;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation.Effects;

/// <summary>
/// Animation effect class for a generic dash slash (when Hornet swings her nail whilst sprinting when having Hunter,
/// Witch, or Architect crest equipped.
/// </summary>
internal class DashSlash : SlashBase {
    /// <summary>
    /// The dash slash type for the dash slash animation effect.
    /// </summary>
    private readonly DashSlashType _dashSlashType;

    /// <summary>
    /// Construct the dash slash animation effect for the given dash slash type.
    /// </summary>
    /// <param name="dashSlashType">The dash slash type.</param>
    public DashSlash(DashSlashType dashSlashType) {
        _dashSlashType = dashSlashType;
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (effectInfo == null || effectInfo.Length < 1) {
            Logger.Error("Could not get null or empty effect info for DashAttack");
            return;
        }
        
        var packet = new Packet(effectInfo);
        var slashEffects = packet.ReadBitFlag<SlashEffect>();

        var sprintFsm = HeroController.instance.sprintFSM;

        if (crestType.IsHunter() || crestType is CrestType.Witch or CrestType.Cursed or CrestType.Cloakless) {
            DashStabNailAttack? dashStabNailAttackPrefab;

            // Cursed has no dash stab of its own and reuses the Witch config
            var configCrest = crestType == CrestType.Cursed ? CrestType.Witch : crestType;
            if (!AnimationUtil.GetConfigsFromCrestType(configCrest, out var configGroup, out _) ||
                configGroup == null) {
                Logger.Warn($"Could not get config group for DashSlash animation effect, crest: {crestType}");
                return;
            }

            if (crestType.IsHunter() || crestType is CrestType.Cloakless) {
                dashStabNailAttackPrefab = configGroup.DashStab?.GetComponent<DashStabNailAttack>();
            } else {
                var dashStabParent = configGroup.DashStab;
                if (dashStabParent == null) {
                    Logger.Warn("Dash Stab Parent is null for DashSlash animation effect for Witch crest");
                    return;
                }
                
                if (_dashSlashType == DashSlashType.Witch1) {
                    dashStabNailAttackPrefab = dashStabParent
                        .FindGameObjectInChildren("Dash Stab 1")?
                        .GetComponent<DashStabNailAttack>();
                } else if (_dashSlashType == DashSlashType.Witch2) {
                    dashStabNailAttackPrefab = dashStabParent
                        .FindGameObjectInChildren("Dash Stab 2")?
                        .GetComponent<DashStabNailAttack>();
                } else {
                    Logger.Warn("DashSlashType for DashSlash animation effect is incompatible for Witch crest");
                    return;
                }
            }

            if (dashStabNailAttackPrefab == null) {
                Logger.Warn("Prefab for DashStabNailAttack is null for DashSlash animation effect");
                return;
            }

            var playerAttacks = playerObject.FindGameObjectInChildren("Attacks");
            if (playerAttacks == null) {
                Logger.Warn("Player object does not have player attacks child, cannot play dash slash");
                return;
            }

            var slashParent = new GameObject("Dash Slash Parent");
            slashParent.transform.SetParent(playerAttacks.transform);
            slashParent.SetActive(false);
            slashParent.transform.localPosition = Vector3.zero;
            slashParent.transform.localScale = Vector3.one;

            var slashObj = Object.Instantiate(dashStabNailAttackPrefab.gameObject, slashParent.transform);

            var dashStab = slashObj.GetComponent<DashStabNailAttack>();
            var poly = slashObj.GetComponent<PolygonCollider2D>();
            var mesh = slashObj.GetComponent<MeshRenderer>();
            var anim = slashObj.GetComponent<tk2dSpriteAnimator>();
            var scale = dashStab.scale;

            var imbuedAnim = dashStab.imbuedSlashAnim;
            if (imbuedAnim) {
                // Hidden by the attack's Awake, which never runs on this copy
                var imbuedMesh = imbuedAnim.GetComponent<MeshRenderer>();
                if (imbuedMesh) imbuedMesh.enabled = false;
            }

            var clashTink = slashObj.transform.Find("Clash Tink");
            if (clashTink && clashTink.GetComponent<PolygonCollider2D>() is { } clashPoly && clashPoly) {
                clashPoly.enabled = false;
            }

            // Before the copy wakes up: the attack script subscribes to the damager for the own hero, whom a copy has
            // not got
            Object.DestroyImmediate(dashStab);
            slashParent.SetActive(true);

            // Play frame 0 of animator
            anim.PlayFromFrame(0);

            // Enable polygon collider
            poly.enabled = true;
            // Enable mesh renderer
            mesh.enabled = true;

            // OnSlashStarting
            var longclaw = slashEffects.Contains(SlashEffect.Longclaw);
            ApplyLongclawMultiplier(longclaw, SlashType.Dash, slashObj, scale);
            
            if (ServerSettings.IsPvpEnabled && ShouldDoDamage) {
                AddDamageHeroComponent(slashObj, ServerSettings.NeedleDamage);
            }

            FixRemoteAttack(slashObj);

            // TODO: Nail imbuement (see OnPlaySlash in NailAttackBase.cs)
            
            // Activate game object in ActivateGameObject action in "Witch?" state

            slashParent.DestroyAfterTime(0.2f);
        } else if (crestType == CrestType.Architect) {
            // Play the animation from SlashBase, given that the Sprint FSM calls StartSlash for the Architect crest
            Play(playerObject, SlashType.Dash, crestType, slashEffects);
            
            // TODO: Add charged dash stab/slash, see alternative states in Sprint FSM for Architect/Toolmaster
            var playAudioEvent = sprintFsm.GetFirstAction<PlayAudioEvent>("Drill Attack Unch");

            AudioUtil.PlayAudio(playAudioEvent, playerObject);
        }
    }

    /// <inheritdoc/>
    protected override NailAttackBase? GetNailAttackBase(
        SlashType type, 
        CrestType crestType, 
        bool isInBeastRageMode, 
        HeroController.ConfigGroup configGroup,
        HeroController.ConfigGroup? overrideGroup
    ) {
        if (crestType == CrestType.Architect) {
            return GetPropertyFromConfigGroup(
                configGroup, 
                overrideGroup, 
                group => GetNailAttackBaseComponentFromObject(group.DashStab)
            );
            // TODO: Add charged dash stab/slash, see alternative states in Sprint FSM for Architect/Toolmaster
        }
        return base.GetNailAttackBase(type, crestType, isInBeastRageMode, configGroup, overrideGroup);
    }

    /// <summary>
    /// Enumeration of dash slash types.
    /// </summary>
    public enum DashSlashType {
        /// <summary>
        /// Shared type used for both Hunter and Architect crests.
        /// </summary>
        Shared,
        Witch1,
        Witch2
    }
}
