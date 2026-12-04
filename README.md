# Space Station 14 - Mobile (Android)

Android port of [Space Station 14](https://github.com/space-wizards/space-station-14).

> [!WARNING]
> **Disclaimer / Unofficial Client**
>
> This Android port is **NOT** developed, provided, or supported by the Space Wizards Federation.
>
> * **Use at your own risk:** Stability, controls, and performance may vary depending on your device.
> * **Do not report mobile-specific issues** (crashes, low FPS, touch UI bugs) via in-game `ahelp` or to official Wizard's Den staff.
> * Report bugs or compatibility issues in the [Issues](https://github.com/SolomonNumb1/space-station-14-mobile/issues) section of this repository.

### System Requirements

**Minimum:**
- **OS:** Android 8.0+ (API 26+)
- **SoC:** MediaTek Helio G99 / Snapdragon 695 class or equivalent (`arm64-v8a`)
- **GPU:** OpenGL ES 3.0+
- **RAM:** 8 GB *(4–6 GB devices may launch the lobby or lighter servers, but struggle or hit out-of-memory limits in populated rounds)*
- **Storage:** 4+ GB free space (APK + downloaded engines + server content cache)

**Recommended:**
- **OS:** Android 11+
- **SoC:** Snapdragon 7+ / 8-series, Dimensity 8000/9000 series, or equivalent (`arm64-v8a`)
- **GPU:** OpenGL ES 3.2
- **RAM:** 12 GB+
- **Storage:** 4+ GB free space

## Features
- **Multi-Engine Support:** Downloads pre-compiled Android RobustToolbox engines on demand (`android-engines`, verified via SHA-256) for Wizard's Den and community forks (Goobstation, Starlight, Delta-V, Colonial Marines / RMC14, Deadspace, etc.).
- **Touch Controls & Multi-Touch:** Move with the virtual joystick while pressing action buttons independently (`EXAM`, `PULL`, `ALT`, `SEC`, `USE`, `INTER`, `HAND`, `DROP`, `BAG`, `THROW`).
- **Launcher Controls Editor:** Interactive two-column **Layout Editor** (drag buttons and joystick, snap to grid, safe-zone guides), **Buttons & Keys** list to add or rebind keys, and **Sensitivity & Video** settings (`200%` default scale, opacity, UI scale, FPS limit, lighting, parallax).
- **Hub Cache & Retries:** Uses Android's native HTTP stack with GZip, caches the server list locally (`ss14_hub_cache.json`), and retries automatically if the hub drops temporarily.
- **Per-Server Control Layouts:** Servers can offer custom touch layouts via `/mobile_layout.json` or `/info` (`mobile_layout`) without overwriting your global controls.
- **Touch Navigation:** Swipe scrolling in menus, crafting, storage containers, and PDA, plus draggable window headers and pinch-to-zoom.
- **Cache & Diagnostics:** Automatic cleanup of outdated server builds, in-app log viewer, and crash reporter.

## Server Compatibility & Custom Controls
- Bundles RobustToolbox `v298.0.0`. The **Offline Sandbox** starts a local game of Sandbox on Test Station without an account or internet access.
- Servers using other engine versions use Android packages fetched automatically from [`SolomonNumb1/RobustToolbox`](https://github.com/SolomonNumb1/RobustToolbox/releases/tag/android-engines).
- Supports both ACZ and external CDN content hosting (`manifest_url` / `zstd` streaming and direct `.zip` with HTTP `Range` resume).
- Fork & server maintainers can customize mobile touch layouts and verify `/info` compatibility using [Server Integration & Custom Mobile Controls](docs/SERVER_INTEGRATION.md).
- Tested server status and pre-release hub sweep notes are listed in [Tested Servers & Compatibility](docs/TESTED_SERVERS.md).

## Controls
- **Virtual Thumbstick:** 8-way movement with independent touch tracking
- **USE (Z):** Use / activate held item
- **INTER (E):** Primary interaction with world objects
- **SEC (Right-Click):** Secondary interaction toggle (next world tap)
- **HAND (X):** Swap active hand
- **DROP (Q):** Drop held item
- **THROW (Ctrl+Q):** Throw held item
- **BAG (V):** Open/close backpack & storage
- **EXAM (Shift):** Examine toggle (next world tap)
- **PULL (Ctrl):** Pull toggle (next world tap)
- **ALT (Alt):** Alt-click toggle (next world tap)
- **Top Utility Bar (`ESC` / `EDIT` / `HIDE` / `KEYB`):** Menu, live layout customization, visibility toggle, and virtual keyboard
- **Gestures:** Swipe to scroll lists/menus, drag window headers to move UI windows, pinch to zoom

## Settings (Launcher)
Open **Controls & Settings** from the launcher footer:
- **Layout Editor:** Drag buttons/joystick on a live preview canvas, toggle grid snap, adjust individual button sizes, edit key bindings, hide/restore buttons, or add custom key buttons.
- **Buttons & Keys:** Full list view to add, edit, hide, or delete action buttons.
- **Sensitivity & Video:** Touch overlay toggle, overall scale (`80%`–`280%`, default `200%`), opacity, joystick size, UI auto-scale / manual scale, target FPS, graphics/lighting toggles, and content cache cleanup.

## Architecture
- `Content.Android/` - Android launcher, UI, engine/content downloaders, and SDL3 activity bridge
- `space-station-14/` - Upstream Space Station 14 (Git submodule)
- `space-station-14/RobustToolbox/` - RobustToolbox engine with mobile & rendering patches (Git submodule)
- `patches/` - Reproducible patch sets applied in CI (`client-fixes.patch`, `mobile.patch`, `mobile-lidgren.patch`)
- `docs/` - Documentation ([`SERVER_INTEGRATION.md`](docs/SERVER_INTEGRATION.md), [`TESTED_SERVERS.md`](docs/TESTED_SERVERS.md), [`LEGAL.md`](docs/LEGAL.md))

## Building
Built via GitHub Actions ([`.github/workflows/android-release.yml`](.github/workflows/android-release.yml)). The APK build uses Python 3 to package the resources from the pinned Space Station 14 and RobustToolbox sources.

## Credits
- Initial port, native builds, multi-engine support & launcher: **[SolomonNumb1](https://github.com/SolomonNumb1)**
- Multi-touch, swipe scrolling & crash reporter: **[Ixee24](https://github.com/Ixee24)**

## Documentation & Legal
- [Tested Servers & Compatibility](docs/TESTED_SERVERS.md)
- [Server Integration & Custom Mobile Controls](docs/SERVER_INTEGRATION.md)
- [Legal Disclaimer & Notices](docs/LEGAL.md)
- Open-source under the [MIT License](LICENSE).
- "Space Station 14" and "RobustToolbox" are copyrighted by the Space Wizards Federation and individual contributors. This independent community project is not affiliated with or endorsed by the Space Wizards Federation.
