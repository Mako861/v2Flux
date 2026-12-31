import pathlib
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))

import build  # noqa: E402


class ReleaseNotesTests(unittest.TestCase):
    assets = [
        {"name": "v2Flux-windows-64-desktop.zip"},
        {"name": "v2Flux-windows-arm64-desktop.zip"},
        {"name": "v2Flux-linux-64.zip"},
        {"name": "v2Flux-linux-arm64.zip"},
    ]

    def test_single_header_and_one_list_entry_per_asset(self):
        notes = build.release_notes("0.1.0", "8.0.5", self.assets)

        self.assertEqual(1, notes.count("# v2Flux"))
        self.assertEqual(4, notes.count("- `"))
        for asset in self.assets:
            self.assertIn(f"- `{asset['name']}`", notes)

    def test_header_precedes_the_list(self):
        notes = build.release_notes("0.1.0", "8.0.5", self.assets)

        self.assertTrue(notes.startswith("# v2Flux 0.1.0\n"))
        self.assertLess(notes.index("# v2Flux"), notes.index("- `"))

    def test_bridge_only_for_first_release(self):
        self.assertEqual("v0.1.0", build.release_tag("0.1.0", None))
        self.assertEqual("v8.0.5.14", build.release_tag("0.1.0", "v8.0.5.14"))
        with self.assertRaises(ValueError):
            build.release_tag("0.1.1", "v8.0.5.14")

    def test_package_names_use_v2flux(self):
        self.assertEqual(
            ("v2Flux-windows-64", "v2Flux-windows-64-desktop.zip", "windows", "x64"),
            build.package_names("win-x64"))
        self.assertEqual(
            ("v2Flux-linux-arm64", "v2Flux-linux-arm64.zip", "linux", "arm64"),
            build.package_names("linux-arm64"))

    def test_replace_test_result_keeps_directory_and_updates_assets(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            destination = root / "test-win-x64"
            destination.mkdir()
            (destination / "package.zip").write_bytes(b"old")
            result = root / "result"
            result.mkdir()
            (result / "package.zip").write_bytes(b"new")
            (result / "SHA256SUMS.txt").write_text("new-checksum")
            build.install_test_result(result, destination)
            self.assertEqual(b"new", (destination / "package.zip").read_bytes())
            self.assertEqual("new-checksum", (destination / "SHA256SUMS.txt").read_text())
            self.assertFalse((destination / ".rollback").exists())

    def test_failed_test_replacement_restores_previous_assets(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            destination = root / "test-win-x64"
            destination.mkdir()
            result = root / "result"
            result.mkdir()
            for name in ("SHA256SUMS.txt", "package.zip"):
                (destination / name).write_bytes(b"old")
                (result / name).write_bytes(b"new")
            original_replace = pathlib.Path.replace

            def fail_package_replace(source, target):
                if source == result / "package.zip":
                    raise OSError("simulated replacement failure")
                return original_replace(source, target)

            with patch.object(pathlib.Path, "replace", fail_package_replace):
                with self.assertRaises(OSError):
                    build.install_test_result(result, destination)
            for name in ("SHA256SUMS.txt", "package.zip"):
                self.assertEqual(b"old", (destination / name).read_bytes())
            self.assertFalse((destination / ".rollback").exists())

    def test_publication_uses_parallel_msbuild_by_default_with_explicit_override(self):
        with patch.object(build.subprocess, "run") as run:
            build.publish_project("v2rayN.Desktop", "win-x64", pathlib.Path("out"))
            self.assertIn("-m", run.call_args.args[0])
            self.assertNotIn("-m:1", run.call_args.args[0])
            build.publish_project("v2rayN.Desktop", "win-x64", pathlib.Path("out"), jobs=1)
            self.assertIn("-m:1", run.call_args.args[0])


class PruneOldReleasesTests(unittest.TestCase):
    def _make_dirs(self, root, names):
        for name in names:
            (root / name).mkdir()

    def test_keeps_three_newest_by_numeric_semver_and_leaves_other_dirs(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            self._make_dirs(root, [
                "v0.1.2",
                "v0.1.7",
                "v0.1.8",
                "v0.1.9",
                "v0.1.10",
                "test-win-x64",
                "review-v0.1.5",
                "notes",
            ])
            (root / "README.txt").write_text("keep")

            removed = build.prune_old_releases(root, keep=3)

            self.assertEqual({"v0.1.2", "v0.1.7"}, {p.name for p in removed})
            remaining = {p.name for p in root.iterdir()}
            self.assertEqual({
                "v0.1.10",
                "v0.1.9",
                "v0.1.8",
                "test-win-x64",
                "review-v0.1.5",
                "notes",
                "README.txt",
            }, remaining)

    def test_preserves_explicit_release_even_if_older_than_top_three(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            self._make_dirs(root, ["v0.1.5", "v0.1.6", "v0.1.7", "v0.1.8", "v0.1.9"])

            removed = build.prune_old_releases(root, keep=3, preserve=root / "v0.1.5")

            self.assertEqual({"v0.1.6"}, {p.name for p in removed})
            self.assertTrue((root / "v0.1.5").is_dir())
            self.assertEqual({"v0.1.5", "v0.1.7", "v0.1.8", "v0.1.9"}, {p.name for p in root.iterdir()})


if __name__ == "__main__":
    unittest.main()
