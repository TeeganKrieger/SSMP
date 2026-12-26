// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using GlobalSettings;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// The looks of the lasting states of a player: maggots, frost and an imbued needle.
/// </summary>
internal class HeroStatus : AnimationEffect {
    [Flags]
    public enum Status : byte {
        None = 0,
        Maggoted = 1,
        Frost = 2,
        ImbuedFire = 4,
        ImbuedPoison = 8,
        SaltWater = 16,
        Salted = 32,
        SizzleAcid = 64,
        SizzleVoid = 128
    }

    private static HeroSilkAcid? _silkAcid;

    private static readonly int BlackThreadAmount = Shader.PropertyToID("_BlackThreadAmount");

    private const string MarkerPrefix = "SSMP Status ";

    /// <summary>
    /// How long a state is shown without being sent again. The owner repeats it every few seconds.
    /// </summary>
    private const float Lifetime = 7f;

    /// <summary>
    /// The states of the local hero.
    /// </summary>
    public static Status GetLocal(HeroController hero) {
        var status = Status.None;
        if (hero.cState.isMaggoted) {
            status |= Status.Maggoted;
        }

        if (hero.cState.inFrostRegion) {
            status |= Status.Frost;
        }

        var element = hero.NailImbuement ? hero.NailImbuement.GetCurrentElement(false) : NailElements.None;
        if (element is NailElements.Fire or NailElements.FireSalt) {
            status |= Status.ImbuedFire;
        } else if (element is NailElements.Poison or NailElements.PoisonSalt) {
            status |= Status.ImbuedPoison;
        }

        if (hero.cState.inSaltWater) {
            status |= Status.SaltWater;
        }

        if (hero.cState.isSalted) {
            status |= Status.Salted;
        }

        if (!_silkAcid) {
            _silkAcid = hero.GetComponent<HeroSilkAcid>();
        }

        if (_silkAcid && _silkAcid!.isInsideAnyRegion) {
            foreach (var sizzle in _silkAcid.sizzles) {
                if (sizzle.Value.InsideRegions.Count > 0) {
                    status |= sizzle.Key == HeroSilkAcid.SizzleTypes.Void ? Status.SizzleVoid : Status.SizzleAcid;
                }
            }
        }

        return status;
    }

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() => null;

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var status = effectInfo is { Length: 1 } ? (Status) effectInfo[0] : Status.None;
        var effects = GetPlayerEffects(playerObject);
        var hero = HeroController.instance;

        Set(effects, Status.Maggoted, status, marker => {
            marker.Flash = flash => flash.FlashingMaggot();
            marker.Particles(hero.maggotEffectPrefab);
        });
        Set(effects, Status.Frost, status, marker => {
            marker.Flash = flash => flash.FlashingFrosted();
            marker.Particles(hero.frostedEffect);
        });
        Set(effects, Status.ImbuedFire, status, marker => Imbue(marker, NailElements.Fire));
        Set(effects, Status.ImbuedPoison, status, marker => Imbue(marker, NailElements.Poison));
        Set(effects, Status.SaltWater, status, marker => marker.Flash = flash => flash.FlashingSalted());
        Set(effects, Status.Salted, status, marker => marker.Flash = flash => flash.FlashingSaltAntic());
        Set(effects, Status.SizzleAcid, status, marker => Sizzle(marker, HeroSilkAcid.SizzleTypes.Acid));
        Set(effects, Status.SizzleVoid, status, marker => Sizzle(marker, HeroSilkAcid.SizzleTypes.Void));
    }

    /// <summary>
    /// Standing in silk acid or void: its particles, and the yellow flashing or the black threads on the sprite.
    /// </summary>
    private static void Sizzle(StatusMarker marker, HeroSilkAcid.SizzleTypes type) {
        var silkAcid = HeroController.instance.GetComponent<HeroSilkAcid>();
        if (silkAcid) {
            var config = silkAcid.sizzleConfigs[(int) type];
            marker.Particles(config.LoopParticles);
        }

        if (type == HeroSilkAcid.SizzleTypes.Acid) {
            marker.Flash = flash => flash.Flash(
                new Color(246f / 255f, 239f / 255f, 108f / 255f), 0.7f, 0.1f, 0.01f, 0.1f, 0f, repeating: true, 0, 2);
        } else {
            marker.BlackThread = true;
        }
    }

    private static void Imbue(StatusMarker marker, NailElements element) {
        var config = HeroController.instance.NailImbuement.GetConfig(element);
        if (!config) {
            return;
        }

        var flashConfig = config.HeroFlashing;
        marker.Flash = flash => flash.Flash(flashConfig);
        marker.Particles(config.HeroParticles);
    }

    private static void Set(GameObject effects, Status one, Status all, Action<StatusMarker> setUp) {
        var name = MarkerPrefix + one;
        var existing = effects.FindGameObjectInChildren(name);

        if ((all & one) == 0) {
            if (existing) {
                existing!.name = "Removed";
                UnityEngine.Object.Destroy(existing);
            }

            return;
        }

        if (existing) {
            existing!.GetComponent<StatusMarker>().EndTime = Time.time + Lifetime;
            return;
        }

        var obj = new GameObject(name);
        obj.transform.SetParent(effects.transform, false);
        var marker = obj.AddComponent<StatusMarker>();
        marker.EndTime = Time.time + Lifetime;
        setUp(marker);
        marker.Begin(effects.transform.parent.gameObject);

        TestEventLog.Log(
            "remote_hero_status", ("player", effects.transform.parent.parent?.name), ("status", one.ToString()));
    }

    /// <summary>
    /// One state shown on a player: its flashing and particles end with this object.
    /// </summary>
    internal class StatusMarker : MonoBehaviour {
        public float EndTime;

        public Func<SpriteFlash, SpriteFlash.FlashHandle>? Flash;

        /// <summary>
        /// Whether the sprite is covered in the black threads of the void.
        /// </summary>
        public bool BlackThread;

        private tk2dSprite? _sprite;
        private SpriteFlash? _flash;
        private SpriteFlash.FlashHandle _handle;

        /// <summary>
        /// Add a copy of the particles of the state.
        /// </summary>
        public void Particles(Component? source) {
            if (!source) {
                return;
            }

            var copy = RemoteCopy.Create(source!.gameObject, transform);
            copy.transform.localPosition = Vector3.zero;
            var particles = copy.GetComponent<PlayParticleEffects>();
            if (particles) {
                particles.PlayParticleSystems();
            }
        }

        public void Begin(GameObject playerObject) {
            if (Flash != null && playerObject.TryGetComponent<SpriteFlash>(out var flash)) {
                _flash = flash;
                _handle = Flash(flash);
            }

            if (BlackThread && playerObject.TryGetComponent<tk2dSprite>(out var sprite)) {
                _sprite = sprite;
                sprite.EnableKeyword("BLACKTHREAD");
                sprite.SetFloat(BlackThreadAmount, 1f);
            }
        }

        private void Update() {
            if (Time.time >= EndTime) {
                Destroy(gameObject);
            }
        }

        private void OnDestroy() {
            if (_flash) {
                _flash!.CancelRepeatingFlash(_handle);
            }

            if (_sprite) {
                _sprite!.SetFloat(BlackThreadAmount, 0f);
                _sprite.DisableKeyword("BLACKTHREAD");
            }
        }
    }
}
