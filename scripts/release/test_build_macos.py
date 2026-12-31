import io
import json
from pathlib import Path
import struct
import tempfile
import unittest
import xml.etree.ElementTree as ET

import build_macos as bm
import prepare_inputs as inputs
import update_release_notes_macos as notes


class MacOsReleaseTests(unittest.TestCase):
    def test_targets_split_keeps_windows_linux_unchanged(self):
        self.assertEqual(inputs.TARGETS, ("win-x64", "win-arm64", "linux-x64", "linux-arm64"))
        self.assertEqual(inputs.MACOS_TARGETS, ("osx-x64", "osx-arm64"))
        for rid in inputs.MACOS_TARGETS:
            self.assertIn(rid, inputs.ALL_TARGETS)

    def test_inputs_lock_has_valid_macos_entries(self):
        lock = json.loads(inputs.LOCK.read_text(encoding="utf-8"))
        for rid in ("osx-x64", "osx-arm64"):
            entries = lock[rid]
            destinations = {entry[2] for entry in entries}
            self.assertEqual(destinations, {"bin/xray/xray", "bin/mihomo/mihomo"})
            for url, expected, _dest, *_member in entries:
                self.assertTrue(url.startswith("https://"))
                self.assertEqual(len(expected), 64)
                self.assertTrue(all(c in "0123456789abcdef" for c in expected))

    def test_macos_package_names(self):
        self.assertEqual(
            bm.macos_package_names("osx-arm64"),
            ("v2Flux-macos-arm64", "v2Flux-macos-arm64.zip", "v2Flux-macos-arm64.dmg", "arm64"),
        )
        self.assertEqual(
            bm.macos_package_names("osx-x64"),
            ("v2Flux-macos-64", "v2Flux-macos-64.zip", "v2Flux-macos-64.dmg", "x64"),
        )

    def test_render_info_plist_contains_required_keys(self):
        xml_text = bm.render_info_plist("0.1.10")
        root = ET.fromstring(xml_text)
        mapping = {}
        children = list(root.find("dict"))
        for i in range(0, len(children), 2):
            mapping[children[i].text] = children[i + 1].text
        self.assertEqual(mapping["CFBundleExecutable"], "v2Flux")
        self.assertEqual(mapping["CFBundleShortVersionString"], "0.1.10")
        self.assertEqual(mapping["CFBundleVersion"], "0.1.10")
        self.assertEqual(mapping["LSMinimumSystemVersion"], "13.6")
        self.assertTrue(mapping["NSLocalNetworkUsageDescription"].strip())

    def test_assemble_app_bundle_creates_expected_layout(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            portable = base / "portable"
            (portable / "bin").mkdir(parents=True)
            (portable / "v2Flux").write_bytes(b"bin")
            (portable / "bin" / "geoip.dat").write_bytes(b"geo")
            (portable / "v2rayN.icns").write_bytes(b"icns")
            app_dir = base / "v2Flux.app"
            bm.assemble_app_bundle(portable, app_dir, "0.1.10")
            self.assertTrue((app_dir / "Contents/MacOS/v2Flux").is_file())
            self.assertFalse((app_dir / "Contents/MacOS/v2Flux").is_symlink())
            self.assertTrue((app_dir / "Contents/Resources/bin/geoip.dat").is_file())
            self.assertTrue((app_dir / "Contents/MacOS/bin/geoip.dat").is_symlink())
            self.assertEqual((app_dir / "Contents/MacOS/bin/geoip.dat").read_bytes(), b"geo")
            self.assertTrue((app_dir / "Contents/Resources/NotStoreConfigHere.txt").is_file())
            self.assertTrue((app_dir / "Contents/MacOS/NotStoreConfigHere.txt").is_symlink())
            self.assertEqual((app_dir / "Contents/Resources/AppIcon.icns").read_bytes(), b"icns")
            self.assertIn("0.1.10", (app_dir / "Contents/Info.plist").read_text(encoding="utf-8"))

    def test_check_macho_arch_validates_thin_and_fat_headers(self):
        x64_thin = struct.pack("<II", 0xFEEDFACF, bm.CPU_TYPE_X64) + b"\x00" * 56
        arm64_thin = struct.pack("<II", 0xFEEDFACF, bm.CPU_TYPE_ARM64) + b"\x00" * 56
        fat_header = struct.pack(">II", 0xCAFEBABE, 2) + struct.pack(">IIIII", bm.CPU_TYPE_X64, 0, 0, 0, 0) + struct.pack(">IIIII", bm.CPU_TYPE_ARM64, 0, 0, 0, 0)

        bm.check_macho_arch(io.BytesIO(x64_thin), "x64", "xray")
        bm.check_macho_arch(io.BytesIO(arm64_thin), "arm64", "xray")
        bm.check_macho_arch(io.BytesIO(fat_header), "x64", "mihomo")
        bm.check_macho_arch(io.BytesIO(fat_header), "arm64", "mihomo")

        with self.assertRaises(ValueError):
            bm.check_macho_arch(io.BytesIO(x64_thin), "arm64", "xray")
        with self.assertRaises(ValueError):
            bm.check_macho_arch(io.BytesIO(b"\x7fELF\x02\x01" + b"\x00" * 58), "x64", "elf")
        with self.assertRaises(ValueError):
            bm.check_macho_arch(io.BytesIO(b"MZ" + b"\x00" * 62), "x64", "pe")


class MacOsReleaseNotesPatchTests(unittest.TestCase):
    SAMPLE_BODY = (
        "| Платформа / Platform | Скачать / Download |\n"
        "| --- | --- |\n"
        "| Windows x64 | [Download v2Flux for Windows x64](https://github.com/Mako861/v2Flux/releases/download/v0.1.12/v2Flux-windows-64-desktop.zip) |\n"
        "| Linux x64 | [Download v2Flux for Linux x64](https://github.com/Mako861/v2Flux/releases/download/v0.1.12/v2Flux-linux-64.zip) |\n"
        "| macOS (DMG / ZIP) | *Сборки для macOS появятся автоматически, как только завершится сборка GitHub Actions / macOS builds will appear automatically once GitHub Actions finishes* |\n"
        "| Контрольные суммы / Checksums | [SHA256SUMS.txt](https://github.com/Mako861/v2Flux/releases/download/v0.1.12/SHA256SUMS.txt) |\n"
        "\n"
        "## Патч-ноты\n"
        "\n"
        "**v2Flux 0.1.12**. База: v2RayN 8.0.6.\n"
    )

    def test_replaces_pending_row_and_adds_macos_checksums(self):
        updated = notes.patch_release_notes(self.SAMPLE_BODY, "v0.1.12")
        self.assertNotIn("появятся автоматически", updated)
        self.assertIn("v2Flux-macos-arm64.dmg", updated)
        self.assertIn("v2Flux-macos-64.dmg", updated)
        self.assertIn("v2Flux-macos-arm64.zip", updated)
        self.assertIn("v2Flux-macos-64.zip", updated)
        self.assertIn("SHA256SUMS.txt", updated)
        self.assertIn("SHA256SUMS-macos.txt", updated)
        self.assertTrue(updated.endswith("\n## Патч-ноты\n\n**v2Flux 0.1.12**. База: v2RayN 8.0.6.\n"))

    def test_patch_is_idempotent(self):
        once = notes.patch_release_notes(self.SAMPLE_BODY, "v0.1.12")
        twice = notes.patch_release_notes(once, "v0.1.12")
        self.assertEqual(once, twice)
        self.assertEqual(twice.count("v2Flux-macos-arm64.dmg"), 1)
        self.assertEqual(twice.count("SHA256SUMS-macos.txt"), 2)  # link label + URL

    def test_readme_macos_uses_recursive_dot_xattr_command(self):
        source = Path(bm.__file__).read_text(encoding="utf-8")
        self.assertIn("xattr -cr .", source)
        self.assertNotIn("xattr -cr ./v2Flux", source)

    def test_entitlements_plist_contains_dotnet_jit_keys(self):
        root = ET.fromstring(bm.render_entitlements_plist())
        keys = [el.text for el in root.find("dict") if el.tag == "key"]
        self.assertIn("com.apple.security.cs.allow-jit", keys)
        self.assertIn("com.apple.security.cs.allow-unsigned-executable-memory", keys)
        self.assertIn("com.apple.security.cs.disable-library-validation", keys)

    def test_collect_app_sign_targets_orders_inside_out(self):
        with tempfile.TemporaryDirectory() as tmp:
            app_dir = Path(tmp) / "v2Flux.app"
            macos = app_dir / "Contents" / "MacOS"
            (macos / "bin" / "xray").mkdir(parents=True)
            (macos / "bin" / "mihomo").mkdir(parents=True)
            dylib = macos / "libfoo.dylib"
            xray = macos / "bin" / "xray" / "xray"
            mihomo = macos / "bin" / "mihomo" / "mihomo"
            amaz = macos / "AmazTool"
            exe = macos / "v2Flux"
            for p in (dylib, xray, mihomo, amaz, exe):
                p.write_bytes(b"bin")

            targets = bm.collect_app_sign_targets(app_dir)
            self.assertEqual(targets[-1], app_dir)
            self.assertNotIn(exe, targets)
            for dep in (dylib, xray, mihomo, amaz):
                self.assertLess(targets.index(dep), targets.index(app_dir))

    def test_sign_app_bundle_applies_entitlements_to_amaztool(self):
        source = Path(bm.__file__).read_text(encoding="utf-8")
        self.assertIn('("v2Flux", "AmazTool", app_dir.name)', source)
        self.assertIn('for ext in ("*.dylib", "*.so"):', source)
        self.assertNotIn("CFBundleIconName", bm.render_info_plist("0.1.11"))
        self.assertIn('ROOT / "artifacts/release-cache"', source)
