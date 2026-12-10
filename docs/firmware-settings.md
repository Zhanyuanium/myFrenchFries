# Named BIOS settings (`HP_BIOSSetting`)

Companion to the private command channel in `bios-protocol.md`. Almost every firmware switch
lives here, and the firmware **describes itself**, so no per-model dialect table is needed.

## Interface

- Namespace: `root\HP\InstrumentedBIOS`
- Enumerate: `SELECT * FROM HP_BIOSSetting`
  - instances are really `HPBIOS_BIOSEnumeration` / `HPBIOS_BIOSInteger` / `HPBIOS_BIOSString`
  - useful properties: `Name`, `Value` (`*current,others`), `CurrentValue`, `PossibleValues`,
    `Path` (BIOS menu path), `IsReadOnly`, `RequiresPhysicalPresence`, `SecurityLevel`, `Sequence`
- Write: `HP_BIOSSettingInterface.SetBIOSSetting(Name, Password, Value, out Return)`
  - `Return = 0` is success; pass an empty string for `Password` when no password is set
- Privilege: administrator. Non-admin reads fail with access denied.

`Path` + `Sequence` are enough to build the UI from the firmware's own menu structure instead of
hard-coding a switch list per SKU.

## Measured on the target (163 entries)

Relevant and worth exposing:

| Setting | Current | Allowed | Notes |
|---|---|---|---|
| `Fan Always On` | Disable | Disable / Enable | fan always spinning; **not** a curve |
| `Keyboard Backlight Timeout` | `<-Unknown->` | 5s / 15s / 30s / 1min / 5min / Never | **write-only**: EC never reports the current value |
| `Adaptive Battery Extender` | Enable | Disable / Enable | firmware side of Battery Extender Mode |
| `Adaptive Battery Extender Status` | Activated | Not activated / Activated | read-only |
| `Battery Safety Mode` | Disable | Disable / Enable | semantics unconfirmed — do not explain it in the UI |
| `Battery Remaining Time` | Enabled | Disabled / Enabled | already covered by Windows battery UI |
| `Wake on Touch` / `Power On When AC Detected` / `NumLock on at boot` | — | — | put under an "advanced firmware" fold |

## Writes are refused on this unit

`SetBIOSSetting` returns **`Return = 6`** for every setting tried, with an empty password:

| setting | value | return | read-back |
|---|---|---|---|
| `Fan Always On` | Enable | 6 | unchanged (Disable) |
| `NumLock on at boot` | Enable | 6 | unchanged (Disable) |
| `Wake on Touch` | Disable | 6 | unchanged (Enable) |

The method itself reports success (`ReturnValue = True`), so this is the firmware refusing, not a
caller error. Reads are unaffected, and the private performance-mode channel (`0x4C`) still writes
successfully — so the two halves of the firmware surface behave differently on this machine.

Working theory was `Sure Start BIOS Settings Protection`; that was **wrong**. Turning it off changed
nothing. The setup password was the next suspect — **also wrong**:

```
HP_BIOSPassword  Name="Setup Password"  IsSet=1
```

With a candidate password, all four combinations return the same `6`:

| call | return |
|---|---|
| `Password = "<utf-16/>" + candidate` | 6 |
| `Password = candidate` (plain) | 6 |
| `Password = "<utf-16/>" + deliberately wrong` | 6 |
| no `Password` argument | 6 |

A correct and a deliberately wrong password cannot produce identical results, so the credential is
never consulted. It is not a password problem.

The denial is **global**, not per setting: `Fan Always On`, `NumLock on at boot`, `Wake on Touch`,
`Asset Tag` and `Ownership Tag` all return 6, including string settings that are not EC-backed.

Conclusion: this unit's firmware refuses `HP_BIOSSettingInterface.SetBIOSSetting` for every setting
from the OS, regardless of credentials. Reads work; the private performance-mode channel (`0x4C`)
still writes. Unless the BIOS-side cause is found (Sure Start event pending, manufacturing lock,
BIOS policy), the firmware-switch half of the UI must stay read-only.

## Current values and what a UI can trust

- `Value` returns `*current,others` for enumerations, and `CurrentValue` is authoritative.
- `Keyboard Backlight Timeout` reports `CurrentValue = <-Unknown->`: the EC never exposes it, so the
  UI can offer values but cannot show the current one.

## Not present on this machine

- No `Battery Care Function` / `Battery Health Manager` / `Charge Control`
  → **no charge limit on this hardware** (myHP's "maximize battery health 80%" cannot work here)
- No `Thermal Control Mode` style setting → performance mode is private-channel only

## Read-only info in the same namespace

`Product Name`, `Serial Number`, `System Board ID`, `BIOS Revision`, `Build ID`,
`HW Platform Cycle` (here `24C2`, used to pick the SystemControl dialect), `Feature Byte`
(the SMBIOS feature string, contains `BATT_CARE`).
