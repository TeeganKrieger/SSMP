#!/bin/bash
# Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
# Builds the dedicated server's sources together with the web page tests and runs them. No game needed.
H="$(dirname "$(readlink -f "$0")")"
# files the tests leave beside the program
rm -rf "$H"/bin/Debug/net9.0/worlds "$H"/bin/Debug/net9.0/*settings.json "$H"/bin/Debug/net9.0/webpassword.json \
    "$H"/bin/Debug/net9.0/banned.json
dotnet build "$H/webtest.csproj" --no-incremental -v q || { echo "WEB TEST BUILD FAILED"; exit 1; }
dotnet "$H/bin/Debug/net9.0/SSMPServer.dll"
