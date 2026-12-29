// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMPServer.Web;
using SSMP.Util;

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
    public string Description => Texts.Get("commands.web_password.description");

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] arguments) {
        if (commandSender.Type != CommandSenderType.Console) {
            commandSender.SendMessage(Texts.Get("commands.web_password.console_only"));
            return;
        }

        var own = arguments.Length == 2 ? arguments[1] : null;
        if (arguments.Length > 2 || own is { Length: < WebAuth.MinPasswordLength or > WebAuth.MaxPasswordLength }) {
            commandSender.SendMessage(
                Texts.Get("commands.web_password.usage", ("fewest", WebAuth.MinPasswordLength))
            );
            return;
        }

        var password = own ?? WebAuth.Generate();
        if (!auth.SetPassword(password)) return;

        if (own == null) console(Texts.Get("commands.web_password.new", ("password", password)));
        commandSender.SendMessage(Texts.Get("commands.web_password.changed"));
    }
}
