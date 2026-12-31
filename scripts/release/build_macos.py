#!/usr/bin/env python3
"""Build v2Flux macOS packages (.dmg and portable .zip) on macOS runners."""

import argparse
import os
from pathlib import Path
import shutil
import stat
import struct
import subprocess
import sys
import tempfile
from xml.sax.saxutils import escape
import zipfile

from build import CHANNEL, PROTECTED, ROOT, SOURCE, publish_project, release_tag, version_info
from prepare_inputs import LOCK, MACOS_TARGETS, digest

CPU_TYPE_X64 = 0x01000007
CPU_TYPE_ARM64 = 0x0100000C
EXPECTED_CPU = {
    "x64": CPU_TYPE_X64,
    "arm64": CPU_TYPE_ARM64,
}


def macos_package_names(rid):
    if rid not in MACOS_TARGETS:
        raise ValueError(f"unsupported macOS RID: {rid!r}")
    arch = rid.split("-")[1]
    file_arch = "64" if arch == "x64" else arch
    root = f"v2Flux-macos-{file_arch}"
    return root, f"{root}.zip", f"{root}.dmg", arch


def render_info_plist(version):
    safe_version = escape(version)
    return f"""<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleDevelopmentRegion</key>
  <string>en</string>
  <key>CFBundleLocalizations</key>
  <array>
    <string>en</string>
    <string>ru</string>
  </array>
  <key>CFBundleDisplayName</key>
  <string>v2Flux</string>
  <key>CFBundleExecutable</key>
  <string>v2Flux</string>
  <key>CFBundleIconFile</key>
  <string>AppIcon</string>
  <key>CFBundleIdentifier</key>
  <string>com.v2flux.desktop</string>
  <key>CFBundleName</key>
  <string>v2Flux</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>{safe_version}</string>
  <key>CFBundleVersion</key>
  <string>{safe_version}</string>
  <key>CSResourcesFileMapped</key>
  <true/>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>NSLocalNetworkUsageDescription</key>
  <string>v2Flux needs local network access for its local Mihomo/Xray proxy loop, TUN routing, and user-configured LAN rules.</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.6</string>
</dict>
</plist>
"""


def check_macho_arch(stream, arch, name):
    expected = EXPECTED_CPU[arch]
    header = stream.read(8)
    if len(header) < 8:
        raise ValueError(f"{name} is not a macOS/{arch} Mach-O executable")
    magic_le = struct.unpack_from("<I", header, 0)[0]
    magic_be = struct.unpack_from(">I", header, 0)[0]

    if magic_le == 0xFEEDFACF:
        cputype = struct.unpack_from("<I", header, 4)[0]
        if cputype == expected:
            return
    elif magic_le == 0xCFFAEDFE:
        cputype = struct.unpack_from(">I", header, 4)[0]
        if cputype == expected:
            return
    elif magic_be == 0xCAFEBABE:
        nfat_arch = struct.unpack_from(">I", header, 4)[0]
        if 1 <= nfat_arch <= 16:
            table = stream.read(nfat_arch * 20)
            if len(table) == nfat_arch * 20:
                cpus = {struct.unpack_from(">I", table, i * 20)[0] for i in range(nfat_arch)}
                if expected in cpus:
                    return
    raise ValueError(f"{name} is not a macOS/{arch} Mach-O executable")


def verify_macos_zip(rid, path):
    root, _, _, arch = macos_package_names(rid)
    executables = {"v2Flux", "AmazTool", "bin/xray/xray", "bin/mihomo/mihomo"}
    required = executables | {
        "LICENSE.txt",
        "licenses/Xray.txt",
        "licenses/Mihomo.txt",
        "RELEASE_INPUTS.json",
        "README-MACOS.txt",
        "bin/geoip.dat",
        "bin/geosite.dat",
        "bin/geoip.metadb",
        "bin/Country.mmdb",
        "bin/geoip-only-cn-private.dat",
    }
    with zipfile.ZipFile(path) as archive:
        files = {}
        destinations = {}
        for entry in archive.infolist():
            parts = entry.filename.rstrip("/").split("/")
            if (
                parts[0] != root
                or any(p in ("", ".", "..") or p.casefold() in PROTECTED for p in parts)
                or "\\" in entry.filename
                or ":" in entry.filename
                or stat.S_ISLNK(entry.external_attr >> 16)
            ):
                raise ValueError(f"invalid ZIP entry: {entry.filename}")
            if len(parts) == 1:
                if not entry.is_dir():
                    raise ValueError("ZIP root is not a directory")
                continue
            relative = "/".join(parts[1:])
            if parts[1].casefold() == "binconfigs":
                raise ValueError(f"user configuration in release ZIP: {relative}")
            if relative in destinations:
                raise ValueError(f"duplicate ZIP entry: {relative}")
            destinations[relative] = entry.is_dir()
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
            if entry.create_system != 3 or not ((entry.external_attr >> 16) & stat.S_IXUSR):
                raise ValueError(f"missing macOS execute bit: {name}")
            with archive.open(entry) as stream:
                check_macho_arch(stream, arch, name)
        if corrupt := archive.testzip():
            raise ValueError(f"invalid ZIP checksum: {corrupt}")
    print(f"Verified ZIP {path.name}: {len(files)} files ({rid})", flush=True)


MACHO_MAGICS_LE = {0xFEEDFACF, 0xCFFAEDFE, 0xFEEDFACE, 0xCEFAEDFE}
MACHO_MAGICS_BE = {0xCAFEBABE, 0xBEBAFECA}
MACOS_MAIN_EXES = {"v2Flux", "AmazTool", "bin/xray/xray", "bin/mihomo/mihomo"}


def _is_macho_file(path):
    if path.suffix.lower() in (".dylib", ".so"):
        return True
    try:
        with path.open("rb") as stream:
            header = stream.read(4)
    except OSError:
        return False
    if len(header) < 4:
        return False
    magic_le = struct.unpack_from("<I", header, 0)[0]
    magic_be = struct.unpack_from(">I", header, 0)[0]
    return magic_le in MACHO_MAGICS_LE or magic_be in MACHO_MAGICS_BE


def assemble_app_bundle(portable_dir, app_dir, version):
    contents = app_dir / "Contents"
    macos_dir = contents / "MacOS"
    resources_dir = contents / "Resources"
    if app_dir.exists():
        shutil.rmtree(app_dir)
    macos_dir.mkdir(parents=True, exist_ok=True)
    resources_dir.mkdir(parents=True, exist_ok=True)

    # macOS codesign rejects non-Mach-O data files inside Contents/MacOS/.
    # Keep Mach-O binaries in Contents/MacOS/ and store static data files in
    # Contents/Resources/ with relative symlinks back in Contents/MacOS/.
    for src in sorted(portable_dir.rglob("*")):
        if not src.is_file() or src.is_symlink():
            continue
        rel = src.relative_to(portable_dir)
        rel_posix = rel.as_posix()
        if rel_posix in MACOS_MAIN_EXES or _is_macho_file(src):
            dst = macos_dir / rel
            dst.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(src, dst)
        else:
            res_dst = resources_dir / rel
            res_dst.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(src, res_dst)
            res_dst.chmod(0o644)
            link_dst = macos_dir / rel
            link_dst.parent.mkdir(parents=True, exist_ok=True)
            os.symlink(os.path.relpath(res_dst, link_dst.parent), link_dst)

    marker_res = resources_dir / "NotStoreConfigHere.txt"
    marker_res.write_text(
        "When this file exists, v2Flux stores user configs outside the .app bundle.\n",
        encoding="utf-8",
    )
    marker_res.chmod(0o644)
    marker_link = macos_dir / "NotStoreConfigHere.txt"
    os.symlink(os.path.relpath(marker_res, marker_link.parent), marker_link)

    icon_src = portable_dir / "v2rayN.icns"
    if not icon_src.is_file():
        icon_src = SOURCE / "v2rayN.Desktop" / "v2rayN.icns"
    if icon_src.is_file():
        app_icon = resources_dir / "AppIcon.icns"
        shutil.copyfile(icon_src, app_icon)
        app_icon.chmod(0o644)
    (contents / "Info.plist").write_text(render_info_plist(version), encoding="utf-8")


def render_entitlements_plist():
    return """<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>com.apple.security.cs.allow-jit</key>
    <true/>
    <key>com.apple.security.cs.allow-unsigned-executable-memory</key>
    <true/>
    <key>com.apple.security.cs.disable-library-validation</key>
    <true/>
</dict>
</plist>
"""


def collect_app_sign_targets(app_dir):
    macos_dir = app_dir / "Contents" / "MacOS"
    nested = []
    if macos_dir.is_dir():
        for ext in ("*.dylib", "*.so"):
            for item in sorted(macos_dir.rglob(ext)):
                if item.is_file() and not item.is_symlink():
                    nested.append(item)
        for rel in ("bin/xray/xray", "bin/mihomo/mihomo", "AmazTool"):
            helper = macos_dir / rel
            if helper.is_file() and not helper.is_symlink():
                nested.append(helper)
    targets = list(dict.fromkeys(nested))
    # Signing the .app bundle signs CFBundleExecutable (Contents/MacOS/v2Flux)
    # and seals CodeResources in one pass.
    targets.append(app_dir)
    return targets


def _sign_app_bundle(app_dir, identity="-", entitlements_path=None):
    use_hardened = identity != "-"
    for target in collect_app_sign_targets(app_dir):
        cmd = ["codesign", "--force", "--sign", identity]
        if use_hardened:
            cmd.extend(["--options", "runtime", "--timestamp"])
            if entitlements_path is not None and target.name in ("v2Flux", "AmazTool", app_dir.name):
                cmd.extend(["--entitlements", str(entitlements_path)])
        cmd.append(str(target))
        subprocess.run(cmd, check=True)
    subprocess.run(["codesign", "--verify", "--deep", "--strict", str(app_dir)], check=True)


def _adhoc_sign(path):
    subprocess.run(["codesign", "--force", "--sign", "-", str(path)], check=True)


def _sign_portable_binaries(out):
    targets = [out / name for name in ("v2Flux", "AmazTool", "bin/xray/xray", "bin/mihomo/mihomo")]
    for ext in ("*.dylib", "*.so"):
        for lib in sorted(out.rglob(ext)):
            if lib.is_file() and not lib.is_symlink():
                targets.append(lib)
    for target in dict.fromkeys(targets):
        if target.is_file():
            _adhoc_sign(target)


def _pack_zip(out, path):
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


def _create_dmg(app_dir, dmg_path, staging_dir):
    if staging_dir.exists():
        shutil.rmtree(staging_dir)
    staging_dir.mkdir(parents=True, exist_ok=True)
    shutil.copytree(app_dir, staging_dir / "v2Flux.app", symlinks=True)
    os.symlink("/Applications", staging_dir / "Applications")
    subprocess.run(
        [
            "hdiutil",
            "create",
            "-volname",
            "v2Flux",
            "-srcfolder",
            str(staging_dir),
            "-ov",
            "-format",
            "UDZO",
            str(dmg_path),
        ],
        check=True,
    )


def build_target(rid, tmp, result, version, base, tag, jobs=None, sign_identity="-"):
    root, zip_name, dmg_name, arch = macos_package_names(rid)
    out = tmp / root
    helper = tmp / f"helper-{rid}"
    publish_project("v2rayN.Desktop", rid, out, jobs=jobs)
    publish_project("AmazTool", rid, helper, bundle_native=True, jobs=jobs)
    shutil.copyfile(helper / "AmazTool", out / "AmazTool")
    for group in ("common", rid):
        shutil.copytree(tmp / "inputs" / group, out, dirs_exist_ok=True)
    shutil.copyfile(ROOT / "LICENSE", out / "LICENSE.txt")
    shutil.copyfile(LOCK, out / "RELEASE_INPUTS.json")
    for filename in ("v2Flux", "AmazTool", "bin/xray/xray", "bin/mihomo/mihomo"):
        executable = out / filename
        executable.chmod(executable.stat().st_mode | 0o111)
    (out / "README-MACOS.txt").write_text(
        f"v2Flux {version} (macOS/{arch}), based on v2RayN {base}\n"
        "First launch (unsigned app): xattr -cr /Applications/v2Flux.app\n"
        "Portable ZIP launch: unzip, run xattr -cr ., then ./v2Flux\n"
        "Guide: https://github.com/" + CHANNEL + f"/blob/{tag}/docs/MACOS.md\n"
        "User configs and generated diagnostics may contain sensitive data. Do not publish them.\n",
        encoding="utf-8",
    )
    _sign_portable_binaries(out)

    zip_path = result / zip_name
    _pack_zip(out, zip_path)
    verify_macos_zip(rid, zip_path)

    app_dir = tmp / f"app-{rid}" / "v2Flux.app"
    assemble_app_bundle(out, app_dir, version)
    entitlements_path = tmp / "entitlements.plist"
    entitlements_path.write_text(render_entitlements_plist(), encoding="utf-8")
    _sign_app_bundle(app_dir, identity=sign_identity, entitlements_path=entitlements_path)

    dmg_path = result / dmg_name
    _create_dmg(app_dir, dmg_path, tmp / f"dmg-{rid}")
    if not dmg_path.is_file() or dmg_path.stat().st_size == 0:
        raise ValueError(f"failed to create DMG: {dmg_path}")
    print(f"Created DMG {dmg_path.name} ({dmg_path.stat().st_size} bytes)", flush=True)
    return [zip_path, dmg_path]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--targets", nargs="+", choices=MACOS_TARGETS, default=list(MACOS_TARGETS))
    parser.add_argument("--expect-tag")
    parser.add_argument("--dist", type=Path, required=True)
    parser.add_argument("--cache", type=Path, default=Path(os.environ.get("V2FLUX_RELEASE_CACHE", ROOT / "artifacts/release-cache")))
    parser.add_argument("--jobs", type=int)
    parser.add_argument("--sign-identity", default="-")
    args = parser.parse_args()

    if sys.platform != "darwin":
        parser.exit(1, "build_macos.py must run on macOS (requires codesign and hdiutil).\n")
    if args.dist.exists():
        parser.exit(1, f"output directory already exists: {args.dist}\n")

    version, base, _ = version_info()
    tag = release_tag(version, args.expect_tag)
    args.dist.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".build-macos-", dir=args.dist.parent) as workspace:
        tmp = Path(workspace)
        subprocess.run(
            [sys.executable, str(Path(__file__).with_name("prepare_inputs.py")), "--cache", str(args.cache), "--out", str(tmp / "inputs"), *args.targets],
            check=True,
        )
        result = tmp / "result"
        result.mkdir()
        built = []
        for rid in dict.fromkeys(args.targets):
            built.extend(build_target(rid, tmp, result, version, base, tag, jobs=args.jobs, sign_identity=args.sign_identity))
        checksums = [f"{digest(p)}  {p.name}" for p in sorted(built, key=lambda item: item.name)]
        (result / "SHA256SUMS-macos.txt").write_text("\n".join(checksums) + "\n", encoding="utf-8")
        result.rename(args.dist)
    print(f"macOS release files: {args.dist}", flush=True)


if __name__ == "__main__":
    main()
