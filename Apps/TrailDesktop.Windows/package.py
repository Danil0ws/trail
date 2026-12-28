#!/usr/bin/env python3
"""Build the self-contained Windows desktop ZIP from a packaged Windows CLI."""

import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import zipfile

APP = Path(__file__).resolve().parent
OUTPUT = APP / "publish"
NAME = "TrailDesktop-win-x64"
CLI = "trail-windows-x86_64"
RUNNER = "runners/android/Artifacts/trail-runner-android"
COMMANDS = ("trail.exe", "traild.exe")
LICENSES = ("LICENSE", "NOTICE", "THIRD_PARTY_LICENSES.txt", "TRAIL-RUST-LICENSES.txt")
RUNTIMES = ("Microsoft.NETCore.App.Runtime.win-x64", "Microsoft.WindowsDesktop.App.Runtime.win-x64")


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def unpack_cli(archive, folder):
    checksum = archive.with_suffix(".zip.sha256")
    if checksum.read_text(encoding="ascii").split() != [sha256(archive), archive.name]:
        raise ValueError(f"CLI checksum mismatch: {archive.name}")

    # Write only known relative paths. Each input file is copied byte for byte.
    expected = {f"{CLI}/{item}": item for item in (
        *COMMANDS, *LICENSES, RUNNER + ".apk", RUNNER + ".manifest.json"
    )}
    with zipfile.ZipFile(archive) as package:
        if sorted(package.namelist()) != sorted(expected):
            raise ValueError(f"Expected exactly the Windows x64 package layout from scripts/package-cli.py ({CLI}/)")
        for entry, name in expected.items():
            file = folder / name
            file.parent.mkdir(parents=True, exist_ok=True)
            with package.open(entry) as source, file.open("xb") as target:
                shutil.copyfileobj(source, target)
            if file.stat().st_size == 0:
                raise ValueError(f"Empty package member: {name}")

    apk = folder / (RUNNER + ".apk")
    manifest = json.loads((folder / (RUNNER + ".manifest.json")).read_text(encoding="utf-8"))
    if manifest["formatVersion"] != 1 or manifest["apk"] != apk.name or manifest["apkSHA256"] != sha256(apk):
        raise ValueError("The Android Runner does not match its manifest")


def copy_runtime_notices(folder):
    # Use the SDK and exact pack versions resolved by this publish, even with a
    # custom NuGet cache or several installed servicing updates.
    assets = json.loads((APP / "obj/project.assets.json").read_text(encoding="utf-8-sig"))
    framework = assets["project"]["frameworks"]["net10.0-windows"]
    sdk = Path(framework["runtimeIdentifierGraphPath"]).parents[2]
    notices = folder / "licenses"
    notices.mkdir()
    shutil.copyfile(sdk / "LICENSE.txt", notices / "DOTNET-SDK-LICENSE.txt")
    shutil.copyfile(sdk / "ThirdPartyNotices.txt", notices / "DOTNET-SDK-ThirdPartyNotices.txt")

    dependencies = {dep["name"]: dep["version"] for dep in framework["downloadDependencies"]}
    for name in RUNTIMES:
        version = dependencies[name].strip("[]").split(",")[0].strip()
        packages = [Path(root) / name.lower() / version for root in assets["packageFolders"]]
        pack = next((path for path in packages if path.is_dir()), None)
        if pack is None:
            raise ValueError(f"Missing NuGet runtime package {name} {version}")
        files = {file.name.upper(): file for file in pack.iterdir() if file.is_file()}
        license_file = files.get("LICENSE.TXT") or files["LICENSE"]
        target = notices / name
        target.mkdir()
        shutil.copyfile(license_file, target / license_file.name)
        # WindowsDesktop can ship only LICENSE. Copy its notices when supplied.
        for key in ("THIRD-PARTY-NOTICES.TXT", "THIRDPARTYNOTICES.TXT"):
            if key in files:
                shutil.copyfile(files[key], target / files[key].name)
                break
        else:
            if name == RUNTIMES[0]:
                raise ValueError(f"Missing third-party notices in {name} {version}")


def package(cli_zip, dotnet):
    OUTPUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=OUTPUT) as temporary:
        root = Path(temporary)
        cli = root / CLI
        unpack_cli(cli_zip, cli)
        folder = root / NAME
        subprocess.run([
            dotnet, "publish", APP / "TrailDesktop.csproj", "-c", "Release",
            "-r", "win-x64", "--self-contained", "true", f"-p:TrailBin={cli}",
            "-p:DebugType=None", "-o", folder,
        ], cwd=APP, check=True)
        if not (folder / "TrailDesktop.exe").stat().st_size:
            raise ValueError("Empty desktop executable")
        for name in COMMANDS:
            if sha256(folder / name) != sha256(cli / name):
                raise ValueError(f"The publish output did not use the packaged {name}")
        for name in LICENSES:
            shutil.copyfile(cli / name, folder / name)
        shutil.copytree(cli / "runners", folder / "runners")
        copy_runtime_notices(folder)

        package = root / (NAME + ".zip")
        with zipfile.ZipFile(package, "w", zipfile.ZIP_DEFLATED) as archive:
            for path in sorted(folder.rglob("*")):
                if path.is_file():
                    archive.write(path, path.relative_to(root).as_posix())
        with zipfile.ZipFile(package) as archive:
            damaged = archive.testzip()
            if damaged:
                raise ValueError(f"Damaged archive member: {damaged}")
        digest = package.with_suffix(".zip.sha256")
        digest.write_text(f"{sha256(package)}  {package.name}\n", encoding="ascii", newline="\n")
        package.replace(OUTPUT / package.name)
        digest.replace(OUTPUT / digest.name)
        print(OUTPUT / package.name)
        print(OUTPUT / digest.name)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("cli_zip", type=Path, help="Windows x64 CLI ZIP with its .sha256 file beside it")
    parser.add_argument("--dotnet", type=Path, help="Path to the .NET 10 SDK dotnet.exe")
    args = parser.parse_args()
    if sys.platform != "win32":
        parser.error("Build the Windows desktop package on Windows")
    try:
        package(args.cli_zip.resolve(), args.dotnet.resolve() if args.dotnet else "dotnet")
    except (KeyError, ValueError, OSError, zipfile.BadZipFile, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Packaging failed: {error}\n")


if __name__ == "__main__":
    main()
