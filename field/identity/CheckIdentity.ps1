param(
    [string]$Resources = 'Dev1,Dev2,Dev3,Dev4,Dev5',
    [string]$ReportDirectory = (Join-Path $env:LOCALAPPDATA 'ArtCapture\IdentityChecks'),
    [switch]$InventoryOnly
)
$ErrorActionPreference = 'Stop'
$names = @($Resources.Split(',') | ForEach-Object { $_.Trim() })
if ($names -contains '' -or $names.Count -gt 5 -or @($names | Sort-Object -Unique).Count -ne $names.Count) {
    throw '请输入 1 至 5 个互不相同的 DMC 资源名，用英文逗号分隔。'
}
if (-not [Environment]::Is64BitProcess) { throw '此工具需要 x64 Windows PowerShell。' }
$arch = 'x64'
$system = [Environment]::GetFolderPath('System')
$dll = Join-Path $system 'ART_SCOPE.dll'
$dir = [IO.Directory]::CreateDirectory($ReportDirectory).FullName
$file = Join-Path $dir ('identity-{0}-{1}-{2}.json' -f (Get-Date -Format 'yyyyMMdd-HHmmss'),$arch,[guid]::NewGuid().ToString('N').Substring(0,8))
$data = [ordered]@{
    ToolVersion = '1.3'; Started = (Get-Date -Format o); Finished = $null
    Architecture = $arch; WindowsVersion = [Environment]::OSVersion.Version.ToString()
    RuntimePath = $dll; RuntimeFileVersion = $null; Exports = $null
    RequestedResources = $names; ArtDmcProcessSeenAtStart = $null; DmcTreeModels = $null
    WindowsDriverCandidates = @(); Cards = @(); Warnings = @()
    PciSlotEvidence = @(); VendorSubkeys = @(); VendorRegistryValues = @(); ArtDmcConfigMatches = @()
    State = '启动中'; ActiveResource = $null; Error = $null
}
function Save-Report {
    $tmp = "$file.tmp"
    [IO.File]::WriteAllText($tmp, ($data | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($true))
    if ([IO.File]::Exists($file)) { [IO.File]::Replace($tmp, $file, [NullString]::Value) }
    else { [IO.File]::Move($tmp, $file) }
}
function Read-RegistryValues([Microsoft.Win32.RegistryKey]$Key) {
    $values = [ordered]@{}
    if ($null -eq $Key) { return $values }
    try {
        foreach ($name in $Key.GetValueNames()) {
            try {
                $value = $Key.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                if ($value -is [byte[]]) {
                    if ($value.Length -gt 64) { continue }
                    $value = [BitConverter]::ToString($value)
                } elseif ($value -is [string[]]) {
                    $value = @($value | Select-Object -First 32 | ForEach-Object { $_.Substring(0,[Math]::Min(256,$_.Length)) })
                } elseif ($value -is [string]) {
                    $value = $value.Substring(0,[Math]::Min(256,$value.Length))
                }
                $label = if ($name.Length -eq 0) { '(默认)' } else { $name }
                $values[$label] = $value
            } catch { }
        }
    } catch { }
    return $values
}

function Get-VendorRegistryValues {
    $paths = @('HKLM:\SOFTWARE\ART Technology','HKLM:\SOFTWARE\WOW6432Node\ART Technology')
    $paths += @(Get-ChildItem -Path 'HKLM:\SYSTEM\CurrentControlSet\Services\Art*' -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty PSPath)
    $count = 0
    foreach ($path in $paths) {
        try {
            $root = Get-Item -LiteralPath $path -ErrorAction SilentlyContinue
            if (!$root) { continue }
            $keys = @($root) + @(Get-ChildItem -LiteralPath $path -Recurse -ErrorAction SilentlyContinue | Select-Object -First 199)
            foreach ($key in $keys) {
                $values = Read-RegistryValues $key
                if ($values.Count -eq 0) {
                    [ordered]@{ Key = $key.Name; Name = $null; Value = $null }
                    if (++$count -ge 200) { return }
                } else {
                    foreach ($name in $values.Keys) {
                        [ordered]@{ Key = $key.Name; Name = $name; Value = $values[$name] }
                        if (++$count -ge 200) { return }
                    }
                }
            }
        } catch { }
    }
}

function Get-ConfigMatches([string[]]$Roots) {
    $count = 0
    $seen = @{}
    foreach ($root in ($Roots | Select-Object -Unique)) {
        if (![IO.Directory]::Exists($root)) { continue }
        foreach ($item in (Get-ChildItem -LiteralPath $root -File -Recurse -Depth 4 -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -in '.ini','.xml','.cfg','.json' -and $_.Length -le 512KB } | Select-Object -First 256)) {
            if ($seen.ContainsKey($item.FullName)) { continue }
            $seen[$item.FullName] = $true
            try {
                $number = 0
                foreach ($line in [IO.File]::ReadLines($item.FullName)) {
                    $number++
                    $match = [regex]::Match($line,'Dev|8586|Slot|Bus|Serial','IgnoreCase')
                    if ($match.Success) {
                        $start = [Math]::Max(0,$match.Index-128)
                        [ordered]@{ Path = $item.FullName; Line = $number; Text = $line.Substring($start,[Math]::Min(1024,$line.Length-$start)).Trim() }
                        if (++$count -ge 200) { return }
                    }
                }
            } catch { }
        }
    }
}

Write-Host "报告位置：$file"
Save-Report
$probe = $null
$exitCode = 0
try {
    try {
        $data['PciSlotEvidence'] = @(foreach ($dev in Get-PnpDevice -PresentOnly | Where-Object InstanceId -like 'PCI\VEN_1E42&DEV_8586*') {
            $props = @{}
            foreach ($prop in Get-PnpDeviceProperty -InstanceId $dev.InstanceId -ErrorAction SilentlyContinue) { $props[$prop.KeyName]=$prop.Data }
            $parent=$props['DEVPKEY_Device_Parent']
            $up=if ($parent) { (Get-PnpDeviceProperty -InstanceId $parent -KeyName DEVPKEY_Device_UINumber -ErrorAction SilentlyContinue).Data }
            $key=Get-Item -LiteralPath ("HKLM:\SYSTEM\CurrentControlSet\Enum\"+$dev.InstanceId+"\Device Parameters") -ErrorAction SilentlyContinue
            $addr=$props['DEVPKEY_Device_Address']
            $device = if ($null -ne $addr) { $addr -shr 16 }
            $function = if ($null -ne $addr) { $addr -band 65535 }
            [ordered]@{ InstanceId=$dev.InstanceId; UI_NUMBER=$props['DEVPKEY_Device_UINumber']; Parent=$parent; ParentUI=$up
                BusNumber=$props['DEVPKEY_Device_BusNumber']; Address=$addr; Device=$device
                'Function'=$function; LocationInfo=$props['DEVPKEY_Device_LocationInfo']
                LocationPaths=$props['DEVPKEY_Device_LocationPaths']; UniqueIdBit=[bool]($props['DEVPKEY_Device_Capabilities'] -band 16)
                DeviceParameters=(Read-RegistryValues $key) }
        })

    } catch { $data.Warnings+="读取 PnP 槽位证据：$($_.Exception.Message)" }
    try {
        $data.VendorRegistryValues = @(Get-VendorRegistryValues)
        $data.VendorSubkeys = @($data.VendorRegistryValues | ForEach-Object { $_.Key } | Select-Object -Unique)
    } catch { $data.Warnings += "读取阿尔泰注册表：$($_.Exception.Message)" }
    $roots = @(foreach ($base in @($env:ProgramFiles, [Environment]::GetEnvironmentVariable('ProgramFiles(x86)'), $env:ProgramData, $env:LOCALAPPDATA, $env:APPDATA)) {
        if ($base) {
            Join-Path $base 'ART Technology'
            Join-Path $base 'ArtDMC'
        }
    })
    try { $data.ArtDmcConfigMatches = @(Get-ConfigMatches $roots) }
    catch { $data.Warnings += "读取 ArtDMC 配置：$($_.Exception.Message)" }
    if ($InventoryOnly) {
        $data.State = '只读证据采集结束'
    } else {
        Add-Type -Path (Join-Path $PSScriptRoot 'IdentityProbe.dll')
        $data.ArtDmcProcessSeenAtStart = [bool](Get-Process -Name ArtDMC -ErrorAction SilentlyContinue)
        try { $data.DmcTreeModels = [ArtCapture.IdentityProbe]::ReadDmcModels() }
        catch { $data.Warnings += "读取可见 DMC 设备树：$($_.Exception.GetBaseException().Message)" }
        try {
            $data.WindowsDriverCandidates = @(Get-CimInstance Win32_PnPSignedDriver -Filter "DeviceName LIKE '%8586%' OR DeviceID LIKE '%VEN_1E42%'" -OperationTimeoutSec 10 |
                Select-Object DeviceName,DeviceID,DriverVersion,DriverProviderName)
        } catch { $data.Warnings += "读取 Windows 驱动列表：$($_.Exception.Message)" }
        if (-not [IO.File]::Exists($dll)) { throw "未找到 $arch 官方运行库：$dll" }
        $data.RuntimeFileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($dll).FileVersion
        $probe = [ArtCapture.IdentityProbe]::new($dll)
        $data.Exports = $probe.Exports
        foreach ($name in $names) {
            $data.ActiveResource = $name
            $data.State = '查询中'
            Save-Report
            Write-Host "正在查询 $name ..."
            $row = $probe.Query($name)
            $data.Cards += $row
            Write-Host ("{0}  init={1}  seriesRc={2}  seriesKey={3}  close={4}  EEP={5}  sysRaw={6}  {7}" -f
                $name,$row.InitCode,$row.SeriesCode,$row.SeriesKeyHex,$row.CloseCode,$row.EepCode,$row.SysDriverRaw,($row.Notes -join ' '))
            if ($row.Notes.Count) { $exitCode = 2 }
            $data.ActiveResource = $null
            Save-Report
            if ($null -ne $row.CloseCode -and $row.CloseCode -lt 0) {
                throw "关闭 $name 失败，已保存原始返回码，停止继续打开设备。"
            }
        }
        $data.State = if ($exitCode -eq 0) { '查询结束' } else { '查询结束，部分信息需核对' }
    }
} catch {
    $data.State = '检测中止'
    $data.Error = $_.Exception.GetBaseException().Message
    $exitCode = 1
    Write-Host $data.Error
} finally {
    if ($null -ne $probe) { $probe.Dispose() }
    $data.Finished = Get-Date -Format o
    Save-Report
    Write-Host "$($data.State)。报告：$file"
    $portable = Join-Path $PSScriptRoot ([IO.Path]::GetFileName($file))
    if ($portable -ne $file) {
        try {
            [IO.File]::Copy($file, "$portable.tmp")
            [IO.File]::Move("$portable.tmp", $portable)
            Write-Host "可回传的报告：$portable"
        } catch {
            Write-Warning "工具目录副本保存失败。请从 $file 取回本次报告。$($_.Exception.Message)"
        }
    }
}
exit $exitCode
