// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;
using QuestPlaymakerActions;
using SSMP.Logging;
using SSMP.Util;

namespace SSMP.Game.Client.Quest;

/// <summary>
/// A boss that is beaten only for a wish ends that wish in the script of its body, and the script goes on when the
/// banner of the granted wish is closed. Alone nobody meets such a boss without the wish. In a session a player can:
/// quests like these are personal, the fight is everyone's. No banner is shown to who does not have the wish, so that
/// player would stand without control behind shut gates for good. For them the wish is left alone, and the script is
/// told that the banner is over.
/// </summary>
internal static class UnheldWish {
    /// <summary>The event of the game that says the banner of a wish is closed.</summary>
    private const string BannerEnd = "WISH PROMISED END";

    /// <summary>
    /// Whether the end of a wish is passed over: it was never accepted, and the state goes on only with the banner.
    /// </summary>
    internal static bool Passes(bool accepted, IEnumerable<string> transitionEvents) =>
        !accepted && transitionEvents.Contains(BannerEnd);

    /// <summary>
    /// Hook the game's two actions that end a wish whatever its progress.
    /// </summary>
    public static void RegisterHooks(List<Hook> hooks) {
        Add<EndQuest>(hooks);
        Add<EndQuestV2>(hooks);
    }

    private static void Add<T>(List<Hook> hooks) where T : QuestFsmAction {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        hooks.Add(new Hook(
            typeof(T).GetMethod("DoQuestAction", any)!,
            (Action<Action<T, FullQuestBase>, T, FullQuestBase>) ((orig, self, quest) => {
                if (!Passes(quest.IsAccepted, self.State.Transitions.Select(t => t.EventName))) {
                    orig(self, quest);
                    return;
                }

                Logger.Info($"Wish '{quest.name}' was not accepted: its end is passed over");
                TestEventLog.Log(
                    "unheld_wish_passed", ("quest", quest.name), ("object", self.Fsm.GameObject.name),
                    ("state", self.State.Name)
                );

                self.Finish();
                if (self.Fsm.FsmComponent is { } component) {
                    MonoBehaviourUtil.Instance.StartCoroutine(GoOn(component, self.State.Name));
                }
            })
        ));
    }

    /// <summary>A frame later, when the rest of the state has run as it does before the banner closes.</summary>
    private static IEnumerator GoOn(PlayMakerFSM component, string state) {
        yield return null;
        if (component != null && component.ActiveStateName == state) component.SendEvent(BannerEnd);
    }
}
