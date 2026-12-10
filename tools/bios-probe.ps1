#Requires -RunAsAdministrator
<#
.SYNOPSIS
    HP BIOS 私有通道探针：读性能/散热模式、读支持列表、可选写入。

.DESCRIPTION
    协议见 docs/bios-protocol.md。只读操作安全；-SetMode 会真的改变机器状态，
    成功后会立即回读确认，并在未指定 -Keep 时恢复原值。

.EXAMPLE
    .\bios-probe.ps1
    读当前模式 + 支持列表。

.EXAMPLE
    .\bios-probe.ps1 -SetMode 0
    切到 Performance，回读确认后再恢复原模式。
#>
param(
    [ValidateRange(-1, 6)][int]$SetMode = -1,
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'

$empty = New-Object byte[] 0
$secu  = [byte[]](0x53, 0x45, 0x43, 0x55)   # "SECU"

$inst  = Get-WmiObject -Namespace root\WMI -Class hpqBIntM
if (-not $inst) { throw 'hpqBIntM 实例不存在（需要管理员，且机器须支持 HP BIOS WMI）' }
$inCls = [wmiclass]'root\WMI:hpqBDataIn'

function Invoke-Bios {
    param(
        [uint32]$Command,       # 1 = 读, 2 = 写
        [uint32]$CommandType,   # 13 = 支持模式, 76 = 系统控制
        [byte[]]$Payload,
        [ValidateSet(0, 4, 128)] [int]$ReturnSize = 128
    )
    $i = $inCls.CreateInstance()
    if ($Payload) { $size = $Payload.Length; $buf = $Payload }
    else { $size = 0; $buf = New-Object byte[] 0 }

    $i.Command     = $Command
    $i.CommandType = $CommandType
    $i.Size        = [uint32]$size
    $i.hpqBData    = $buf
    $i.Sign        = $secu
    $i.Active      = $true

    $method = "hpqBIOSInt$ReturnSize"
    $r = Invoke-WmiMethod -InputObject $inst -Name $method -ArgumentList @($i)
    [pscustomobject]@{
        ReturnCode = $r.OutData.rwReturnCode
        Data       = $r.OutData.Data
    }
}

$modeNames = @('Performance', 'Balanced', 'Cool', 'Quiet', 'PowerSaver', 'Auto', 'Silent')

# --- 支持的模式 ---
$sup = Invoke-Bios -Command 1 -CommandType 13 -ReturnSize 128
if ($sup.ReturnCode -ne 0) { throw "读取支持列表失败，return code = $($sup.ReturnCode)" }

$mask = [int]$sup.Data[6]
$bitToMode = @{ 1 = 5; 2 = 1; 3 = 0; 4 = 2; 5 = 3; 6 = 4; 7 = 6 }
$supported = @()
if (($mask -band 1) -ne 0) {
    foreach ($bit in 1..7) {
        if (($mask -band (1 -shl $bit)) -ne 0) { $supported += $bitToMode[$bit] }
    }
}

# --- 当前模式 ---
$cur = Invoke-Bios -Command 1 -CommandType 76 -ReturnSize 128
if ($cur.ReturnCode -ne 0) { throw "读取当前模式失败，return code = $($cur.ReturnCode)" }
$current = [int]$cur.Data[0]

Write-Output ("支持模式 : " + (($supported | Sort-Object | ForEach-Object { "$_=$($modeNames[$_])" }) -join ', '))
Write-Output ("当前模式 : $current=$($modeNames[$current])")

if ($SetMode -lt 0) { return }

if ($supported -notcontains $SetMode) { throw "模式 $SetMode 不受本机支持" }

$write = Invoke-Bios -Command 2 -CommandType 76 -Payload ([byte[]]@([byte]$SetMode, 0, 0, 0)) -ReturnSize 4
Write-Output "写入 $SetMode : return code = $($write.ReturnCode)"
if ($write.ReturnCode -ne 0) { throw '写入失败' }

Start-Sleep -Milliseconds 800
$check = Invoke-Bios -Command 1 -CommandType 76 -ReturnSize 128
Write-Output "回读 : $([int]$check.Data[0])=$($modeNames[[int]$check.Data[0]])"

if (-not $Keep -and $SetMode -ne $current) {
    [void](Invoke-Bios -Command 2 -CommandType 76 -Payload ([byte[]]@([byte]$current, 0, 0, 0)) -ReturnSize 4)
    Start-Sleep -Milliseconds 800
    $back = Invoke-Bios -Command 1 -CommandType 76 -ReturnSize 128
    Write-Output "已恢复 : $([int]$back.Data[0])=$($modeNames[[int]$back.Data[0]])"
}
