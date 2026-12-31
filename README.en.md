<div align="center">

<img src="docs/assets/logo.png" alt="v2Flux logo" width="112" />

# v2Flux

**A [v2RayN](https://github.com/2dust/v2rayN) modification on Avalonia Desktop featuring the Flux Orbit UI, encrypted storage, and a managed Mihomo (TUN + rules) → Xray (connections) pipeline.**

<p>
  <a href="README.md">Русский</a> · <strong>English</strong>
</p>

<p>
  <a href="https://github.com/Mako861/v2Flux/releases/latest"><img src="https://img.shields.io/github/v/release/Mako861/v2Flux?label=release" alt="Latest release" /></a>
  <img src="https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20%7C%20macOS-0078D4" alt="Platforms: Windows | Linux | macOS" />
  <img src="https://img.shields.io/badge/base-v2RayN-5B6CF9" alt="Base: v2RayN" />
  <img src="https://img.shields.io/badge/.NET-10%20%7C%20Avalonia%2012-512BD4" alt=".NET 10 | Avalonia 12" />
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Mako861/v2Flux" alt="License: GPL-3.0" /></a>
</p>

<p>
  <a href="#download--quick-start">Download</a> ·
  <a href="#key-features">Features</a> ·
  <a href="#how-it-works">How It Works</a> ·
  <a href="#security-data--compatibility">Security</a> ·
  <a href="#build-from-source--tests">Build</a> ·
  <a href="#credits--license">License</a>
</p>

<table align="center">
  <tr>
    <td align="center">
      <img src="docs/assets/preview-dark.png" alt="v2Flux – dark theme" width="440" />
      <br /><sub>Dark theme (Flux Orbit)</sub>
    </td>
    <td align="center">
      <img src="docs/assets/preview-light.png" alt="v2Flux – light theme" width="440" />
      <br /><sub>Light theme (Flux Orbit)</sub>
    </td>
  </tr>
</table>

</div>

---

## About & Differences from v2RayN

**v2Flux** is a modification of [v2RayN](https://github.com/2dust/v2rayN) focused on **TUN-only** operation and managed subscriptions. For managed profiles, `Xray` handles server connections (the default primary core), while `Mihomo` manages the TUN interface, routing rules, and traffic statistics.

| Capability | v2Flux | Upstream v2RayN |
| --- | --- | --- |
| Interface | Flux Orbit (Avalonia Desktop, RU/EN, 6 themes + system, compact mode, tray popup) | Classic Avalonia / WPF |
| Core pipeline (managed) | `Mihomo` (TUN + rules + stats) → `Xray` (direct egress or `SOCKS5` fallback) | Single active core |
| Storage & secrets | `SQLCipher` for `guiNDB.db`, `AES-256-GCM` for custom profiles, OS-bound key, Xray configs via `stdin:` | Plaintext SQLite and config files |
| Kill Switch & Anti-Bypass | Three-mode (`Off` / `TunnelOnly` / `Strict`) OS-level guard (`WFP` / `nftables` / `pf`), Anti-Bypass on by default, mandatory rules, and process signature checks | Not included |
| Updates | Built-in GitHub updater (`AmazTool`), local ZIP, and macOS `.dmg`/`.zip` (with `BundleBinSync` core sync) | Built-in GitHub updater |
| Release channel | Windows, Linux, and macOS (`x64` / `arm64`), Avalonia Desktop only | Windows, Linux, macOS, WPF, WebAPI |

---

## Key Features

### Interface & Usability
- **Themes:** 6 built-in themes (`V2Flux`, `V2FluxLight`, `SimpleGrayDark`, `SimpleGrayLight`, `Midnight`, `Graphite`) plus `FollowSystem`, full RU/EN localization, and a unified `WindowChrome`.
- **Compact mode, tray popup & accidental-disable protection:** minimal window layout, quick tray popup (TUN toggle, `Rules`/`Global`, subscription/server picker, Kill Switch disarm), and TUN disable confirmation.
- **Single-click switching:** change servers without tearing down TUN (double-click-only option available in settings).
- **Server checks & monitoring:** batched ping, managed speedtest, active rules inspection, and the «Monitoring → App Isolation» view.
- **macOS support:** native window chrome (`WindowDecorations.Full`), menu-bar integration, and dynamic `utun` handling.

### Routing & Rules
- **TUN-only mode:** `system` stack by default (plus `mixed` and `gvisor`), `find-process-mode: strict`.
- **Direct Xray egress:** bypasses Mihomo with automatic `Wi-Fi ↔ LAN` interface switching (authenticated local `SOCKS5` with UDP fallback).
- **`Xray → Mihomo` converter:** conservative conversion without guessing (all 23 Mihomo rule types, `sourcePort`, `sourceIP`, built-in `ext` geo).
- **User rules & pre-`Global` rules:** running process picker with app icons, rule drafts, `USER_UP_RULES` / `USER_DOWN_RULES` insertion markers, and separate rules evaluated before `Global` (with an option to keep subscription `REJECT` rules).

### Security & Privacy
- **Encrypted database:** `guiNDB.db` is fully encrypted via `SQLCipher` (automatic in-place migration on first launch).
- **Encrypted profiles & keys:** custom profile files use `AES-256-GCM` (`V2FXENC2`), and `guiConfigs/v2flux.key` is protected by OS facilities.
- **Minimal secrets on disk:** runtime Xray configs are piped in memory via `stdin:`; temporary Mihomo config is deleted right after startup.
- **Three-mode Kill Switch & Anti-Bypass (`Off` / `TunnelOnly` / `Strict`):** in `TunnelOnly` mode (default), the OS filter (`WFP` / `nftables` / `pf`) blocks apps from bypassing the active TUN; `Strict` additionally blocks all outbound traffic on core failure or TUN loss (optional LAN access while keeping DNS/DoT ports `53`/`853` blocked; DHCP preserved).
- **Masking & anti-bypass guard:** secret redaction (including `IPv4:port`, `[IPv6]:port`, and YAML keys) in logs and config preview; built-in mandatory guard rules and signed manifest, process digital signature verification (enabled by default), Windows `WFP` net-event monitor, hit log in «Monitoring → App Isolation», service settings window, and hardened file/key ACLs.

### Updates & Subscriptions
- **Flexible updates:** built-in updates from GitHub Releases and installation from a local ZIP archive.
- **Subscription auto-updates:** configurable update interval and expiry reminders.
- **Dual subscription modes:** managed `v2Flux` mode alongside classic `v2RayN` mode.
- **Diagnostics:** bounded runtime and core-validator event buffer with clear config validation error hints.

---

## Download & Quick Start

Published builds are available on the [v2Flux GitHub Releases](https://github.com/Mako861/v2Flux/releases/latest) page. Archives bundle `Xray`, `Mihomo`, `geodata` files, and the `.NET runtime`.

| Платформа / Platform | Скачать / Download |
| --- | --- |
| Windows x64 | [Download v2Flux for Windows x64](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-windows-64-desktop.zip) |
| Windows arm64 | [Download v2Flux for Windows arm64](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-windows-arm64-desktop.zip) |
| Linux x64 | [Download v2Flux for Linux x64](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-linux-64.zip) |
| Linux arm64 | [Download v2Flux for Linux arm64](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-linux-arm64.zip) |
| macOS Apple Silicon (DMG) | [Download v2Flux for macOS arm64 (DMG)](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-macos-arm64.dmg) |
| macOS Intel (DMG) | [Download v2Flux for macOS x64 (DMG)](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-macos-64.dmg) |
| macOS Apple Silicon (ZIP) | [Download v2Flux for macOS arm64 (ZIP)](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-macos-arm64.zip) |
| macOS Intel (ZIP) | [Download v2Flux for macOS x64 (ZIP)](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-macos-64.zip) |
| Контрольные суммы / Checksums | [SHA256SUMS.txt](https://github.com/Mako861/v2Flux/releases/latest/download/SHA256SUMS.txt) / [SHA256SUMS-macos.txt](https://github.com/Mako861/v2Flux/releases/latest/download/SHA256SUMS-macos.txt) |

**Quick start:**
1. Download and extract the archive for your OS and architecture into a separate folder (on Linux, preserve executable permissions).
2. Run `v2Flux.exe` (Windows) or `./v2Flux` (Linux).
3. Import a subscription, pick a server, and turn TUN on.

**macOS (13.6+):** drag the `.dmg` into `/Applications` or extract the `.zip`, then remove the quarantine attribute once via `xattr -cr`. Full instructions (including macOS 15+ permissions, `utun`, and `pf`) are in [docs/MACOS.md](docs/MACOS.md) (Russian).

> [!IMPORTANT]
> **Administrator privileges (Windows):** run `v2Flux.exe` as Administrator – this is required to create the TUN interface and operate the Kill Switch.

**Updating:** use the built-in updater (`AmazTool`) or install from a local ZIP archive.

> [!CAUTION]
> **Do not run alongside other proxy clients:** running `v2Flux` simultaneously with other VPN/proxy clients (such as `v2RayN`, `Clash Verge`, and similar apps) is not supported due to core, TUN adapter, and port conflicts. Fully close other clients before launching `v2Flux`.

`WPF` (`v2rayN.Windows`) and `WebAPI` are **not included** in this release channel.

> [!WARNING]
> **Code signing:** Windows/Linux releases are **not signed** with Authenticode / GPG (Windows Defender SmartScreen may display an unknown publisher warning), and macOS builds use **ad-hoc signing** without Apple notarization. `SHA256SUMS.txt` and `SHA256SUMS-macos.txt` verify byte integrity only, not cryptographic authenticity.

---

## How It Works

```mermaid
flowchart LR
    Apps["OS Applications"] --> Tun["TUN (Mihomo)<br/>rules & stats"]
    Tun -->|"DIRECT rule"| Direct["Direct Egress"]
    Tun -->|"PROXY rule"| Xray["Xray<br/>(primary core)"]
    Xray -->|"Default (DirectXrayEgress)"| Nic["Physical Interface<br/>(sockopt.interface)"]
    Xray -.->|"Fallback if no adapter found"| Socks["Local SOCKS5<br/>(v2fl-protect, UDP)"]
    Socks -.-> Nic
```

<details>
<summary><b>Runtime details & defaults</b></summary>

- **Hot-switch without dropping TUN:** when the TUN configuration is compatible, switching servers restarts only `Xray` while `Mihomo` reloads via `PUT /configs` without recreating the virtual adapter (falls back to a full reload if needed).
- **Network switching (`Wi-Fi ↔ LAN`):** `NetworkInterfaceWatcher` detects physical adapter changes (1.5 s debounce) and rebinds `Xray` via `hot-switch`.
- **TUN/DNS defaults:** `stack: system` (`mixed` and `gvisor` are also available), `find-process-mode: strict`, `DirectDnsForDirectRules = true` (direct DNS for `DIRECT` rules; set `false` to proxy all DNS), **IPv6 disabled by default** unless explicitly enabled.
- **Xray 26.12+ compatibility:** legacy `settings.vnext` / `settings.servers` arrays are automatically flattened into the new `settings` schema.
- **Subscription integrity:** raw subscription payloads are never overwritten; user rules are stored separately and injected at markers (`USER_UP_RULES` / `USER_CUSTOM_RULES` / `USER_DOWN_RULES`).

</details>

Subscription specification: [Xray subscription format guide (RU)](docs/xray-subscription-format.md) and routing example [v2flux-xray-routing.example.json](docs/examples/v2flux-xray-routing.example.json).

---

## Security, Data & Compatibility

- **Encrypted storage:** `guiNDB.db` is fully encrypted using **`SQLCipher`**; custom profile files under `guiConfigs/` are encrypted using **`AES-256-GCM`** (`V2FXENC2`).
- **Master key & ACLs:** stored in `guiConfigs/v2flux.key` and protected by the OS – Windows `DPAPI` + SYSTEM App-Bound broker (auto-rewrap to `V2FXSID2`), Linux `SO_PEERCRED` broker / Secret Service / machine-bound fallback (blocks dangerous profiling env vars), macOS Keychain (`Security.framework`) + app-binding. Access to sensitive files and keys is restricted via ACLs (`FileAclHelper`).
- **Minimal secrets on disk:** runtime `Xray` configs are piped via `stdin:`; `binConfigs/configPre.json` (`Mihomo`) is removed immediately after startup and on shutdown. Diagnostic exports mask sensitive values, though you should still review logs manually before sharing.
- **Single-instance lock:** keeps `Mutex("v2rayN")` so legacy `v2rayN.exe` and `v2Flux.exe` cannot open the same data directory simultaneously.

> [!IMPORTANT]
> **Database compatibility**
> On first launch, an existing plaintext `guiNDB.db` is migrated to **`SQLCipher`** in place. After migration, the database can **no longer be opened** by upstream `v2RayN` or older releases. Back up your data directory before migrating.

**Kill Switch modes & limitations (`Off` / `TunnelOnly` / `Strict`):**
- **`TunnelOnly` (default, Anti-Bypass):** while TUN is active, the OS filter (`WFP` / `nftables` / `pf`) blocks apps from bypassing the tunnel and logs events in «Monitoring → App Isolation» (on Windows, stale sockets are silently dropped during the first ~15 s).
- **`Strict`:** includes Anti-Bypass and additionally blocks all outbound traffic (`fail-closed`) if a core crashes or TUN is lost (optional LAN access while DNS/DoT ports `53` and `853` remain blocked).
- **`Off`:** OS-level filtering is disabled; on failure, the UI explicitly warns that traffic falls back to `DIRECT`.
- **Limitations:** on Windows, the dynamic `WFP` session is destroyed if the app crashes (`fail-open`); on Linux, core exemptions require `UID 0` and mark `0x563246`; on macOS, Kill Switch operates via `pf` (`sudo` / `pfctl`); protection covers **managed** profiles only.

---

## Build from Source & Tests

**Prerequisites:** `.NET SDK 10`, `Python 3.11+` (for release build/publish scripts).

```bash
# Build the product solution (excludes WPF and WebAPI)
dotnet build v2rayN/v2Flux.slnx -c Release

# Automated tests
dotnet test --project v2rayN/ServiceLib.Tests -c Release
dotnet test --project v2rayN/V2Flux.Tests -c Release
dotnet test --project v2rayN/V2Flux.UiTests -c Release
python3 -m unittest discover -s scripts/release -p 'test_*.py'

# Build a test Windows x64 package -> artifacts/release/test-win-x64/
python3 scripts/release/build.py --test
```

See [scripts/release/README.md](scripts/release/README.md) (Russian) for full release tagging, 4-platform build, and publishing instructions.

---

## Credits & License

**v2Flux** is a modification of [v2RayN](https://github.com/2dust/v2rayN).

- [v2RayN](https://github.com/2dust/v2rayN) – upstream client
- [Xray-core](https://github.com/XTLS/Xray-core) – primary connection core
- [Mihomo](https://github.com/MetaCubeX/mihomo) – TUN, routing, and statistics core
- [Avalonia UI](https://avaloniaui.net/) – cross-platform UI framework

Licensed under **[GPL-3.0](LICENSE)** (same as upstream `v2RayN`).
