// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using GlobalEnums;
using SSMP.Game.Client.BossJoin;
using SSMP.Game.World;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// Binding the body of a dead player with their full cocoon: the prompt over the body, the press that begins it and the
/// action that is sent.
/// </summary>
internal partial class RunManager {
    private const float ReachBeside = 1.8f, ReachAbove = 1.5f;

    private BindShow? _bindShow;
    private BindShow Binder => _bindShow ??= new BindShow(_netClient, _bossDeath);

    private JoinPrompt? _bindPrompt;
    private readonly BindPrompt _overBody = new();
    private bool _promptShown, _buttonShown, _waitingShown;
    private float _bossHintAt;

    /// <summary>Whether a press of Bind begins or goes on with binding a body: then it is no Bind of the game's.</summary>
    private bool BindTaken => _promptShown || _bindShow is { Running: true };

    private void UpdateBinding() {
        var hero = HeroController.SilentInstance;
        var input = InputHandler.Instance == null ? null : InputHandler.Instance.inputActions;
        var gameManager = global::GameManager.SilentInstance;
        var usable = hero != null && input != null && gameManager != null && !gameManager.isPaused &&
                     !UiManager.ChatOpen;

        if (_bindShow is { Running: true } show) {
            ShowBindPrompt(null);
            ShowWaitingPrompt(show.Waiting);
            // The cocoon is gone after the word of it, and its player lives: the server has done it
            if (show.Sent && show.Character.Length > 0 && _status != null &&
                _status.Cocoons.All(c => c.Character != show.Character) &&
                _status.Characters.Any(c => c.Id == show.Character && c.Life == LifeState.Alive)) {
                show.Confirm();
            }

            show.Tick(usable && input!.Cast.WasPressed, usable && input!.Jump.WasPressed);
            return;
        }

        ShowWaitingPrompt(false);
        if (!usable || Take.Running || !hero!.acceptingInput || hero.controlReqlinquished || !hero.cState.onGround ||
            Target(hero) is not { } target) {
            ShowBindPrompt(null);
            return;
        }

        if (_bossDeath.InRealFight) {
            ShowBindPrompt(null);
            if (Time.unscaledTime >= _bossHintAt) {
                _bossHintAt = Time.unscaledTime + 30f;
                Reply("Not during a boss fight.");
                TestEventLog.Log("bind_body", ("step", "refused"), ("reason", "boss_fight"));
            }

            return;
        }

        ShowBindPrompt(target.Body);
        if (!input!.Cast.WasPressed && !input.Up.WasPressed) return;

        ShowBindPrompt(null);
        var character = target.Character;
        TestEventLog.Log("bind_body", ("step", "start"), ("character", character), ("debug", character.Length == 0));
        if (character.Length == 0) {
            Binder.Start("", target.Body.Spot, () => _bindShow!.Confirm(), () => null, TriedBound);
        } else {
            var scene = SceneUtil.GetCurrentSceneName();
            Binder.Start(
                character, target.Body.Spot,
                () => Send(new RunAction { Kind = RunActionKind.Bind, Character = character, Scene = scene }),
                () => WhyNoBind(character), _ => { }
            );
        }
    }

    /// <summary>The body within reach whose full cocoon the own player carries; of a try, an empty name.</summary>
    private (string Character, BodyVisual Body)? Target(HeroController hero) {
        if (_triedBody != null && _try is { Real: true, Cocoons: > 0 } && _try.Fill[0] >= 1f &&
            Reaches(hero, _triedBody)) return ("", _triedBody);

        if (!Active || !_loaded || _phase != Phase.Playing) return null;

        foreach (var cocoon in Carried) {
            if (cocoon.Silk >= cocoon.Needed && _bodies.TryGetValue(cocoon.Character, out var body) &&
                body != null && !body.Dissolving && Reaches(hero, body)) return (cocoon.Character, body);
        }

        return null;
    }

    private static bool Reaches(HeroController hero, BodyVisual body) {
        var from = hero.transform.position - body.Spot;
        return Mathf.Abs(from.x) <= ReachBeside && Mathf.Abs(from.y) <= ReachAbove;
    }

    private string? WhyNoBind(string character) {
        if (!Active) return "no_run";
        if (_phase != Phase.Playing || _mine?.Life != LifeState.Alive) return "life";
        if (_status == null || _status.Over) return "over";

        var cocoon = _status.Cocoons.FirstOrDefault(c => c.Character == character);
        if (cocoon == null) return "body_gone";
        if (cocoon.Carrier != OwnPlayer) return "not_carried";

        return cocoon.BodyScene != SceneUtil.GetCurrentSceneName() ? "body_gone" : null;
    }

    /// <summary>Before it begins: the game's prompt over the body, else its button prompt.</summary>
    private void ShowBindPrompt(BodyVisual? body) {
        if (body == null) {
            if (!_promptShown) return;

            _promptShown = false;
            _overBody.Hide();
            ShowButtonPrompt(false);
            return;
        }

        _promptShown = true;
        if (!_overBody.Show(body.transform)) ShowButtonPrompt(true);
    }

    /// <summary>While she waits for the next press: the button, small and low, not over the body.</summary>
    private void ShowWaitingPrompt(bool show) {
        if (show == _waitingShown) return;

        _waitingShown = show;
        ShowButtonPrompt(show);
    }

    private void ShowButtonPrompt(bool show) {
        if (show == _buttonShown) return;

        _buttonShown = show;
        if (!show) {
            if (_bindPrompt != null) _bindPrompt.Hide(false);
            return;
        }

        if (_bindPrompt == null) _bindPrompt = JoinPrompt.Create();
        if (_bindPrompt != null) _bindPrompt.Show("", "Bind", true, true, HeroActionButton.CAST);
    }

    private void EndBinding(string why) {
        _bindShow?.Release(why);
        ShowBindPrompt(null);
        ShowWaitingPrompt(false);
    }
}
