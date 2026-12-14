#!/usr/bin/env python3
"""Writes the winget manifests for a release from its zips, and checks them.

    winget_manifests.py write --version 1.2.3 --zips DIR --out DIR [--repo OWNER/NAME]
    winget_manifests.py check --dir DIR

`write` reads markdowny-<version>-win-x64.zip and -win-arm64.zip from --zips, checks that each
holds markdowny/Markdowny.exe, and writes the version, defaultLocale and installer manifests into
--out/manifests/<letter>/<publisher>/<package>/<version>/, as winget-pkgs lays them out. The
installer URLs are the release's download URLs on GitHub.

`check` validates every manifest under --dir against the winget JSON schemas in
.github/winget/schema (needs PyYAML and jsonschema).

See docs/winget.md.
"""

import argparse
import hashlib
import json
import pathlib
import re
import sys
import zipfile

PACKAGE_IDENTIFIER = "tsvb.markdowny"
MANIFEST_VERSION = "1.10.0"
EXECUTABLE = "markdowny/Markdowny.exe"
ARCHITECTURES = {"x64": "x64", "arm64": "arm64"}  # zip name suffix -> winget Architecture
SCHEMA_DIR = pathlib.Path(__file__).resolve().parent.parent / "winget" / "schema"


def quote(value):
    """A YAML double-quoted scalar (JSON string syntax is valid YAML)."""
    return json.dumps(value, ensure_ascii=False)


def sha256(path):
    digest = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest().upper()


def header(kind):
    return (
        f"# yaml-language-server: $schema=https://aka.ms/winget-manifest.{kind}.{MANIFEST_VERSION}.schema.json\n"
        "# Written by .github/scripts/winget_manifests.py for the release workflow.\n\n"
    )


def write(args):
    version = args.version
    if not re.fullmatch(r"\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?", version):
        sys.exit(f"error: {version!r} isn't a version like 1.2.3 or 1.2.3-beta.1")
    repo = args.repo
    zips = pathlib.Path(args.zips)
    publisher, package = PACKAGE_IDENTIFIER.split(".", 1)
    out = pathlib.Path(args.out) / "manifests" / publisher[0].lower() / publisher / package / version
    out.mkdir(parents=True, exist_ok=True)

    installers = []
    for suffix, architecture in ARCHITECTURES.items():
        name = f"markdowny-{version}-win-{suffix}.zip"
        path = zips / name
        if not path.is_file():
            sys.exit(f"error: {path} not found")
        with zipfile.ZipFile(path) as archive:
            entries = {n.replace("\\", "/") for n in archive.namelist()}
        if EXECUTABLE not in entries:
            sys.exit(f"error: {name} has no {EXECUTABLE}, which the manifest points at")
        url = f"https://github.com/{repo}/releases/download/v{version}/{name}"
        installers.append(
            f"- Architecture: {architecture}\n"
            f"  InstallerUrl: {quote(url)}\n"
            f"  InstallerSha256: {sha256(path)}\n"
        )

    prefix = f"PackageIdentifier: {PACKAGE_IDENTIFIER}\nPackageVersion: {quote(version)}\n"
    files = {
        f"{PACKAGE_IDENTIFIER}.yaml": header("version") + prefix +
            "DefaultLocale: en-US\n"
            "ManifestType: version\n"
            f"ManifestVersion: {MANIFEST_VERSION}\n",
        f"{PACKAGE_IDENTIFIER}.locale.en-US.yaml": header("defaultLocale") + prefix +
            "PackageLocale: en-US\n"
            "Publisher: markdowny contributors\n"
            f"PublisherUrl: https://github.com/{repo}\n"
            f"PublisherSupportUrl: https://github.com/{repo}/issues\n"
            "PackageName: markdowny\n"
            f"PackageUrl: https://github.com/{repo}\n"
            "License: MIT\n"
            f"LicenseUrl: https://github.com/{repo}/blob/v{version}/LICENSE\n"
            "Copyright: Copyright (c) 2026 markdowny contributors\n"
            "ShortDescription: A fast, lightweight, editor-first Markdown editor for Windows.\n"
            "Description: |-\n"
            "  markdowny is a native Windows Markdown editor built with WinUI 3. You edit Markdown as text\n"
            "  with syntax highlighting and keyboard-driven formatting; an outline and a rendered preview\n"
            "  are there when you want them.\n"
            "Moniker: markdowny\n"
            "Tags:\n- markdown\n- editor\n- text-editor\n- writing\n- winui\n"
            f"ReleaseNotesUrl: https://github.com/{repo}/releases/tag/v{version}\n"
            "ManifestType: defaultLocale\n"
            f"ManifestVersion: {MANIFEST_VERSION}\n",
        f"{PACKAGE_IDENTIFIER}.installer.yaml": header("installer") + prefix +
            "MinimumOSVersion: 10.0.19041.0\n"
            "InstallerType: zip\n"
            "NestedInstallerType: portable\n"
            "NestedInstallerFiles:\n"
            f"- RelativeFilePath: {EXECUTABLE.replace('/', chr(92))}\n"
            # The folder goes on PATH rather than a link to the exe being made: the app loads the
            # Windows App SDK and its own files from beside the exe, which a link would move.
            "ArchiveBinariesDependOnPath: true\n"
            "Installers:\n" + "".join(installers) +
            "ManifestType: installer\n"
            f"ManifestVersion: {MANIFEST_VERSION}\n",
    }
    for name, text in files.items():
        (out / name).write_text(text, encoding="utf-8", newline="\n")
        print(out / name)


def check(args):
    import jsonschema
    import yaml

    schemas = {}
    for kind in ("version", "defaultLocale", "installer"):
        with open(SCHEMA_DIR / f"manifest.{kind}.{MANIFEST_VERSION}.json", encoding="utf-8") as f:
            schemas[kind] = json.load(f)
    manifests = sorted(pathlib.Path(args.dir).rglob("*.yaml"))
    if not manifests:
        sys.exit(f"error: no manifests under {args.dir}")
    failed = False
    for path in manifests:
        with open(path, encoding="utf-8") as f:
            # BaseLoader keeps every value a string, as winget reads them (1.10 stays "1.10").
            data = yaml.load(f, Loader=yaml.BaseLoader)
        kind = data.get("ManifestType")
        if kind not in schemas:
            print(f"{path}: unknown ManifestType {kind!r}")
            failed = True
            continue
        data = coerce(data, schemas[kind], schemas[kind])
        errors = sorted(jsonschema.Draft7Validator(schemas[kind]).iter_errors(data), key=lambda e: list(e.path))
        for error in errors:
            print(f"{path}: {'/'.join(map(str, error.path)) or '(root)'}: {error.message}")
        failed |= bool(errors)
        if not errors:
            print(f"{path}: valid {kind} manifest")
    if failed:
        sys.exit(1)


def coerce(value, schema, root):
    """Turns the strings BaseLoader gives into the booleans and numbers the schema expects."""
    schema = resolve(schema, root)
    types = schema.get("type")
    types = types if isinstance(types, list) else [types]
    if isinstance(value, dict):
        properties = schema.get("properties", {})
        return {k: coerce(v, properties.get(k, {}), root) for k, v in value.items()}
    if isinstance(value, list):
        return [coerce(v, schema.get("items", {}), root) for v in value]
    if isinstance(value, str):
        if "boolean" in types and value in ("true", "false"):
            return value == "true"
        if "integer" in types and re.fullmatch(r"-?\d+", value):
            return int(value)
    return value


def resolve(schema, root):
    while isinstance(schema, dict) and "$ref" in schema:
        node = root
        for part in schema["$ref"].lstrip("#/").split("/"):
            node = node[part]
        schema = node
    return schema


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    w = commands.add_parser("write")
    w.add_argument("--version", required=True)
    w.add_argument("--zips", required=True)
    w.add_argument("--out", required=True)
    w.add_argument("--repo", default="tsvb/markdowny")
    w.set_defaults(func=write)
    c = commands.add_parser("check")
    c.add_argument("--dir", required=True)
    c.set_defaults(func=check)
    args = parser.parse_args()
    args.func(args)


if __name__ == "__main__":
    main()
