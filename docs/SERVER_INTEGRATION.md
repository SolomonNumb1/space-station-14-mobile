# Server Integration & Custom Mobile Controls

This document describes what Space Station 14 servers and fork maintainers can provide so mobile players get seamless engine resolution, content downloads, and custom touch-control presets on Android.

---

## 1. Server `/info` Endpoint & Engine Resolution

When a player connects, the Android launcher queries `<server>/info` directly (falling back to the hub `/api/servers/info` query if needed) and reads standard SS14 server metadata plus optional mobile fields:

| Field | Purpose |
| :--- | :--- |
| `connect_address` | UDP endpoint passed to the RobustToolbox client (`ss14://` / `udp://`). |
| `auth.mode` / `auth.public_key` | Auth requirement (`required`, `optional`, `disabled`). |
| `desc` | Description shown in the launcher server browser and search filter. |
| `links` | Links (`Discord`, `GitHub`, `Wiki`, etc.), accepted as either a JSON array of `{ name, icon, url }` or an object map. |
| `build.engine_version` | Target RobustToolbox version (for example `297.0.0`, `293.0.0`, `264.0.14-fix-physics`). |
| `build.fork_id` | Optional fork identifier used for engine package lookup and build cache tracking. |
| `build.acz` | Set `true` for RobustToolbox ACZ hosting, or `false` with external CDN manifest/zip fields. |
| `build.manifest_url` / `manifest_download_url` / `manifest_hash` | Robust Download Protocol v1 (`zstd`-streamed content with Blake2B verification). |
| `build.download_url` / `build.hash` | Direct client `.zip` download with HTTP `Range` resume support. |
| `mobile_layout` | Optional JSON object defining a custom touch-control preset for Android players (see below). |

### How Dynamic Engine Selection Works

1. If `build.engine_version` matches the APK's bundled engine, it launches immediately without extra downloads.
2. Otherwise, [`EngineDownloader`](../Content.Android/Launcher/Api/EngineDownloader.cs) looks up [`engines.json`](https://github.com/SolomonNumb1/RobustToolbox/releases/download/android-engines/engines.json) from the `android-engines` release using the following priority order:
   1. `<engine_version>.<fork_id>` (if `fork_id` is non-empty)
   2. `<engine_version>`
3. Downloaded engine packages are verified by SHA-256 and cached on-device (`engine_cache/`), automatically upgrading whenever a release asset's SHA-256 changes.
4. **Keep `build.engine_version` accurate** in your `/info` response—most active upstream and fork builds (`264.x` through `297.x`, including Marine/RMC forks) already have pre-built Android engines in `android-engines`.

---

## 2. Providing a Custom Touch Layout (`mobile_layout`)

Forks with unique mechanics (for example combat stances, reload, squad comms, abilities, vehicles, or custom hotkeys) can advertise a server-specific touch layout. Players are prompted once when joining and can accept, decline, or adjust it locally without overwriting their global controls.

### Delivery Methods

Servers can provide a mobile layout in either of two places:

1. **In Content VFS (`/mobile_layout.json`):** Place `mobile_layout.json` at the root of your client's content resources (`Resources/mobile_layout.json`). **Checked first** when entering the game (`ClientRunLevel.InGame`).
2. **In `/info` JSON (`mobile_layout`):** Include a `"mobile_layout": { ... }` object at the top level of your `/info` response. This is forwarded by the launcher when `/mobile_layout.json` is not present in VFS.

### How the Client Handles Server Presets

- **Per-Server Prompt:** The overlay computes a SHA-256 hash of the layout JSON and keys decisions per server in `mobile_server_layouts.json`.
- **Non-Destructive:** Choosing **ACCEPT LAYOUT** applies the preset only to that server. Choosing **DECLINE (KEEP MINE)** keeps the player's global controls.
- **Edit & Revert Support:** Players can move/resize buttons inside `EDIT [SERVER LAYOUT]` or click **USE GLOBAL** at any time to revert back to their personal layout.
- **Update Detection:** If your server updates the preset (changing its SHA-256 hash), the prompt is shown again on the player's next join.

### JSON Schema

```json
{
  "name": "Example Fork Preset",
  "replace_defaults": false,
  "hide": ["alt", "pull"],
  "controls": [
    {
      "id": "stick",
      "x": 0.14,
      "y": 0.68
    },
    {
      "id": "use",
      "label": "USE",
      "key": "Z",
      "x": 0.88,
      "y": 0.66,
      "size": 54,
      "accent": "#00B4D8"
    },
    {
      "id": "reload",
      "label": "RLD",
      "key": "R",
      "x": 0.72,
      "y": 0.34,
      "size": 48,
      "accent": "#E67E22",
      "toggle": false
    }
  ]
}
```

#### Top-Level Fields

| Field | Type | Default | Description |
| :--- | :--- | :--- | :--- |
| `name` | `string` | `"Server Custom Controls"` | Display name shown in the acceptance modal. |
| `replace_defaults` | `bool` | `false` | If `true`, removes all built-in action buttons whose `id` is not listed in `controls`. Protected top buttons (`esc`, `edit`, `hide`, `keyb`) are always kept. |
| `hide` | `string[]` | `[]` | Built-in action button IDs to remove (cannot hide protected top buttons `esc`, `edit`, `hide`, `keyb`). |
| `controls` | `object[]` | `[]` | Up to `32` control definitions to reposition, modify, or add. |

#### Control Entry Fields (`controls[]`)

| Field | Type | Description |
| :--- | :--- | :--- |
| `id` | `string` (required) | Target ID (`; ` and `:` characters are stripped). Use `"stick"` for the virtual thumbstick (only `x`/`y` apply), a built-in action button ID (`use`, `inter`, `sec`, `hand`, `drop`, `alt`, `exam`, `pull`, `bag`, `throw`), or any new custom ID. Protected IDs (`esc`, `edit`, `hide`, `keyb`) are ignored. |
| `label` | `string` | Short button caption (defaults to uppercase `id` when creating a new custom button). |
| `key` | `string` | Any `Robust.Shared.Input.Keyboard.Key` enum name, parsed case-insensitively (e.g., `"Z"`, `"E"`, `"R"`, `"F"`, `"X"`, `"Q"`, `"V"`, `"Space"`, `"Control"`, `"Shift"`, `"Alt"`, `"Tab"`, `"Number1"`, `"LBracket"`). |
| `special` | `string` | Special action enum (`"None"`, `"Primary"`, `"Secondary"`, `"KeyboardToggle"`, `"Throw"`, `"Custom"`). |
| `x`, `y` | `float` | Control position. Values in `0.0 .. 1.0` are treated as **normalized viewport fractions** (strongly recommended so layouts scale cleanly across phone aspect ratios). Values `> 1.0` are treated as raw pixel coordinates. |
| `size` | `float` | Base button diameter in pixels, clamped to `32 .. 96` (multiplied at runtime by the user's `mobile.controls_scale`, default `2.0`). |
| `accent` | `string` | Border color in `#RRGGBB` or `#RRGGBBAA` hex format. |
| `toggle` | `bool` | If `true`, shows the active-toggle indicator dot and latches on tap until triggered/untoggled. |

#### Built-In Default Control IDs

| ID | Default Label | Default Binding | Default Toggle | Notes |
| :--- | :--- | :--- | :--- | :--- |
| `stick` | — | Movement (`W/A/S/D`) | — | Virtual thumbstick (`x`/`y` positioning only). |
| `use` | `USE` | `Z` (`ActivateItemInHand`) | `false` | Primary in-hand action. |
| `inter` | `INTER` | `E` (`Use`) | `false` | Interact with world object. |
| `sec` | `SEC` | `Secondary` (Right-Click) | `true` | Next world tap performs secondary interaction. |
| `hand` | `HAND` | `X` (`SwapHands`) | `false` | Swap active hand. |
| `drop` | `DROP` | `Q` (`Drop`) | `false` | Drop held item. |
| `alt` | `ALT` | `Alt` | `true` | Next world tap sends `Alt+Click`. |
| `exam` | `EXAM` | `Shift` | `true` | Next world tap sends `Shift+Click` (Examine). |
| `pull` | `PULL` | `Control` | `true` | Next world tap sends `Ctrl+Click` (Pull). |
| `bag` | `BAG` | `V` (`OpenBackpack`) | `false` | Open/close storage container. |
| `throw` | `THROW` | `Throw` (`Ctrl+Q`) | `false` | Throw held item. |
| `esc`, `edit`, `hide`, `keyb` | `ESC`, `EDIT`, `HIDE`, `KEYB` | Protected top bar | — | Cannot be hidden, removed, or overridden by `mobile_layout`. |

---

## 3. Compatibility Best Practices for Fork Maintainers

- **Avoid platform-specific P/Invoke calls in shared/client content:** Content assemblies run on Android `.NET` (`arm64-v8a`). Any direct Windows/x86 native DLL P/Invokes should be guarded with `OperatingSystem.IsWindows()` / `OperatingSystem.IsLinux()` checks.
- **Avoid blocking `Parallel.ForEach` on heavy JIT/reflection startup if modifying engine code:** Android Mono/ALC runs initialization cleanest when data definition registration stays sequential (`OperatingSystem.IsAndroid()` guard is already applied across all `android-engines` builds).
- **Avoid fullscreen overlay clutter on small viewports:** Keep `controls` concise (`0.0..1.0` coordinates inside right/left thumb arcs) and keep top/bottom margins clear for chat, hotbar, and protected `ESC / EDIT / HIDE / KEYB` buttons.
- **Respect mobile UI scaling & gestures:** Standard RobustToolbox UI containers, `ScrollContainer`, and draggable windows already support touch drag/scroll out of the box when standard controls are used.
