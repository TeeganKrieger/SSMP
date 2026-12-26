// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Game.Client.Hunt;
using SSMP.Game.World;
using SSMP.Ui.World;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using T = SSMP.Ui.Hunt.HuntUiTexts;
using W = SSMP.Ui.World.WorldWidgets;

namespace SSMP.Ui.Hunt;

/// <summary>
/// What a match writes on the screen: the clock and the objective at the top, a large line in the middle (a waiting
/// hunter, a pause, loading, the end) and the lifeline at the bottom. It takes no input.
/// </summary>
internal class HuntHud {
    private const float BannerTime = 8f;
    private static readonly Color Shade = new(0f, 0f, 0f, 0.55f);

    private GameObject? _root;
    private Image? _cover;
    private Text? _clock;
    private Text? _goal;
    private Text? _main;
    private Text? _sub;
    private Text? _foot;

    private string _bannerTitle = "";
    private string _bannerLine = "";
    private float _bannerUntil;

    private string _shown = "";

    /// <summary>What is on show, for tools.</summary>
    public string State => _shown.Length == 0 ? "nothing" : _shown;

    /// <summary>The result of a match, over whatever comes next.</summary>
    public void Banner(string title, string line) {
        _bannerTitle = title;
        _bannerLine = line;
        _bannerUntil = Time.unscaledTime + BannerTime;
    }

    public void EndBanner() => _bannerUntil = 0f;

    public void Clear() {
        EndBanner();
        _shown = "";
        if (_root != null) Object.Destroy(_root);
        _root = null;
    }

    private struct Content {
        public string Clock;
        public string Goal;
        public string Main;
        public string Sub;
        public string Foot;
        public Color Cover;
    }

    public void Update(
        HuntStatus status, HuntLink link, bool inGame, bool atTitle, double? resumeIn, string lifelineKey,
        bool choosing
    ) {
        var content = new Content { Clock = "", Goal = "", Main = "", Sub = "", Foot = "", Cover = Color.clear };
        var banner = Time.unscaledTime < _bannerUntil;
        // The game's own pause menu has the screen to itself
        var gameMenu = inGame && global::GameManager.SilentInstance is { GameState: GlobalEnums.GameState.PAUSED };

        if (banner) {
            content.Main = _bannerTitle;
            content.Sub = _bannerLine;
            content.Cover = Shade;
        } else if (link.InMatch && inGame) {
            Match(ref content, status, link, resumeIn, lifelineKey, choosing);
        } else if (link.InMatch && atTitle) {
            content.Sub = T.Joining;
        }

        if (gameMenu) {
            content.Main = content.Sub = content.Foot = "";
            content.Cover = Color.clear;
        }

        Draw(content);
    }

    private static void Match(
        ref Content content, HuntStatus status, HuntLink link, double? resumeIn, string lifelineKey, bool choosing
    ) {
        var clock = link.Clock;
        content.Clock = status.TimeLimit is { } limit
            ? $"{HuntTexts.Time(clock)} / {HuntTexts.Time(limit)}"
            : HuntTexts.Time(clock);
        content.Goal = HuntTexts.Goal(status.Rules);

        if (status.Phase == HuntPhase.Loading) {
            content.Main = T.Loading;
            content.Cover = Shade;
            return;
        }

        if (status.Phase == HuntPhase.Paused) {
            content.Main = resumeIn is { } left ? T.GoingOn((int) System.Math.Ceiling(left)) : T.Paused;
            content.Sub = resumeIn != null ? ""
                : (status.PauseReason ?? "") + (status.CanManage ? "\n" + T.ResumeHint : "");
            content.Cover = Shade;
            return;
        }

        if (link.Own is not { } own) return;

        switch (own.Role) {
            case HuntRole.Waiting:
                var wait = own.SpawnAt - clock;
                // Nobody to watch yet: black. Otherwise the other hunters are seen, with the time on top
                var watching = status.Players.Any(p => p.Team == HuntTeam.Hunter && p.Role == HuntRole.Playing);
                if (watching) {
                    if (wait > 0) content.Sub = T.YouStart(HuntTexts.Left(wait));
                } else if (!choosing) {
                    content.Main = wait > 0 ? T.YouStart(HuntTexts.Left(wait)) : "";
                    content.Cover = Color.black;
                }

                break;
            case HuntRole.Out:
                content.Sub = T.Out;
                break;
            case HuntRole.Playing when own.Team == HuntTeam.Hunter && status.Rules.HuntLifelineEvery > 0:
                content.Foot = clock < status.NextLifeline
                    ? T.LifelineIn(HuntTexts.Left(status.NextLifeline - clock))
                    : T.Lifeline(lifelineKey);
                break;
            case HuntRole.Playing when own.Team == HuntTeam.Runner && status.Rules.HuntLoseBy == 1:
                content.Foot = T.Lives(own.Lives);
                break;
        }
    }

    private void Draw(Content c) {
        var now = string.Join("|", c.Clock, c.Goal, c.Main, c.Sub, c.Foot, c.Cover.a.ToString("0.##"));
        if (c is { Clock: "", Main: "", Sub: "", Foot: "" } && c.Cover == Color.clear) {
            _shown = "";
            if (_root != null) _root.SetActive(false);
            return;
        }

        if (_root == null) {
            if (UiManager.UiGameObject == null) return;

            Build();
            _shown = "";
        }

        _root!.SetActive(true);
        if (now == _shown) return;

        _shown = now;
        _cover!.color = c.Cover;
        _clock!.text = c.Clock;
        _goal!.text = c.Goal;
        _main!.text = c.Main;
        _sub!.text = c.Sub;
        _foot!.text = c.Foot;
    }

    private void Build() {
        _root = new GameObject("SSMP_HuntHud");
        var rect = _root.AddComponent<RectTransform>();
        rect.SetParent(UiManager.UiGameObject!.transform, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        // Below the chat and every menu of the mod
        rect.SetAsFirstSibling();
        _cover = _root.AddComponent<Image>();
        _cover.raycastTarget = false;

        _clock = Line(0f, 500f, 800f, 44f, 34, W.Plain);
        _goal = Line(0f, 462f, 900f, 34f, 24, W.Faint);
        _main = Line(0f, 40f, 1400f, 90f, 60, W.Gold);
        _sub = Line(0f, -55f, 1400f, 90f, 32, W.Plain);
        _foot = Line(0f, -495f, 800f, 40f, 28, W.Plain);
    }

    private Text Line(float x, float y, float width, float height, int size, Color color) {
        var text = W.Paragraph(_root!.transform, "", x, y, width, height, size, color);
        var shadow = text.gameObject.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.9f);
        shadow.effectDistance = new Vector2(2f, -2f);
        return text;
    }
}
