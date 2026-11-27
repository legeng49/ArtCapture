param(
    [string]$Resources = 'Dev1,Dev2,Dev3,Dev4,Dev5',
    [string]$ReportDirectory = (Join-Path $env:LOCALAPPDATA 'ArtCapture\IdentityChecks')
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
    ToolVersion = '1.1'; Started = (Get-Date -Format o); Finished = $null
    Architecture = $arch; WindowsVersion = [Environment]::OSVersion.Version.ToString()
    RuntimePath = $dll; RuntimeFileVersion = $null; Exports = $null
    RequestedResources = $names; ArtDmcProcessSeenAtStart = $null; DmcTreeModels = $null
    WindowsDriverCandidates = @(); Cards = @(); Warnings = @()
    State = '启动中'; ActiveResource = $null; Error = $null
}
function Save-Report {
    $tmp = "$file.tmp"
    [IO.File]::WriteAllText($tmp, ($data | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($true))
    if ([IO.File]::Exists($file)) { [IO.File]::Replace($tmp, $file, [NullString]::Value) }
    else { [IO.File]::Move($tmp, $file) }
}
Write-Host "报告位置：$file"
Save-Report
$probe = $null
$exitCode = 0
try {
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
