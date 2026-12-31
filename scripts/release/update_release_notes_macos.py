#!/usr/bin/env python3
"""Idempotently insert verified macOS download links into a GitHub Release body."""

import argparse
from pathlib import Path
import re
import sys

DEFAULT_REPO = "Mako861/v2Flux"
MACOS_ROW_RE = re.compile(r"^\|\s*macOS\b", re.IGNORECASE)
CHECKSUMS_ROW_RE = re.compile(
    r"^\|\s*(?:Контрольные\s+суммы(?:\s*/\s*Checksums)?|Checksums)\s*\|",
    re.IGNORECASE,
)


def build_macos_rows(tag: str, repo: str = DEFAULT_REPO) -> list[str]:
    base = f"https://github.com/{repo}/releases/download/{tag}"
    return [
        f"| macOS Apple Silicon (DMG) | [Download v2Flux for macOS arm64 (DMG)]({base}/v2Flux-macos-arm64.dmg) |",
        f"| macOS Intel (DMG) | [Download v2Flux for macOS x64 (DMG)]({base}/v2Flux-macos-64.dmg) |",
        f"| macOS Apple Silicon (ZIP) | [Download v2Flux for macOS arm64 (ZIP)]({base}/v2Flux-macos-arm64.zip) |",
        f"| macOS Intel (ZIP) | [Download v2Flux for macOS x64 (ZIP)]({base}/v2Flux-macos-64.zip) |",
    ]


def patch_release_notes(body: str, tag: str, repo: str = DEFAULT_REPO) -> str:
    newline = "\r\n" if "\r\n" in body else "\n"
    trailing_newline = body.endswith(("\n", "\r\n"))
    lines = body.splitlines()

    macos_rows = build_macos_rows(tag, repo)
    checksum_url = f"https://github.com/{repo}/releases/download/{tag}/SHA256SUMS-macos.txt"
    checksum_link = f"[SHA256SUMS-macos.txt]({checksum_url})"

    # Drop any pending notice or previously inserted macOS rows in the top table.
    cleaned: list[str] = []
    in_top_table = False
    top_table_done = False
    for line in lines:
        stripped = line.strip()
        if not top_table_done and stripped.startswith("|"):
            in_top_table = True
            if MACOS_ROW_RE.match(stripped):
                continue
        elif in_top_table:
            top_table_done = True
        cleaned.append(line)

    # Locate the checksums row within the first table.
    checksums_idx = None
    in_top_table = False
    for idx, line in enumerate(cleaned):
        stripped = line.strip()
        if stripped.startswith("|"):
            in_top_table = True
            if CHECKSUMS_ROW_RE.match(stripped):
                checksums_idx = idx
                break
        elif in_top_table:
            break

    if checksums_idx is not None:
        row = cleaned[checksums_idx].rstrip()
        if "SHA256SUMS-macos.txt" not in row:
            if row.endswith("|"):
                inner = row[:-1].rstrip()
                row = f"{inner} · {checksum_link} |"
            else:
                row = f"{row} · {checksum_link}"
        result = cleaned[:checksums_idx] + macos_rows + [row] + cleaned[checksums_idx + 1 :]
    else:
        # Fallback: append after the first table block (or prepend if no table exists).
        insert_at = 0
        seen_table = False
        for idx, line in enumerate(cleaned):
            if line.strip().startswith("|"):
                seen_table = True
                insert_at = idx + 1
            elif seen_table:
                break
        extra = macos_rows + [f"| Контрольные суммы / Checksums | {checksum_link} |"]
        if seen_table:
            result = cleaned[:insert_at] + extra + cleaned[insert_at:]
        else:
            header = ["| Платформа / Platform | Скачать / Download |", "| --- | --- |"]
            result = header + extra + ([""] if cleaned else []) + cleaned

    output = newline.join(result)
    if trailing_newline or body == "":
        output += newline
    return output


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tag", required=True)
    parser.add_argument("--repo", default=DEFAULT_REPO)
    parser.add_argument("--in", dest="input_path", type=Path)
    parser.add_argument("--out", dest="output_path", type=Path)
    args = parser.parse_args()

    body = args.input_path.read_text(encoding="utf-8") if args.input_path else sys.stdin.read()
    updated = patch_release_notes(body, args.tag, args.repo)
    if args.output_path:
        args.output_path.write_text(updated, encoding="utf-8")
    else:
        sys.stdout.write(updated)


if __name__ == "__main__":
    main()
