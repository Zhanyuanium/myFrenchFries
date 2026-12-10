# UI → WinUI control mapping

Rule: use stock controls. Anything custom is a maintenance cost and a chance to look wrong in
high contrast / touch / RTL. `design/prototype.html` is drawn to match these controls, not the
other way round.

| UI element | Control | Notes |
|---|---|---|
| Window chrome | `AppWindow` + `ExtendsContentIntoTitleBar` | standard caption buttons, no custom chrome |
| App icon | `design/logo.svg` → rasterised `.ico` | four slanted bars, lengths short-long-long-short |
| Device identity | `TextBlock` stack (`Subtitle` + `Body`) | one `Subtitle` level only |
| Battery summary | `TextBlock` + a 4 px `ProgressBar`-free fill | level and health are text; no gauge |
| Performance modes | `SelectorBar` (WinUI 3 1.5+) | one `SelectorBarItem` per mode; unsupported modes get `IsEnabled=false` and a `ToolTip` |
| Firmware switches | `SettingsCard` + `ToggleSwitch` | CommunityToolkit.WinUI.Controls.SettingsControls |
| Keyboard backlight | `SettingsCard` + `ComboBox` | header says the firmware cannot report the current value |
| Advanced firmware | `SettingsExpander` | same toolkit; collapsed by default |
| Trackpad gesture | `SettingsCard` + `ToggleSwitch` | |
| Settings rows | `SettingsCard` + `ToggleSwitch` | |
| About | `SettingsCard` + `HyperlinkButton` | version string from assembly info |
| Broker disconnected | `InfoBar` (Severity=Warning) | replaces any status bar; absent when healthy |
| Firmware error | `InfoBar` inline above the failing card | carries the raw return code |
| Theme | `Application.RequestedTheme = Default` | follows the system; no in-app switch |

## Deliberately not done

- No status bar. The selected state is visible on the control that owns it.
- No tray icon, no tray menu, no global hotkeys (decided 2026-11-12). The window is the only entry.
- No custom-drawn segmented control, no custom toggle, no custom window chrome.
- No "current: X" label next to a selector that already shows the selection.
