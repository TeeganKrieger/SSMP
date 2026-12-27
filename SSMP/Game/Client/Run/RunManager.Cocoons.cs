// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.BossJoin;
using SSMP.Game.Client.Hunt;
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
    private readonly DoubleTapDetector _putDownTap = new();

    /// <summary>Cocoons that were hit and until when the server's answer is waited for.</summary>
    private readonly Dictionary<string, float> _taken = new();

    private float _takeBlocked;

    /// <summary>
    /// Cocoons of a death just now and from when they are seen: the death is shown first. The state is the server's at
    /// once, only the picture waits.
    /// </summary>
    private readonly Dictionary<string, float> _forming = new();

    /// <summary>Who carried each cocoon at the last state, to see one being taken.</summary>
    private readonly Dictionary<string, ushort> _carrying = new();

    /// <summary>
    /// The takings seen: who, whose cocoon, and after which death of theirs. The full show is for the first of each, so
    /// that putting a cocoon down and taking it again is no way to be safe.
    /// </summary>
    private readonly HashSet<(ushort Player, string Character, int Deaths)> _takings = [];

    private TakeShow? _takeShow;

    private TakeShow Take => _takeShow ??= new TakeShow(
        _netClient, _bossDeath, WhyNoTake, at => _aura.Burst(at)
    );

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
        RegisterAnimations();
        // While connecting, before the first room is shown: loading it later would be seen
        TakeVoice.Prepare();
        // Read ahead, so that the art of binding can be loaded as soon as a world is entered
        MonoBehaviourUtil.Instance.StartCoroutine(BundleCatalog.Read(_ => { }));
        EventHooks.GameMapPositionCompassAndCorpse += OnMapShown;
        EventHooks.GameMapCloseQuickMap += OnMapClosed;
    }

    private void DeregisterCocoonHooks() {
        EventHooks.GameMapPositionCompassAndCorpse -= OnMapShown;
        EventHooks.GameMapCloseQuickMap -= OnMapClosed;
        _takeShow?.Release("session");
        EndBinding("session");
        TakeVoice.Unload();
        ChapelArt.Unload();
        DeregisterAnimations();
        ClearCocoons();
        _map.Clear();
    }

    private void ResetCocoonState() {
        _fill = _filling = 0;
        _restAt = 0f;
        _wasSitting = true;
        _putDownTap.Reset();
        _takeShow?.Release("reset");
        EndBinding("reset");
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
        AnswerTake();
        if (carried.Count > 0 && !_hinted && Rules.CanDropCocoon) {
            _hinted = true;
            _hintUntil = Time.unscaledTime + HintSeconds;
        }
    }

    /// <summary>
    /// The threads to whoever else has just taken a cocoon, or without one to be seen the burst of black thread. The
    /// own player's began with the hit. A hunter sees none of it.
    /// </summary>
    private void NoteTaken() {
        var now = _status!.Cocoons.Where(c => c.Carrier != null)
                          .ToDictionary(c => c.Character, c => c.Carrier!.Value);
        if (_carryingKnown && Active && _loaded && !HuntLink.Current.IsHunter) {
            foreach (var pair in now) {
                if (_carrying.TryGetValue(pair.Key, out var before) && before == pair.Value) continue;

                // The own show began with the hit; only now is the taking certain
                if (pair.Value == OwnPlayer) {
                    _takings.Add((pair.Value, pair.Key, DeathsOf(pair.Key)));
                    continue;
                }

                var first = _takings.Add((pair.Value, pair.Key, DeathsOf(pair.Key)));
                if (CarrierTransform(pair.Value) is not { } at) continue;

                if (_visuals.TryGetValue(pair.Key, out var visual) && visual.Exists) {
                    Take.Show(pair.Value, visual.Position, visual.Figure(), at, first);
                } else {
                    _aura.Burst(at);
                }
            }
        }

        _carrying.Clear();
        foreach (var pair in now) _carrying[pair.Key] = pair.Value;
        _carryingKnown = true;
    }

    private int DeathsOf(string character) =>
        _status?.Characters.FirstOrDefault(c => c.Id == character)?.Deaths ?? 0;

    /// <summary>What the server says of the cocoon whose taking is being shown.</summary>
    private void AnswerTake() {
        if (_takeShow is not { Running: true } show || show.Character.Length == 0) return;

        var cocoon = _status!.Cocoons.FirstOrDefault(c => c.Character == show.Character);
        if (cocoon?.Carrier is { } carrier) {
            if (carrier == OwnPlayer) {
                show.Confirm();
                return;
            }
        } else if (show.Waiting != null && cocoon != null) {
            // Some other change; the answer is still to come
            return;
        }

        // Somebody was faster, or it is not hers any more. After the black there is nothing left to hold back
        if (TakeShow.Hides) show.Release("not_hers");
    }

    private string? WhyNoTake() {
        if (!Active) return "no_run";
        if (_phase != Phase.Playing || _mine?.Life != LifeState.Alive) return "life";
        if (_status == null || _status.Over) return "over";
        return Match && HuntLink.Current.Status?.Phase != HuntPhase.Running ? "match" : null;
    }

    /// <summary><c>/debug take</c>: the taking of a cocoon next to the own player, without any.</summary>
    public void DebugTake() {
        var hero = HeroController.SilentInstance;
        if (hero == null || !_netClient.IsConnected || Take.Running) return;

        var at = hero.transform.position + new Vector3(hero.cState.facingRight ? 2.5f : -2.5f, 0.5f, 0f);
        CocoonBreak.Play(at);
        Take.Start("", at, CocoonVisual.Figure(at), 0f);
    }

    private bool TryFill(HitInstance hit) {
        if (_try is { Real: true } && _try.Fill[0] < 1f && !RemoteAttackComponent.IsRemoteAttack(hit.Source)) {
            _try.Hit();
            return true;
        }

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
        UpdateBodies(scene);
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

            var at = new Vector2(cocoon.X, cocoon.Y);
            if (cocoon.BodyScene == scene) at = Hung(at, new Vector2(cocoon.BodyX, cocoon.BodyY));
            visual.Place(at.x, at.y);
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

    /// <summary>How long the message that no more cocoons can be carried is not repeated.</summary>
    private const float FullToldSeconds = 6f;

    private float _fullToldAt;

    /// <summary>A needle hit on a lying cocoon takes it up.</summary>
    private bool OnCocoonHit(string character, HitInstance hit) {
        if (!hit.IsNailDamage || RemoteAttackComponent.IsRemoteAttack(hit.Source)) return false;

        var hero = HeroController.SilentInstance;
        if (!Active || _status == null || _status.Over || hero == null || _phase != Phase.Playing || _bossDeath.IsDown ||
            _mine?.Life != LifeState.Alive || hero.cState.dead || Time.unscaledTime < _takeBlocked ||
            _status.Cocoons.FirstOrDefault(c => c.Character == character) is not { Carrier: null } cocoon ||
            !_visuals.TryGetValue(character, out var visual)) return false;

        if (Carried.Count >= Rules.CocoonsCarried) {
            if (Time.unscaledTime >= _fullToldAt) {
                _fullToldAt = Time.unscaledTime + FullToldSeconds;
                UiManager.InternalChatBox.AddMessage(
                    (Rules.CocoonsCarried == 1
                        ? "You already carry a cocoon."
                        : $"You can carry {Rules.CocoonsCarried} cocoons.") +
                    (Rules.CanDropCocoon ? " Double tap Taunt to put one down." : " Bring its player back first.")
                );
                TestEventLog.Log("run_pickup_full", ("character", character), ("carried", Carried.Count));
            }

            return false;
        }

        // The last resort: a body may have to be bound in this room
        ChapelArt.Prepare(true);
        _takeBlocked = Time.unscaledTime + TakeSeconds;
        _taken[character] = Time.unscaledTime + AnswerSeconds;
        Send(new RunAction { Kind = RunActionKind.PickUp, Character = character });
        TestEventLog.Log("run_pickup", ("character", character), ("scene", cocoon.Scene));
        var where = visual.Position;
        var shadow = visual.Figure();
        CocoonBreak.Play(where);
        visual.Destroy();
        _visuals.Remove(character);
        if (OwnPlayer is not { } own) {
            if (shadow != null) UnityEngine.Object.Destroy(shadow);
        } else {
            if (!_takings.Contains((own, character, DeathsOf(character)))) Take.Start(character, where, shadow, AnswerSeconds);
            else Take.Show(null, where, shadow, hero.transform, false);
        }

        return true;
    }

    private void UpdateHint() {
        if (_hintUntil <= 0f) return;

        // Nothing can be pressed while the cocoon is being taken
        if (_takeShow is { Running: true }) {
            _hintUntil = Time.unscaledTime + HintSeconds;
            return;
        }

        if (Time.unscaledTime > _hintUntil || Carried.Count == 0 || _phase != Phase.Playing) {
            _hintUntil = 0f;
            if (_hint != null) _hint.Hide(false);
            return;
        }

        if (_hint == null) _hint = JoinPrompt.Create();
        if (_hint != null) _hint.Show("Double tap", "Put the cocoon down", true, true, HeroActionButton.TAUNT);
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
        ClearBodies();
        foreach (var visual in _visuals.Values) visual.Destroy();
        _visuals.Clear();
        _hintUntil = 0f;
        if (_hint != null) _hint.Hide(true);
    }

    /// <summary>A double tap of Taunt lays the cocoon taken last down.</summary>
    private void UpdateCocoonInput() {
        // Every frame, also with no run: the debug command has none
        _takeShow?.Tick();
        UpdateBinding();

        var hero = HeroController.SilentInstance;
        var input = InputHandler.Instance == null ? null : InputHandler.Instance.inputActions;
        var gameManager = global::GameManager.SilentInstance;
        var controllable = hero != null && hero.acceptingInput && !hero.controlReqlinquished;
        var was = _wasControllable;
        _wasControllable = controllable;
        if (!Active || !_loaded || input == null || gameManager == null || gameManager.isPaused || hero == null ||
            _phase != Phase.Playing) return;

        if (!Rules.CanDropCocoon || Carried.LastOrDefault() is not { } cocoon) {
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
        if (Active && _status != null) _map.Show(map, _status.Cocoons, OwnPlayer);
    }

    private void OnMapClosed(GameMap map) => _map.Clear();
}
