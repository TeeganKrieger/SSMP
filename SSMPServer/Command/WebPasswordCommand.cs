// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMPServer.Web;

namespace SSMPServer.Command;

/// <summary>
/// Command that sets the password of the web page. Console only.
/// </summary>
/// <param name="auth">The password and sessions of the web page.</param>
/// <param name="console">Writes to the console only, not to the log file.</param>
internal class WebPasswordCommand(WebAuth auth, Action<string> console) : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/webpassword";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => "Make a new password for the web page, or set your own (console only).";

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] arguments) {
        if (commandSender.Type != CommandSenderType.Console) {
            commandSender.SendMessage("The password can only be set on the server's console.");
            return;
        }

        var own = arguments.Length == 2 ? arguments[1] : null;
        if (arguments.Length > 2 || own is { Length: < WebAuth.MinPasswordLength or > WebAuth.MaxPasswordLength }) {
            commandSender.SendMessage(
                $"Usage: webpassword [password of {WebAuth.MinPasswordLength} or more signs]. " +
                "Without one, a password is made for you."
            );
            return;
        }

        var password = own ?? WebAuth.Generate();
        if (!auth.SetPassword(password)) return;

        if (own == null) console($"New web page password (shown only now, note it down): {password}");
        commandSender.SendMessage("The web page password is changed; everybody has to log in again.");
    }
}
