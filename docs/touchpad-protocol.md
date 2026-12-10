# Touchpad edge gesture ioctl — verified on this machine

Target: HP OmniBook Ultra Flip Laptop 14-fh0xxx (Synaptics SYNA3580 haptic touchpad).

The single-finger left/right edge slide gesture (brightness / volume) is controlled directly via
`DeviceIoControl` on the touchpad driver device node. **No administrator privilege or broker is
required** — a standard user token can open and toggle it directly.

## 1. Device node

Open with `CreateFileW(path, GENERIC_READ | GENERIC_WRITE, 0, NULL, OPEN_EXISTING, 0, NULL)`:

1. Try `\\.\ETDPTP` (ELAN haptic touchpad).
2. If that fails (`INVALID_HANDLE_VALUE`), try `\\.\SYNTP` (Synaptics haptic touchpad).

On this machine `\\.\ETDPTP` returns `ERROR_FILE_NOT_FOUND` (2) and `\\.\SYNTP` succeeds.

## 2. Control codes

| Operation | IOCTL | Input | Output | Meaning |
|---|---|---|---|---|
| Get state | `0x9C41204C` | none | 1 byte | `0` = disabled, `1` = enabled (values `>= 2` are invalid) |
| Set state | `0x9C412050` | 1 byte (`0` or `1`) | none | Applies immediately, no reboot |

## 3. Verified probe on this machine

Measured as a non-elevated user:

| Step | Action | Result |
|---|---|---|
| Initial | `0x9C41204C` | `1` (enabled) |
| Disable | `0x9C412050` (`[0]`) → read back | `True`, read back `0` |
| Restore | `0x9C412050` (`[1]`) → read back | `True`, read back `1` |

## 4. Evidence

Recovered from `HapticTouchpadService.dll` v1.88.4843.0 (`hpcustomcapcomp.inf_amd64_7c8316110d8c2dc6`):
- `HapticTouchpadService::GetScrollState` (`0x180002d50`): opens `\\.\ETDPTP` then `\\.\SYNTP`, calls `DeviceIoControl(h, 0x9c41204c, ...)`.
- `HapticTouchpadService::SetScrollState` (`0x180003220`): opens `\\.\ETDPTP` then `\\.\SYNTP`, calls `DeviceIoControl(h, 0x9c412050, ...)`.
