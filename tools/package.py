#!/usr/bin/env python3
# Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
"""Builds the two downloads of a release into a folder (default: artifacts).

    python3 tools/package.py [--out FOLDER] [--suffix=-dev.12]
    python3 tools/package.py --version        only prints the version

SSMP_Resynced-VERSION.zip          the mod, in the layout of Thunderstore (mod managers and by hand)
SSMP_Resynced_Server-VERSION.zip   the standalone server for Windows, Linux and Mac

Needs Python 3.11 and the .NET 10 SDK, but not the game. Everything in the zips is listed below, so nothing else gets in.
"""
import argparse
import json
import pathlib
import re
import struct
import subprocess
import sys
import tempfile
import tomllib
import zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
STORE = ROOT / "thunderstore"
LICENSES = ["LICENSE", "THIRD-PARTY-LICENSES.md"]
MOD = ["SSMP.dll", "SSMP.pdb", "BouncyCastle.Cryptography.dll"]
SERVER = ["SSMPServer.dll", "SSMPServer.pdb", "SSMPServer.deps.json", "SSMPServer.runtimeconfig.json",
          "SSMP.dll", "SSMP.pdb", "BouncyCastle.Cryptography.dll", "Newtonsoft.Json.dll"]


def project_version(project):
    text = (ROOT / project / f"{project}.csproj").read_text(encoding="utf-8")
    return re.search(r"<Version>([^<]+)</Version>", text).group(1)


def version():
    mod, server = project_version("SSMP"), project_version("SSMPServer")
    if mod != server:
        sys.exit(f"The mod has version {mod}, the server {server}. They have to be the same.")
    if not re.fullmatch(r"\d+\.\d+\.\d+", mod):
        sys.exit(f"Version {mod}: Thunderstore wants three numbers (1.2.3).")
    return mod


def dotnet(*args):
    subprocess.run(["dotnet", *args, "-nologo", "-v", "quiet"], check=True, cwd=ROOT)


def manifest(number):
    package = tomllib.loads((STORE / "thunderstore.toml").read_text(encoding="utf-8"))["package"]
    if not re.fullmatch(r"[a-zA-Z0-9_]{1,128}", package["name"]):
        sys.exit("The name may only have letters, digits and _")
    if len(package["description"]) > 250:
        sys.exit("The description is longer than 250 characters")
    width, height = struct.unpack(">II", (STORE / "icon.png").read_bytes()[16:24])
    if (width, height) != (256, 256):
        sys.exit("icon.png has to be 256x256")
    return package["name"], json.dumps({
        "name": package["name"], "version_number": number, "website_url": package["websiteUrl"],
        "description": package["description"],
        "dependencies": [f"{name}-{wanted}" for name, wanted in package["dependencies"].items()]
    }, indent=2)


def pack(path, files):
    """files: name in the zip -> a path or the content"""
    path.unlink(missing_ok=True)
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as target:
        for name, source in files.items():
            info = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            # The program file for Linux has to stay one
            info.external_attr = (0o755 if name.endswith("/SSMPServer") else 0o644) << 16
            target.writestr(info, source if isinstance(source, str) else source.read_bytes())
    print(f"{path}  {path.stat().st_size // 1024} KB, {len(files)} files")


def main():
    parser = argparse.ArgumentParser(description="Builds the downloads of a release.")
    parser.add_argument("--version", action="store_true", help="only print the version")
    parser.add_argument("--out", default="artifacts")
    parser.add_argument("--suffix", default="", help="goes into the file names, after the version")
    options = parser.parse_args()
    number = version()
    if options.version:
        print(number)
        return

    out = (ROOT / options.out).resolve()
    out.mkdir(parents=True, exist_ok=True)
    name, manifest_text = manifest(number)
    with tempfile.TemporaryDirectory() as folder:
        work = pathlib.Path(folder)
        dotnet("build", "SSMP", "-c", "Release")
        dotnet("publish", "SSMPServer", "-c", "Release", "-o", str(work / "server"))
        # Only for its program file; the rest is the same everywhere
        dotnet("publish", "SSMPServer", "-c", "Release", "-r", "win-x64", "--self-contained", "false",
               "-o", str(work / "win"))
        dotnet("publish", "SSMPServer", "-c", "Release", "-r", "linux-x64", "--self-contained", "false",
               "-o", str(work / "linux"))
        built = ROOT / "bin" / "Release" / "netstandard2.1"

        files = {"manifest.json": manifest_text, "icon.png": STORE / "icon.png", "README.md": STORE / "README.md",
                 "CHANGELOG.md": STORE / "CHANGELOG.md"}
        files |= {name_: ROOT / name_ for name_ in LICENSES}
        files |= {f"plugins/{name_}": built / name_ for name_ in MOD}
        pack(out / f"{name}-{number}{options.suffix}.zip", files)

        top = "SSMP_Resynced_Server/"
        files = {top + name_: work / "server" / name_ for name_ in SERVER}
        files |= {top + "SSMPServer.exe": work / "win" / "SSMPServer.exe",
                  top + "SSMPServer": work / "linux" / "SSMPServer"}
        files |= {top + name_: ROOT / name_ for name_ in [*LICENSES, "README.md", "CHANGELOG.md"]}
        pack(out / f"{name}_Server-{number}{options.suffix}.zip", files)


if __name__ == "__main__":
    main()
