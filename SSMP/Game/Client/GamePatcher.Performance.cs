// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Animation;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Affected = HeroPerformanceRegion.AffectedState;

namespace SSMP.Game.Client;

/// <summary>
/// The Needolin of every player moves enemies and song gates, not only that of the player whose game runs them. The game asks
/// <see cref="HeroPerformanceRegion"/>, which only knows the local hero, so while an enemy asks, the regions of the
/// other playing players count too. Characters, doors, memories and everything else that takes the local hero stay
/// with the local hero's own song.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// FSMs of characters: their reaction to a song starts a talk, so it stays with the own song.
    /// </summary>
    private static readonly string[] TalkFsmNames = ["Dialogue", "Conversation", "Call Out"];

    private delegate Affected GetAffectedState(Transform transform, bool ignoreRange);

    private delegate Affected GetAffectedStateWithRadius(Transform transform, float radius);

    private Hook? _affectedStateHook;
    private Hook? _affectedRadiusHook;
    private Hook? _performanceActionHook;
    private Hook? _singReactionHook;

    /// <summary>
    /// Whether the question asked right now is one that every player's song answers.
    /// </summary>
    private static bool _anyoneCounts;

    private void RegisterPerformanceHooks() {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public |
                                   BindingFlags.NonPublic;
        try {
            var region = typeof(HeroPerformanceRegion);
            _affectedStateHook = new Hook(
                region.GetMethod(nameof(HeroPerformanceRegion.GetAffectedState), flags), OnGetAffectedState);
            _affectedRadiusHook = new Hook(
                region.GetMethod(nameof(HeroPerformanceRegion.GetAffectedStateWithRadius), flags),
                OnGetAffectedStateWithRadius);
            _performanceActionHook = new Hook(
                typeof(CheckHeroPerformanceRegionBase).GetMethod("DoAction", flags), OnPerformanceAction);
            _singReactionHook = new Hook(
                typeof(HeroPerformanceSingReaction).GetMethod("OnUpdate", flags), OnSingReactionUpdate);
        } catch (Exception e) {
            Logger.Error($"Could not hook the Needolin reactions:\n{e}");
        }
    }

    private void DisposePerformanceHooks() {
        _affectedStateHook?.Dispose();
        _affectedRadiusHook?.Dispose();
        _performanceActionHook?.Dispose();
        _singReactionHook?.Dispose();
        _affectedStateHook = _affectedRadiusHook = _performanceActionHook = _singReactionHook = null;
    }

    private static void OnPerformanceAction(
        Action<CheckHeroPerformanceRegionBase, bool> orig,
        CheckHeroPerformanceRegionBase self,
        bool isDelayed
    ) {
        var target = AnyRemotePerforming() ? self.TargetTransform : null;
        _anyoneCounts = target != null && (IsEnemy(target) && !IsTalkFsm(self.Fsm) || IsSongGate(target));
        try {
            orig(self, isDelayed);
        } finally {
            _anyoneCounts = false;
        }
    }

    private static void OnSingReactionUpdate(
        Action<HeroPerformanceSingReaction> orig,
        HeroPerformanceSingReaction self
    ) {
        _anyoneCounts = AnyRemotePerforming() && IsEnemy(self.transform);
        try {
            orig(self);
        } finally {
            _anyoneCounts = false;
        }
    }

    private static bool AnyRemotePerforming() {
        foreach (var player in RemoteNeedolin.Players) {
            if (player.IsPerforming) return true;
        }

        return false;
    }

    /// <summary>
    /// A gate that opens while someone plays nearby: each player's game moves its own, so it has to hear the others.
    /// </summary>
    private static bool IsSongGate(Transform transform) =>
        transform.name.StartsWith("Song_Gate_set", StringComparison.Ordinal);

    /// <summary>
    /// Something with health that cannot be talked to: characters with health stay with the own song.
    /// </summary>
    private static bool IsEnemy(Transform transform) =>
        transform.GetComponentInParent<HealthManager>(true) != null &&
        transform.GetComponentInParent<InteractableBase>(true) == null;

    private static bool IsTalkFsm(HutongGames.PlayMaker.Fsm? fsm) => fsm != null && Array.IndexOf(TalkFsmNames, fsm.Name) >= 0;

    private static Affected OnGetAffectedState(GetAffectedState orig, Transform transform, bool ignoreRange) {
        var state = orig(transform, ignoreRange);
        return _anyoneCounts ? WithRemotePlayers(state, transform, ignoreRange, 0f) : state;
    }

    private static Affected OnGetAffectedStateWithRadius(
        GetAffectedStateWithRadius orig,
        Transform transform,
        float radius
    ) {
        var state = orig(transform, radius);
        return _anyoneCounts ? WithRemotePlayers(state, transform, false, radius) : state;
    }

    /// <summary>
    /// The strongest effect on an object: that of the local song, or that of another playing player, measured with the
    /// same regions around that player.
    /// </summary>
    private static Affected WithRemotePlayers(Affected state, Transform other, bool ignoreRange, float radius) {
        var region = HeroPerformanceRegion._instance;
        var hero = HeroController.SilentInstance;
        if (state == Affected.ActiveInner || !region || hero == null) {
            return state;
        }

        // Where the region sits relative to its player
        var offset = (Vector2) (region.transform.position - hero.transform.position) + region.centreOffset;

        foreach (var player in RemoteNeedolin.Players) {
            if (!player.IsPerforming) {
                continue;
            }

            if (ignoreRange) {
                return Affected.ActiveInner;
            }

            var centre = (Vector2) player.transform.position + offset;
            var position = radius > 0f
                ? HeroPerformanceRegion.GetPosInRadius(centre, other.position, radius)
                : (Vector2) other.position;
            var scale = player.HasMusicianCharm ? GlobalSettings.Gameplay.MusicianCharmNeedolinRangeMult : 1f;

            if (IsInRegion(position, centre, region.innerSize * scale)) {
                NoteRemoteSongHeard(other, player);
                return Affected.ActiveInner;
            }

            if (state == Affected.None && IsInRegion(position, centre, region.outerSize * scale)) {
                NoteRemoteSongHeard(other, player);
                state = Affected.ActiveOuter;
            }
        }

        return state;
    }

    private static bool IsInRegion(Vector2 position, Vector2 centre, Vector2 size) =>
        Mathf.Abs(position.x - centre.x) <= size.x * 0.5f && Mathf.Abs(position.y - centre.y) <= size.y * 0.5f;

    private static float _nextSongNote;

    private static void NoteRemoteSongHeard(Transform enemy, RemoteNeedolin player) {
        if (Time.unscaledTime < _nextSongNote) {
            return;
        }

        _nextSongNote = Time.unscaledTime + 2f;
        TestEventLog.Log(
            "remote_song_heard", ("object", enemy.name), ("player", player.transform.parent?.name));
    }
}
