// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Curated registry of which <see cref="EntityType"/>s are bosses. The entity registry and the game's
/// <see cref="HealthManager"/> have no reliable "is boss" flag, so this list is maintained by hand from the canonical
/// boss names in <see cref="EntityType"/>. Multi-part bosses (e.g. <see cref="EntityType.GreatConchflies"/>) count each
/// registered part as a boss. Entity types that are not in the entity registry yet are simply never matched.
/// </summary>
internal static class BossRegistry {
    /// <summary>
    /// The set of entity types that are bosses.
    /// </summary>
    private static readonly HashSet<EntityType> BossTypes = [
        EntityType.MossMother,
        EntityType.BellBeast,
        EntityType.SavageBeastfly,
        EntityType.ForebrothersSignisAndGron,
        EntityType.FourthChorus,
        EntityType.SkullTyrant,
        EntityType.GurrTheOutcast,
        EntityType.LastClaw,
        EntityType.SkarrsingerKarmelita,
        EntityType.Moorwing,
        EntityType.FatherOfTheFlame,
        EntityType.Crawfather,
        EntityType.DisgracedChefLugoli,
        EntityType.GroalTheGreat,
        EntityType.SisterSplinter,
        EntityType.ShrineGuardianSeth,
        EntityType.Nyleth,
        EntityType.LastJudge,
        EntityType.GreatConchflies,
        EntityType.RagingConchfly,
        EntityType.CrustKingKhann,
        EntityType.WatcherAtTheEdge,
        EntityType.Voltvyrm,
        EntityType.SecondSentinel,
        EntityType.TheUnravelled,
        EntityType.CogworkDancers,
        EntityType.Trobbio,
        EntityType.TormentedTrobbio,
        EntityType.Broodmother,
        EntityType.PlasmifiedZango,
        EntityType.Palestag,
        EntityType.CloverDancers,
        EntityType.GargantGloom,
        EntityType.SummonedSaviour,
        EntityType.BellEater,
        EntityType.Shakra,
        EntityType.GarmondAndZaza,
        EntityType.LostGarmond,
        EntityType.Pinstress,
        EntityType.Widow,
        EntityType.FirstSinner,
        EntityType.Phantom,
        EntityType.Lace,
        EntityType.GrandMotherSilk,
        EntityType.LostLace,
        EntityType.BayPirateBoss,
        EntityType.BayGullHuge,
        EntityType.BayPirateHulkKelp,
        EntityType.BlueAngel,
        EntityType.BlueWhale
    ];

    /// <summary>
    /// Synced with the care of a boss, but fought like any enemy: they shut nobody in, and the game gives them neither
    /// a title card nor a defeat flag (docs/design/entity-coverage.md, "Which fights are boss fights").
    /// </summary>
    private static readonly HashSet<EntityType> MiniBosses = [EntityType.GargantGloom];

    /// <summary>
    /// What bosses throw, by the start of the object's name: the prefabs their scripts spawn (from scene dumps, the
    /// Moorwing sickle from a test run). No effects, and nothing of a boss that only fights behind doors is needed.
    /// </summary>
    private static readonly Dictionary<EntityType, string[]> Thrown = new() {
        { EntityType.Moorwing, ["Vampire Gnat Sickle"] },
        { EntityType.Widow, ["Spinner_vertical_slash", "Spinner AtkBell", "Spinner BellShot"] },
        { EntityType.DisgracedChefLugoli, ["Chef Maggot Blob"] },
        { EntityType.RagingConchfly, ["Conch Projectile"] },
        { EntityType.GreatConchflies, ["Conch Projectile"] },
        { EntityType.FatherOfTheFlame, ["Wisp Fireball"] },
        {
            EntityType.GroalTheGreat,
            ["Swamp Shaman Fireball", "Swamp Shaman Projectile", "Swamp Bounce Pod Explosion Shaman"]
        },
        { EntityType.TormentedTrobbio, ["Trobbio Cross Bomb", "Tormented Trobbio Tornado", "Delayed Pop Explosion Trobbio"] },
        { EntityType.BayPirateHulkKelp, ["Bay Kelp Jelly Bomb", "Bay Jelly Tiny"] }
    };

    /// <summary>Whether an object with this name is one that the boss throws.</summary>
    public static bool Throws(EntityType type, string objectName) =>
        Thrown.TryGetValue(type, out var names) &&
        System.Array.Exists(names, name => objectName.StartsWith(name, System.StringComparison.Ordinal));

    /// <summary>
    /// Has a boss's type by its name and health of its own, but is no body of it: Sister Splinter's spikes stay as they
    /// are when she dies, and would hold up her death for good.
    /// </summary>
    public static bool IsBossHazard(EntityType type, string objectName) =>
        type == EntityType.SisterSplinter && objectName.StartsWith("Splinter Queen Spike", System.StringComparison.Ordinal);

    /// <summary>
    /// Whether the given entity type is a boss.
    /// </summary>
    /// <param name="type">The entity type.</param>
    /// <returns>True if the type is a boss, false otherwise.</returns>
    public static bool IsBoss(EntityType type) {
        return BossTypes.Contains(type);
    }

    /// <summary>
    /// Whether a fight with the type is a boss fight: going down, watching, joining, health by the boss factor.
    /// </summary>
    public static bool IsFoughtAsBoss(EntityType type) => IsBoss(type) && !MiniBosses.Contains(type);

    /// <summary>
    /// Whether the entity is a boss that can be fought here. Some types are also met as helpers without any health
    /// (Shakra in the gauntlet of Hunter's March).
    /// </summary>
    public static bool IsFightableBoss(Entity entity) =>
        IsFoughtAsBoss(entity.Type) && (LivesWithoutHealth(entity.Type) || entity.Object.Host != null &&
            entity.Object.Host.GetComponentInChildren<HealthManager>(true) != null);

    /// <summary>Whether a boss leaves the space between its arena's doors as part of its fight.</summary>
    public static bool FightsBeyondGates(EntityType type) =>
        type is EntityType.BellEater or EntityType.FourthChorus or EntityType.GreatConchflies
            or EntityType.RagingConchfly;

    /// <summary>Whether a boss that has no <see cref="HealthManager"/> of its own still lives.</summary>
    public static bool LivesWithoutHealth(EntityType type) =>
        // Father of the Flame: his arms count their hits in FSMs. He lives until his flag is set
        type == EntityType.FatherOfTheFlame && PlayerData.instance != null &&
        !PlayerData.instance.GetBool("defeatedWispPyreEffigy");

    /// <summary>
    /// Whether the given entity is a boss that is currently alive and active in the scene, from the perspective of
    /// the local client (host object when scene host, client copy otherwise).
    /// </summary>
    /// <param name="entity">The entity to check.</param>
    /// <param name="isSceneHost">Whether the local player is the scene host.</param>
    /// <returns>True if the entity is a living, active boss.</returns>
    public static bool IsLivingActiveBoss(Entity entity, bool isSceneHost) {
        if (!IsFoughtAsBoss(entity.Type)) {
            return false;
        }

        var gameObject = isSceneHost ? entity.Object.Host : entity.Object.Client;
        if (gameObject == null || !gameObject.activeInHierarchy ||
            entity.Type == EntityType.SisterSplinter && IsBossHazard(entity.Type, gameObject.name)) {
            return false;
        }

        var healthManager = gameObject.GetComponent<HealthManager>();
        return healthManager != null
            ? healthManager.hp > 0 && !healthManager.isDead
            : LivesWithoutHealth(entity.Type);
    }
}
