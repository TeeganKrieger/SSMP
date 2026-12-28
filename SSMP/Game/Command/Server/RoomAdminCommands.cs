// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.World;
using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Command.Server;

/// <summary>
/// What the room commands need of the server: the room of a player with everybody in it (null if they are in none),
/// and sending to one player.
/// </summary>
internal record RoomAdminLink(
    Func<ushort, (string Name, string Scene, IReadOnlyList<ushort> Players)?> Room,
    Action<ushort, SceneEffectData> Send,
    Action<ushort, string> Tell
);

/// <summary>
/// The commands of admins about the room they are in. The server only knows who is there: the games do the work, as
/// only they have the room.
/// </summary>
internal abstract class RoomAdminCommand : IServerCommand, ICommandWithDescription {
    protected readonly RoomAdminLink Link;

    protected RoomAdminCommand(RoomAdminLink link) {
        Link = link;
    }

    public abstract string Trigger { get; }

    public virtual string[] Aliases => [];

    public abstract string Description { get; }

    public bool AuthorizedOnly => true;

    public abstract void Execute(ICommandSender sender, string[] args);

    protected bool TryRoom(ICommandSender sender, out ushort id, out (string Name, string Scene, IReadOnlyList<ushort> Players) room) {
        id = 0;
        room = default;
        if (sender is IPlayerCommandSender player && Link.Room(player.Id) is { } found) {
            id = player.Id;
            room = found;
            return true;
        }

        sender.SendMessage("Only in a room of the game: this is about the room you are in.");
        return false;
    }

    protected void Ask(ushort id, string scene, RoomAdminRequest request, bool answer) => Link.Send(id, new SceneEffectData {
        Kind = SceneEffectData.KindRoomAdmin, Scene = scene, Key = request.Encode(), Flag = answer
    });
}

/// <summary><c>/door list</c> and <c>/door open|close &lt;number|name|all&gt; [--save]</c>.</summary>
internal class DoorCommand : RoomAdminCommand {
    public DoorCommand(RoomAdminLink link) : base(link) {
    }

    public override string Trigger => "/door";

    public override string[] Aliases => ["/doors"];

    public override string Description => "List the doors and gates of your room, or force them open or shut.";

    public override void Execute(ICommandSender sender, string[] args) {
        if (RoomAdmin.ParseDoor(args) is not { } request) {
            sender.SendMessage(RoomAdmin.DoorUsage);
            return;
        }

        if (!TryRoom(sender, out var id, out var room)) return;

        if (request.Verb == "list") {
            Ask(id, room.Scene, request, true);
            return;
        }

        // Everybody in the room, so that what is not synchronised changes too; only the asker is answered
        foreach (var other in room.Players) {
            if (other != id) {
                Link.Tell(other, $"{room.Name} forces doors {(request.Verb == "open" ? "open" : "shut")} here.");
            }

            Ask(other, room.Scene, request, other == id);
        }
    }
}

/// <summary><c>/flags [filter] [page]</c>: the values that matter for the room of the sender.</summary>
internal class FlagsCommand : RoomAdminCommand {
    public FlagsCommand(RoomAdminLink link) : base(link) {
    }

    public override string Trigger => "/flags";

    public override string Description => "List the saved values that your room uses: /flags [filter] [page].";

    public override void Execute(ICommandSender sender, string[] args) {
        if (TryRoom(sender, out var id, out var room)) Ask(id, room.Scene, RoomAdmin.ParseFlags(args), true);
    }
}
