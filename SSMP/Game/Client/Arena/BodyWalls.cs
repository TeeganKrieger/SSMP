// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;
using SSMP.Util;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// Walls that are not gates: solid walls of a boss's own body that shut its arena without any door or BattleScene.
/// Who is between them is inside the fight. The inner sides are taken from the walls as they stand now, also while
/// switched off, so that walls that move apart or together are followed.
/// </summary>
internal static class BodyWalls {
    /// <summary>The walls of one scene, by paths below a root object, and the FSM that runs the fight.</summary>
    private record Entry(
        string Scene, string Root, string Left, string Right, string Conductor, string Fsm, string[] Idle
    );

    private static readonly Entry[] Table = [
        new(
            "Bellway_Centipede_Arena", "Boss Scene", "BodyWall L/Hero Blocker", "BodyWall R/Hero Blocker",
            "Centipede Control", "Control", ["", "Init", "Briefly Activate Bell Beast NPC", "Dormant"]
        )
    ];

    /// <summary>
    /// How far from the inner side of a wall the hero has to be to count as inside. Less than half the hero's width:
    /// who stands right against a wall is inside as well.
    /// </summary>
    private const float Margin = 0.1f;

    /// <summary>Seconds until walls that were not found are looked for again.</summary>
    private const float RetrySeconds = 1f;

    private static Entry? _entry;
    private static Collider2D? _left;
    private static Collider2D? _right;
    private static PlayMakerFSM? _conductor;
    private static string _scene = "";
    private static float _nextSearch;

    /// <summary>The range of x between the walls of the current scene. False where there are no such walls.</summary>
    public static bool TryGetInner(out float left, out float right) {
        left = right = 0f;
        if (!Find()) return false;

        var leftArea = ArenaBounds.Footprint(_left);
        var rightArea = ArenaBounds.Footprint(_right);
        if (leftArea == null || rightArea == null) return false;

        left = leftArea.Value.xMax + Margin;
        right = rightArea.Value.xMin - Margin;
        return left < right;
    }

    /// <summary>Whether the walls of the current scene shut the arena now, in a fight that runs.</summary>
    public static bool Stand() =>
        Find() && IsSolid(_left!) && IsSolid(_right!) && _conductor != null &&
        !_entry!.Idle.Contains(_conductor!.ActiveStateName);

    /// <summary>Whether both walls are there to walk into, whatever the fight's conductor says in this game.</summary>
    public static bool Solid() => Find() && IsSolid(_left!) && IsSolid(_right!);

    private static bool IsSolid(Collider2D collider) => collider.enabled && collider.gameObject.activeInHierarchy;

    private static bool Find() {
        var scene = SceneUtil.GetCurrentSceneName();
        if (scene != _scene) {
            _scene = scene;
            _entry = Table.FirstOrDefault(e => e.Scene == scene);
            _left = _right = null;
            _conductor = null;
            _nextSearch = 0f;
        }

        if (_entry == null) return false;
        if (_left != null && _right != null) return true;
        if (Time.unscaledTime < _nextSearch) return false;

        _nextSearch = Time.unscaledTime + RetrySeconds;
        var root = SceneManager.GetActiveScene().GetRootGameObjects().FirstOrDefault(o => o.name == _entry.Root);
        if (root == null) return false;

        var left = root!.transform.Find(_entry.Left);
        var right = root.transform.Find(_entry.Right);
        var conductor = root.transform.Find(_entry.Conductor);
        _left = left != null ? left!.GetComponent<Collider2D>() : null;
        _right = right != null ? right!.GetComponent<Collider2D>() : null;
        _conductor = conductor != null
            ? conductor!.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == _entry.Fsm)
            : null;
        return _left != null && _right != null;
    }
}
