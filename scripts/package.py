#!/usr/bin/env python3
"""Publish the Windows runtime bundles and write archives with SHA-256 checksums."""

import argparse
import hashlib
import json
import shutil
import tempfile
import re
import subprocess
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PROJECT = ROOT / "src" / "OpenChute" / "OpenChute.csproj"
SETUP_PROJECT = ROOT / "src" / "OpenChute.Setup" / "OpenChute.Setup.csproj"
ARCHITECTURES = ("win-x64", "win-arm64")


def package(rid: str, version: str, out: Path, installer: bool = False) -> None:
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
    if installer:
        build_installer(archive, rid, version, out)


def build_installer(archive: Path, rid: str, version: str, out: Path) -> None:
    expected = f"OpenChute-{version}-{rid}.zip"
    if archive.name != expected or not archive.is_file():
        raise ValueError(f"Expected an existing archive named {expected}.")
    out.mkdir(parents=True, exist_ok=True)
    output = out / f"OpenChute-{version}-{rid}-setup.exe"
    with tempfile.TemporaryDirectory(prefix="openchute-setup-") as folder:
        subprocess.run(
            [
                "dotnet", "publish", str(SETUP_PROJECT), "-c", "Release", "-r", rid,
                "--self-contained", "true", "-o", folder, "-p:PublishSingleFile=true",
                "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:EnableCompressionInSingleFile=true",
                "-p:TargetLatestRuntimePatch=true", "-p:DebugType=None", "-p:DebugSymbols=false",
                f"-p:Version={version}", f"-p:SetupPayload={archive.resolve()}",
            ],
            cwd=ROOT,
            check=True,
        )
        shutil.copy2(Path(folder) / "OpenChute.Setup.exe", output)
    with output.open("rb") as data:
        digest = hashlib.file_digest(data, "sha256").hexdigest()
    output.with_suffix(".exe.sha256").write_text(f"{digest}  {output.name}\n", encoding="ascii")
    print(f"{output.name}  {digest}")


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
    parser.add_argument("--installer", action="store_true", help="Also build native per-user Windows setup executables.")
    parser.add_argument("--setup-from-archive", type=Path, help="Build setup for a previously verified portable release archive.")
    parser.add_argument("--version", help="Version of a previous release when using --setup-from-archive.")
    args = parser.parse_args()
    if args.setup_from_archive:
        if not args.version or not re.fullmatch(r"\d+\.\d+\.\d+", args.version) or len(args.rid or []) != 1:
            parser.error("--setup-from-archive requires one --rid and an explicit three-part --version")
        build_installer(args.setup_from_archive.resolve(), args.rid[0], args.version, args.out.resolve())
        return
    if args.version:
        parser.error("--version requires --setup-from-archive")
    version = ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/Version")
    if version is None:
        raise ValueError("The project version is missing.")
    for rid in args.rid or ARCHITECTURES:
        package(rid, version, args.out.resolve(), args.installer)


if __name__ == "__main__":
    main()
