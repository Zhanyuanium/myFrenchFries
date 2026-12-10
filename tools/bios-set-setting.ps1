#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Writes one named HP BIOS setting through HPBIOS_BIOSSettingInterface.SetBIOSSetting.

.DESCRIPTION
    Verified on the target (HP OmniBook Ultra Flip 14-fh0xxx, BIOS W75 01.05.00):
    writes succeed once the Setup Password is sent with HP's encoding marker,
    e.g. Password = "<utf-16/>" + <the setup password>. HP's own HPCMSL builds
    the same string; see docs/firmware-settings.md.

    Return codes (HP CMI):
      0 Success            4 Failed (usually a bad Value)
      1 Not Supported      5 Invalid Parameter
      2 Unspecified Error  6 Access Denied
      3 Timeout

    IMPORTANT: 6 does not only mean "wrong password". The firmware locks password
    authentication after 3 failed attempts until the next power cycle, and while
    locked even the correct password returns 6. This script makes exactly one
    attempt and never retries, so it cannot burn the lockout budget by itself.

    A setting with IsReadOnly = 1 cannot be written at all: the firmware returns 6
    regardless of the password. That is a property of the setting, not a credential
    problem (e.g. NumLock on at boot, Wake on Touch, Ownership Tag on this unit).

.PARAMETER Name
    Exact HP_BIOSSetting.Name, e.g. "Fan Always On".

.PARAMETER Value
    New value. For enumerations use one of PossibleValues, e.g. Enable.

.PARAMETER Password
    The BIOS Setup password, plain text, exactly as typed at the F10 prompt.

.PARAMETER PasswordFile
    Read the password from a file instead of the command line (UTF-8/UTF-16 BOM
    accepted, trailing CR/LF stripped). The file is not deleted.

.PARAMETER NoOp
    Write the setting's current value back. Validates the credential and the write
    path without changing the machine.

.EXAMPLE
    .\bios-set-setting.ps1 -Name 'Fan Always On' -Value Disable -Password 'secret'

.EXAMPLE
    .\bios-set-setting.ps1 -Name 'Fan Always On' -Value Enable -PasswordFile .\pw.txt -NoOp
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Name,
    [Parameter(Mandatory)][string]$Value,
    [string]$Password,
    [string]$PasswordFile,
    [switch]$NoOp
)

$ErrorActionPreference = 'Stop'
$ns = 'root\HP\InstrumentedBIOS'

$rcMeaning = @{
    0  = 'Success'
    1  = 'Not Supported'
    2  = 'Unspecified Error'
    3  = 'Timeout'
    4  = 'Failed (check the Value spelling/case)'
    5  = 'Invalid Parameter'
    6  = 'Access Denied (wrong password, or password-attempt lockout)'
    7  = 'BIOS user already exists'
    8  = 'BIOS user not present'
    9  = 'BIOS user name too long'
    10 = 'Password policy not met'
    11 = 'Invalid keyboard layout'
    12 = 'Too many users'
    32768 = 'Security or password policy not met'
}

function Get-Setting([string]$SettingName) {
    Get-CimInstance -Namespace $ns -ClassName HP_BIOSSetting |
        Where-Object { $_.Name -eq $SettingName } |
        Select-Object -First 1
}

if ($PasswordFile) {
    $Password = (Get-Content -LiteralPath $PasswordFile -Raw).TrimEnd("`r", "`n")
}
if (-not $PSBoundParameters.ContainsKey('Password') -and -not $PasswordFile) {
    $Password = ''
}

$setting = Get-Setting $Name
if (-not $setting) {
    Write-Error "No HP_BIOSSetting named '$Name' (names are case-sensitive)."
    exit 1
}
if ($setting.IsReadOnly -eq 1) {
    Write-Host "Refusing: '$Name' is IsReadOnly = 1; the firmware rejects it with 6 for any password." -ForegroundColor Yellow
    exit 3
}
if ($NoOp) { $Value = $setting.CurrentValue }

$pwIsSet = (Get-CimInstance -Namespace $ns -ClassName HP_BIOSPassword |
    Where-Object Name -eq 'Setup Password').IsSet

if ($pwIsSet -eq 1 -and [string]::IsNullOrEmpty($Password)) {
    Write-Host 'Refusing: a Setup Password is set and none was supplied.' -ForegroundColor Yellow
    Write-Host 'A blind attempt would spend one of the three password attempts and can lock the firmware.' -ForegroundColor Yellow
    exit 5
}

Write-Host ("Setting      : {0}" -f $Name)
Write-Host ("Path         : {0}" -f $setting.Path)
Write-Host ("Current      : {0}" -f $setting.CurrentValue)
Write-Host ("New          : {0}" -f $Value)
Write-Host ("Setup password set: {0}" -f $pwIsSet)
if ($setting.RequiresPhysicalPresence -eq 1) {
    Write-Host "Note: RequiresPhysicalPresence = 1 - the BIOS may ask for confirmation at the next boot." -ForegroundColor Yellow
}

# HP encodes the credential with a marker. SupportedEncoding "utf-16" means
# "<utf-16/>" + password; the marker is required even for an empty password
# (HPCMSL sends "<utf-16/>" alone when no password is set).
$credential = '<utf-16/>' + $Password

$iface = Get-CimInstance -Namespace $ns -ClassName HPBIOS_BIOSSettingInterface
$result = Invoke-CimMethod -InputObject $iface -MethodName SetBIOSSetting -Arguments @{
    Name     = $Name
    Value    = $Value
    Password = $credential
}

$rc = [int]$result.Return
$meaning = if ($rcMeaning.ContainsKey($rc)) { $rcMeaning[$rc] } else { "Unknown code $rc" }
Write-Host ("Return       : {0} ({1})" -f $rc, $meaning)

Start-Sleep -Milliseconds 300
$after = (Get-Setting $Name).CurrentValue
Write-Host ("Read-back    : {0}" -f $after)

if ($rc -eq 6) {
    Write-Host ''
    Write-Host 'Do NOT retry blindly: the same return code covers a wrong password and the' -ForegroundColor Yellow
    Write-Host '3-attempt password lockout, which is cleared only by a power cycle.' -ForegroundColor Yellow
    Write-Host 'If you are sure the password is right: reboot, then run this script once.' -ForegroundColor Yellow
}

if ($rc -ne 0) { exit 2 }
if ($after -ne $Value) {
    Write-Host "Warning: return code 0 but read-back differs (the setting may apply at next boot)." -ForegroundColor Yellow
    exit 4
}
