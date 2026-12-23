using GlobalEnums;
using SSMP.Game.Client.Ending;
using UnityEngine;

namespace SSMP.Util;

/// <summary>
/// Keeps a name tag readable: at the end of every frame (after animations and the game's own scale changes), the
/// world rotation is reset and the world x/y scale is made positive. The game's <c>KeepWorldScalePositive</c> only
/// corrects the scale in a batched update, so states that flip or rotate the player after it ran (e.g. sitting on a
/// bench or lying down) could leave the name tag mirrored for the rest of the frame.
/// </summary>
internal class UprightNameTag : MonoBehaviour {
    /// <summary>
    /// The frame in which it was last checked whether a cutscene runs, and the answer.
    /// </summary>
    private static int _checkedFrame = -1;

    private static bool _cutscene;

    private MeshRenderer? _renderer;

    /// <summary>
    /// Correct the orientation of the name tag after all updates of this frame.
    /// </summary>
    private void LateUpdate() {
        // Only the renderer: whether the tag exists at all is the business of the settings and of spectating
        if (_renderer == null) {
            _renderer = GetComponent<MeshRenderer>();
        }

        if (_renderer != null) {
            _renderer.enabled = !IsCutscene();
        }

        var selfTransform = transform;

        if (selfTransform.rotation != Quaternion.identity) {
            selfTransform.rotation = Quaternion.identity;
        }

        var lossyScale = selfTransform.lossyScale;
        if (lossyScale.x >= 0f && lossyScale.y >= 0f) {
            return;
        }

        var localScale = selfTransform.localScale;
        if (lossyScale.x < 0f) {
            localScale.x = -localScale.x;
        }

        if (lossyScale.y < 0f) {
            localScale.y = -localScale.y;
        }

        selfTransform.localScale = localScale;
    }

    /// <summary>
    /// Whether the own screen shows a cutscene or scripted scene, in which no name tag belongs: the game's
    /// cutscenes and cinematics, the shared ending, and every scene that hides the HUD and holds the hero.
    /// </summary>
    private static bool IsCutscene() {
        if (_checkedFrame == Time.frameCount) {
            return _cutscene;
        }

        _checkedFrame = Time.frameCount;

        var gameManager = global::GameManager.SilentInstance;
        var cameras = GameCameras.SilentInstance;
        var hero = HeroController.SilentInstance;
        var cutscene = gameManager != null && gameManager.GameState == GameState.CUTSCENE ||
                       EndingSync.InSequence ||
                       cameras != null && (cameras.IsInCinematic ||
                                           hero != null && hero.controlReqlinquished && !hero.cState.dead &&
                                           !cameras.IsHudVisible);

        if (cutscene != _cutscene) {
            _cutscene = cutscene;
            TestEventLog.Log("name_tags", ("hidden", cutscene));
        }

        return cutscene;
    }
}
