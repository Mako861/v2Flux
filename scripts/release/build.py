#!/usr/bin/env python3
"""Build the v2Flux Avalonia release from the current checkout (no publishing)."""

import argparse
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import shutil
import stat
import struct
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile

from prepare_inputs import LOCK, TARGETS, digest

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
SOURCE = ROOT / "v2rayN"
CHANNEL = "Mako861/v2Flux"
KEEP_RELEASES = 3
RELEASE_DIR_RE = re.compile(r"^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$")
PROTECTED = ("secrets", ".env", "private", "ssh-keys", "credentials.json", "site-and-bedolaga")


def package_names(rid):
    win = rid.startswith("win-")
    arch = rid.split("-")[1]
    os_name = "windows" if win else "linux"
    root = f"v2Flux-{os_name}-{'64' if arch == 'x64' else arch}"
    return root, root + ("-desktop.zip" if win else ".zip"), os_name, arch


def check_arch(stream, os_name, arch, name):
    header = stream.read(64)
    if len(header) == 64 and os_name == "windows" and header[:2] == b"MZ":
        offset = struct.unpack_from("<I", header, 60)[0]
        if 64 <= offset <= 1024 * 1024:
            stream.seek(offset)
            if stream.read(6) == b"PE\0\0" + struct.pack("<H", {"x64": 0x8664, "arm64": 0xAA64}[arch]):
                return
    if len(header) == 64 and os_name == "linux" and header[:6] == b"\x7fELF\x02\x01":
        if struct.unpack_from("<H", header, 18)[0] == {"x64": 62, "arm64": 183}[arch]:
            return
    raise ValueError(f"{name} is not a {os_name}/{arch} executable")


def verify_zip(rid, path):
    root, _, os_name, arch = package_names(rid)
    ext = ".exe" if os_name == "windows" else ""
    executables = {f"{name}{ext}" for name in ("v2Flux", "AmazTool", "bin/xray/xray", "bin/mihomo/mihomo")}
    required = executables | {"LICENSE.txt", "licenses/Xray.txt", "licenses/Mihomo.txt", "RELEASE_INPUTS.json",
                              "bin/geoip.dat", "bin/geosite.dat", "bin/geoip.metadb", "bin/Country.mmdb",
                              "bin/geoip-only-cn-private.dat"}
    if ext:
        required.update(("README-WINDOWS.txt", "tools/vpn-check-v4.ps1"))
        if arch == "x64":
            required.add("bin/EnableLoopback.exe")
    else:
        required.add("README-LINUX.txt")
    with zipfile.ZipFile(path) as archive:
        files = {}
        destinations = {}
        for entry in archive.infolist():
            parts = entry.filename.rstrip("/").split("/")
            if (parts[0] != root or any(p in ("", ".", "..") or p.casefold() in PROTECTED for p in parts)
                    or "\\" in entry.filename or ":" in entry.filename or stat.S_ISLNK(entry.external_attr >> 16)):
                raise ValueError(f"invalid ZIP entry: {entry.filename}")
            if len(parts) == 1:
                if not entry.is_dir():
                    raise ValueError("ZIP root is not a directory")
                continue
            relative = "/".join(parts[1:])
            if parts[1].casefold() == "binconfigs":
                raise ValueError(f"user configuration in release ZIP: {relative}")
            key = relative.casefold() if ext else relative
            if key in destinations:
                raise ValueError(f"duplicate ZIP entry: {relative}")
            destinations[key] = entry.is_dir()
            if not entry.is_dir():
                files[relative] = entry
        for key in destinations:
            parent = key.rpartition("/")[0]
            while parent:
                if destinations.get(parent) is False:
                    raise ValueError(f"ZIP entry is nested beneath a file: {key}")
                parent = parent.rpartition("/")[0]
        missing = sorted(name for name in required if name not in files or files[name].file_size == 0)
        if missing:
            raise ValueError(f"missing files in {path.name}: {', '.join(missing)}")
        for name in sorted(executables):
            entry = files[name]
            if not ext and (entry.create_system != 3 or not (entry.external_attr >> 16) & stat.S_IXUSR):
                raise ValueError(f"missing Linux execute bit: {name}")
            with archive.open(entry) as stream:
                check_arch(stream, os_name, arch, name)
        if corrupt := archive.testzip():
            raise ValueError(f"invalid ZIP checksum: {corrupt}")
    print(f"Verified ZIP {path.name}: {len(files)} files ({rid})", flush=True)


def git(*args):
    return subprocess.check_output(["git", "-C", str(ROOT), *args], text=True).strip()


def snapshot():
    exclusions = [f":(exclude,glob,icase)**/{n}{suffix}" for n in PROTECTED for suffix in ("", "/**")]
    return git("rev-parse", "HEAD"), git("status", "--porcelain", "--untracked-files=normal", "--", ".", *exclusions)


def version_info():
    props = ET.parse(SOURCE / "Directory.Build.props")
    version = props.findtext("./PropertyGroup/Version", "")
    core = props.findtext("./PropertyGroup/CoreVersion", "")
    revision = props.findtext("./PropertyGroup/CoreRevision", "")
    for number in (version, core):
        if not re.fullmatch(r"(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}", number):
            raise ValueError(f"Expected a three-part version, got {number!r}")
    if not re.fullmatch(r"[a-f0-9]{40}", revision):
        raise ValueError("CoreRevision must be a full Git SHA")
    constants = (SOURCE / "ServiceLib/V2Flux/V2FluxConstants.cs").read_text(encoding="utf-8-sig")
    if f'UpdateRepository = "{CHANNEL}";' not in constants:
        raise ValueError("release channel does not match V2FluxConstants.cs")
    return version, core, revision


def release_tag(version, expected):
    # The last legacy tag carries the same 0.1.0 binary for existing clients.
    if version == "0.1.0" and expected == "v8.0.5.14":
        return expected
    tag = f"v{version}"
    if expected is not None and tag != expected:
        raise ValueError(f"requested tag {expected!r} does not match project version ({tag})")
    return tag


def publish_project(project, rid, output, *, bundle_native=False, trim=False, jobs=None):
    flags = ["-p:IncludeNativeLibrariesForSelfExtract=true"] if bundle_native else []
    if trim:
        flags += ["-p:PublishTrimmed=true", "-p:TrimMode=partial"]
    parallel = "-m" if jobs is None else f"-m:{jobs}"
    subprocess.run(["dotnet", "publish", str(SOURCE / project / f"{project}.csproj"), "-c", "Release",
                    "-r", rid, "--self-contained", "true", "-p:PublishSingleFile=true", "-p:PublishTrimmed=false",
                    "-p:PublishReadyToRun=false", "-nodeReuse:false", parallel, "-o", str(output), *flags],
                   cwd=ROOT, check=True)


def package(rid, tmp, result, version, base, tag, trim=False, jobs=None):
    root, name, os_name, arch = package_names(rid)
    windows = os_name == "windows"
    out = tmp / root
    helper = tmp / f"helper-{rid}"
    publish_project("v2rayN.Desktop", rid, out, trim=trim, jobs=jobs)
    publish_project("AmazTool", rid, helper, bundle_native=True, jobs=jobs)
    updater = "AmazTool.exe" if windows else "AmazTool"
    shutil.copyfile(helper / updater, out / updater)
    for group in ("common", rid):
        shutil.copytree(tmp / "inputs" / group, out, dirs_exist_ok=True)
    shutil.copyfile(ROOT / "LICENSE", out / "LICENSE.txt")
    shutil.copyfile(LOCK, out / "RELEASE_INPUTS.json")
    if windows:
        (out / "tools").mkdir(exist_ok=True)
        shutil.copyfile(HERE / "vpn-check-v4.ps1", out / "tools/vpn-check-v4.ps1")
        launch = "v2Flux.exe"
    else:
        launch = "./v2Flux (unzip with Unix permissions preserved)"
        for filename in ("v2Flux", updater, "bin/xray/xray", "bin/mihomo/mihomo"):
            executable = out / filename
            executable.chmod(executable.stat().st_mode | 0o111)
    (out / f"README-{os_name.upper()}.txt").write_text(
        f"v2Flux {version} ({os_name}/{arch}), based on v2RayN {base}\n"
        f"Extract to a separate directory and run {launch}. Do not start the bundled updater manually.\n"
        "User configs and generated diagnostics may contain sensitive data. Do not publish them.\n"
        f"Application source: https://github.com/{CHANNEL}/tree/{tag}\n"
        "Bundled components: exact source projects/releases in RELEASE_INPUTS.json; see LICENSE.txt and licenses/.\n",
        encoding="utf-8")
    path = result / name
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED, compresslevel=3) as archive:
        for folder, dirs, filenames in os.walk(out):
            dirs[:] = sorted(n for n in dirs if n.casefold() not in PROTECTED)
            for filename in sorted(filenames):
                if filename.casefold() in PROTECTED or filename.endswith((".pdb", ".dbg", ".debug", ".sym")):
                    continue
                entry = Path(folder) / filename
                if entry.is_symlink():
                    raise ValueError(f"symlink in publish output: {entry}")
                archive.write(entry, entry.relative_to(out.parent).as_posix())
    verify_zip(rid, path)
    return dict(name=name, rid=rid, os=os_name, arch=arch, assetRoot=root, size=path.stat().st_size, sha256=digest(path))


def release_notes(version, base, assets):
    """Single deterministic release body: one header and one list of ZIPs."""
    lines = [
        f"# v2Flux {version}",
        "",
        f"Based on v2RayN {base}. Unzip the package for your OS and CPU into a separate directory.",
        "",
    ]
    lines.extend(f"- `{asset['name']}`" for asset in assets)
    return "\n".join(lines) + "\n"


def install_test_result(result, dist):
    """Replace generated test assets only after the new package is verified."""
    if dist.is_symlink() or (dist.exists() and not dist.is_dir()):
        raise ValueError(f"invalid test output directory: {dist}")
    if not dist.exists():
        result.rename(dist)
        return

    sources = sorted(result.iterdir())
    for source in sources:
        destination = dist / source.name
        if destination.is_symlink() or (destination.exists() and not destination.is_file()):
            raise ValueError(f"invalid existing test asset: {destination}")

    backup = dist / ".rollback"
    backup.mkdir()  # A second installation cannot replace assets concurrently.
    installed = []
    try:
        for source in sources:
            destination = dist / source.name
            if destination.exists():
                destination.replace(backup / source.name)
            source.replace(destination)
            installed.append(destination)
    except OSError:
        # Preserve rollback files if restoration itself fails.
        for destination in reversed(installed):
            destination.unlink()
        for old in backup.iterdir():
            old.replace(dist / old.name)
        backup.rmdir()
        raise
    shutil.rmtree(backup)


def prune_old_releases(release_root: Path, *, keep: int = KEEP_RELEASES, preserve: Path | None = None) -> list[Path]:
    """Keep the newest `keep` semver release dirs (`vX.Y.Z`) plus `preserve`."""
    if keep < 1 or not release_root.is_dir():
        return []
    candidates = []
    for entry in release_root.iterdir():
        if entry.is_symlink() or not entry.is_dir():
            continue
        match = RELEASE_DIR_RE.fullmatch(entry.name)
        if match:
            version_key = tuple(int(part) for part in match.groups())
            candidates.append((version_key, entry))
    candidates.sort(key=lambda item: item[0], reverse=True)
    preserved = preserve.resolve() if preserve is not None else None
    keep_paths = {entry.resolve() for _, entry in candidates[:keep]}
    if preserved is not None:
        keep_paths.add(preserved)
    removed = []
    for _, entry in candidates:
        if entry.resolve() in keep_paths:
            continue
        shutil.rmtree(entry)
        removed.append(entry)
    return removed


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--targets", nargs="+", choices=TARGETS)
    parser.add_argument("--test", action="store_true", help="Build Windows x64 into the single replaceable test-win-x64 directory")
    parser.add_argument("--dist", type=Path, help="New directory for the assembled release")
    parser.add_argument("--cache", type=Path, default=ROOT / "artifacts/release-cache")
    parser.add_argument("--require-tag", action="store_true", help="Require clean HEAD at v<Version> and all four targets")
    parser.add_argument("--expect-tag", help="Require the specified tag to equal v<Version>")
    parser.add_argument("--trim", action="store_true", help="Experimental: publish with PublishTrimmed=partial (smaller ZIP, lower RSS; needs smoke)")
    parser.add_argument("--jobs", type=int, help="Limit MSBuild processes (default: parallel; 1 for restricted build environments)")
    parser.add_argument("--verify-zip", nargs=2, metavar=("RID", "ZIP"))
    args = parser.parse_args()
    try:
        if args.verify_zip:
            rid, path = args.verify_zip
            if rid not in TARGETS:
                raise ValueError(f"unsupported target: {rid}")
            verify_zip(rid, Path(path))
            return
        if args.test:
            if args.dist is not None or args.require_tag or (args.targets is not None and args.targets != ["win-x64"]):
                raise ValueError("--test uses the fixed test-win-x64 output and Windows x64 only")
            args.targets = ["win-x64"]
        elif args.targets is None:
            args.targets = TARGETS
        if len(set(args.targets)) != len(args.targets):
            raise ValueError("duplicate target")
        if args.jobs is not None and args.jobs < 1:
            raise ValueError("--jobs must be positive")
        for tool in ("git", "dotnet", "curl"):
            if not shutil.which(tool):
                raise ValueError(f"missing required tool: {tool}")
        version, base, revision = version_info()
        tag = release_tag(version, args.expect_tag)
        commit, status = snapshot()
        if args.require_tag and (status or set(args.targets) != set(TARGETS)
                                 or git("rev-parse", "--verify", f"refs/tags/{tag}^{{commit}}") != commit):
            raise ValueError(f"release requires all targets and a clean checkout at {tag}")
        dist = (ROOT / "artifacts/release" / "test-win-x64" if args.test
                else args.dist or ROOT / "artifacts/release" / tag).absolute()
        if not args.test and (dist.exists() or dist.is_symlink()):
            raise ValueError(f"destination already exists; choose a new --dist: {dist}")
        dist.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix=".build-release-", dir=dist.parent) as temp:
            tmp = Path(temp)
            result = tmp / "result"
            result.mkdir()
            subprocess.run([sys.executable, str(HERE / "prepare_inputs.py"), "--cache", str(args.cache),
                            "--out", str(tmp / "inputs"), *args.targets], check=True)
            assets = [package(rid, tmp, result, version, base, tag, trim=args.trim, jobs=args.jobs) for rid in args.targets]
            if snapshot() != (commit, status):
                raise ValueError("checkout changed while building")
            manifest = dict(product="v2Flux", version=version, displayVersion=version, tag=tag, commit=commit,
                            coreVersion=base, coreRevision=revision,
                            dirty=bool(status), base=f"v2RayN {base}", license="GPL-3.0", channel=CHANNEL,
                            inputs={"lockSha256": digest(LOCK)}, assets=assets,
                            builtAt=datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"))
            (result / "release-manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
            (result / "SHA256SUMS.txt").write_text("".join(f"{a['sha256']}  {a['name']}\n" for a in assets), encoding="utf-8")
            (result / "RELEASE_NOTES.md").write_text(release_notes(version, base, assets), encoding="utf-8")
            # The handoff must be publishable from Windows where gh is
            # authenticated; include the publisher itself so a build cannot
            # produce a directory without it.
            shutil.copy2(HERE / "publish.py", result / "publish.py")
            if args.test:
                install_test_result(result, dist)
            else:
                result.rename(dist)
                if args.dist is None:
                    pruned = prune_old_releases(dist.parent, preserve=dist)
                    if pruned:
                        print(f"Pruned old releases: {', '.join(p.name for p in pruned)}")
        print(f"Release files: {dist}")
    except (OSError, ValueError, zipfile.BadZipFile, subprocess.CalledProcessError) as error:
        parser.exit(1, f"release build: {error}\n")


if __name__ == "__main__":
    main()
