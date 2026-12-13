#!/usr/bin/env python3
"""Publish self-contained TraceDesk bundles with third-party notices."""

import argparse
import errno
import hashlib
import json
from pathlib import Path
import plistlib
import shutil
import stat
import struct
import subprocess
import tempfile
import time
from urllib.request import urlopen
import zipfile


ROOT = Path(__file__).resolve().parent
PROJECT = "TraceDesk.Avalonia"
APP = "TraceDesk"
UPDATER = "TraceDesk.Updater"
RIDS = ("win-x64", "osx-arm64", "osx-x64", "linux-x64")
JQ_VERSION = "1.8.2"
JQ_ASSETS = {
    "win-x64": ("jq-windows-amd64.exe", "a6fc67fedaf9128a3309a1e2ebb8b986aeccf70122ee46d2cb4849e423f0c627"),
    "linux-x64": ("jq-linux-amd64", "b1c22172dd303f3be49e935aa56aa48a8b7a46e0bc838b4997d3bb451495870f"),
}
AVALONIA_NOTICES = ("Avalonia-LICENSE.txt", "Avalonia-NOTICE.md")
VENDORED_NOTICES = {
    **{f"Avalonia{suffix}/11.3.13": AVALONIA_NOTICES for suffix in (
        "", ".Desktop", ".FreeDesktop", ".Native", ".Remote.Protocol", ".Skia",
        ".Themes.Fluent", ".Win32", ".X11",
    )},
    "Avalonia.Controls.DataGrid/11.3.13": ("Avalonia.Controls.DataGrid-LICENSE.txt", "Avalonia-NOTICE.md"),
    "Avalonia.AvaloniaEdit/11.4.1": ("AvaloniaEdit-LICENSE.txt",),
    "MicroCom.Runtime/0.11.0": ("MicroCom.Runtime-LICENSE.txt",),
    "Tmds.DBus.Protocol/0.21.3": ("Tmds.DBus.Protocol-LICENSE.txt",),
    "Net.Codecrete.QrCodeGenerator/3.2.1": ("Net.Codecrete.QrCodeGenerator-LICENSE.txt",),
    "Acornima/1.9.1": ("Acornima.txt",),
    "Jint/4.18.1": ("Jint.txt",),
    "JmesPath.Net/1.1.0": ("JmesPath.Net.txt",),
    "JmesPath.Net.Parser/1.1.0": ("JmesPath.Net.txt",),
    "YamlDotNet/18.1.1": ("YamlDotNet-LICENSE.txt", "YamlDotNet-LibYaml-LICENSE.txt"),
}
PACKAGE_NOTICES = {
    "Avalonia.Angle.Windows.Natives": ("LICENSE",),
    "Newtonsoft.Json": ("LICENSE.md",),
    "SkiaSharp": ("LICENSE.txt", "THIRD-PARTY-NOTICES.txt"),
    "HarfBuzzSharp": ("LICENSE.txt",),
    **{f"{name}.NativeAssets.{platform}": ("LICENSE.txt", "THIRD-PARTY-NOTICES.txt")
       for name in ("SkiaSharp", "HarfBuzzSharp") for platform in ("Win32", "macOS", "Linux")},
}


def publish(args, rid, stage, project=PROJECT, options=()):
    build = stage / "build" if args.build_cache is None else args.build_cache / project
    output = stage / "publish"
    command = [
        args.dotnet, "publish", str(ROOT / "src" / project), "-c", "Release", "-r", rid,
        "--self-contained", "true", "--artifacts-path", str(build), "-o", str(output),
        "-p:DisableTransitiveFrameworkReferenceDownloads=true",
    ]
    command.extend(options)
    for source in args.source:
        command.extend(("--source", source))
    if args.build_log == "compact":
        command.extend(("--tl:off", "--verbosity", "quiet", "-clp:NoSummary"))
    if args.build_log:
        component = "desktop app and core" if project == PROJECT else "automatic updater"
        print(f"      Building the {component}...", flush=True)
        started = time.monotonic()
    try:
        subprocess.run(command, cwd=ROOT, check=True)
    except subprocess.CalledProcessError as error:
        if args.build_log != "compact":
            raise
        print(f"      Failed to build the {component} (exit code {error.returncode}).", flush=True)
        raise SystemExit(error.returncode) from None
    if args.build_log:
        print(f"      Built the {component} in {time.monotonic() - started:.1f} s.", flush=True)
    restore = json.loads((build / "obj" / project / "project.assets.json").read_text(encoding="utf-8-sig"))
    return output, [Path(folder) for folder in restore["packageFolders"]]


def add_notices(manifest, package_folders, rid, destination):
    if not manifest["runtimeTarget"]["name"].endswith("/" + rid):
        raise ValueError(f"Unexpected runtime in the publish manifest for {rid}")
    dependencies = manifest["libraries"]
    runtime = f"Microsoft.NETCore.App.Runtime.{rid}"
    core_runtime = [key.removeprefix("runtimepack.") for key in dependencies
                    if key.startswith(f"runtimepack.{runtime}/")]
    if len(core_runtime) != 1:
        raise ValueError(f"Expected one self-contained .NET runtime pack for {rid}")
    destination.mkdir(parents=True)
    index = ["TraceDesk — third-party notices", f"Distribution: {rid}", ""]

    def copy_and_list(component, files):
        index.append(component)
        for source, filename in files:
            data = source.read_bytes()
            if not data.strip():
                raise ValueError(f"Empty license or notice: {source}")
            target = destination / filename
            if not target.exists():
                target.write_bytes(data)
            elif target.read_bytes() != data:
                raise ValueError(f"Conflicting license or notice: {target}")
            index.append(f"  {filename}")

    def bundled(filename):
        path = ROOT / "licenses" / filename
        if not path.is_file():
            path = ROOT / "src" / PROJECT / "Licenses" / filename
        return path, filename

    def from_package(component, filenames):
        package, version = component.split("/")
        relative = Path(package.lower()) / version.lower()
        folder = next((base / relative for base in package_folders if (base / relative).is_dir()), None)
        if folder is None:
            raise FileNotFoundError(f"Missing restored NuGet package: {component}")
        return [(folder / filename, f"{package}-{filename}") for filename in filenames]

    for component, details in sorted(dependencies.items()):
        if details["type"] not in ("package", "runtimepack"):
            continue
        package = component.split("/")[0]
        if component in VENDORED_NOTICES:
            files = [bundled(filename) for filename in VENDORED_NOTICES[component]]
        elif package in PACKAGE_NOTICES:
            files = from_package(component, PACKAGE_NOTICES[package])
        elif component == f"runtimepack.{core_runtime[0]}":
            files = from_package(core_runtime[0], ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"))
        else:
            raise ValueError(f"Add the license and notices for {component} before publishing.")
        copy_and_list(component.removeprefix("runtimepack."), files)
    if rid in JQ_ASSETS:
        copy_and_list(f"jq/{JQ_VERSION}", [bundled("jq.txt"), bundled("Oniguruma-LICENSE.txt")])
    index.extend(["", "System SQLite copyright information: https://sqlite.org/copyright.html", ""])
    (destination / "THIRD-PARTY-NOTICES.txt").write_text("\n".join(index), encoding="utf-8")


def add_jq(publish_dir, stage, rid):
    asset, checksum = JQ_ASSETS[rid]
    jq = ROOT / ".tools" / ("jq.exe" if rid == "win-x64" else asset)
    if not jq.is_file():
        jq = stage / asset
        url = f"https://github.com/jqlang/jq/releases/download/jq-{JQ_VERSION}/{asset}"
        with urlopen(url, timeout=60) as download, jq.open("wb") as file:
            shutil.copyfileobj(download, file)
    with jq.open("rb") as file:
        if hashlib.file_digest(file, "sha256").hexdigest() != checksum:
            raise ValueError(f"Unexpected SHA-256 for {jq}")
    shutil.copyfile(jq, publish_dir / ("jq.exe" if rid == "win-x64" else "jq"))


def add_mac_metadata(contents, version):
    resources = contents / "Resources"
    resources.mkdir(exist_ok=True)
    numeric_version = version.split("+", 1)[0].split("-", 1)[0]
    with (contents / "Info.plist").open("wb") as file:
        plistlib.dump({
            "CFBundleDisplayName": "TraceDesk", "CFBundleName": "TraceDesk",
            "CFBundleExecutable": APP, "CFBundleIdentifier": "org.tracedesk.TraceDesk",
            "CFBundleIconFile": "TraceDesk.icns", "CFBundlePackageType": "APPL",
            "CFBundleVersion": numeric_version, "CFBundleShortVersionString": numeric_version,
            "NSHighResolutionCapable": True,
        }, file)
    ico = (ROOT / "src" / PROJECT / "Assets" / "TraceDesk.ico").read_bytes()
    for entry in range(struct.unpack_from("<H", ico, 4)[0]):
        width, height, _, _, _, _, size, offset = struct.unpack_from("<BBBBHHII", ico, 6 + 16 * entry)
        png = ico[offset:offset + size]
        if width == height == 0 and png.startswith(b"\x89PNG\r\n\x1a\n"):
            chunk = struct.pack(">4sI", b"ic08", len(png) + 8) + png
            (resources / "TraceDesk.icns").write_bytes(struct.pack(">4sI", b"icns", len(chunk) + 8) + chunk)
            return
    raise ValueError("TraceDesk.ico needs a 256×256 PNG entry for the macOS icon.")


def write_zip(bundle, archive_path, programs, licenses):
    with zipfile.ZipFile(archive_path, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for path in sorted(bundle.rglob("*")):
            if not path.is_file():
                continue
            relative = path.relative_to(bundle.parent).as_posix()
            info = zipfile.ZipInfo.from_file(path, relative)
            info.create_system = 3
            runnable = path in programs or path.suffix.lower() in (".exe", ".dylib")
            mode = 0o755 if runnable else 0o644
            info.external_attr = (stat.S_IFREG | mode) << 16
            info.compress_type = zipfile.ZIP_DEFLATED
            with path.open("rb") as source, archive.open(info, "w") as target:
                shutil.copyfileobj(source, target)
    with zipfile.ZipFile(archive_path) as archive:
        for program in programs:
            info = archive.getinfo(program.relative_to(bundle.parent).as_posix())
            if info.external_attr >> 16 & 0o111 != 0o111:
                raise ValueError(f"Missing executable permissions for {info.filename} in {archive_path}")
        for file in licenses.iterdir():
            if archive.read(file.relative_to(bundle.parent).as_posix()) != file.read_bytes():
                raise ValueError(f"Missing or different notice in {archive_path}: {file.name}")
        bad_entry = archive.testzip()
        if bad_entry:
            raise ValueError(f"Invalid ZIP entry: {bad_entry}")


def build(args, rid, stage):
    published, packages = publish(args, rid, stage)
    manifest = json.loads((published / f"{APP}.deps.json").read_text(encoding="utf-8-sig"))
    version, = (component.split("/", 1)[1] for component, details in manifest["libraries"].items()
                if details["type"] == "project" and component.startswith(f"{APP}/"))
    if rid in ("win-x64", "linux-x64"):
        bundle = stage / f"TraceDesk-{rid}"
        published.rename(bundle)
        licenses = bundle / "licenses"
        if args.build_log:
            print("      Adding jq and third-party licenses...", flush=True)
        add_jq(bundle, stage, rid)
        if rid == "win-x64":
            executable = bundle / f"{APP}.exe"
            runtime = bundle / "coreclr.dll"
        else:
            (bundle / "jq.exe").unlink(missing_ok=True)
            executable = bundle / APP
            runtime = bundle / "libcoreclr.so"
            for name in ("libSkiaSharp.so", "libHarfBuzzSharp.so"):
                if not (bundle / name).is_file():
                    raise FileNotFoundError(f"Missing Linux native library: {name}")
    else:
        bundle = stage / "TraceDesk.app"
        contents = bundle / "Contents"
        contents.mkdir(parents=True)
        binaries = contents / "MacOS"
        published.rename(binaries)
        (binaries / "jq.exe").unlink(missing_ok=True)
        add_mac_metadata(contents, version)
        executable = binaries / APP
        licenses = contents / "Resources" / "licenses"
        runtime = binaries / "libcoreclr.dylib"
    if not executable.is_file() or not runtime.is_file():
        raise FileNotFoundError(f"Incomplete self-contained publish for {rid}")
    add_notices(manifest, packages, rid, licenses)
    programs = [executable]
    # UpdateBundle.Current only supports in-app installation on Windows and macOS.
    if rid == "linux-x64":
        programs.append(bundle / "jq")
        if (bundle / "createdump").is_file():
            programs.append(bundle / "createdump")
    else:
        updater_publish, _ = publish(args, rid, stage / "updater", UPDATER, (
            "-p:PublishTrimmed=true", "-p:TrimMode=full",
            "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:EnableCompressionInSingleFile=true",
        ))
        updater = UPDATER + (".exe" if rid == "win-x64" else "")
        shutil.copyfile(updater_publish / updater, executable.parent / updater)
        programs.append(executable.parent / updater)
    install_manifest = licenses.parent
    files = sorted(path.relative_to(bundle).as_posix() for path in bundle.rglob("*") if path.is_file())
    (install_manifest / ".tracedesk-install-files").write_text("\n".join(files) + "\n", encoding="utf-8")
    if args.bundle_directory is not None:
        destination = args.bundle_directory.absolute()
        if destination.exists() or destination.is_symlink():
            raise FileExistsError(destination)
        destination.parent.mkdir(parents=True, exist_ok=True)
        try:
            return bundle.rename(destination)
        except OSError as error:
            if error.errno != errno.EXDEV and getattr(error, "winerror", None) != 17:
                raise
        # A custom installation directory may be on another volume.
        shutil.copytree(bundle, destination)
        return destination
    archive_path = stage / f"TraceDesk-{version}-{rid}.zip"
    write_zip(bundle, archive_path, programs, licenses)
    return archive_path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet", default="dotnet", help="Path to the .NET 10 SDK executable.")
    parser.add_argument("--rid", action="append", choices=RIDS, help="Build this target. Defaults to all platforms.")
    parser.add_argument("--source", action="append", default=[], help="Optional NuGet source for restore.")
    parser.add_argument("--output", type=Path, default=ROOT / "artifacts", help="Destination for the ZIP archives.")
    parser.add_argument("--bundle-directory", type=Path,
                        help="Publish win-x64 to a new directory without creating an archive.")
    parser.add_argument("--build-cache", type=Path,
                        help="Reuse intermediate MSBuild files for a local Windows build.")
    parser.add_argument("--build-log", choices=("compact", "detailed"),
                        help="Show local build steps and timings. Compact keeps .NET warnings and errors.")
    args = parser.parse_args()
    if args.bundle_directory is not None and args.rid != ["win-x64"]:
        parser.error("--bundle-directory requires --rid win-x64")
    if args.build_cache is not None:
        if args.bundle_directory is None:
            parser.error("--build-cache requires --bundle-directory")
        args.build_cache = args.build_cache.resolve()
    dotnet = shutil.which(args.dotnet)
    if dotnet is None:
        parser.error(f".NET SDK not found: {args.dotnet}")
    args.dotnet = str(Path(dotnet).absolute())
    args.output = args.output.resolve()
    args.output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".avalonia-publish-", dir=args.output) as temporary:
        staging = Path(temporary)
        outputs = []
        for rid in dict.fromkeys(args.rid or RIDS):
            stage = staging / rid
            stage.mkdir()
            outputs.append(build(args, rid, stage))
        for output in outputs:
            if args.bundle_directory is None:
                destination = args.output / output.name
                output.replace(destination)
                output = destination
            if not args.build_log or args.bundle_directory is None:
                print(output, flush=True)


if __name__ == "__main__":
    main()
