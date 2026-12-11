# myFrenchFries

A minimal, fast replacement for HP's **myHP** app (`AD2F1837.myHP`) on an HP OmniBook Ultra Flip 14.
Same relationship as **g-helper** to MyASUS / Armoury Crate: keep only the features that the
firmware can do and Windows cannot, drop the storefront.

中文说明见 [README.zh-CN.md](README.zh-CN.md)。

## Screenshots

| Hardware Control | Firmware & System |
|---|---|
| ![Hardware Control](docs/images/screenshot-control.png) | ![Firmware & System](docs/images/screenshot-firmware.png) |

## Why

The OEM app measures **623 MB on disk / 5646 files** and **598 MB resident across 4 processes**
at idle, for a device panel that is mostly a shop, a support portal and a print hub:

| OEM component | Size |
|---|---|
| `HP.HPX.dll` (React Native for Windows bundle + .NET Native) | 216 MB |
| `Weblets/` (WebView2 micro-frontends, 46 locales x 110 modules) | 179 MB |
| `win32/` (native feature hosts) | 95 MB |

## Scope

Kept (exclusive to the firmware):

- thermal / performance mode (Performance, Balanced, Cool, Quiet, PowerSaver, Auto, Silent — the full
  enumeration is always present; per-machine availability comes from the firmware bitmap and unsupported
  entries are shown disabled)
- named firmware switches (`Fan Always On`, `Keyboard Backlight Timeout`, wake/power-on flags)
- the "advanced firmware" fold, generated from the firmware's own menu tree
- touchpad edge gestures (brightness / volume) — the engine lives in the Synaptics driver; only a toggle
- read-only device and battery information

Dropped: account, store and recommendations, printing, support / warranty / chat / diagnostics,
updates, telemetry, AI, dock, pen pages, audio, display colour, presence detection, OSD.

Not available on this hardware: a battery charge limit (no such firmware setting exists).

## Verified so far

- `docs/bios-protocol.md` — the HP BIOS WMI private channel, read and write, measured end to end
- `docs/firmware-settings.md` — named settings, what exists on this machine and what does not
- `tools/bios-probe.ps1` — runnable probe (read current/supported mode, optional write + restore)

## Layout

```
docs/    protocol and firmware notes
tools/   one-off probes used to establish the protocol
```

## Ground rules

- No silent fallback. If the firmware rejects a write, show the raw return code and leave the
  control disabled; never substitute a weaker action behind the user's back.
- No background service unless a privilege boundary forces one.
- No network access.

## Author & License

- Author: **浪迹星海@Zhanyuanium**
- License: [GNU AGPL v3](LICENSE)
