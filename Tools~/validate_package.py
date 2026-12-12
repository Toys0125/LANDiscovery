"""Check the distributable Unity package."""

import argparse
import json
from pathlib import Path, PurePosixPath
import re
import sys


ROOT = Path(__file__).resolve().parent.parent


def load_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def require(condition, message):
    if not condition:
        raise ValueError(message)


def validate(tag=None):
    package = load_json(ROOT / "package.json")
    version = package["version"]
    require(re.fullmatch(r"\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?", version), "Invalid version")
    if tag:
        require(tag == f"v{version}", f"Tag {tag} does not match package version {version}")
    require(package["basis"]["channels"] == ["developer", "experimental"], "Verify Basis channel compatibility")

    modules = package["basisServer"]["modules"]
    for module in modules:
        relative = PurePosixPath(module["path"])
        require(not relative.is_absolute() and ".." not in relative.parts, "Unsafe server module path")
        folder = ROOT.joinpath(*relative.parts)
        require(folder.is_dir() and any(folder.rglob("*.cs")), f"Missing server sources: {relative}")
        require(module["assembly"] in ("BasisNetworkServer", "BasisServerTests"), "Unexpected server assembly")
    require(package["basisServer"]["nuget"]["MeaMod.DNS"] == package["vpmDependencies"]["nuget.meamod.dns"],
            "Server and Unity MeaMod.DNS versions differ")

    runtime = load_json(ROOT / "Runtime" / "BasisLanDiscovery.asmdef")
    editor = load_json(ROOT / "Editor" / "BasisLanDiscovery.Editor.asmdef")
    require("WebGL" in runtime["excludePlatforms"], "Multicast runtime must exclude WebGL")
    require(editor["includePlatforms"] == ["Editor"], "Editor code must remain editor-only")

    # Unity ignores hidden paths and directories ending in ~. Every other asset needs a stable GUID.
    assets = [p for p in ROOT.rglob("*") if not any(
        part.startswith(".") or part.endswith("~") for part in p.relative_to(ROOT).parts
    )]
    guids = {}
    for path in assets:
        if path.suffix == ".meta":
            require(path.with_suffix("").exists(), f"Orphaned meta: {path.relative_to(ROOT)}")
            match = re.search(r"^guid: ([a-f0-9]{32})$", path.read_text(encoding="utf-8"), re.MULTILINE)
            require(match is not None, f"Invalid GUID in {path.relative_to(ROOT)}")
            guid = match.group(1)
            require(guid not in guids, f"Duplicate Unity GUID: {path} and {guids.get(guid)}")
            guids[guid] = path
        else:
            require(Path(str(path) + ".meta").is_file(), f"Missing Unity meta: {path.relative_to(ROOT)}")

    languages = sorted((ROOT / "Localization" / "Languages").glob("*.json"))
    english = load_json(ROOT / "Localization" / "Languages" / "en.json")
    expected_keys = {entry["key"] for entry in english["entries"]}
    for path in languages:
        language = load_json(path)
        keys = [entry["key"] for entry in language["entries"]]
        require(language["code"] == path.stem, f"Language code differs from filename: {path.name}")
        require(len(keys) == len(set(keys)), f"Duplicate localization keys: {path.name}")
        require(set(keys) == expected_keys, f"Missing or extra localization keys: {path.name}")
        require(all(entry["value"].strip() for entry in language["entries"]), f"Empty translation: {path.name}")

    for name in ("README.md", "CHANGELOG.md", "LICENSE", "THIRD-PARTY-NOTICES.md"):
        require((ROOT / name).is_file(), f"Missing {name}")
    require(f"## {version} - " in (ROOT / "CHANGELOG.md").read_text(), "Missing changelog release")
    readme = (ROOT / "README.md").read_text(encoding="utf-8")
    require(f'{package["repository"]["url"]}#v{version}' in readme, "README installation URL is out of date")
    require("dooly123/Basis-LAN-Discovery-Package" not in readme, "README points to the old repository")
    print(f'Validated {package["name"]} {version}: {len(guids)} asset GUIDs, '
          f'{len(languages)} languages, {len(modules)} server modules.')


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tag", help="Require a release tag matching the manifest, e.g. v0.1.0")
    args = parser.parse_args()
    try:
        validate(args.tag)
    except (ValueError, KeyError, OSError) as error:
        print(f"Package validation failed: {error}", file=sys.stderr)
        sys.exit(1)
