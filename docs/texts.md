# Editing the mod's texts

The wording that players read is in one file, [`SSMP/Resource/texts.json`](../SSMP/Resource/texts.json). It is grouped
the way you see it in the game (main menu, worlds and characters, server settings, gamemodes and rules, Manhunt, chat
news, commands, errors, the answers of the web page), and each key says where the text is.

## How to edit

A line looks like this. Change only what is right of the colon, between the quotes.

```json
"new_help": "Starts a new game. Everyone who joins plays in this world.",
```

- A quote inside a text is written `\"`, a new line `\n`.
- Words in braces, such as `{player}` or `{count}`, are filled in by the game. Keep each of them; you can move them
  around in the sentence. Do not invent new ones.
- Some texts have a form for one and a form for several (`help_one_character`, `help_characters`). Change both.

## Trying an edit without building

Put a `texts.json` beside the DLL (the folder of `SSMP.dll` in the BepInEx plugins; for the standalone server the
folder of `SSMP.dll` there) and restart. You can copy the whole file, or write only the entries you change, in the same
groups:

```json
{
  // comments are allowed here
  "worlds": { "new_help": "A fresh start for everyone who joins." }
}
```

The log says how many texts were taken. An entry that cannot be used (unknown key, missing or unknown placeholder,
empty) is named in the log with its line, and the built-in text is shown. If the file is not valid JSON, the log says
at which line, and all built-in texts are shown.

Some texts are sent by the server: why you cannot join or teleport, what a Manhunt match announces, the answers of
server commands and of the web page. They come from the server's file. If you host from the game, that is your own.

## Making the change permanent

Edit `SSMP/Resource/texts.json` and build. It is inside the DLL.

## Not in the file

- The web page itself (`SSMPServer/Web/Page`): its labels are still in the page's own files.
- Place names on the web page's map (`SSMPServer/Web/SketchMap.cs`).
- Command words, setting names typed into commands, and developer commands (`/debug`, `/netsim`, `/netstats`, the room
  and world data repair commands, `log`).
- The log, and the messages of the console when the server starts.
- Names that come from the game's own language files.
