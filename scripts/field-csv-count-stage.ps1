# Check the field analyzer against both generations of exported files.
param([string]$FieldDirectory = (Join-Path $PSScriptRoot '..\field'))
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $FieldDirectory 'FieldCsv.cs')
$temp = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) ('ArtFieldCsv-' + [guid]::NewGuid()))
$utf8 = New-Object Text.UTF8Encoding($true)
function Write-Sample($card, $metadata) {
    $file = Join-Path $temp.FullName "第${card}张卡_第1轮.csv"
    [IO.File]::WriteAllLines($file, [string[]]@("第${card}张卡,第1轮$metadata",'采样点序号,CH0(mV)','0,-1','1,1'), $utf8)
    return $file
}
function Read-Sample($metadata) {
    $file = Write-Sample 1 $metadata
    return [FieldCsv]::Read($file,1,1,2,[int[]]@(0),0,'Rise',0.0)
}
function Check-Sync($first, $second, $expectedError) {
    $null = Write-Sample 1 $first
    $null = Write-Sample 2 $second
    $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $result = (& $ps -NoProfile -ExecutionPolicy Bypass -File (Join-Path $FieldDirectory 'FieldCheck.ps1') -Mode Analyze -CsvDir $temp.FullName -Cards '1,2' -Channels '0' -N 2 -P 1 -Rate 1000 -Master 1 -MeasureChannel 0 -Edge Rise -ThresholdMv 0 -MaxSkewPoints 0) -join "`n"
    if ($expectedError) {
        if ($LASTEXITCODE -eq 0 -or $result -notmatch $expectedError) { throw "现场同步混组检查失败：$result" }
    } else {
        if ($LASTEXITCODE -ne 0 -or $result -notmatch '卡间偏差通过') { throw "现场同步复验失败：$result" }
        if ($result -notmatch '(?m)^报告 (.+\.json)\s*$') { throw '现场工具未输出报告路径' }
        $report = Get-Content -Raw -Encoding UTF8 -LiteralPath $Matches[1].Trim() | ConvertFrom-Json
        foreach ($record in $report.Groups[0].Records) {
            if ($record.PSObject.Properties['CaptureAttempt']) { throw 'CSV 检查报告写出了采集序号' }
        }
    }
}
try {
    $new = Read-Sample ',总采集轮次,3'
    if ($new.Round -ne 1 -or $null -ne $new.CaptureAttempt -or $new.TotalAcquisitions -ne 3 -or
        $new.Rows -ne 2 -or $new.EdgeIndex -ne 1) { throw '新版 CSV 的轮次、总次数或样点读取有误' }
    $legacy = Read-Sample ',采集序号,2,总采集轮次,3'
    if ($legacy.CaptureAttempt -ne 2 -or $legacy.TotalAcquisitions -ne 3) { throw '0.2.9 CSV 兼容失败' }
    $old = Read-Sample ''
    if ($null -ne $old.CaptureAttempt -or $null -ne $old.TotalAcquisitions -or $old.EdgeIndex -ne 1) { throw '旧版 CSV 不能推断次数' }
    foreach ($bad in @(',总采集轮次,0',',总采集轮次,',',总采集轮次,x',',总采集轮次,2,多余',
        ',采集序号,0,总采集轮次,3',',采集序号,3,总采集轮次,2',',采集序号,2',
        ',总采集轮次,3,采集序号,2',',采集序号,2,总采集轮次,NaN',',采集序号,2,总采集轮次,3,5')) {
        $rejected = $false
        try { $null = Read-Sample $bad } catch { $rejected = $true }
        if (!$rejected) { throw "接受了无效采集次数：$bad" }
    }
    $secondAttempt = ',采集序号,2,总采集轮次,2'
    Check-Sync ',总采集轮次,2' ',总采集轮次,4' ''
    Check-Sync $secondAttempt ',总采集轮次,4' ''
    Check-Sync $secondAttempt ',采集序号,2,总采集轮次,4' ''
    Check-Sync $secondAttempt ',采集序号,3,总采集轮次,3' '采集序号不一致'
    Check-Sync '' '' ''
    Check-Sync '' $secondAttempt '缺少采集序号'
    Write-Host 'PASS FieldCsv current/legacy headers, total counts and round matching'
} finally {
    $temp.GetFiles() | ForEach-Object { $_.Delete() }
    $temp.Delete()
}
