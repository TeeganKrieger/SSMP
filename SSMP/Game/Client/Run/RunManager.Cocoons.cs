// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.BossJoin;
using SSMP.Game.World;
using SSMP.Hooks;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// Cocoons: seeing them lie in the world, taking them up by a hit and putting them down, filling them, resting with them,
/// and what shows that somebody carries some.
/// </summary>
internal partial class RunManager {
    /// <summary>One swing takes one cocoon, also where several lie.</summary>
    private const float TakeSeconds = 0.4f;

    /// <summary>A taken cocoon that the server has not given over within this shows again.</summary>
    private const float AnswerSeconds = 3f;

    /// <summary>How long the hint for putting down is shown.</summary>
    private const float HintSeconds = 6f;

    /// <summary>The server takes silk a few times a second.</summary>
    private const float FillSeconds = 0.25f;

    /// <summary>Seconds on a bench before the rest counts: the bench has set the respawn point by then.</summary>
    private const float RestSeconds = 1.5f;

    private readonly Dictionary<string, CocoonVisual> _visuals = new();
    private readonly CocoonMap _map = new();
    private readonly CarrierAura _aura = new();
    private readonly CocoonIcons _icons = new();
    private readonly DoubleTapDetector _putDownTap = new();

    /// <summary>Cocoons that were hit and until when the server's answer is waited for.</summary>
    private readonly Dictionary<string, float> _taken = new();

    private float _takeBlocked;

    /// <summary>
    /// Cocoons of a death just now and from when they are seen: the death is shown first. The state is the server's at
    /// once, only the picture waits.
    /// </summary>
    private readonly Dictionary<string, float> _forming = new();

    /// <summary>How many cocoons each carrier had at the last state, to see one being taken.</summary>
    private readonly Dictionary<ushort, int> _carrying = new();

    private bool _carryingKnown;

    private JoinPrompt? _hint;
    private float _hintUntil;

    /// <summary>The hint for putting down is shown once while the game runs.</summary>
    private bool _hinted;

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
        _taken.Clear();
        _carrying.Clear();
        _carryingKnown = false;
        _forming.Clear();
    }

    /// <summary>The cocoons the own player carries, in the order they were taken.</summary>
    private List<RunCocoon> Carried => OwnPlayer is { } own && _mine?.Life == LifeState.Alive
        ? CarriedBy(own)
        : [];

    private List<RunCocoon> CarriedBy(ushort player) =>
        _status?.Cocoons.Where(c => c.Carrier == player).ToList() ?? [];

    /// <summary>Whether silk from here counts for this cocoon.</summary>
    private bool Takes(RunCocoon cocoon, string area) =>
        cocoon.Silk < cocoon.Needed && (!Rules.SilkOnlyInArea || area == cocoon.Area);

    /// <summary>
    /// The silk in each, with what is on the way to the server: it fills one after the other, as the server does it.
    /// </summary>
    private List<(RunCocoon Cocoon, int Silk)> WithPending(List<RunCocoon> cocoons, int pending) {
        var area = global::GameManager.instance.GetCurrentMapZone();
        return cocoons.Select(cocoon => {
            var part = Takes(cocoon, area) ? System.Math.Min(pending, cocoon.Needed - cocoon.Silk) : 0;
            pending -= part;
            return (cocoon, cocoon.Silk + part);
        }).ToList();
    }

    private bool Filled(RunCocoon cocoon) =>
        OwnPlayer is { } own &&
        WithPending(CarriedBy(own), _filling + _fill).Any(c => c.Cocoon.Character == cocoon.Character &&
                                                             c.Silk >= c.Cocoon.Needed);

    private void HoldNewCocoons(RunStatus before, RunStatus now) {
        var until = Time.unscaledTime + BossDeathManager.DeathSeconds();
        foreach (var cocoon in now.Cocoons) {
            if (before.Cocoons.All(c => c.Character != cocoon.Character)) _forming[cocoon.Character] = until;
        }
    }

    /// <summary>Whether the death that this cocoon comes from is still to be seen.</summary>
    private bool Forming(string character) =>
        character == _mine?.Id && _bossDeath.DeathBodyThere ||
        _forming.TryGetValue(character, out var until) && Time.unscaledTime < until;

    private void OnCocoonsChanged() {
        // What was sent is in the state now, or lost
        _filling = 0;
        var carried = Carried;
        if (carried.Count == 0) _fill = 0;
        foreach (var cocoon in _status!.Cocoons.Where(c => c.Carrier != null)) _taken.Remove(cocoon.Character);

        NoteTaken();
        if (carried.Count > 0 && !_hinted) {
            _hinted = true;
            _hintUntil = Time.unscaledTime + HintSeconds;
        }
    }

    /// <summary>The burst of black thread at whoever has just taken a cocoon.</summary>
    private void NoteTaken() {
        var now = _status!.Cocoons.Where(c => c.Carrier != null)
                          .GroupBy(c => c.Carrier!.Value)
                          .ToDictionary(g => g.Key, g => g.Count());
        if (_carryingKnown && Active && _loaded) {
            foreach (var pair in now) {
                _carrying.TryGetValue(pair.Key, out var before);
                if (pair.Value > before && CarrierTransform(pair.Key) is { } at) _aura.Burst(at);
            }
        }

        _carrying.Clear();
        foreach (var pair in now) _carrying[pair.Key] = pair.Value;
        _carryingKnown = true;
    }

    private bool TryFill(HitInstance hit) {
        if (!Active || RemoteAttackComponent.IsRemoteAttack(hit.Source)) return false;

        var carried = Carried;
        var area = global::GameManager.instance.GetCurrentMapZone();
        // Where none of them takes it, the silk is the carrier's own
        var room = carried.Where(c => Takes(c, area)).Sum(c => c.Needed - c.Silk);
        if (_filling + _fill >= room) return false;

        _fill++;
        var (cocoon, silk) = WithPending(carried, _filling + _fill).Last(c => c.Silk > c.Cocoon.Silk);
        TestEventLog.Log(
            "run_fill", ("character", cocoon.Character), ("silk", silk), ("needed", cocoon.Needed), ("area", area)
        );
        return true;
    }

    private void SendFill() {
        if (_fill == 0 || Time.unscaledTime < _nextFill || Carried.FirstOrDefault() is not { } cocoon) return;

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
        if (!Active || Carried.LastOrDefault(c => c.Silk < c.Needed) is not { } cocoon) return;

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
        var carried = Carried;
        if (carried.Count == 0) return;

        // What is still waiting belongs into the cocoon before the rest
        while (_fill > 0) {
            _nextFill = 0f;
            SendFill();
        }

        var pd = PlayerData.instance;
        var wake = new WakePlace {
            Scene = pd.respawnScene, Marker = pd.respawnMarkerName, Type = pd.respawnType, MapZone = (int) pd.mapZone
        };
        Send(new RunAction { Kind = RunActionKind.Rest, Character = carried[0].Character, Wake = wake });
        TestEventLog.Log(
            "run_rest", ("scene", wake.Scene), ("marker", wake.Marker), ("here", SceneUtil.GetCurrentSceneName()),
            ("cocoons", carried.Select(c => $"{c.Name}:{c.Silk}/{c.Needed}").ToList())
        );
    }

    private void UpdateCocoons() {
        SendFill();
        UpdateVisuals();
    }

    private void UpdateVisuals() {
        var gameManager = global::GameManager.SilentInstance;
        if (gameManager == null || gameManager.IsInSceneTransition || _status == null) return;

        foreach (var id in _taken.Where(t => Time.unscaledTime > t.Value).Select(t => t.Key).ToList()) {
            _taken.Remove(id);
        }

        var scene = SceneUtil.GetCurrentSceneName();
        var wanted = new HashSet<string>();
        foreach (var cocoon in _status.Cocoons) {
            if (cocoon.Carrier != null || cocoon.Scene != scene || _taken.ContainsKey(cocoon.Character) ||
                Forming(cocoon.Character)) continue;

            wanted.Add(cocoon.Character);
            if (!_visuals.TryGetValue(cocoon.Character, out var visual) || !visual.Exists) {
                var character = cocoon.Character;
                if (CocoonVisual.Create(hit => OnCocoonHit(character, hit)) is not { } made) continue;

                _visuals[character] = visual = made;
                TestEventLog.Log(
                    "run_cocoon_shown", ("character", character), ("scene", scene), ("x", cocoon.X), ("y", cocoon.Y)
                );
            }

            visual.Place(cocoon.X, cocoon.Y);
        }

        foreach (var id in _visuals.Keys.Where(id => !wanted.Contains(id)).ToList()) {
            // Taken by somebody else: seen to break here too
            if (_visuals[id].Exists && _status.Cocoons.Any(c => c.Character == id && c.Carrier != null)) {
                CocoonBreak.Play(_visuals[id].Position);
            }

            _visuals[id].Destroy();
            _visuals.Remove(id);
        }
    }

    /// <summary>A needle hit on a lying cocoon takes it up.</summary>
    private bool OnCocoonHit(string character, HitInstance hit) {
        if (!hit.IsNailDamage || RemoteAttackComponent.IsRemoteAttack(hit.Source)) return false;

        var hero = HeroController.SilentInstance;
        if (!Active || _status == null || _status.Over || hero == null || _phase != Phase.Playing || _bossDeath.IsDown ||
            _mine?.Life != LifeState.Alive || hero.cState.dead || Time.unscaledTime < _takeBlocked ||
            _status.Cocoons.FirstOrDefault(c => c.Character == character) is not { Carrier: null } cocoon ||
            !_visuals.TryGetValue(character, out var visual)) return false;

        _takeBlocked = Time.unscaledTime + TakeSeconds;
        _taken[character] = Time.unscaledTime + AnswerSeconds;
        Send(new RunAction { Kind = RunActionKind.PickUp, Character = character });
        TestEventLog.Log("run_pickup", ("character", character), ("scene", cocoon.Scene));
        CocoonBreak.Play(visual.Position);
        visual.Destroy();
        _visuals.Remove(character);
        return true;
    }

    /// <summary>What is drawn anew every frame: shine, auras, the icons of the display and the hint.</summary>
    private void UpdateLooks() {
        foreach (var visual in _visuals.Values) visual.Shine(Time.unscaledTime);

        var running = Active && _loaded && _status != null && global::GameManager.SilentInstance != null;
        var auras = new List<(ushort, Transform, bool)>();
        if (running) {
            foreach (var carrier in _status!.Cocoons.Where(c => c.Carrier != null).Select(c => c.Carrier!.Value)
                                            .Distinct()) {
                var cocoons = CarriedBy(carrier);
                var full = carrier == OwnPlayer
                    ? WithPending(cocoons, _filling + _fill).Any(c => c.Silk >= c.Cocoon.Needed)
                    : cocoons.Any(c => c.Silk >= c.Needed);
                if (CarrierTransform(carrier) is { } at) auras.Add((carrier, at, full));
            }
        }

        var hero = HeroController.SilentInstance;
        if (_aura.Trying is { } asFull && hero != null) {
            auras.RemoveAll(a => a.Item1 == ushort.MaxValue || a.Item1 == OwnPlayer);
            auras.Add((ushort.MaxValue, hero.transform, asFull));
        }

        _aura.Update(auras);

        // While watching, the display is that of who is watched
        ushort? shownOf = Spectator is { IsActive: true } watching ? watching.Target : OwnPlayer;
        var fills = running && shownOf is { } of
            ? WithPending(CarriedBy(of), of == OwnPlayer ? _filling + _fill : 0)
                .Select(c => c.Cocoon.Needed <= 0 ? 1f : (float) c.Silk / c.Cocoon.Needed).ToList()
            : [];
        _icons.Update(fills);
        UpdateHint();
    }

    private void UpdateHint() {
        if (_hintUntil <= 0f) return;

        if (Time.unscaledTime > _hintUntil || Carried.Count == 0 || _phase != Phase.Playing) {
            _hintUntil = 0f;
            if (_hint != null) _hint.Hide(false);
            return;
        }

        if (_hint == null) _hint = JoinPrompt.Create();
        if (_hint != null) _hint.Show("Double tap", "Put the cocoon down", true, true, HeroActionButton.TAUNT);
    }

    /// <summary><c>/debug aura</c>: try out the auras on the own hero.</summary>
    public void DebugAura(string what, string[] rest) => Reply(_aura.Choose(what, rest));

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
        _hintUntil = 0f;
        if (_hint != null) _hint.Hide(true);
    }

    /// <summary>A double tap of Taunt lays the cocoon taken last down.</summary>
    private void UpdateCocoonInput() {
        var hero = HeroController.SilentInstance;
        var input = InputHandler.Instance == null ? null : InputHandler.Instance.inputActions;
        var gameManager = global::GameManager.SilentInstance;
        var controllable = hero != null && hero.acceptingInput && !hero.controlReqlinquished;
        var was = _wasControllable;
        _wasControllable = controllable;
        if (!Active || !_loaded || input == null || gameManager == null || gameManager.isPaused || hero == null ||
            _phase != Phase.Playing) return;

        if (Carried.LastOrDefault() is not { } cocoon) {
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

    private void OnMapShown(GameMap map) {
        if (Active && _status != null) _map.Show(map, _status.Cocoons);
    }

    private void OnMapClosed(GameMap map) => _map.Clear();
}
