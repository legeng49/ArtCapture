$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $Root 'field\PackageWindow.cs')
function Wait-PackageCondition($predicate, [string]$failure) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if (& $predicate) { return }
        Start-Sleep -Milliseconds 100
    } while ($timer.Elapsed.TotalSeconds -lt 30)
    throw $failure
}
$trial = Join-Path ([IO.Path]::GetTempPath()) ("阿尔泰 离线复验 " + [guid]::NewGuid())
$version = & (Join-Path $PSScriptRoot 'release-version.ps1')
$dist = Join-Path $Root ('dist\' + $version.ToString(3))
$oldDir = $env:ARTCAPTURE_EXPORT_DIR
$oldDll = $env:ARTCAPTURE_SCOPE_DLL
try {
    $arch = 'x64'
    $folder = Join-Path $trial $arch
    Expand-Archive -LiteralPath (Join-Path $dist "ArtCapture-Win10-$arch.zip") -DestinationPath $folder
    $files = @(Get-ChildItem -LiteralPath $folder -Force)
    if ($files.Count -ne 3 -or (Compare-Object @('ArtCapture.exe','ArtCapture.exe.config','试机说明.txt') $files.Name)) { throw "发布清单异常 $arch" }
    $app = Join-Path $folder 'ArtCapture.exe'
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo($app).FileVersion -ne $version.ToString()) { throw "发布版本错误 $arch" }
    $release = Join-Path $Root "build\$arch\Release"
    foreach ($file in 'ArtCapture.exe','ArtCapture.exe.config') {
        $original = (Get-FileHash -LiteralPath (Join-Path $release $file)).Hash
        if ((Get-FileHash -LiteralPath (Join-Path $folder $file)).Hash -ne $original) { throw "发布文件与 Release 不一致 $arch/$file" }
    }
    $bytes = [IO.File]::ReadAllBytes($app)
    $pe = [BitConverter]::ToInt32($bytes,60)
    $machine = [BitConverter]::ToUInt16($bytes,$pe+4)
    if ($machine -ne 0x8664) { throw "EXE 位数错误 $arch" }
    $report = Join-Path $folder '无驱动诊断.txt'
    $env:ARTCAPTURE_SCOPE_DLL = Join-Path $folder '未安装运行库.dll'
    $p = Start-Process $app -WorkingDirectory $folder -ArgumentList "--shell-report `"$report`" --close-after-report" -PassThru
    try {
        if (-not $p.WaitForExit(20000) -or $p.ExitCode -ne 0) { throw "诊断启动失败 $arch" }
    } finally { if (-not $p.HasExited) { $p.Kill() }; $p.Dispose() }
    $diagnosis = [IO.File]::ReadAllText($report)
    if ($diagnosis -notmatch 'plotFrameCount=0' -or $diagnosis -notmatch '未检测到采集卡' -or $diagnosis -notmatch 'SDK运行库：未识别') { throw "诊断内容错误 $arch" }
    foreach ($count in 4,5) {
        $csvDir = Join-Path $folder "第 $count 组"
        New-Item $csvDir -ItemType Directory | Out-Null
        $env:ARTCAPTURE_EXPORT_DIR = $csvDir
        $p = Start-Process $app -WorkingDirectory $folder -ArgumentList "--simulate --cards $count --sim-step-ms 30 --sim-last-ms 100 --initial-n 32 --initial-p 4" -PassThru
        try {
            Wait-PackageCondition { $p.Refresh(); $p.MainWindowHandle -ne 0 -and [PackageWindow]::Click($p.MainWindowHandle,'开始采集') } "启动采集失败 $arch/$count"
            Wait-PackageCondition { [PackageWindow]::Click($p.MainWindowHandle,'保存全部') } "未发布结果 $arch/$count"
            Wait-PackageCondition { @(Get-ChildItem $csvDir -Filter '*.csv').Count -eq $count } "导出数量异常 $arch/$count"
            if ([PackageWindow]::CountCaption($p.MainWindowHandle,"已显示 $count 个波形图框") -ne 1) { throw "图框数量错误 $arch/$count" }
            foreach ($i in 1..$count) {
                if ([PackageWindow]::CountCaption($p.MainWindowHandle,"第${i}张卡  第1轮") -ne 1) { throw "图框标题错误 $arch/$count/$i" }
                $csv = [IO.File]::ReadAllLines((Join-Path $csvDir "第${i}槽_第1轮.csv"))
                if ($csv.Count -ne 34 -or $csv[0] -ne "第${i}槽,第1轮,总采集轮次,1" -or $csv[1] -notmatch 'CH0\(mV\)' -or $csv[-1] -notmatch '^31,') { throw "CSV错误 $arch/$count/$i" }
            }
            Write-Output "$arch $count 卡：启动、采集、逐卡图框与 mV CSV 通过"
        } finally { if (-not $p.HasExited) { $p.Kill(); $p.WaitForExit() }; $p.Dispose() }
    }
} finally {
    $env:ARTCAPTURE_EXPORT_DIR = $oldDir
    $env:ARTCAPTURE_SCOPE_DLL = $oldDll
}
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'field-csv-count-stage.ps1')
if ($LASTEXITCODE -ne 0) { throw '现场工具 CSV 轮次兼容性验收失败' }
$fieldKit = Join-Path $trial 'field-kit'
Expand-Archive -LiteralPath (Join-Path $dist ("ArtCapture-" + $version.ToString(3) + "-FieldKit.zip")) -DestinationPath $fieldKit
& powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'round023-stage.ps1') -Exe $app -FieldDirectory $fieldKit -CsvOnly
if ($LASTEXITCODE -ne 0) { throw '交付包新旧槽号 CSV 兼容性验收失败' }
& powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $fieldKit 'FieldCheck.ps1') -Mode Simulate -Architecture x64
if ($LASTEXITCODE -ne 0) { throw '交付包现场模拟验收失败' }
Write-Output "PACKAGE OK $trial"
