// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Blue Angel's grab. Every game runs the lenses and the cutscene itself, and a lens goes to the hero of that game, so
/// each player dodges their own and a catch concerns only who was caught.
/// <list type="bullet">
/// <item>A player who stands outside her cave is not part of the fight: no lens comes to them.</item>
/// <item>The boss waits for the end of the scene host's catch. Where the catch belonged to a previous scene host (who
/// died or left in it), nothing would end it: it is ended here.</item>
/// </list>
/// </summary>
internal static class BlueAngelGrab {
    private const string LensPrefix = "Angel_Lense_Grab";
    private const string CutsceneObject = "Grab Cutscene Control";
    private const string Attack = "ATTACK";
    private const string Caught = "HORNET CAUGHT";
    private const string WaitState = "Grab Wait";
    private const string EndEvent = "GRAB HERO END";

    /// <summary>How long the boss may wait for a catch that this scene host does not have.</summary>
    private const float OrphanSeconds = 1.5f;

    private static float _nextCheck;
    private static float _orphanedSince = -1f;

    /// <summary>
    /// Before an event is processed. Returns false for one that would grab a player outside the cave.
    /// </summary>
    public static bool Allow(HutongGames.PlayMaker.Fsm receiver, FsmEvent? fsmEvent) {
        // Cheap first: every event of every FSM comes through here
        if (fsmEvent == null || fsmEvent.Name != Attack && fsmEvent.Name != Caught) return true;

        var obj = receiver.GameObject;
        if (obj == null) return true;

        var grabs = fsmEvent.Name == Attack
            ? obj.name.StartsWith(LensPrefix) && receiver.ActiveStateName == "Dormant"
            : obj.name == CutsceneObject;
        if (!grabs || BlueAngelRoomSync.IsHeroInCave() != false) return true;

        TestEventLog.Log("blue_angel_grab_skipped", ("object", obj.name), ("event", fsmEvent.Name));
        return false;
    }

    /// <summary>Scene host: end a catch that nobody is in any more.</summary>
    public static void Update(EntityManager entityManager) {
        if (Time.unscaledTime < _nextCheck) return;
        _nextCheck = Time.unscaledTime + 0.25f;

        var boss = OrphanedBoss(entityManager);
        if (boss == null) {
            _orphanedSince = -1f;
            return;
        }

        if (_orphanedSince < 0f) _orphanedSince = Time.unscaledTime;
        if (Time.unscaledTime - _orphanedSince < OrphanSeconds) return;

        _orphanedSince = -1f;
        boss.SendEvent(EndEvent);
        TestEventLog.Log("blue_angel_grab_ended_for_boss", ("state", boss.ActiveStateName));
    }

    /// <summary>The boss that waits for the end of a catch while this player is in none, if so.</summary>
    private static PlayMakerFSM? OrphanedBoss(EntityManager entityManager) {
        if (!entityManager.IsSceneRoleDetermined || !entityManager.IsSceneHost) return null;

        var host = entityManager.ActiveEntities.FirstOrDefault(e => e.Type == EntityType.BlueAngel)?.Object.Host;
        if (host == null || !host.activeInHierarchy) return null;

        var boss = host.LocateMyFSM("Control");
        if (boss == null || boss.ActiveStateName != WaitState) return null;

        // The cutscene and the boss are both children of the boss scene
        var cutscene = host.transform.parent == null ? null : host.transform.parent.Find(CutsceneObject);
        var own = cutscene == null ? null : cutscene.gameObject.LocateMyFSM("Control");
        return own != null && own.ActiveStateName == "Idle" ? boss : null;
    }
}
