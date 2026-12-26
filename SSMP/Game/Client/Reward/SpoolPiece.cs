// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// The spool piece of a wish (Save Sherma). A character only has the number of its pieces, but every source of one
/// leaves a mark: the thirteen that lie in the world, the four of the shops and the wish itself, eighteen in all, as
/// the game counts them for its achievement and in <c>PlayerDataFixer</c>. So a character that has the wish completed
/// and fewer pieces than its other marks plus one has not had the wish's piece; no record of its own is needed.
/// </summary>
internal static class SpoolPiece {
    public const string RewardId = "spool:Save Sherma";

    private const string ItemId = "Silk Spool";

    /// <summary>The silk of a character without any piece.</summary>
    private const int BaseSilk = 9;

    /// <summary>The rooms where a piece lies in the world.</summary>
    public static readonly string[] Scenes = [
        "Arborium_09", "Bone_11b", "Bone_East_13", "Cog_07", "Dock_03c", "Greymoor_02", "Hang_03_top",
        "Library_11b", "Peak_01", "Song_19_entrance", "Under_10", "Ward_01", "Weave_11"
    ];

    /// <summary>Whether the character has the wish's piece, going by its number of pieces.</summary>
    /// <param name="silkMax">The silk of the character.</param>
    /// <param name="parts">Its pieces that are no whole silk yet.</param>
    /// <param name="others">How many pieces it has from elsewhere.</param>
    public static bool Has(int silkMax, int parts, int others) => (silkMax - BaseSilk) * 2 + parts > others;

    public static bool Has(PlayerData pd) {
        var sceneData = SceneData.instance;
        var others = Scenes.Count(scene =>
            sceneData.PersistentBools.TryGetValue(scene, ItemId, out var item) && item.Value
        );
        others += new[] {
            pd.purchasedGrindleSpoolPiece, pd.PurchasedBelltownSpoolSegment, pd.MerchantEnclaveSpoolPiece,
            pd.MetCaravanTroupeLeaderJudge
        }.Count(bought => bought);

        return Has(pd.silkMax, pd.silkSpoolParts, others);
    }

    /// <summary>Add one piece, as picking one up does: two make one more silk.</summary>
    public static void Give(PlayerData pd) {
        pd.InvPaneHasNew = true;
        if (pd.silkSpoolParts < 1) {
            pd.silkSpoolParts++;
            return;
        }

        pd.silkSpoolParts = 0;
        HeroController.instance.AddToMaxSilk(1);
        var cameras = GameCameras.SilentInstance;
        if (cameras != null && cameras.silkSpool != null) cameras.silkSpool.DrawSpool();
    }
}
