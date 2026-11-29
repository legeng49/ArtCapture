$ErrorActionPreference = 'Stop'
$log = Join-Path $Root 'build\verify-sdk\selftest.log'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $log) | Out-Null
if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log -Force }
$selfTest = (Resolve-Path (Join-Path (Split-Path -Parent $Exe) '../SelfTest/ArtCapture.exe')).Path
$release=[Reflection.Assembly]::LoadFrom($Exe)
foreach($type in 'ProductPath','RecordingArtScope','SdkSelfTest'){
    if($release.GetType("ArtCapture.$type")){Fail "Release contains $type"}
}
$argumentReport=Join-Path (Split-Path -Parent $log) 'rejected.txt'
$check=Start-Process -FilePath $Exe -ArgumentList @('--shell-report',('"' + $argumentReport + '"'),'--sdk-selftest') -Wait -PassThru
if($check.ExitCode -ne 2 -or [IO.File]::ReadAllText($argumentReport) -notmatch 'sdk-selftest'){Fail 'Release accepted self-test argument'}
'Release: all three self-test types absent; --sdk-selftest rejected (2)'
$captureFolder = Join-Path (Split-Path -Parent $selfTest) 'AcquisitionLogs'
$previousLogs = @(Get-ChildItem -LiteralPath $captureFolder -Filter 'capture-*.txt' -ErrorAction SilentlyContinue | ForEach-Object Name)
$proc = Start-Process -FilePath $selfTest -ArgumentList @('--sdk-selftest', $log) -Wait -PassThru
$code = $proc.ExitCode
Write-Output "sdk-selftest exit=$code"
if ($code -ne 0) { Fail "sdk selftest exit $code" }
if (-not (Test-Path -LiteralPath $log)) { Fail 'sdk selftest log missing' }
$text = [System.IO.File]::ReadAllText($log, [System.Text.Encoding]::UTF8)
foreach ($part in @('位数 OK','ArtScope_init','读取0次未完成 OK','读取失败未完成 OK','启动失败未完成 OK','读回 mV OK','数字触发 OK','通道组合 OK','D0 双极性量程 OK','单卡 OK','四卡结束等待 OK','首卡仍等待 OK','从卡失败未启主卡 OK','原生单卡 OK','版本查询 OK','取消后重启 OK','矛盾缓冲 OK','短读未发布 OK','查询出错未发布 OK','触发截止 OK','多通道对照 OK','采集溢出未发布 OK','型号核对 OK','驱动唯一 OK','SDK SELFTEST OK','未识别')) {
    if ($text.IndexOf($part, [StringComparison]::Ordinal) -lt 0) { Fail "sdk log missing [$part]" }
}

$captureReports = @(Get-ChildItem -LiteralPath $captureFolder -Filter 'capture-*.txt' |
    Where-Object { $_.Name -notin $previousLogs } | ForEach-Object { [IO.File]::ReadAllText($_.FullName) })
$complete = @($captureReports | Where-Object { $_ -match 'resource=COMPLETE_ONLY\b' })
if ($captureReports -match '\battempt=') { Fail '采集诊断日志仍写入采集序号' }
if ($complete.Count -ne 1) { Fail '本次有限采集缺少独立诊断文件' }
foreach ($expected in 'ArtScope_init code=0','ArtScope_ConfigureHorizontalTiming','ArtScope_StartAcquisition code=0','ArtScope_AcquisitionStatus code=0 enable=1 trigger=0 complete=1','ArtScope_ActualRecordLength','ArtScope_FetchVoltage code=0','ArtScope_Close code=0','result card=1 OK') {
    if (!$complete[0].Contains($expected)) { Fail "有限采集诊断缺少 $expected" }
}
$waiting = @($captureReports | Where-Object { $_ -match 'resource=NOTRIG\b' })
if ($waiting.Count -ne 1 -or !$waiting[0].Contains('result card=1 未触发') -or
    [regex]::Matches($waiting[0],'ArtScope_AcquisitionStatus').Count -ne 1 -or $waiting[0].Contains('ArtScope_FetchVoltage')) {
    Fail '无触发时的诊断或重复状态去重不正确'
}
Write-Output '真实采集路径的成功、等待超时与后台读线程诊断均通过'

foreach ($part in @('参与卡子集保留卡号与硬件启动次序 OK', '拒绝未参与的主卡 OK')) {
    if (!$text.Contains($part)) { Fail "sdk log missing [$part]" }
}
$report = Join-Path $Root 'build\verify-sdk\real.txt'
if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report -Force }
$real = Start-Process -FilePath $Exe -ArgumentList @('--shell-report', $report, '--close-after-report') -Wait -PassThru
if ($real.ExitCode -ne 0) { Fail "real entry exit $($real.ExitCode)" }
$shell = [System.IO.File]::ReadAllText($report, [System.Text.Encoding]::UTF8)
if ($shell.IndexOf('plotFrameCount=0', [StringComparison]::Ordinal) -lt 0) { Fail 'real entry drew frames' }
if ($shell.IndexOf('未检测到采集卡', [StringComparison]::Ordinal) -lt 0) { Fail 'real entry missing card diagnosis' }
if ($shell.IndexOf('不生成模拟波形', [StringComparison]::Ordinal) -lt 0) { Fail 'real entry missing waveform note' }
if ($shell.IndexOf('SDK运行库：未识别', [StringComparison]::Ordinal) -lt 0) { Fail 'real entry missing sdk version' }
if ($shell.IndexOf('采集运行库未就绪', [StringComparison]::Ordinal) -lt 0) { Fail 'real entry missing SDK status' }
Write-Output 'sdk real entry diagnosed'
Copy-Item -LiteralPath $log -Destination (Join-Path $Root 'build\verify-sdk\selftest-copy.log') -Force
& (Join-Path $PSScriptRoot 'discovery-recovery-stage.ps1') -Exe $Exe
powershell -NoProfile -MTA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dmc-refresh-stage.ps1') -Exe $Exe
if ($LASTEXITCODE) { Fail 'DMC refresh regression failed' }
Write-Output 'SDK CHECKS PASSED'
