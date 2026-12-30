#!/usr/bin/env python3
# Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
"""Prints what thunderstore/CHANGELOG.md says about a version: python3 tools/release_notes.py 1.2.3"""
import pathlib
import re
import sys

text = (pathlib.Path(__file__).resolve().parent.parent / "thunderstore/CHANGELOG.md").read_text(encoding="utf-8")
found = re.search(rf"^## {re.escape(sys.argv[1])}\b[^\n]*\n(.*?)(?=^## |\Z)", text, re.M | re.S)
if not found or not found.group(1).strip():
    sys.exit(f"thunderstore/CHANGELOG.md says nothing about {sys.argv[1]}")
print(found.group(1).strip())
