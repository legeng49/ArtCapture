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
foreach ($expected in 'ArtScope_init code=0','ArtScope_ConfigureHorizontalTiming','ArtScope_StartAcquisition code=0','ArtScope_AcquisitionStatus code=0 enable=1 trigger=0 complete=1','ArtScope_ActualRecordLength','ArtScope_FetchVoltage code=0','ArtScope_Close code=0','fetch summary ch0=[125..128] ch1=[-40..-37] ch2=[-40..-37] ch3=[-40..-37] mV','result card=1 OK') {
    if (!$complete[0].Contains($expected)) { Fail "有限采集诊断缺少 $expected" }
}
$short = @($captureReports | Where-Object { $_ -match 'resource=SHORT\b' })
$detail = 'reject fetch mismatch expectedSamples=4 actualSamples=3 expectedChannels=4 actualChannels=4'
if ($short.Count -ne 1 -or !$short[0].Contains($detail)) { Fail '短读诊断缺少实得与预期样本/通道数' }
Write-Output ($complete[0] -split "\r?\n" | Where-Object { $_ -match 'fetch summary' })
Write-Output $detail
$waiting = @($captureReports | Where-Object { $_ -match 'resource=NOTRIG\b' })
if ($waiting.Count -ne 1 -or !$waiting[0].Contains('result card=1 未触发') -or
    [regex]::Matches($waiting[0],'ArtScope_AcquisitionStatus').Count -ne 1 -or $waiting[0].Contains('ArtScope_FetchVoltage')) {
    Fail '无触发时的诊断或重复状态去重不正确'
}
foreach ($scenario in 'READBACK_STALL','READBACK_RETRY_OK','READBACK_CANCEL','NAN_VOLTAGE','INF_VOLTAGE') {
    if (!$text.Contains("$scenario OK")) { Fail "缺少 $scenario SDK 自测通过记录" }
}
foreach ($scenario in 'READBACK_STALL','READBACK_RETRY_OK','NAN_VOLTAGE','INF_VOLTAGE') {
    $reportLines = @($captureReports | Where-Object { $_ -match "\bresource=$scenario\b" })
    if ($reportLines.Count -ne 1) { Fail "$scenario 应有一份独立的采集诊断" }
    $body = $reportLines[0]
    $started = [regex]::Match($body, 'handle=(\d+) ArtScope_StartAcquisition code=0')
    if (!$started.Success) { Fail "$scenario 缺少启动记录" }
    $handle = $started.Groups[1].Value
    $release = -1
    foreach ($api in 'StopAcquisition','ReleaseAcquisition','Close') {
        $index = $body.IndexOf("handle=$handle ArtScope_$api code=0")
        if ($index -le $release) { Fail "$scenario 缺少有序的 $api 释放记录" }
        $release = $index
    }
    switch ($scenario) {
        'READBACK_STALL' {
            $m = [regex]::Match($body, 'readback timeout card=1 hits=(\d+) elapsedMs=(\d+) limitMs=161')
            $healthy = [regex]::Match($body, 'handle=(\d+) ArtScope_init code=0 resource=PXI1Slot2')
            $healthyFetch = $body.IndexOf("handle=$($healthy.Groups[1].Value) ArtScope_FetchVoltage code=0")
            if (!$m.Success -or !$healthy.Success -or $healthyFetch -lt 0 -or $healthyFetch -ge $m.Index -or [int]$m.Groups[1].Value -lt 2 -or [int]$m.Groups[2].Value -lt 161 -or
                !$body.Contains('readback final status card=1 triggered=True') -or
                !$body.Contains('result card=1 已触发但读回超时（SDK -200299') -or !$body.Contains('result card=2 OK')) {
                Fail 'READBACK_STALL 未记录超时、最终状态或其余卡成功'
            }
        }
        'READBACK_RETRY_OK' {
            if (!$body.Contains('ArtScope_FetchVoltage code=-200299') -or !$body.Contains('result card=1 OK') -or
                $body.Contains('readback timeout')) { Fail 'READBACK_RETRY_OK 数据未正常恢复' }
        }
        default {
            if (!$body.Contains('ArtScope_FetchVoltage code=0') -or
                !$body.Contains('reject fetch non-finite voltage ch1 sample=2 bufferSample=2') -or
                !$body.Contains('result card=1 ArtScope_FetchVoltage (SDK -1)')) { Fail "$scenario 缺少拒收证据" }
        }
    }
    Write-Output "$scenario 首卡 Stop/Release/Close 顺序与诊断通过"
}
Write-Output '真实采集路径的成功、等待超时与后台读线程诊断均通过'

foreach ($check in 'ArtScope_ConfigureTriggerSoftWare','ArtScope_ConfigureTriggerSoftWareEx','ArtScope_SendSoftwareTrigger',
    '软件触发 Recording 单卡、独立全软、混编、主从 OK','SOFT_MANUAL 等待并读回（DMA 对齐） OK',
    'SOFT_MANUAL 取消与释放后安全派发 OK','软件触发 ExecutionContext 流抑制 OK',
    'SOFT_ERROR_RETRY 主从重试成功 OK','FAIL_SOFT_SEND_TIMEOUT 截止保留错误 OK',
    'FAIL_SOFT_SEND_CANCEL 取消保留错误 OK','SOFT_RETRY 可再次发送 OK') {
    if (!$text.Contains($check)) { Fail "软件触发自测缺少 $check" }
}
foreach ($scenario in 'SOFT_MANUAL_DMA_MIDDLE','SOFT_MANUAL_CANCEL','SOFT_RETRY','SOFT_ERROR_RETRY','FAIL_SOFT_SEND_TIMEOUT','FAIL_SOFT_SEND_CANCEL') {
    $pattern = "\bresource=$scenario\b"
    $bodies = @($captureReports | Where-Object { $_ -match $pattern })
    if ($bodies.Count -ne 1) { Fail "$scenario 缺少唯一采集日志" }
    $body = $bodies[0]
    if ($scenario -eq 'SOFT_ERROR_RETRY') {
        $master = [regex]::Match($body, 'handle=(\d+) ArtScope_init code=0 resource=SOFT_ERROR_RETRY\b').Groups[1].Value
        $sends = @($body -split "\r?\n" | Where-Object { $_ -match 'ArtScope_SendSoftwareTrigger code=' })
        if (!$master -or $sends.Count -ne 2 -or @($sends -notmatch "handle=$master ArtScope_").Count -ne 0 -or
            !$body.Contains('result card=2 OK') -or !$body.Contains('result card=3 OK')) {
            Fail '主从重试未全部读回或向从卡发出软件触发'
        }
        $body = ($body -split "\r?\n" | Where-Object { $_ -notmatch 'handle=' -or $_ -match "handle=$master " }) -join "`n"
    }
    $order = @('ArtScope_ConfigureTriggerSoftWareEx code=0 count=1 auto=0',
        'ArtScope_StartAcquisition code=0','enable=1 trigger=0 complete=0')
    switch ($scenario) {
        'SOFT_MANUAL_CANCEL' {
            if ($body.Contains('ArtScope_SendSoftwareTrigger') -or $body.Contains('ArtScope_FetchVoltage')) {
                Fail '先取消及释放后尝试派发时仍调用 SDK 触发或读回'
            }
        }
        {$_ -like 'FAIL_SOFT_SEND_*'} {
            $order += 'ArtScope_SendSoftwareTrigger code=-200215','ArtScope_SendSoftwareTrigger code=-200215'
            $reason = if ($scenario -eq 'FAIL_SOFT_SEND_CANCEL') { '已取消' } else { '未触发' }
            if ($body.Contains('ArtScope_FetchVoltage') -or !$body.Contains("result card=1 $reason（最近一次软件触发失败：ArtScope_SendSoftwareTrigger (SDK -200215)）")) {
                Fail '持续发送失败的终止结果缺少最近错误，或错误读回'
            }
        }
        default {
            $send = 'ArtScope_SendSoftwareTrigger code=0'
            if ($scenario -eq 'SOFT_ERROR_RETRY') { $order += 'ArtScope_SendSoftwareTrigger code=-200215' }
            $order += $send
            if ($scenario -eq 'SOFT_RETRY') { $order += $send }
            $order += 'enable=1 trigger=1 complete=1','ArtScope_FetchVoltage code=0'
            if (!$body.Contains('result card=1 OK')) { Fail "$scenario 未完成读回" }
        }
    }
    $order += 'ArtScope_StopAcquisition code=0','ArtScope_ReleaseAcquisition code=0','ArtScope_Close code=0'
    if ($scenario -eq 'SOFT_MANUAL_CANCEL') { $order += 'stale dispatch sent=0 code=0' }
    $next = 0
    foreach ($entry in $order) {
        $idx = $body.IndexOf($entry,$next,[StringComparison]::Ordinal)
        if ($idx -lt 0) { Fail "$scenario 诊断项缺失或乱序 $entry" }
        $next = $idx + $entry.Length
    }
    if ($scenario -eq 'SOFT_MANUAL_DMA_MIDDLE' -and !$body.Contains('N=8 referencePercent=25')) {
        Fail '预触发 DMA 对齐没有按 8 点、25% 重配'
    }
    if ($env:ARTCAPTURE_ROUND023_EVIDENCE) {
        $file = Get-ChildItem -LiteralPath $captureFolder -Filter 'capture-*.txt' |
            Where-Object { $_.Name -notin $previousLogs -and [IO.File]::ReadAllText($_.FullName) -match $pattern } |
            Select-Object -First 1
        Copy-Item -LiteralPath $file.FullName -Destination $env:ARTCAPTURE_ROUND023_EVIDENCE
    }
    Write-Output "$scenario 软件触发等待、发送与句柄释放诊断通过"
}
if ($env:ARTCAPTURE_ROUND023_EVIDENCE) {
    Copy-Item -LiteralPath $log -Destination (Join-Path $env:ARTCAPTURE_ROUND023_EVIDENCE 'sdk-selftest.log') -Force
}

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
