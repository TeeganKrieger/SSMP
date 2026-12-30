# Tests

Checks that run without the game. They need the .NET SDK (9 or 10) with `dotnet` on the `PATH`, `python3`, `bash`
and, for the first restore, access to the package sources in `nuget.config`. Each script exits non-zero if a check
or the build fails.

## Texts

    bash tests/texts/run.sh [edited.json]

- Every key that the code and the web page ask for exists in `SSMP/Resource/texts.json`, no key is unused and the
  placeholders agree (`check_keys.py`).
- An own `texts.json` beside the DLL wins, and whatever is wrong in it falls back to the built-in text with a log
  line (`override/`).
- With an edited `texts.json` as argument it also lists what that file changes and what is wrong in it. Entries that
  would not be used make the run fail; "too long" is only a warning.

## Web page of the dedicated server

    bash tests/web/run.sh

Compiles the sources of `SSMPServer/` together with the tests, starts the server and its web page on free local
ports and checks login, request limits, settings, worlds and characters, gamemodes, Manhunt, the map and the
picture upload. It uses invented players and worlds, written below `tests/web/bin/`.
