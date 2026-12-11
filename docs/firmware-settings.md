# Named BIOS settings (`HP_BIOSSetting`)

> **Machine-specific reference:** Setting counts (163 total, 70 writable, 93 read-only), exact
> `PossibleValues`, and lock-out behavior below were measured on an **HP OmniBook Ultra Flip Laptop
> 14-fh0xxx (BIOS W75 Ver.01.05.00)**. Other HP laptops or BIOS versions may differ.

Companion to the private command channel in `bios-protocol.md`. Almost every firmware switch
lives here, and the firmware **describes itself**, so no per-model dialect table is needed.

## Interface

- Namespace: `root\HP\InstrumentedBIOS`
- Enumerate: `SELECT * FROM HP_BIOSSetting`
  - instances are really `HPBIOS_BIOSEnumeration` / `HPBIOS_BIOSInteger` / `HPBIOS_BIOSString`
  - useful properties: `Name`, `Value` (`*current,others`), `CurrentValue`, `PossibleValues`,
    `Path` (BIOS menu path), `IsReadOnly`, `RequiresPhysicalPresence`, `SecurityLevel`, `Sequence`
- Write: `HP_BIOSSettingInterface.SetBIOSSetting(Name, Password, Value, out Return)`
  - `Return = 0` is success; see [Writing a setting](#writing-a-setting) for the password encoding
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

## Writing a setting

**Writes work on this unit.** Measured 2026-12-11 with the elevated probe, one call per row:

| `Name` / `Value` | `Password` | `Return` | read-back |
|---|---|---|---|
| `Fan Always On` / `Enable` | `"<utf-16/>" + "<setup password>"` | **0** | `Enable` |
| `Fan Always On` / `Enable` | `"<setup password>"` (no marker) | 6 | unchanged |
| `Fan Always On` / `Enable` | *argument omitted* | 6 | unchanged |
| `Fan Always On` / `Enable` | `""` | 6 | unchanged |

`HP_BIOSPassword:Setup Password` reports `SupportedEncoding = {utf-16}`, and that is exactly how the
credential must be passed: the literal marker `<utf-16/>` followed by the password. HP's own HP
Client Management Script Library does the same in `Set-HPBIOSSettingValue`:

```powershell
$c.SetBiosSetting($name, $value, "<utf-16/>" + $password)
```

(and prefixes the *value* too when the setting is an `HPBIOS_BIOSPassword`). With no setup password
set, the credential is `"<utf-16/>"` — the marker alone, not an empty string. The old CMI white
paper used the same idea with a keyboard-scan-code marker (`<kbd/>…`); the marker scheme is HP's,
not ours.

### Return 6 is also the lock-out code

The firmware locks password authentication after **3 failed attempts, until a power cycle**. While
locked, even the correct password returns 6. That is what produced the earlier "6 for every
password" table:

| time (2026-12-10) | what | result |
|---|---|---|
| 21:04 | boot | — |
| 21:14–21:16 | retests with empty/omitted password (≥6 calls) | all 6 |
| 21:21 | client changed to send `<utf-16/>` + password | — |
| 21:27 | correct password + `<utf-16/>` | 6 — still locked |
| 21:31 | **reboot** | lock-out cleared |
| 2026-12-11 02:33 | correct password + `<utf-16/>`, first attempt after boot | **0** |

So the credential *is* consulted; the earlier conclusion "access denied globally, not by
credential" was an artifact of the lock-out that the earlier empty-password attempts had triggered.
Never retry a 6 automatically: a retry loop burns the three attempts and locks a correct password
out. Treat 6 as "wrong password **or** locked"; only a power cycle clears the lock.

### Many settings are read-only by design

93 of the 163 settings have `IsReadOnly = 1`. `SetBIOSSetting` returns 6 for them regardless of the
password — that is not an authentication failure. On this unit, for example:

| setting | `IsReadOnly` |
|---|---|
| `Ownership Tag` | 1 |
| `NumLock on at boot` | 1 |
| `Wake on Touch` | 1 |
| `Fan Always On` | 0 |
| `Asset Tag` | 0 |

`RequiresPhysicalPresence = 1` (17 settings: the two passwords plus all 15 `SecurityLevel = 1`
entries) means the change is accepted but the BIOS may ask for interactive acknowledgement at the
next boot; it is not a denial. Eight of those 15 also carry a `Prerequisites` query requiring
`Setup Password` to be set.

### Prerequisites, and what is *not* needed

- Administrator token. Non-admin cannot even enumerate the classes.
- The Setup Password, encoded as above, whenever one is set.
- `Sure Start BIOS Settings Protection` can stay `Disable`; it was off before the successful write
  and is not the gate for ordinary switches. Whether it changes the rule for `SecurityLevel = 1`
  settings is untested.
- No "unlock" call exists: the class only has `SetBIOSSetting`, `SetSystemDefaults` and
  `FireTestEvent`. The password travels with each call.
- HP Sure Admin / Enhanced BIOS Authentication Mode is not enabled on this unit: `HP_BIOSUser` has
  zero instances and no Sure Admin setting exists. If it were enabled, password auth would be
  replaced by signed payloads (that is the only other write path HP ships).

### What sits between the caller and the firmware

`root\HP\InstrumentedBIOS` is **not** served by an HP user-mode DLL. The class is an ACPI-WMI
mapping:

| Item | Value |
|---|---|
| `__Win32Provider` | `Provider_BIOSInterface`, CLSID `{D2D588B5-D081-11d0-99E0-00C04FC2F8EC}` → `%SystemRoot%\system32\wbem\wmiprov.dll` (WDM instance provider) |
| singleton | `HPBIOS_BIOSSettingInterface`, `InstanceName = ACPI\PNP0C14\1_0` |
| class GUID | `{1F4C91EB-DC5C-460B-951D-C7CB9B4B8D5E}` |
| methods | `SetBIOSSetting` (`WmiMethodId 1`), `SetSystemDefaults` (2), `FireTestEvent` (3) |

So `SetBIOSSetting` is an ACPI control method executed by the firmware; there is no provider DLL to
patch, and no HP service has to be running. The `HPBiosProvider.dll` in the DriverStore belongs to
HP Insights Analytics and only runs `SELECT * FROM HP_BIOSSetting` — it is a read-only collector,
not the write path. `SMBiosService.dll` is an SMBIOS reader.

The private `hpqBIntM` channel (`0x4C`, performance mode) is separate and unrelated; it never
carries named settings.

### Using it

`tools/bios-set-setting.ps1` is a single-shot writer: it checks `IsReadOnly`, encodes the password,
performs exactly one call, prints the return code and reads the value back.

```powershell
.\tools\bios-set-setting.ps1 -Name 'Fan Always On' -Value Enable -Password '<setup password>'
.\tools\bios-set-setting.ps1 -Name 'Fan Always On' -Value Disable -PasswordFile .\pw.txt -NoOp
```

For the UI: gate the toggle on `IsReadOnly`, ask for the setup password when
`HP_BIOSPassword:Setup Password.IsSet = 1`, and on `6` say "wrong password or locked out — power
cycle before retrying" instead of retrying.

## Current values and reboot semantics

- `Value` returns `*current,others` for enumerations, and `CurrentValue` is authoritative.
- `SetBIOSSetting` returning `0` writes BIOS NVRAM; EC-managed items (`Fan Always On`, `Keyboard
  Backlight Timeout`) are loaded by the EC at POST and **require a reboot** to take effect. No
  runtime/hot-apply HP WMI command exists for either setting (`HP.SystemControl.BiosWmi.dll` only
  exposes thermal/performance modes).
- `Keyboard Backlight Timeout` reports a readable `CurrentValue` on this unit (e.g. `30 secs.`); the
  earlier `<-Unknown->` observation is obsolete.
- On BIOS `W75 01.05.00`, `Fan Always On` only requests a minimum spinning floor (not full speed),
  and EC thermal curves may still override it. No fan RPM WMI telemetry is exposed on this unit.

## Not present on this machine

- No `Battery Care Function` / `Battery Health Manager` / `Charge Control`
  → **no charge limit on this hardware** (myHP's "maximize battery health 80%" cannot work here)
- No `Thermal Control Mode` style setting → performance mode is private-channel only

## Read-only info in the same namespace

`Product Name`, `Serial Number`, `System Board ID`, `BIOS Revision`, `Build ID`,
`HW Platform Cycle` (here `24C2`, used to pick the SystemControl dialect), `Feature Byte`
(the SMBIOS feature string, contains `BATT_CARE`).
