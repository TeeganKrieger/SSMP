#!/bin/bash
# Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
# The checks of SSMP/Resource/texts.json. Offline, no game.
#  1 every key the code and the web page ask for exists, none is unused, the placeholders agree
#  2 the own texts.json beside the DLL wins, and what is wrong in it falls back with a log line
#  3 with an edited texts.json as argument: changed, unknown, missing placeholder, too long, by key.
#    Fails on unknown keys and refused entries; "too long" is only a warning.
# Usage: run.sh [edited.json]
H="$(dirname "$(readlink -f "$0")")"; bad=0
OWN=""
if [ -n "$1" ]; then
    [ -f "$1" ] || { echo "no such file: $1"; exit 2; }
    OWN="$(readlink -f "$1")"
fi
export PYTHONDONTWRITEBYTECODE=1
python3 "$H/check_keys.py" || bad=1
rm -rf "$H/override/bin" "$H/override/obj"
if dotnet build "$H/override/override.csproj" -v q; then
    DLL="$H/override/bin/Debug/net9.0/override.dll"
    dotnet "$DLL" || bad=1
    if [ -n "$OWN" ]; then echo "--- $1"; dotnet "$DLL" "$OWN" || bad=1; fi
else
    bad=1
fi
[ $bad = 0 ] && echo "TEXTS OK" || { echo "TEXTS BAD"; exit 1; }
