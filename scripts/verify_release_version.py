#!/usr/bin/env python3
"""Validate committed versions and resolve a stable or preview MSIX release."""
import argparse
import re
from pathlib import Path
from xml.etree import ElementTree

root = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser()
parser.add_argument("--root", type=Path, default=root, help="Directory of the checked-out source")
parser.add_argument("--tag", help="vMAJOR.MINOR.PATCH[-pre-release.N] release tag")
parser.add_argument("--github-output", type=Path, help="Append resolved values to a GitHub Actions output file")
args = parser.parse_args()
root = args.root

number = r"(0|[1-9][0-9]{0,4})"
base = rf"{number}\.{number}\.{number}"
project = ElementTree.parse(root / "GuideAssistant" / "GuideAssistant.csproj").getroot()
versions = [v.text.strip() for v in project.iter("Version") if v.text]
if len(versions) != 1:
    parser.error("Expected exactly one project <Version> element.")
version = versions[0]
match = re.fullmatch(base, version)
if not match or any(int(component) > 65535 for component in match.groups()):
    parser.error(f"Invalid project version: {version}")

manifest = ElementTree.parse(root / "GuideAssistant" / "Package.appxmanifest").getroot()
identity = manifest.find("{http://schemas.microsoft.com/appx/manifest/foundation/windows10}Identity")
if identity is None:
    parser.error("MSIX manifest Identity element is missing.")
stable_msix = f"{version}.0"
if identity.get("Version") != stable_msix:
    parser.error(f"Committed MSIX version {identity.get('Version')!r} must be {stable_msix}")

tag = args.tag or f"v{version}"
tag_match = re.fullmatch(rf"v({base})(?:-pre-release\.([1-9][0-9]{{0,4}}))?", tag)
if not tag_match or tag_match[1] != version:
    parser.error(f"Tag {tag!r} must match v{version} or v{version}-pre-release.N")

serial = int(tag_match[5]) if tag_match[5] else 0
msix_version = stable_msix
if serial:
    if serial > 65535:
        parser.error("Preview serial must be between 1 and 65535.")
    major, minor, patch = map(int, match.groups())
    # Keep a preview above the preceding base version and below the target stable version.
    if patch:
        preview_base = (major, minor, patch - 1)
    elif minor:
        preview_base = (major, minor - 1, 65535)
    elif major:
        preview_base = (major - 1, 65535, 65535)
    else:
        parser.error("v0.0.0 does not support a lower MSIX preview version.")
    msix_version = ".".join(map(str, (*preview_base, serial)))

if args.github_output:
    with args.github_output.open("a", encoding="utf-8") as output:
        output.write(f"release_tag={tag}\nmsix_version={msix_version}\nprerelease={'true' if serial else 'false'}\n")
print(f"Version check passed: {tag} / MSIX {msix_version}")