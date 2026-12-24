using System;
using System.Collections;
using System.Linq;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The start of Act 2 (the Citadel Quest Starter of Coral_10) sets <c>act2Started</c>, which belongs to the story
/// bundle, and accepts a wish, which is personal. A guest who does not adopt the story would keep the wish without the
/// act, and with the wish accepted the starter of their own world does nothing: the act could never begin. So the wish
/// is taken back out of their own save when the act stays out of it, and a save that is in that state already gets
/// the step again from the game.
/// </summary>
internal class Act2OwnData {
    /// <summary>The wish that the step accepts.</summary>
    private const string Wish = "Citadel Investigate";

    /// <summary>The wish before it, which accepting <see cref="Wish"/> completes silently.</summary>
    private const string Previous = "Citadel Seeker";

    private const string StarterRoom = "Coral_10";

    /// <summary>The room next to it, to be ready before the objects of <see cref="StarterRoom"/> start.</summary>
    private const string RoomBefore = "Coral_Judge_Arena";

    private const string Field = nameof(PlayerData.QuestCompletionData);

    /// <summary>The two entries of the own save at the join, null if there was none.</summary>
    private (object? Wish, object? Previous)? _own;

    /// <summary>The own save as it was loaded, before anything of the session is on it.</summary>
    public void NoteOwn(PlayerData pd) {
        _own = Values(pd.QuestCompletionData) is { } values ? (values[Wish], values[Previous]) : null;
    }

    /// <summary>
    /// Add to a merge of the own save: if the act does not get into it, neither does the wish that the visit brought.
    /// A wish that was completed since is further progress and stays, see <see cref="Repair"/>.
    /// </summary>
    public void Restore(PlayerData pd, WorldMerge.Result result) {
        if (_own is not var (ownWish, ownPrevious)) return;

        try {
            const string act = nameof(PlayerData.act2Started);
            var started = result.PlayerData.LastOrDefault(c => c.Name == act) is { Name: act } change
                ? change.Value is true
                : pd.act2Started;
            if (started) return;

            // On top of what the merge has already changed in the wishes
            var wishes = result.PlayerData.LastOrDefault(c => c.Name == Field)?.Value ?? pd.QuestCompletionData;
            if (Values(wishes) is not { } values) return;
            if (values[Wish] is not QuestCompletionData.Completion { IsAccepted: true, IsCompleted: false } ||
                ownWish is QuestCompletionData.Completion { IsAccepted: true }) {
                return;
            }

            var kept = (IDictionary) Activator.CreateInstance(values.GetType());
            foreach (DictionaryEntry entry in values) kept[entry.Key] = entry.Value;

            Put(kept, Wish, ownWish);
            if (kept[Previous] is QuestCompletionData.Completion { IsCompleted: true } &&
                ownPrevious is not QuestCompletionData.Completion { IsCompleted: true }) {
                Put(kept, Previous, ownPrevious);
            }

            // A copy: the game goes on with its own list
            var copy = Act3OwnData.Copy(wishes);
            Act3OwnData.Entries(copy)!.Value.Runtime.SetValue(copy, kept);
            result.PlayerData.Add(new WorldMerge.PlayerDataChange(Field, copy));
            TestEventLog.Log("act2_own_restored", ("wish", Wish));
        } catch (Exception e) {
            Logger.Warn($"Could not take the wish of Act 2 out of the own save:\n{e}");
        }
    }

    /// <summary>
    /// For a save that has beaten the Last Judge and has the wish but not the act: in the room of the step the wish is
    /// taken away, so that the game does the step again. Where the wish was completed since, the flags are set instead.
    /// Only for the player whose world it is. Logs <c>act2_start_made_up</c>.
    /// </summary>
    public static void Repair(string scene) {
        if (scene != StarterRoom && scene != RoomBefore) return;

        try {
            var pd = PlayerData.instance;
            if (pd == null || pd.act2Started || pd.blackThreadWorld || !pd.defeatedLastJudge) return;
            if (Values(pd.QuestCompletionData) is not { } values ||
                values[Wish] is not QuestCompletionData.Completion { IsAccepted: true } wish) {
                return;
            }

            if (!wish.IsCompleted) {
                values.Remove(Wish);
                // The game keeps a list of the accepted wishes until it is told of a change
                QuestManager.IncrementVersion();
            } else if (scene == StarterRoom) {
                pd.act2Started = true;
                pd.visitedCitadel = true;
            } else {
                return;
            }

            TestEventLog.Log("act2_start_made_up", ("scene", scene), ("wishCompleted", wish.IsCompleted));
        } catch (Exception e) {
            Logger.Error($"Could not make up the start of Act 2:\n{e}");
        }
    }

    private static IDictionary? Values(object wishes) =>
        Act3OwnData.Entries(wishes) is var (runtime, _) ? (IDictionary) runtime.GetValue(wishes) : null;

    private static void Put(IDictionary values, string name, object? value) {
        if (value == null) values.Remove(name);
        else values[name] = value;
    }
}
