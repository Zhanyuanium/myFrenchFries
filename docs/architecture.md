# Runtime model

Decided 2026-11-12. Two processes, no tray icon, no hotkeys.

```
myFF.exe            user token, asInvoker, WinUI 3 window, started from Start Menu
myFF.broker.exe     SYSTEM token, no window, started at logon by a scheduled task
        ^                    ^
        +---- named pipe ----+
             \\.\pipe\myff.broker
```

## Why a broker at all

The firmware channel needs administrator (or SYSTEM): `root\WMI:hpqBIntM` and
`root\HP\InstrumentedBIOS` are both unreadable to a normal user token. Every write, and even
reading the current thermal mode, has to cross that boundary. HP's own app solves it the same way
(`HP.SystemControl.Utility.ProcessUtility.LaunchProcessAsSystem`).

Putting the whole UI in an elevated process would be simpler, but it costs a UAC prompt on every
launch and leaves a privileged window with a message loop. The broker keeps the privileged surface
small: a pipe, a command whitelist, no UI, no network.

## Rules

- The UI is always unelevated and has **zero WMI (`System.Management`) dependency**. Device identity
  comes from the registry, `GlobalMemoryStatusEx`, and raw SMBIOS (`GetSystemFirmwareTable('RSMB')`);
  battery facts come from `SetupDi` + `IOCTL_BATTERY_*`; touchpad edge gestures use direct
  `DeviceIoControl` on `\\.\ETDPTP` / `\\.\SYNTP`.
- The broker is a **NativeAOT** executable (`~1.4 MB`, ~6 MB private RAM) using direct COM vtable
  calls (`IWbemLocator` + `ITaskService`), zero `System.Management`, zero JSON.
- Fixed 3-op binary protocol over `\\.\pipe\myff.broker`: 2-byte request (`[op, arg]`), 10-byte
  fixed reply (`[ok, rc(4B), mode, supportedMask, fanAlwaysOn, startupEnabled, reserved]`).
  `Snapshot` returns all startup state in a single pipe round-trip.
- Pipe ACL: owner = the interactive user SID, deny everyone else. SYSTEM alone is not enough —
  another admin process must not be able to pretend to be the UI.
- **Integrity label matters more than the DACL here.** A pipe created by an elevated process inherits
  a High mandatory label, so a medium-integrity UI gets `Access denied` at connect, before any ACL is
  consulted. The broker therefore creates the pipe with an explicit descriptor: DACL = SYSTEM +
  Administrators + the owning user, SACL = `ML;;NW;;ME` (object relabelled Medium). See
  `NativeBrokerHost.cs`.
- One request per connection, 1.5 s client timeout.

## Startup

- Scheduled task at logon, run as SYSTEM (or `NT AUTHORITY\LocalService` with the needed rights if
  that proves sufficient), no window, no taskbar entry.
- The task exists only to start the broker. The UI is never auto-started.
- Uninstall removes the task; leaving it behind would be exactly the kind of residue this project
  exists to avoid.

## Failure contract

Any non-zero firmware return code travels back verbatim and is rendered next to the control that
caused it. No fallback action is ever substituted — a failed thermal-mode write leaves the previous
mode in place and says so.

## What does not need the broker

Battery level, capacity, cycle count and voltage are readable as a normal user
(`root\WMI:BatteryStatus` / `BatteryFullChargedCapacity`), so the overview can render before the
broker answers. Everything firmware-related waits for it.
