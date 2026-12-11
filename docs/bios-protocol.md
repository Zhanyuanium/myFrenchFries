# HP BIOS private WMI channel — reference measurements

> **Machine-specific reference:** All observations below were measured on an **HP OmniBook Ultra Flip
> Laptop 14-fh0xxx (BIOS W75 Ver.01.05.00, Build 24WW2REZ603)** with Intel Core Ultra 7 258V, 32 GB
> RAM, Samsung OLED, and Synaptics SYNA3580 touchpad. Other HP models or BIOS revisions may expose
> different mode bitmaps or command types; do not assume identical values without probing.

**Result: performance/thermal mode is fully reproducible without myHP**, over the HP BIOS
command interface in `root\WMI`. Everything below was measured on the target, not inferred.

---

## 1. Interface

| Item | Value |
|---|---|
| WMI class | `root\WMI` → `hpqBIntM`, single instance `ACPI\PNP0C14\2_0` |
| Methods | `hpqBIOSInt0 / 4 / 128 / 1024 / 4096 / 8192 / 16384 / 32768` (number = return buffer size) |
| In params | `hpqBDataIn`: `Command`, `CommandType`, `Size` (**input** byte count), `hpqBData`, `Sign` |
| Out params | `hpqBDataOut{N}`: `Data`, `rwReturnCode` |
| Signature | `Sign = "SECU"` (`53 45 43 55`), constant |
| Privilege | Administrator (or SYSTEM). Non-admin cannot see the instance |
| Calling | .NET `System.Management`: `ManagementObject.InvokeMethod("hpqBIOSInt128", args)`. In PowerShell the methods live on the **instance** (`Get-WmiObject`), not on the class object |

`Size` is the **input** length: pass `0` for pure reads; the return length comes from the chosen
`hpqBIOSInt{N}`. Mixing these up yields `rwReturnCode=5` (e.g. `Size=128` plus a 128-byte input).

---

## 2. Three commands

### 2.1 Read current mode

```
Command     = 1        (CommandRead)
CommandType = 76       (0x4C, SystemControlCommand)
Size        = 0
hpqBData    = empty
call         hpqBIOSInt128
```
`rwReturnCode=0`; `Data[0]` is the mode. `Data[1..3]` is always `10 04 00` here (unknown, ignore).

Measured: `Data = 05 10 04 00 00 …` → mode 5 (Auto).

### 2.2 Read supported-mode bitmap

```
Command     = 1
CommandType = 13       (0x0D, SystemControlSupportedCommand)
Size        = 0
call         hpqBIOSInt128
```
`Data[6]` is a bitmap: **bit0 is a validity marker**, the other bits map to modes via `modeOrderMap`.

Measured: `Data = B2 19 21 94 22 5B DF 00 01 00 …` → `Data[6] = 0xDF`
→ bits 0,1,2,3,4,6,7 → supports `5,1,0,2,4,6`; **Quiet(3) is not supported**.

### 2.3 Write mode

```
Command     = 2        (CommandWrite)
CommandType = 76
Size        = 4
hpqBData    = [mode, 0, 0, 0]
call         hpqBIOSInt4
```
`rwReturnCode=0` means success; applies immediately, no reboot.

Measured (write, read back, restore):

| Step | Write | Read back |
|---|---|---|
| initial | — | 5 (Auto) |
| write 0 | rc=0 | 0 (Performance) |
| write 5 | rc=0 | 5 (Auto) |

---

## 3. Mode enumeration

Source: myHP's own front end, `react-pc-systemcontrol-mfe.js`
(`r[r.Performance=0]="Performance" … r[r.Silent=6]="Silent"`).

Keep the full 0–6 enumeration in the client regardless of the machine: other HP models do support
mode 3. Per-machine availability comes from the `0x0D` bitmap, and the UI must render an unsupported
mode as **disabled with a reason**, never omit it silently — the user may be on a different model, and
a missing option is indistinguishable from a missing feature.

| Value | Name | Supported here |
|---|---|---|
| -1 | Unknown | — |
| 0 | Performance | yes |
| 1 | Balanced | yes |
| 2 | Cool | yes |
| 3 | Quiet | **no** |
| 4 | PowerSaver | yes |
| 5 | Auto / Smart Sense | yes |
| 6 | Silent | yes |

### Bitmap mapping (`SystemControlCoreBase..cctor`)

| Bit | Mode |
|---|---|
| bit1 | 5 Auto |
| bit2 | 1 Balanced |
| bit3 | 0 Performance |
| bit4 | 2 Cool |
| bit5 | 3 Quiet |
| bit6 | 4 PowerSaver |
| bit7 | 6 Silent |

---

## 4. Return codes

| Code | Meaning | Basis |
|---|---|---|
| 0 | success | measured |
| 3 | invalid signature / command | measured (`Sign=00000000`, `Sign=SEC0`, `Command`/`CommandType` swapped) |
| 4 | invalid command type | `WmiConstants.ReturnCodeInvalidCommandType = 4` |
| 5 | input size rejected | measured (`Size` does not match the interface's expected input length) |

Treat every other non-zero code as failure and surface the raw code to the user — never fall back silently.

---

## 5. Relation to named settings

- Performance mode is **not** among the 163 `HP_BIOSSetting` entries on this machine → the private channel above is the only route.
- Named settings (`Fan Always On`, `Keyboard Backlight Timeout`, …) use `HP_BIOSSetting` +
  `HP_BIOSSettingInterface.SetBIOSSetting`. See `firmware-settings.md`.

## 6. Evidence

| Fact | Source |
|---|---|
| Interface shape, signature, `Size` semantics | `HP.SystemControl.BiosWmi.dll`: `WMIHelper.ExecuteBiosWmiCommandAsync`, `BiosWmiCmd_Get(1, 13, null, 0, 128)` |
| Write payload | same DLL: `SetThermalControlMode` → `Command=2, CommandType=76, Size=4, data[0]=mode` |
| Bitmap mapping | `HP.SystemControl.Utility.dll`: `SystemControlCoreBase..cctor` |
| Mode names | `Weblets/.../react-pc-systemcontrol-mfe.js` |
| Read/write behaviour | elevated probe on this machine, see `../tools/bios-probe.ps1` |
