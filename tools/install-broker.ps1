#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Registers the myFF broker to start at logon with highest privileges.

.DESCRIPTION
    The UI runs as an ordinary user; every firmware call goes through this broker over a named pipe.
    The task is per-user, interactive, elevated, and shows no window. Re-running is safe.

.PARAMETER BrokerPath
    Full path to MyFF.Broker.exe. Defaults to the Release build output of this repo.

.PARAMETER Uninstall
    Remove the task instead of creating it.
#>
param(
    [string]$BrokerPath,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$taskName = 'myFF Broker'
$taskPath = '\myFF\'

if ($Uninstall) {
    $existing = Get-ScheduledTask -TaskName $taskName -TaskPath $taskPath -ErrorAction SilentlyContinue
    if ($existing) {
        Stop-ScheduledTask -TaskName $taskName -TaskPath $taskPath -ErrorAction SilentlyContinue
        Unregister-ScheduledTask -TaskName $taskName -TaskPath $taskPath -Confirm:$false
        Write-Output "removed task '$taskName'"
    } else {
        Write-Output "task '$taskName' was not present"
    }

    Get-Process MyFF.Broker -ErrorAction SilentlyContinue | Stop-Process -Force
    return
}

if (-not $BrokerPath) {
    $repo = Split-Path -Parent $PSScriptRoot
    $aotPath = Join-Path $repo 'src\MyFF.Broker\bin\Release\net11.0-windows\win-x64\publish\MyFF.Broker.exe'
    $BrokerPath = if (Test-Path -LiteralPath $aotPath) { $aotPath } else { Join-Path $repo 'src\MyFF.Broker\bin\Release\net11.0-windows\MyFF.Broker.exe' }
}

if (-not (Test-Path -LiteralPath $BrokerPath)) {
    throw "broker not found: $BrokerPath (build it first: dotnet build src/MyFF.Broker -c Release)"
}
$BrokerPath = (Resolve-Path -LiteralPath $BrokerPath).Path

$user = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name

$action = New-ScheduledTaskAction -Execute $BrokerPath
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -StartWhenAvailable `
    -MultipleInstances IgnoreNew `
    -ExecutionTimeLimit ([TimeSpan]::Zero)

Register-ScheduledTask -TaskName $taskName -TaskPath $taskPath `
    -Action $action -Trigger $trigger -Principal $principal -Settings $settings `
    -Description 'myFF privileged broker: serves firmware reads and writes over a named pipe.' `
    -Force | Out-Null

Start-ScheduledTask -TaskName $taskName -TaskPath $taskPath
Start-Sleep -Seconds 2

$proc = Get-Process MyFF.Broker -ErrorAction SilentlyContinue
if ($proc) {
    Write-Output "task '$taskName' registered and running (pid $($proc.Id)) as $user, highest privileges"
} else {
    Write-Output "task '$taskName' registered, but the broker is not running yet. Check: Get-ScheduledTask '$taskName'"
}
