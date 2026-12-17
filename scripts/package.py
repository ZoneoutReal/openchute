#!/usr/bin/env python3
"""Publish the Windows runtime bundles and write archives with SHA-256 checksums."""

import argparse
import hashlib
import json
import shutil
import subprocess
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PROJECT = ROOT / "src" / "OpenChute" / "OpenChute.csproj"
ARCHITECTURES = ("win-x64", "win-arm64")


def package(rid: str, version: str, out: Path) -> None:
    folder = out / f"OpenChute-{version}-{rid}"
    if folder.exists():
        shutil.rmtree(folder)
    subprocess.run(
        [
            "dotnet", "publish", str(PROJECT), "-c", "Release", "-r", rid,
            "--self-contained", "true", "-o", str(folder),
            "-p:TargetLatestRuntimePatch=true", "-p:DebugType=None", "-p:DebugSymbols=false",
        ],
        cwd=ROOT,
        check=True,
    )
    for name in ("LICENSE", "README.md", "THIRD-PARTY-NOTICES.md"):
        shutil.copy2(ROOT / name, folder / name)
    shutil.copytree(ROOT / "docs", folder / "docs")
    add_runtime_notices(folder, rid)
    archive = Path(shutil.make_archive(str(folder), "zip", out, folder.name))
    with archive.open("rb") as data:
        digest = hashlib.file_digest(data, "sha256").hexdigest()
    archive.with_suffix(".zip.sha256").write_text(f"{digest}  {archive.name}\n", encoding="ascii")
    print(f"{archive.name}  {digest}")


def add_runtime_notices(folder: Path, rid: str) -> None:
    assets = json.loads((PROJECT.parent / "obj" / "project.assets.json").read_text(encoding="utf-8"))
    runtime = json.loads((folder / "OpenChute.runtimeconfig.json").read_text(encoding="utf-8"))
    for framework in runtime["runtimeOptions"]["includedFrameworks"]:
        name = framework["name"]
        package_path = Path(f"{name.lower()}.runtime.{rid}") / framework["version"]
        package = next((Path(cache) / package_path for cache in assets["packageFolders"]
                        if (Path(cache) / package_path).is_dir()), None)
        if package is None:
            raise FileNotFoundError(f"Runtime notices unavailable for {name} ({rid}).")

        dest = folder / "licenses" / name
        dest.mkdir(parents=True)
        for item in package.iterdir():
            words = item.name.lower()
            if item.is_file() and ("license" in words or "notice" in words):
                shutil.copy2(item, dest / item.name)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rid", choices=ARCHITECTURES, action="append")
    parser.add_argument("--out", type=Path, default=ROOT / "artifacts")
    args = parser.parse_args()
    version = ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/Version")
    if version is None:
        raise ValueError("The project version is missing.")
    for rid in args.rid or ARCHITECTURES:
        package(rid, version, args.out.resolve())


if __name__ == "__main__":
    main()
