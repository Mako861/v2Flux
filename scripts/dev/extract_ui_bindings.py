#!/usr/bin/env python3
"""Extract complete Avalonia UI binding & interaction manifest for v2Flux."""
from __future__ import annotations

import pathlib
import re
from collections import defaultdict

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
DESKTOP_DIR = REPO_ROOT / "v2rayN" / "v2rayN.Desktop"
OUT_MD = REPO_ROOT.parent / "tools" / "generated" / "ui-binding-manifest.md"

RE_BIND_CMD = re.compile(r"this\.BindCommand\s*\([^)]*?vm\s*=>\s*vm\.([A-Za-z0-9_]+)\s*,\s*v\s*=>\s*v\.([A-Za-z0-9_]+)", re.S)
RE_BIND = re.compile(r"this\.Bind\s*\([^)]*?vm\s*=>\s*vm\.([A-Za-z0-9_]+)\s*,\s*v\s*=>\s*v\.([A-Za-z0-9_.]+)", re.S)
RE_ONEWAY = re.compile(r"this\.OneWayBind\s*\([^)]*?vm\s*=>\s*vm\.([A-Za-z0-9_]+)\s*,\s*v\s*=>\s*v\.([A-Za-z0-9_.]+)", re.S)
RE_INTERACTION = re.compile(r"([A-Za-z0-9_.]+Interaction)\.RegisterHandler\s*\(")
RE_HOOK = re.compile(r"\b(MarkTunPreflightReady|RefreshHealth|KeyDown)\b")
RE_EVENT = re.compile(r"([A-Za-z0-9_]+)\.(Click|Tapped|DoubleTapped|SelectionChanged|Checked|Unchecked|IsCheckedChanged)\s*\+=")
RE_XAML_BIND = re.compile(r'\{Binding\s+([^}]+)\}')
RE_XAML_CMD = re.compile(r'Command="\{Binding\s+([^}]+)\}"')
RE_DATATYPE = re.compile(r'x:DataType="([^"]+)"')
RE_COMPILED = re.compile(r'x:CompileBindings="([^"]+)"')


def extract_for_pair(axaml: pathlib.Path) -> dict:
    rel = axaml.relative_to(DESKTOP_DIR).as_posix()
    cs = axaml.with_suffix(".axaml.cs")
    ax_text = axaml.read_text(encoding="utf-8", errors="replace")
    cs_text = cs.read_text(encoding="utf-8", errors="replace") if cs.exists() else ""

    dt = RE_DATATYPE.search(ax_text)
    cb = RE_COMPILED.search(ax_text)

    bind_cmds = sorted({f"`vm.{a}` -> `v.{b}`" for a, b in RE_BIND_CMD.findall(cs_text)})
    binds = sorted({f"`vm.{a}` <-> `v.{b}`" for a, b in RE_BIND.findall(cs_text)})
    oneways = sorted({f"`vm.{a}` -> `v.{b}`" for a, b in RE_ONEWAY.findall(cs_text)})
    interactions = sorted({f"`{x}`" for x in RE_INTERACTION.findall(cs_text)})
    hooks = sorted({f"`{x}`" for x in RE_HOOK.findall(cs_text)})
    events = sorted({f"`{el}.{ev}`" for el, ev in RE_EVENT.findall(cs_text)})

    xaml_cmds = sorted({f"`{m.strip().split(',')[0]}`" for m in RE_XAML_CMD.findall(ax_text)})
    raw_binds = []
    for m in RE_XAML_BIND.findall(ax_text):
        key = m.strip().split(",")[0].strip()
        if key:
            raw_binds.append(f"`{key}`")
    xaml_binds = sorted(set(raw_binds))

    return {
        "rel": rel,
        "has_cs": cs.exists(),
        "datatype": dt.group(1) if dt else "-",
        "compiled": cb.group(1) if cb else "not set",
        "bind_cmds": bind_cmds,
        "binds": binds,
        "oneways": oneways,
        "interactions": interactions,
        "hooks": hooks,
        "events": events,
        "xaml_cmds": xaml_cmds,
        "xaml_binds": xaml_binds,
    }


def main() -> None:
    axamls = sorted(DESKTOP_DIR.rglob("*.axaml"))
    axamls = [p for p in axamls if "bin/" not in p.as_posix() and "obj/" not in p.as_posix()]

    entries = [extract_for_pair(p) for p in axamls]
    totals = defaultdict(int)
    for e in entries:
        totals["files"] += 1
        totals["bind_cmds"] += len(e["bind_cmds"])
        totals["binds"] += len(e["binds"])
        totals["oneways"] += len(e["oneways"])
        totals["interactions"] += len(e["interactions"])
        totals["hooks"] += len(e["hooks"])
        totals["events"] += len(e["events"])
        totals["xaml_cmds"] += len(e["xaml_cmds"])
        totals["xaml_binds"] += len(e["xaml_binds"])

    lines: list[str] = [
        "# Манифест привязок и взаимодействий UI (`v2Flux` – Слой 1)",
        "",
        "**Назначение:** автоматический эталон для безопасного переноса всех `.axaml` и `.axaml.cs` в новый дизайн (Волны A–D). Сгенерирован скриптом `v2Flux/scripts/dev/extract_ui_bindings.py`.",
        "",
        "## Сводка по `v2rayN.Desktop`",
        "",
        f"- Всего `.axaml`-файлов: **{totals['files']}**",
        f"- `this.BindCommand`: **{totals['bind_cmds']}**",
        f"- `this.Bind`: **{totals['binds']}**",
        f"- `this.OneWayBind`: **{totals['oneways']}**",
        f"- `Interaction.RegisterHandler`: **{totals['interactions']}**",
        f"- Критичные хуки (`MarkTunPreflightReady`, `RefreshHealth`, `KeyDown`): **{totals['hooks']}**",
        f"- Прямые события (`.Click`, `.Tapped`, `.DoubleTapped`, `.SelectionChanged`, ...): **{totals['events']}**",
        f"- XAML `Command=\"{{Binding ...}}\"`: **{totals['xaml_cmds']}**",
        f"- XAML `{{Binding ...}}` (уникальных на файл): **{totals['xaml_binds']}**",
        "",
        "## Реестр по файлам",
        "",
    ]

    for e in entries:
        count_all = sum(len(e[k]) for k in ("bind_cmds", "binds", "oneways", "interactions", "hooks", "events", "xaml_cmds", "xaml_binds"))
        lines.append(f"### `{e['rel']}`")
        lines.append(f"- `x:DataType`: `{e['datatype']}` | `x:CompileBindings`: `{e['compiled']}` | code-behind: `{'yes' if e['has_cs'] else 'no'}` | всего элементов: **{count_all}**")

        def emit_list(label: str, items: list[str]) -> None:
            if not items:
                return
            lines.append(f"- **{label} ({len(items)}):**")
            for item in items:
                lines.append(f"  - [ ] {item}")

        emit_list("BindCommand", e["bind_cmds"])
        emit_list("Bind (two-way)", e["binds"])
        emit_list("OneWayBind", e["oneways"])
        emit_list("Interaction.RegisterHandler", e["interactions"])
        emit_list("Hooks", e["hooks"])
        emit_list("Events", e["events"])
        emit_list("XAML Command", e["xaml_cmds"])
        emit_list("XAML Binding", e["xaml_binds"])
        lines.append("")

    OUT_MD.parent.mkdir(parents=True, exist_ok=True)
    OUT_MD.write_text("\n".join(lines), encoding="utf-8")
    print(f"Wrote {OUT_MD}")
    print(dict(totals))


if __name__ == "__main__":
    main()
