#!/usr/bin/env python3
"""Fails when a file that differs from the original project lacks its change notice (LGPL 2.1, section 2b).

Run from anywhere inside the repository: python3 tools/check_license_notices.py
Needs the git history back to the upstream commits below (a shallow clone is not enough).

- A file of the original that was modified carries a notice with dated "Changes:" lines at its top.
  Where the format allows no comment (JSON and the like), CHANGELOG.md lists it.
- A deleted file of the original is listed in CHANGELOG.md.
- A C# file that neither of the two original commits has carries the license line at its top.

The script cannot tell whether the dated lines are complete: add one when you change such a file.
"""
import os
import re
import subprocess
import sys

# The original project's main branch at the time of the fork, and the tip of its entity-sync branch,
# which this fork includes.
ORIGINALS = ("85f2247", "f1bddec")
COMMENTABLE = (".cs", ".csproj", ".props", ".targets", ".xml", ".yml", ".yaml", ".md")


def git(*args):
    return subprocess.run(["git", *args], capture_output=True, text=True, check=True, cwd=ROOT).stdout


def head(path):
    with open(f"{ROOT}/{path}", encoding="utf-8-sig", errors="replace") as file:
        return [line.strip() for _, line in zip(range(40), file)]


def has_changes(lines):
    starts = [i for i, line in enumerate(lines) if re.match(r"(//|#)?\s*Changes:$", line)]
    return bool(starts) and "LGPL" in "\n".join(lines[:starts[0]]) and any(
        re.match(r"(//|#)?\s*(- )?\d{4}-\d\d-\d\d", line) for line in lines[starts[0] + 1:starts[0] + 4])


ROOT = subprocess.run(["git", "rev-parse", "--show-toplevel"], capture_output=True, text=True,
                      check=True).stdout.strip()

modified, deleted = set(), set()
for original in ORIGINALS:
    try:
        output = git("diff", "--name-status", "--no-renames", original)
    except subprocess.CalledProcessError:
        sys.exit(f"Commit {original} is not available. Fetch the full history first.")
    for line in output.splitlines():
        status, path = line.split("\t", 1)
        if status == "M":
            modified.add(path)
        elif status == "D" and original == ORIGINALS[0]:
            deleted.add(path)

tracked = git("ls-files", "--cached", "--others", "--exclude-standard").splitlines()
with open(f"{ROOT}/CHANGELOG.md", encoding="utf-8") as changelog_file:
    changelog = changelog_file.read()

problems = []
for path in sorted(modified - deleted):
    # LICENSE is the license text itself and CHANGELOG.md is the central list
    if path in ("LICENSE", "CHANGELOG.md"):
        continue
    if path.endswith(COMMENTABLE):
        if not has_changes(head(path)):
            problems.append(f"{path}: modified original file without a change notice at the top")
    elif f"`{path}`" not in changelog:
        problems.append(f"{path}: modified original file that is not listed in CHANGELOG.md")
for path in sorted(deleted):
    if f"`{path}`" not in changelog:
        problems.append(f"{path}: deleted original file that is not listed in CHANGELOG.md")
originals = {path for original in ORIGINALS for path in git("ls-tree", "-r", "--name-only", original).splitlines()}
for path in sorted(set(tracked) - originals):
    if path.endswith(".cs") and os.path.exists(f"{ROOT}/{path}") and "LGPL" not in "\n".join(head(path)[:6]):
        problems.append(f"{path}: new C# file without the license line at the top")

print("\n".join(problems) if problems else "All license notices are in place.")
sys.exit(1 if problems else 0)
