// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Game.Client.BossDeath;
using SSMP.Util;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Ui.Hunt;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// What is seen of carried cocoons: auras and indicators, and the tool to try them out (<c>/debug looks</c>), which
/// works in any world and changes nothing but the own picture.
/// </summary>
internal partial class RunManager {
    private const KeyCode LooksKey = KeyCode.F7;

    /// <summary>The id of the own hero while nobody has given one: only tried out.</summary>
    private const ushort TryId = ushort.MaxValue;

    private readonly CarrierAura _aura = new();
    private readonly CocoonIndicators _indicators = new();
    private readonly LooksTry _try = new();
    private LooksPanel? _panel;

    private void RegisterLooks() {
        Infestation.Register();
        LooksSettings.TryBind = Infestation.TryBind;
        var holder = new GameObject("SSMP Looks Panel");
        Object.DontDestroyOnLoad(holder);
        _panel = holder.AddComponent<LooksPanel>();
        _panel.Try = _try;
        _panel.Take = TryTake;
        _panel.Lay = DebugCocoon;
    }

    private void DeregisterLooks() {
        LooksSettings.TryBind = null;
        Infestation.Deregister();
        if (_panel != null) {
            if (_panel.Open) _panel.Toggle();
            Object.Destroy(_panel.gameObject);
            _panel = null;
        }

        _laid?.Destroy();
        _laid = null;
        ClearTriedBody();
        _try.Clear();
        _aura.Clear();
        _indicators.Clear();
    }

    /// <summary>A cocoon only seen here, to try how one is found and taken.</summary>
    private CocoonVisual? _laid;

    /// <summary>The body under it.</summary>
    private BodyVisual? _triedBody;

    private void ClearTriedBody() {
        if (_triedBody != null) Object.Destroy(_triedBody.gameObject);
        _triedBody = null;
    }

    private void TriedBound(bool bound) {
        if (!bound) return;

        if (_triedBody != null) {
            var hero = HeroController.SilentInstance;
            if (hero != null) Take.Show(null, hero.transform.position, null, _triedBody.transform, true);
            _triedBody.Dissolve(true);
        }

        _triedBody = null;
        _try.Clear();
        Reply("The body you bound is alive again: its player would rise here now.");
    }

    /// <summary><c>/debug bundles</c>: which bundles hold the game's art.</summary>
    public void DebugBundles(string[] arguments) => BundleSurvey.Run(arguments, Reply);

    /// <summary>
    /// <c>/debug body</c>, the same as <c>/debug cocoon</c>: a body with a cocoon over it next to the own player. A
    /// needle hit takes the cocoon as a real one, with the show, the aura and the infested bar; hits on enemies fill
    /// it, and the full one is bound into the body. Nothing of it is sent.
    /// </summary>
    public void DebugCocoon() {
        var hero = HeroController.SilentInstance;
        if (hero == null || hero.cState.dead || !_netClient.IsConnected) {
            Reply("Join a world first.");
            return;
        }

        ChapelArt.Prepare(true);
        _laid?.Destroy();
        _try.Clear();
        _laid = CocoonVisual.Create(OnLaidHit);
        if (_laid == null) {
            Reply("The game has no cocoon to show in this room.");
            return;
        }

        var beside = hero.transform.position + new Vector3(hero.cState.facingRight ? 3f : -3f, 0f, 0f);
        var spot = BossDeathManager.SafeStandBelow(hero, beside, 10f) ?? hero.transform.position;
        ClearTriedBody();
        _triedBody = BodyVisual.Create("Friend", "", spot);
        var over = Hung(spot, spot);
        _laid.Place(over.x, over.y);
        Reply("A body lies next to you. Hit the cocoon, fill it on enemies, and bind it at the body.");
    }

    private bool OnLaidHit(HitInstance hit) {
        var hero = HeroController.SilentInstance;
        var laid = _laid;
        if (!hit.IsNailDamage || RemoteAttackComponent.IsRemoteAttack(hit.Source) || hero == null || hero.cState.dead ||
            _bossDeath.IsDown || laid is not { Exists: true } || Take.Running) {
            return false;
        }

        var where = laid.Position;
        var shadow = laid.Figure();
        CocoonBreak.Play(where);
        laid.Destroy();
        _laid = null;
        Take.Start("", where, shadow, 0f);
        _try.Clear();
        _try.Real = true;
        _try.Cocoons = 1;
        return true;
    }

    /// <summary>Nothing of a try is kept through a death, and its body goes with the room.</summary>
    private void EndTried() {
        if (_try.Real && HeroController.SilentInstance is { cState.dead: true }) {
            _try.Clear();
            ClearTriedBody();
        }
    }

    private void TryTake() {
        if (_try.Cocoons >= LooksTry.Most) return;

        _try.Fill[_try.Cocoons] = 0f;
        _try.Cocoons++;
        var hero = HeroController.SilentInstance;
        if (hero != null) _aura.Burst(hero.transform);
    }

    /// <summary>What is drawn anew every frame: shine, auras, indicators and the hint.</summary>
    private void UpdateLooks() {
        if (Input.GetKeyDown(LooksKey) && _panel != null && !AnimationPanel.Typing) _panel.Toggle();
        LooksSettings.Store();
        foreach (var visual in _visuals.Values) visual.Shine(Time.unscaledTime);
        if (_laid is { Exists: true }) _laid.Shine(Time.unscaledTime);
        EndTried();

        var running = Active && _loaded && _status != null && global::GameManager.SilentInstance != null;
        var carriers = new List<(ushort Player, Transform At, List<CarriedLook> Cocoons)>();
        if (running) {
            foreach (var carrier in _status!.Cocoons.Where(c => c.Carrier != null).Select(c => c.Carrier!.Value)
                                            .Distinct().ToList()) {
                // Not before the threads of the cocoon are there
                if (TakeShow.HidesFor(carrier) || carrier == OwnPlayer && TakeShow.Hides) continue;
                if (CarrierTransform(carrier) is { } at) carriers.Add((carrier, at, LooksOf(carrier)));
            }
        }

        var hero = HeroController.SilentInstance;
        // While watching, the display is that of who is watched
        ushort? shownOf = Spectator is { IsActive: true } watching ? watching.Target : OwnPlayer;
        var shown = running && shownOf is { } of ? LooksOf(of) : [];
        if (_try.Cocoons > 0 && !TakeShow.Hides && hero != null && !hero.cState.dead) {
            var tried = Enumerable.Range(0, _try.Cocoons)
                                  .Select(i => new CarriedLook($"Friend {i + 1}", _try.Fill[i], Color.white))
                                  .ToList();
            carriers.RemoveAll(c => c.Player == OwnPlayer);
            carriers.Add((TryId, hero.transform, tried));
            shown = tried;
        }

        _aura.Update(
            carriers.Select(c => (c.Player, c.At, c.Cocoons.Max(o => o.Fill), c.Cocoons.Any(o => o.Fill >= 1f)))
                    .ToList()
        );
        _indicators.Update(shown, carriers);
        UpdateInfestation(running);
        UpdateHint();
    }

    private void UpdateInfestation(bool running) {
        var hero = HeroController.SilentInstance;
        var alive = hero != null && !hero.cState.dead;
        var watching = Spectator is { IsActive: true };
        var real = running && !Rules.CarrierCanBind && !_status!.Over;
        // Until the cocoon is gone, also when it is full
        var own = real && alive && !IsOut && !TakeShow.Hides && Carried.Count > 0;
        var tried = alive && !TakeShow.Hides && _try.Cocoons > 0;
        var watched = real && Spectator?.Target is { } target && !TakeShow.HidesFor(target) &&
                      CarriedBy(target).Count > 0;
        Infestation.Update(own, tried, watching, watched, running || _laid != null);
    }

    private List<CarriedLook> LooksOf(ushort player) {
        var team = Match && ColorUtility.TryParseHtmlString(HuntTexts.RunnerColor, out var runner)
            ? runner
            : Color.white;
        return WithPending(CarriedBy(player), player == OwnPlayer ? _filling + _fill : 0)
               .Select(c => new CarriedLook(
                   NameOf(c.Cocoon.Character, c.Cocoon.Name), c.Cocoon.Needed <= 0 ? 1f : (float) c.Silk / c.Cocoon.Needed, team
               ))
               .ToList();
    }

    /// <summary>
    /// <c>/debug looks</c> opens the window. <c>indicator n</c>, <c>cocoons n</c>, <c>fill i 0..1</c>, <c>take</c>,
    /// <c>hit</c>, <c>carry name</c>, <c>full name</c>, <c>color carry|full name</c>, <c>mix on|off</c> and
    /// <c>reset</c> do the same without it.
    /// </summary>
    public void DebugLooks(string[] arguments) {
        if (_panel == null) {
            Reply("Join a world first.");
            return;
        }

        if (arguments.Length == 0) {
            _panel.Toggle();
            return;
        }

        var looks = LooksSettings.Current;
        var first = arguments.Length > 1 ? arguments[1] : "";
        var second = arguments.Length > 2 ? arguments[2] : "";
        int.TryParse(first, out var number);
        var done = true;
        switch (arguments[0]) {
            case "indicator" when number >= 1 && number <= LooksSettings.Indicators.Length:
                looks.Indicator = number;
                LooksSettings.Changed();
                break;
            case "cocoons" when number is >= 0 and <= LooksTry.Most:
                _try.Cocoons = number;
                break;
            case "fill" when number >= 1 && number <= LooksTry.Most &&
                             float.TryParse(second, NumberStyles.Float, CultureInfo.InvariantCulture, out var fill):
                _try.Fill[number - 1] = Mathf.Clamp01(fill);
                break;
            case "take":
                TryTake();
                break;
            case "hit":
                _try.Hit();
                break;
            case "carry" when LooksSettings.Auras.Contains(first):
                looks.CarryAura = first;
                LooksSettings.Changed();
                break;
            case "full" when LooksSettings.Auras.Contains(first):
                looks.FullAura = first;
                LooksSettings.Changed();
                break;
            case "colour" or "color" when first == "carry" && LooksSettings.CarryColours.Contains(second):
                looks.CarryColour = second;
                LooksSettings.Changed();
                break;
            case "colour" or "color" when first == "full" && LooksSettings.FullColours.Contains(second):
                looks.FullColour = second;
                LooksSettings.Changed();
                break;
            case "mix":
                looks.MixOver = first == "on";
                LooksSettings.Changed();
                break;
            case "reset":
                LooksSettings.Reset();
                break;
            default:
                done = false;
                break;
        }

        Reply(done
            ? $"Looks: {string.Join(" ", arguments)}"
            : "Looks: indicator 1-7, cocoons 0-4, fill 1-4 0..1, take, hit, carry|full <aura>, " +
              "color carry|full <name>, mix on|off, reset. Auras: " + string.Join(", ", LooksSettings.Auras));
    }
}
