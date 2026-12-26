// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-25: Added a fall argument that shows a way of going down and getting up
// 2026-12-25: Added a spectate argument that watches a player anywhere in the world
// 2026-12-25: Added a looks argument that tries out how carried cocoons look
// 2026-12-26: /debug take
// 2026-12-26: /debug animations
// 2026-12-26: /debug bundles

using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Logging;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Command for executing debug-related things.
/// </summary>
internal class DebugCommand(
    System.Action<int> fall,
    System.Action<string> spectate,
    System.Action<string[]> looks,
    System.Action take, System.Action cocoon, System.Action<string[]> animations, System.Action<string[]> bundles
) : IClientCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/debug";

    /// <inheritdoc />
    public string[] Aliases => ["/dbg"];
    
    /// <inheritdoc />
    public string Description => "Output various debug information to the log.";

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        // /debug fall <1-3>: show one way of going down and getting up, without any death
        if (arguments.Length > 2 && arguments[1] == "fall" && int.TryParse(arguments[2], out var variant)) {
            fall(variant);
            return;
        }

        // /debug spectate <name> | off: watch a player anywhere, and come back
        if (arguments.Length > 2 && arguments[1] == "spectate") {
            spectate(string.Join(" ", arguments, 2, arguments.Length - 2));
            return;
        }

        // /debug cocoon: a cocoon to break, without a dead player
        if (arguments.Length > 1 && arguments[1] is "cocoon" or "body") {
            cocoon();
            return;
        }

        // /debug animations [play <name>|stop|sequence ...]: every clip of Hornet, without arguments the window (F8)
        if (arguments.Length > 1 && arguments[1] == "animations") {
            animations(arguments.Length > 2 ? arguments[2..] : []);
            return;
        }

        // /debug bundles [load <file> [asset]]: where the game's art lies, and what loading it costs
        if (arguments.Length > 1 && arguments[1] == "bundles") {
            bundles(arguments.Length > 2 ? arguments[2..] : []);
            return;
        }

        // /debug take: the show of taking a cocoon, without any
        if (arguments.Length > 1 && arguments[1] == "take") {
            take();
            return;
        }

        // /debug looks [...]: the window and commands that try out how carried cocoons look
        if (arguments.Length > 1 && arguments[1] == "looks") {
            looks(arguments.Length > 2 ? arguments[2..] : []);
            return;
        }

        OutputBindFsmStateNames();
    }

    private void OutputBindFsmStateNames() {
        var heroFsms = HeroController.instance.GetComponents<PlayMakerFSM>();
        foreach (var heroFsm in heroFsms) {
            if (heroFsm.FsmName == "Bind") {
                for (var i = 0; i < heroFsm.FsmStates.Length; i++) {
                    var state = heroFsm.FsmStates[i];

                    Logger.Info($"{i}: {state.name}");
                }

                break;
            }
        }
    }

    private void ListHeroControllerFsmNames() {
        var hc = HeroController.instance;
        Logger.Info($"sprintFSM: {hc.sprintFSM.name}, {hc.sprintFSM.fsm.name}");
        Logger.Info($"sprintFSM: {hc.toolsFSM.name}, {hc.toolsFSM.fsm.name}");
        Logger.Info($"sprintFSM: {hc.mantleFSM.name}, {hc.mantleFSM.fsm.name}");
        Logger.Info($"sprintFSM: {hc.umbrellaFSM.name}, {hc.umbrellaFSM.fsm.name}");
        Logger.Info($"sprintFSM: {hc.silkSpecialFSM.name}, {hc.silkSpecialFSM.fsm.name}");
        Logger.Info($"sprintFSM: {hc.crestAttacksFSM.name}, {hc.crestAttacksFSM.fsm.name}");
        Logger.Info($"sprintFSM: {hc.harpoonDashFSM.name}, {hc.harpoonDashFSM.fsm.name}");
        Logger.Info($"sprintFSM: {hc.superJumpFSM.name}, {hc.superJumpFSM.fsm.name}");
        Logger.Info($"sprintFSM: {hc.bellBindFSM.name}, {hc.bellBindFSM.fsm.name}");
        Logger.Info($"sprintFSM: {hc.wallScrambleFSM.name}, {hc.wallScrambleFSM.fsm.name}");
    }

    private void EquipCloaklessCrest() {
        ToolItemManager.AutoEquip(ToolItemManager.GetCrestByName("Cloakless"), true, true);
    }

    private void EquipCursedCrest() {
        ToolItemManager.AutoEquip(ToolItemManager.GetCrestByName("Cursed"), true, true);
    }

    private void Test() {
        tk2dSpriteAnimationClip clip = null!;

        Logger.Info($"Animation clip: {clip.name}, fps: {clip.fps}, frames length: {clip.frames.Length}");
        for (var i = 0; i < clip.frames.Length; i++) {
            var frame = clip.frames[i];
            if (frame.triggerEvent) {
                var secondsUntilFrame = (i + 1) / clip.fps;

                Logger.Info($"Frame {i} has triggerEvent, seconds until frame: {secondsUntilFrame}");
            }
        }
    }
}
