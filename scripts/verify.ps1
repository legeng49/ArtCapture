param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('shell', 'rounds', 'export', 'sdk', 'cursor', 'audit', 'package', 'layout', 'regression')]
    [string]$Stage
)

$ErrorActionPreference = 'Stop'
$env:ARTCAPTURE_NO_PREFS='1'
$Root = Split-Path -Parent $PSScriptRoot

function Fail([string]$Message) {
    Write-Output "FAIL $Message"
    throw $Message
}

if ($Stage -eq 'package') {
    . (Join-Path $PSScriptRoot 'package-stage.ps1')
    exit 0
}

$Exe = Join-Path $Root 'build\x64\Release\ArtCapture.exe'
if (-not (Test-Path -LiteralPath $Exe)) {
    Fail "x64 Release executable is missing. Run .\scripts\build.ps1 -Platform x64 first. Expected $Exe"
}

if ($Stage -eq 'regression') {
    # Handle child exit codes explicitly even in PowerShell 7.
    $PSNativeCommandUseErrorActionPreference = $false
    $checks = [ordered]@{
        'analysis-stage.ps1' = @('-HeadlessOnly')
        'updater-signature-stage.ps1' = @()
        'preset-stage.ps1' = @()
        'overlay-selection-stage.ps1' = @()
        'dpi-font-stage.ps1' = @('-Dialogs')
        'settings-proportions.ps1' = @()
        'round019-stage.ps1' = @()
        'round020-stage.ps1' = @()
        'round022-stage.ps1' = @()
        'workflow-stage.ps1' = @()
        'round023-stage.ps1' = @()
        'round024-stage.ps1' = @()
        'round025-stage.ps1' = @()
        'round026-stage.ps1' = @()
        'round027-stage.ps1' = @()
    }
    foreach ($check in $checks.GetEnumerator()) {
        $script = Join-Path $PSScriptRoot $check.Key
        $options = $check.Value
        Write-Output "REGRESSION START $($check.Key)"
        & powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File $script -Exe $Exe @options
        $code = $LASTEXITCODE
        if ($code -ne 0) {
            Write-Output "REGRESSION FAIL $($check.Key) (exit $code)"
            exit $code
        }
        Write-Output "REGRESSION PASS $($check.Key)"
    }
    Write-Output 'REGRESSION OK'
    exit 0
}

if ($Stage -eq 'audit') {
    . (Join-Path $PSScriptRoot 'audit-stage.ps1')
    exit 0
}

if ($Stage -eq 'layout') {
    & (Join-Path $PSScriptRoot 'layout-stage.ps1') -Exe $Exe
    exit 0
}

if ($Stage -eq 'cursor') {
    & (Join-Path $PSScriptRoot 'cursor-stage.ps1') -Exe $Exe
    Write-Output 'CURSOR OK'
    exit 0
}

if ($Stage -eq 'export') {
    . (Join-Path $PSScriptRoot 'export-stage.ps1')
    Write-Output 'EXPORT OK'
    exit 0
}

if ($Stage -eq 'sdk') {
    . (Join-Path $PSScriptRoot 'sdk-stage.ps1')
    Write-Output 'SDK OK'
    exit 0
}

function Test-WinExeX64([string]$Path) {
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -lt 512 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) {
        return 'not a PE file'
    }
    $pe = [BitConverter]::ToInt32($bytes, 0x3C)
    $machine = [BitConverter]::ToUInt16($bytes, $pe + 4)
    if ($machine -ne 0x8664) {
        return "machine is 0x{0:X4}, expected x64 0x8664" -f $machine
    }
    $magic = [BitConverter]::ToUInt16($bytes, $pe + 24)
    if ($magic -ne 0x20B) {
        return "optional magic is 0x{0:X4}, expected PE32+ 0x20B" -f $magic
    }
    $subsystem = [BitConverter]::ToUInt16($bytes, $pe + 24 + 68)
    if ($subsystem -ne 2) {
        return "subsystem is $subsystem, expected WINDOWS_GUI 2"
    }
    return $null
}

$peError = Test-WinExeX64 $Exe
if ($peError) {
    Fail $peError
}
Write-Output "PE x64 WinExe OK $Exe"

$OutDir = Join-Path $Root 'build\verify-shell'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

function Read-Report([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) {
        Fail "report missing: $Path"
    }
    $map = @{}
    foreach ($line in [System.IO.File]::ReadAllLines($Path, [System.Text.Encoding]::UTF8)) {
        $split = $line.IndexOf('=')
        if ($split -lt 1) { continue }
        $map[$line.Substring(0, $split)] = $line.Substring($split + 1)
    }
    return $map
}

function Assert-Eq($Map, [string]$Key, [string]$Expected, [string]$Name) {
    $actual = [string]$Map[$Key]
    if ($actual -ne $Expected) {
        Fail "$Name $Key expected [$Expected] actual [$actual]"
    }
}

function Assert-Has($Map, [string]$Key, [string]$Part, [string]$Name) {
    $actual = [string]$Map[$Key]
    if ($actual.IndexOf($Part, [StringComparison]::Ordinal) -lt 0) {
        Fail "$Name $Key missing [$Part] actual [$actual]"
    }
}

function Assert-NotHas($Map, [string]$Key, [string]$Part, [string]$Name) {
    $actual = [string]$Map[$Key]
    if ($actual.IndexOf($Part, [StringComparison]::Ordinal) -ge 0) {
        Fail "$Name $Key unexpectedly contains [$Part] actual [$actual]"
    }
}

function Invoke-Art([string[]]$Arguments, [int]$TimeoutSec) {
    $process = Start-Process -FilePath $Exe -ArgumentList $Arguments -PassThru
    if (-not $process.WaitForExit($TimeoutSec * 1000)) {
        try { $process.Kill() } catch { }
        Fail "timed out: $($Arguments -join ' ')"
    }
    return $process.ExitCode
}

Add-Type -AssemblyName System.Drawing
function Assert-Png([string]$Path, [string]$Name) {
    if (-not (Test-Path -LiteralPath $Path)) {
        Fail "$Name screenshot missing: $Path"
    }
    $image = [System.Drawing.Image]::FromFile($Path)
    try {
        if ($image.Width -lt 800 -or $image.Height -lt 500) {
            Fail "$Name screenshot is $($image.Width)x$($image.Height)"
        }
    } finally {
        $image.Dispose()
    }
}

function Assert-CommonShell($Map, [string]$Name) {
    Assert-Eq $Map 'ok' 'true' $Name
    Assert-Eq $Map 'plotFrameCount' '0' $Name
    Assert-Eq $Map 'endWaitEnabled' 'false' $Name
    Assert-Eq $Map 'saveAllEnabled' 'false' $Name
    if ($Map['simulated'] -eq 'true') { Assert-Has $Map 'actionNote' '禁用' $Name }
    else { Assert-Has $Map 'actionNote' '采集运行库未就绪' $Name }
    Assert-Has $Map 'modes' '全部开始，各卡独立触发' $Name
    Assert-Has $Map 'modes' '单卡采集' $Name
    Assert-Has $Map 'modes' '主卡外触发同步' $Name
    Assert-Has $Map 'channelOptions' 'CH0|CH1|CH2|CH3|CH4|CH5|CH6|CH7' $Name
    Assert-Eq $Map 'checkedChannels' 'CH0' $Name
    Assert-Eq $Map 'sampleRate' '100000000' $Name
    Assert-Eq $Map 'totalPoints' '10000' $Name
    Assert-Eq $Map 'preTriggerPoints' '1000' $Name
    Assert-Has $Map 'limitLabel' '量程用 V' $Name
    Assert-Has $Map 'limitLabel' '触发阈值用 mV' $Name
    Assert-Has $Map 'exercise' 'warn=预触发点数 P 不能大于每通道总点数 N。' $Name
    Assert-Has $Map 'controlBoard' '控制板' $Name
}

function Get-Cards([string]$Field) {
    $cards = @()
    if ([string]::IsNullOrWhiteSpace($Field)) {
        return $cards
    }
    foreach ($part in ($Field -split ';')) {
        if ([string]::IsNullOrWhiteSpace($part)) { continue }
        $fields = $part.Split('|')
        if ($fields.Length -lt 9) {
            Fail "card record is incomplete: $part"
        }
        $cards += [pscustomobject]@{
            Index = $fields[0]
            Model = $fields[1]
            DeviceId = $fields[2]
            Slot = $fields[3]
            Badge = $fields[4]
            Status = $fields[5]
            Ranges = $fields[6]
            Sources = $fields[7]
            Unit = $fields[8]
        }
    }
    return $cards
}

function Invoke-ShellCase([string]$Name, [string[]]$LaunchArgs, [bool]$Simulated, [int]$CardCount) {
    $report = Join-Path $OutDir ($Name + '.txt')
    $shot = Join-Path $OutDir ($Name + '.png')
    if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report -Force }
    if (Test-Path -LiteralPath $shot) { Remove-Item -LiteralPath $shot -Force }
    $arguments = @()
    $arguments += $LaunchArgs
    $arguments += @('--shell-report', $report, '--screenshot', $shot, '--close-after-report')
    $code = Invoke-Art $arguments 60
    if ($code -ne 0) {
        Fail "$Name exit code $code"
    }
    $map = Read-Report $report
    Assert-CommonShell $map $Name
    Assert-Eq $map 'simulated' ($(if ($Simulated) { 'true' } else { 'false' })) $Name
    Assert-Eq $map 'cardCount' ([string]$CardCount) $Name
    Assert-Eq $map 'dragHandleCount' ([string]$CardCount) $Name
    Assert-Png $shot $Name
    return $map
}

if ($Stage -eq 'rounds') {
    & (Join-Path $PSScriptRoot 'settings-lock-stage.ps1') -Exe $Exe
    . (Join-Path $PSScriptRoot 'rounds-stage.ps1')
    Write-Output 'ROUNDS OK'
    exit 0
}

$real = Invoke-ShellCase 'real' @() $false 0
Assert-Eq $real 'bannerTitle' '设备接口待接入' 'real'
Assert-Has $real 'bannerBody' '未检测到采集卡' 'real'
Assert-Has $real 'bannerBody' '未检测到采集驱动' 'real'
Assert-Eq $real 'driverDetected' 'false' 'real'
Assert-Eq $real 'deviceDetected' 'false' 'real'
Assert-Eq $real 'title' '四／五卡数据采集' 'real'
Assert-NotHas $real 'title' '模拟' 'real'
Assert-NotHas $real 'bannerTitle' '模拟' 'real'
Assert-Has $real 'emptyHint' '现场验收' 'real'
Assert-Has $real 'emptyHint' '运行库' 'real'
Assert-Eq $real 'cards' '' 'real'
Assert-Eq $real 'startEnabled' 'false' 'real'
Assert-Eq $real 'targetEnabled' 'false' 'real'
Assert-Has $real 'exercise' '全部开始，各卡独立触发=>目标卡(disabled)' 'real'
Assert-Has $real 'exercise' '单卡采集=>目标卡(disabled)' 'real'
Assert-Has $real 'exercise' '主卡外触发同步=>主卡(disabled)' 'real'
Assert-Has $real 'controlBoard' '未识别' 'real'

function Assert-Sim($Map, [string]$Name, [int]$Count, [int]$StandardCount, [int]$WideCount) {
    Assert-Eq $Map 'startEnabled' 'true' $Name
    Assert-Eq $Map 'bannerTitle' ("模拟 · {0} 张卡" -f $Count) $Name
    Assert-Has $Map 'title' '模拟' $Name
    Assert-Has $Map 'bannerBody' '不是硬件发现结果' $Name
    Assert-Has $Map 'bannerBody' '模拟' $Name
    Assert-NotHas $Map 'bannerTitle' '设备接口待接入' $Name
    Assert-Has $Map 'controlBoard' '模拟数据未包含控制板' $Name
    Assert-Has $Map 'exercise' '全部开始，各卡独立触发=>目标卡(disabled)' $Name
    Assert-Has $Map 'exercise' '单卡采集=>目标卡(enabled)' $Name
    Assert-Has $Map 'exercise' '主卡外触发同步=>主卡(enabled)' $Name
    Assert-Has $Map 'exercise' '模拟 · 主卡' $Name
    Assert-Has $Map 'exercise' '从卡，接收主卡转发触发' $Name
    $cards = Get-Cards ([string]$Map['cards'])
    if ($cards.Count -ne $Count) {
        Fail "$Name parsed card count $($cards.Count)"
    }
    $seen = @{}
    $standard = 0
    $wide = 0
    foreach ($card in $cards) {
        if ($card.Badge -ne '模拟') { Fail "$Name badge $($card.Badge)" }
        if ($card.Status.IndexOf('模拟', [StringComparison]::Ordinal) -lt 0) { Fail "$Name status $($card.Status)" }
        if ($card.Slot.IndexOf('模拟', [StringComparison]::Ordinal) -lt 0) { Fail "$Name slot $($card.Slot)" }
        if ($card.Unit -ne 'mV') { Fail "$Name threshold unit $($card.Unit)" }
        if ($card.Sources -ne '模拟边沿/数字 PFI/软件触发') { Fail "$Name sources $($card.Sources)" }
        if ($seen.ContainsKey($card.DeviceId)) { Fail "$Name duplicate id $($card.DeviceId)" }
        $seen[$card.DeviceId] = $true
        if ($card.Model -eq 'PXIe8586') {
            $standard++
            if ($card.Ranges -ne '±1 V/±5 V') { Fail "$Name standard ranges $($card.Ranges)" }
        } elseif ($card.Model -eq 'PXIe8586-D0') {
            $wide++
            if ($card.Ranges -ne '±1 V/±10 V') { Fail "$Name D0 ranges $($card.Ranges)" }
        } else {
            Fail "$Name unknown model $($card.Model)"
        }
    }
    if ($standard -ne $StandardCount -or $wide -ne $WideCount) {
        Fail "$Name model counts standard=$standard wide=$wide"
    }
}

$sim4 = Invoke-ShellCase 'sim4' @('--simulate', '--cards', '4') $true 4
Assert-Sim $sim4 'sim4' 4 2 2
$sim5 = Invoke-ShellCase 'sim5' @('--simulate', '--cards', '5') $true 5
Assert-Sim $sim5 'sim5' 5 3 2

$badReport = Join-Path $OutDir 'bad-simulate.txt'
if (Test-Path -LiteralPath $badReport) { Remove-Item -LiteralPath $badReport -Force }
$badCode = Invoke-Art @('--simulate', '--shell-report', $badReport, '--close-after-report') 20
if ($badCode -eq 0) { Fail 'simulate without --cards exited 0' }
$bad = Read-Report $badReport
Assert-Eq $bad 'ok' 'false' 'bad-simulate'
Assert-Has $bad 'error' '--cards' 'bad-simulate'

$badCountReport = Join-Path $OutDir 'bad-count.txt'
if (Test-Path -LiteralPath $badCountReport) { Remove-Item -LiteralPath $badCountReport -Force }
$badCount = Invoke-Art @('--simulate', '--cards', '3', '--shell-report', $badCountReport) 20
if ($badCount -eq 0) { Fail 'cards 3 exited 0' }
$badCountMap = Read-Report $badCountReport
Assert-Eq $badCountMap 'ok' 'false' 'bad-count'

Write-Output 'SHELL OK'
Write-Output "exe=$Exe"
Write-Output 'real=设备接口待接入 cards=0 buttons=disabled frames=0'
Write-Output 'sim4=模拟 cards=4 models=PXIe8586,PXIe8586-D0 buttons=disabled frames=0'
Write-Output 'sim5=模拟 cards=5 models=PXIe8586,PXIe8586-D0 buttons=disabled frames=0'
exit 0
