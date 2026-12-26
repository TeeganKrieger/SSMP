// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.BossJoin;
using SSMP.Game.World;
using SSMP.Hooks;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>Cocoons in the world: seeing them, taking them up and down, filling them, resting with them.</summary>
internal partial class RunManager {
    /// <summary>How near a cocoon the hero must be to take it, beside and above or below.</summary>
    private const float ReachBeside = 2.5f;

    private const float ReachHeight = 4f;

    /// <summary>Where a carried cocoon hangs, from the middle of its carrier, and how small it is.</summary>
    private static readonly Vector3 CarryOffset = new(0f, 1.8f, 0.001f);

    private const float CarryScale = 0.5f;

    /// <summary>The server takes silk a few times a second.</summary>
    private const float FillSeconds = 0.25f;

    /// <summary>Seconds on a bench before the rest counts: the bench has set the respawn point by then.</summary>
    private const float RestSeconds = 1.5f;

    private readonly Dictionary<string, CocoonVisual> _visuals = new();
    private readonly CocoonMap _map = new();
    private readonly DoubleTapDetector _putDownTap = new();

    private JoinPrompt? _prompt;
    private RunCocoon? _inReach;

    /// <summary>Silk not sent yet, and what was sent since the last state.</summary>
    private int _fill;

    private int _filling;
    private float _nextFill;
    private bool _wasSitting;
    private float _restAt;
    private bool _wasControllable;

    private void RegisterCocoonHooks() {
        EventHooks.GameMapPositionCompassAndCorpse += OnMapShown;
        EventHooks.GameMapCloseQuickMap += OnMapClosed;
    }

    private void DeregisterCocoonHooks() {
        EventHooks.GameMapPositionCompassAndCorpse -= OnMapShown;
        EventHooks.GameMapCloseQuickMap -= OnMapClosed;
        ClearCocoons();
        _map.Clear();
    }

    private void ResetCocoonState() {
        _fill = _filling = 0;
        _restAt = 0f;
        _wasSitting = true;
        _putDownTap.Reset();
    }

    /// <summary>The cocoon the own player carries, null for none.</summary>
    private RunCocoon? Carried => OwnPlayer is { } own && _mine?.Life == LifeState.Alive
        ? _status?.Cocoons.FirstOrDefault(c => c.Carrier == own)
        : null;

    private bool Filled(RunCocoon cocoon) => cocoon.Silk + _filling + _fill >= cocoon.Needed;

    private void OnCocoonsChanged() {
        // What was sent is in the state now, or lost
        _filling = 0;
        if (Carried == null) _fill = 0;
    }

    private bool TryFill(HitInstance hit) {
        if (!Active || Carried is not { } cocoon || Filled(cocoon)) return false;
        if (RemoteAttackComponent.IsRemoteAttack(hit.Source)) return false;

        var area = global::GameManager.instance.GetCurrentMapZone();
        // Elsewhere the silk is the carrier's own
        if (Rules.SilkOnlyInArea && area != cocoon.Area) return false;

        _fill++;
        TestEventLog.Log(
            "run_fill", ("character", cocoon.Character), ("silk", cocoon.Silk + _filling + _fill),
            ("needed", cocoon.Needed), ("area", area)
        );
        return true;
    }

    private void SendFill() {
        if (_fill == 0 || Time.unscaledTime < _nextFill || Carried is not { } cocoon) return;

        _nextFill = Time.unscaledTime + FillSeconds;
        var amount = System.Math.Min(_fill, RunRules.FillPerMessage);
        _fill -= amount;
        _filling += amount;
        Send(new RunAction {
            Kind = RunActionKind.Fill, Character = cocoon.Character, Amount = amount,
            Area = global::GameManager.instance.GetCurrentMapZone()
        });
    }

    private void OnCarrierHit() {
        if (!Active || Carried is not { } cocoon || cocoon.Silk >= cocoon.Needed) return;

        Send(new RunAction { Kind = RunActionKind.Hit, Character = cocoon.Character });
        TestEventLog.Log("run_hit", ("character", cocoon.Character), ("silk", cocoon.Silk));
    }

    /// <summary>A rest of the carrier revives with a full cocoon and spills otherwise; the server does both.</summary>
    private void UpdateRest() {
        var sitting = PlayerData.instance.atBench && _phase == Phase.Playing;
        if (sitting && !_wasSitting) _restAt = Time.unscaledTime + RestSeconds;
        _wasSitting = sitting;
        if (!sitting) _restAt = 0f;
        if (_restAt <= 0f || Time.unscaledTime < _restAt) return;

        _restAt = 0f;
        if (Carried is not { } cocoon) return;

        // What is still waiting belongs into the cocoon before the rest
        while (_fill > 0) {
            _nextFill = 0f;
            SendFill();
        }

        var pd = PlayerData.instance;
        var wake = new WakePlace {
            Scene = pd.respawnScene, Marker = pd.respawnMarkerName, Type = pd.respawnType, MapZone = (int) pd.mapZone
        };
        Send(new RunAction { Kind = RunActionKind.Rest, Character = cocoon.Character, Wake = wake });
        TestEventLog.Log(
            "run_rest", ("character", cocoon.Character), ("scene", wake.Scene), ("marker", wake.Marker),
            ("here", SceneUtil.GetCurrentSceneName()), ("silk", cocoon.Silk), ("needed", cocoon.Needed)
        );
    }

    private void UpdateCocoons() {
        SendFill();
        UpdateVisuals();
        UpdatePrompt();
    }

    private void UpdateVisuals() {
        var gameManager = global::GameManager.SilentInstance;
        if (gameManager == null || gameManager.IsInSceneTransition || _status == null) return;

        var scene = SceneUtil.GetCurrentSceneName();
        var wanted = new HashSet<string>();
        foreach (var cocoon in _status.Cocoons) {
            Transform? carrier = null;
            if (cocoon.Carrier is { } by) {
                carrier = CarrierTransform(by);
                if (carrier == null) continue;
            } else if (cocoon.Scene != scene) {
                continue;
            }

            wanted.Add(cocoon.Character);
            if (!_visuals.TryGetValue(cocoon.Character, out var visual) || !visual.Exists) {
                if (CocoonVisual.Create() is not { } made) continue;

                _visuals[cocoon.Character] = visual = made;
                TestEventLog.Log(
                    "run_cocoon_shown", ("character", cocoon.Character), ("carried", carrier != null),
                    ("scene", scene), ("x", cocoon.X), ("y", cocoon.Y)
                );
            }

            visual.Place(
                carrier, carrier == null ? new Vector3(cocoon.X, cocoon.Y, 0f) : CarryOffset,
                carrier == null ? 1f : CarryScale
            );
        }

        foreach (var id in _visuals.Keys.Where(id => !wanted.Contains(id)).ToList()) {
            _visuals[id].Destroy();
            _visuals.Remove(id);
        }
    }

    private Transform? CarrierTransform(ushort player) {
        if (player == OwnPlayer) {
            var hero = HeroController.SilentInstance;
            return hero == null || hero.cState.dead ? null : hero.transform;
        }

        return _playerData.TryGetValue(player, out var data) && data.IsInLocalScene && data.PlayerObject != null &&
               data.PlayerObject.activeInHierarchy
            ? data.PlayerObject.transform
            : null;
    }

    private void ClearCocoons() {
        foreach (var visual in _visuals.Values) visual.Destroy();
        _visuals.Clear();
        _inReach = null;
        if (_prompt != null) _prompt.Hide(true);
    }

    /// <summary>The cocoon that lies within reach, the nearest of several.</summary>
    private RunCocoon? Reachable() {
        var hero = HeroController.SilentInstance;
        if (_status == null || _status.Over || hero == null || _phase != Phase.Playing || _bossDeath.IsDown ||
            _mine?.Life != LifeState.Alive || Carried != null || hero.cState.dead || PlayerData.instance.atBench ||
            !hero.acceptingInput) return null;

        var scene = SceneUtil.GetCurrentSceneName();
        var at = hero.transform.position;
        return _status.Cocoons
                      .Where(c => c.Carrier == null && c.Scene == scene && Mathf.Abs(c.X - at.x) <= ReachBeside &&
                                  Mathf.Abs(c.Y - at.y) <= ReachHeight)
                      .OrderBy(c => Vector2.Distance(at, new Vector2(c.X, c.Y)))
                      .FirstOrDefault();
    }

    /// <summary>The offer at a cocoon, in the look of the game's button prompts.</summary>
    private void UpdatePrompt() {
        _inReach = Reachable();
        if (_inReach == null) {
            if (_prompt != null) _prompt.Hide(false);
            return;
        }

        if (_prompt == null) _prompt = JoinPrompt.Create();
        if (_prompt != null) {
            _prompt.Show(
                "Press", $"Carry {_inReach.Name}  ({_inReach.Silk}/{_inReach.Needed} silk)", true, false,
                HeroActionButton.UP
            );
        }
    }

    /// <summary>Up takes a cocoon that is in reach, a double tap of Taunt lays the carried one down.</summary>
    private void UpdateCocoonInput() {
        var hero = HeroController.SilentInstance;
        var input = InputHandler.Instance == null ? null : InputHandler.Instance.inputActions;
        var gameManager = global::GameManager.SilentInstance;
        var controllable = hero != null && hero.acceptingInput && !hero.controlReqlinquished;
        var was = _wasControllable;
        _wasControllable = controllable;
        if (!Active || !_loaded || input == null || gameManager == null || gameManager.isPaused || hero == null ||
            _phase != Phase.Playing) return;

        // Up would also rest at a bench or talk there: the cocoon comes first, it is gone once it is picked up
        if (_inReach != null) InteractManager.SetEnabledDelay(0.15f);
        if (_inReach is { } near && input.Up.WasPressed && controllable) {
            Send(new RunAction { Kind = RunActionKind.PickUp, Character = near.Character });
            TestEventLog.Log("run_pickup", ("character", near.Character), ("scene", near.Scene));
            _inReach = null;
            return;
        }

        if (Carried is not { } cocoon) {
            _putDownTap.Reset();
            return;
        }

        if (!_putDownTap.Update(input.Taunt.WasPressed, input.Taunt.IsPressed, was, Time.unscaledTime)) return;

        var at = hero.transform.position;
        // On ground where somebody can get to it again
        var spot = BossDeathManager.SafeStandBelow(hero, at, 40f) ?? at;
        var scene = SceneUtil.GetCurrentSceneName();
        Send(new RunAction {
            Kind = RunActionKind.PutDown, Character = cocoon.Character, Scene = scene, X = spot.x, Y = spot.y
        });
        TestEventLog.Log("run_putdown", ("character", cocoon.Character), ("scene", scene), ("x", spot.x), ("y", spot.y));
    }

    /// <summary>The fill of the carried cocoon and who is inside.</summary>
    private string? CarryText() {
        if (Carried is not { } cocoon) return null;

        var silk = System.Math.Min(cocoon.Needed, cocoon.Silk + _filling + _fill);
        var state = silk >= cocoon.Needed
            ? "full. Rest at a bench to revive them."
            : $"{silk} of {cocoon.Needed} silk. Hit enemies to fill it.";
        return $"You carry {cocoon.Name}: {state}\nDouble tap Taunt to put it down.";
    }

    private void OnMapShown(GameMap map) {
        if (Active && _status != null) _map.Show(map, _status.Cocoons);
    }

    private void OnMapClosed(GameMap map) => _map.Clear();
}
