// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// The own texts.json: it wins, and what is wrong in it falls back to the built-in text with a log line.
using SSMP.Logging;
using SSMP.Util;

if (args.Length > 0) return Owner.Report(args[0]);

var bad = 0;
void Check(string what, bool ok) {
    if (!ok) {
        bad++;
        Console.WriteLine("FAIL " + what + "\n  " + string.Join("\n  ", Logger.Lines));
    }
}

var folder = Directory.CreateTempSubdirectory("texts").FullName;
var file = Path.Combine(folder, "texts.json");
void Own(string? content) {
    File.Delete(file);
    if (content != null) File.WriteAllText(file, content);
    Logger.Lines.Clear();
    Texts.Reload(folder);
}

bool Logged(params string[] parts) => Logger.Lines.Any(l => parts.All(l.Contains));

Own(null);
Check("built-in", Texts.Get("buttons.back") == "Back" && Logger.Lines.Count == 0);
Check("placeholder", Texts.Get("cocoons.news_died", ("name", "Ann {x}")) == "Ann {x} died, but can still be revived.");
Check("lists", Texts.JoinNames(["Ann", "Ben", "Cat"]) == "Ann, Ben and Cat");

Own("""
    // a comment is allowed
    { "buttons": { "back": "Zurueck" /* and here */ }, "cocoons": { "news_died": "{name} is gone." } }
    """);
Check("own wins", Texts.Get("buttons.back") == "Zurueck" && Texts.Get("buttons.yes") == "Yes");
Check("own with placeholder", Texts.Get("cocoons.news_died", ("name", "Ann")) == "Ann is gone.");

Own("""
    {
      "cocoons": {
        "news_died": "Gone.",
        "news_fallen": "{name} and {boss}"
      },
      "buttons": { "back": "", "yes": 5, "no": "Nope" },
      "nothing": { "here": "x" }
    }
    """);
Check("missing placeholder", Texts.Get("cocoons.news_died", ("name", "Ann")) == "Ann died, but can still be revived." &&
                             Logged("cocoons.news_died", "line 3", "{name}"));
Check("unknown placeholder", Texts.Get("cocoons.news_fallen", ("name", "Ann")) == "Ann has died permanently." &&
                             Logged("cocoons.news_fallen", "{boss}"));
Check("empty", Texts.Get("buttons.back") == "Back" && Logged("buttons.back", "empty"));
Check("no text", Texts.Get("buttons.yes") == "Yes" && Logged("buttons.yes", "quotes"));
Check("unknown key", Logged("nothing.here", "no such text"));
Check("the good one still counts", Texts.Get("buttons.no") == "Nope");

foreach (var broken in new[] { "{\n  \"buttons\": {\n    \"back\": \"x\"\n    \"yes\": \"y\"\n  }\n}", "[1]", "", "{" }) {
    Own(broken);
    Check("broken: " + broken, Texts.Get("buttons.back") == "Back" && Logger.Lines.Count > 0);
}

Own("{\n  \"buttons\": {\n    \"back\": \"x\"\n    \"yes\": \"y\"\n  }\n}");
Check("line of broken JSON", Logged("line 4"));

Check("missing key does not throw", Texts.Get("no.such.key") == "no.such.key" && Logged("no.such.key"));

var builtIn = Texts.Reload(folder);
foreach (var (key, text) in builtIn) Check("built-in within the limit: " + key, Limits.Over(key, text, text) == null);
Directory.Delete(folder, true);
Console.WriteLine(bad == 0 ? "OVERRIDE OK" : $"OVERRIDE BAD ({bad})");
return bad == 0 ? 0 : 1;

namespace SSMP.Logging {
    internal static class Logger {
        public static readonly List<string> Lines = [];
        public static void Info(string line) { }
        public static void Warn(string line) => Lines.Add(line);
        public static void Error(string line) => Lines.Add(line);
    }
}
