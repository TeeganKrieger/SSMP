// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Game.Client.Room;

/// <summary>
/// A signal with which a room FSM starts a boss when the local player walks into its range. For a player who is not the
/// scene host it only reaches their own copy of the boss, which does nothing, so it is given to the scene host. The room
/// FSM itself does not run there: the host's camera and walls stay as they are until they walk in.
/// </summary>
/// <param name="Scene">The room; the sender may be in one of its extra scenes.</param>
/// <param name="Object">The name of the sending object.</param>
/// <param name="Fsm">The name of its FSM.</param>
/// <param name="Signal">The register event, or the event to the object in <paramref name="Target"/>.</param>
/// <param name="Target">The FSM variable with the receiving object, null for a register event.</param>
/// <param name="Waiting">The states of the host's FSM in which its boss still waits.</param>
internal sealed record StartSignal(
    string Scene,
    string Object,
    string Fsm,
    string Signal,
    string? Target,
    string[] Waiting
);

/// <summary>The start signals that are known.</summary>
internal static class StartSignals {
    private static readonly string[] Chorus = ["Meet Ready", "Remeet Ready"];

    public static readonly StartSignal[] All = [
        // Fourth Chorus: the rematch, and the first encounter (through the resting golem)
        new("Bone_East_08", "Boss Scene", "Control", "ACTIVATE GOLEM", null, Chorus),
        new("Bone_East_08", "Boss Scene", "Control", "WAKE", "Golem_rest", Chorus),
        // Shakra's duel: the pole that calls her
        new("Greymoor_08", "Mapper Call Pole", "Control", "MAPPER CALL", null, ["Idle", "Hit", "Send Event"])
    ];
}
