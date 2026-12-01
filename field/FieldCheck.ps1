[CmdletBinding()]
param(
    [ValidateSet('Menu','Detect','ProbeCards','Simulate','Launch','Analyze')][string]$Mode='Menu',
    [ValidateSet('Auto','x64')][string]$Architecture='Auto',
    [string]$CsvDir, [string]$Cards, [string]$Channels, [string]$DmcResources,
    [int]$N=0, [int]$P=-1, [double]$Rate=0, [int]$Master=0, [int]$Round=0,
    [ValidateSet('None','Rise','Fall')][string]$Edge='None',
    [int]$MeasureChannel=-1, [Nullable[double]]$ThresholdMv,
    [int]$MaxSkewPoints=-1
)
$ErrorActionPreference='Stop'
if (-not [Environment]::Is64BitOperatingSystem) { throw '现场工具需要 Windows 10/11 x64。' }
$kit=$PSScriptRoot
$script:verifiedResources=$null
$root=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'ArtCapture\FieldChecks'
$out=Join-Path $root ((Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+[guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $out -Force | Out-Null
Write-Host "本次报告目录 $out"
function Json($data,$name) { $data | ConvertTo-Json -Depth 9 | Set-Content -LiteralPath (Join-Path $out $name) -Encoding UTF8 }
function Exe($arch) {
    $path=Join-Path $kit "app-$arch\ArtCapture.exe"
    $manifest=Get-Content -LiteralPath (Join-Path $kit 'release-hashes.json') -Encoding UTF8 -Raw | ConvertFrom-Json
    $hash=$manifest.$arch
    if ((Get-FileHash -LiteralPath $path).Hash -ne $hash) { throw "$arch EXE 与工具包的发布清单不一致" }
    return $path
}
function FrameworkRelease {
    $v=Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -Name Release -ErrorAction SilentlyContinue
    return [int]$v.Release
}
function ProbeHost($arch) {
    $sys='System32'
    if ($arch -eq 'x64' -and -not [Environment]::Is64BitProcess) { $sys='Sysnative' }
    return (Join-Path $env:windir "$sys\WindowsPowerShell\v1.0\powershell.exe")
}
function Detect {
    $arch='x64'
    $release=FrameworkRelease
    $exePath=Exe $arch
    $hostExe=ProbeHost $arch
    $file=Join-Path $out "runtime-$arch.json"
    & $hostExe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $kit 'ProbeRuntime.ps1') -Exe $exePath -Report $file
    if ($LASTEXITCODE -ne 0) { throw "$arch 预检子进程失败 $LASTEXITCODE" }
    $item=Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
    Write-Host "$arch  DLL=$($item.DLL)  版本=$($item.FileVersion)  $($item.Detail)"
    $checks=@($item)
    $ready=@($checks | Where-Object Ready | ForEach-Object Architecture)
    $recommended=if ($release -ge 528040 -and $ready.Count) { $ready[0] } else { $null }
    Json ([ordered]@{Computer=$env:COMPUTERNAME;OS64=[Environment]::Is64BitOperatingSystem;OS=[Environment]::OSVersion.VersionString;FrameworkRelease=$release;Runtime=$checks;Recommended=$recommended;Time=(Get-Date -Format o)}) 'environment.json'
    Write-Host ".NET Framework Release=$release"
    if ($recommended) { Write-Host "可用的真实采集包 $recommended" } else { Write-Host '当前没有满足 .NET 4.8 和系统版 ART-SCOPE 运行库条件的组合。' }
    return $ready
}
function LaunchApp($arch,$arguments,$csv) {
    $exePath=Exe $arch
    $info=New-Object Diagnostics.ProcessStartInfo
    $info.FileName=$exePath; $info.WorkingDirectory=Split-Path -Parent $exePath
    $info.UseShellExecute=$false; $info.Arguments=$arguments
    foreach ($key in 'ARTCAPTURE_SCOPE_DLL','ARTCAPTURE_EXPORT_DIR','ARTCAPTURE_SHOT_DIR') { $info.EnvironmentVariables.Remove($key) }
    $info.EnvironmentVariables.Remove('ARTCAPTURE_VERIFIED_RESOURCES')
    if ($script:verifiedResources -and [string]::IsNullOrEmpty($arguments)) {
        $info.EnvironmentVariables['ARTCAPTURE_VERIFIED_RESOURCES']=$script:verifiedResources
    }
    if ($csv) { $info.EnvironmentVariables['ARTCAPTURE_EXPORT_DIR']=$csv }
    return [Diagnostics.Process]::Start($info)
}
function Until($condition,$p,$errorText) {
    $sw=[Diagnostics.Stopwatch]::StartNew()
    do {
        $p.Refresh()
        if ($p.HasExited) { throw "模拟进程提前退出 $($p.ExitCode)" }
        if (& $condition) { return }
        Start-Sleep -Milliseconds 100
    } while ($sw.Elapsed.TotalSeconds -lt 45)
    throw $errorText
}
function Simulate($arch) {
    if ((FrameworkRelease) -lt 528040) { throw '模拟验收需要 .NET Framework 4.8' }
    if (-not ('PackageWindow' -as [type])) { Add-Type -Path (Join-Path $kit 'PackageWindow.cs') }
    if (-not ('FieldCsv' -as [type])) { Add-Type -Path (Join-Path $kit 'FieldCsv.cs') }
    foreach ($count in 4,5) {
        $csv=Join-Path $out ("模拟-$arch-$count-"+[guid]::NewGuid().ToString('N').Substring(0,8))
        New-Item -ItemType Directory $csv | Out-Null
        $p=LaunchApp $arch "--simulate --cards $count --sim-step-ms 30 --sim-last-ms 100 --initial-n 32 --initial-p 4" $csv
        try {
            Until { $p.MainWindowHandle -ne 0 -and [PackageWindow]::Click($p.MainWindowHandle,'开始采集') } $p '未能开始模拟采集'
            Until { [PackageWindow]::Click($p.MainWindowHandle,'保存全部') } $p '未能保存模拟结果'
            Until { @(Get-ChildItem -LiteralPath $csv -Filter '*.csv').Count -eq $count } $p '模拟 CSV 数量不足'
            foreach ($id in 1..$count) {
                if ([PackageWindow]::CountCaption($p.MainWindowHandle,"第${id}张卡  第1轮") -ne 1) { throw "缺少第 $id 张卡的模拟图框" }
                $null=[FieldCsv]::Read((Join-Path $csv "第${id}槽_第1轮.csv"),$id,1,32,[int[]]@(0),-1,'None',0)
            }
            Write-Host "$arch 模拟 $count 卡通过，$count 框、$count 个 CSV，每通道 32 点。"
            Json @{Scope='模拟';Architecture=$arch;Cards=$count;Rows=32;Result='通过';Directory=$csv} ("模拟-$arch-$count.json")
        } finally {
            if (-not $p.HasExited) { $null=$p.CloseMainWindow(); if (-not $p.WaitForExit(4000)) { $p.Kill() } }
            $p.Dispose()
        }
    }
}
function IdList($text,$min,$max) {
    if ($text -notmatch '^\s*\d+(\s*,\s*\d+)*\s*$') { throw '请用英文逗号分隔整数编号' }
    $list=[int[]]($text.Split(',') | ForEach-Object { [int]$_.Trim() })
    if (@($list|Where-Object {$_ -lt $min -or $_ -gt $max}).Count -or @($list|Select-Object -Unique).Count -ne $list.Count) { throw "编号越界或重复，有效范围 $min 到 $max" }
    return ($list|Sort-Object)
}
function Analyze {
    $Edge=@{none='None';rise='Rise';fall='Fall'}[$Edge]
    $ids=[int[]]@(IdList $Cards 1 5); $chs=[int[]]@(IdList $Channels 0 7)
    if ($N -lt 1 -or $N -gt 1000000 -or $Round -lt 0) { throw '请核对每通道点数 N 及期望轮号' }
    if ($Edge -ne 'None' -and ($ids.Count -lt 2 -or $ids -notcontains $Master -or $chs -notcontains $MeasureChannel -or
        $P -le 0 -or $P -ge $N -or $Rate -le 0 -or [double]::IsNaN($Rate) -or [double]::IsInfinity($Rate) -or
        $null -eq $ThresholdMv -or [double]::IsNaN($ThresholdMv) -or [double]::IsInfinity($ThresholdMv) -or $MaxSkewPoints -lt -1)) { throw '同步检查需至少两卡、参与的主卡、已采的测量通道、阈值、正采样率，以及 0<P<N 的可观察边沿' }
    if (-not ('FieldCsv' -as [type])) { Add-Type -Path (Join-Path $kit 'FieldCsv.cs') }
    $parent=Get-Item -LiteralPath $CsvDir
    if (-not $parent.PSIsContainer) { throw '请选择 CSV 目录' }
    $groups=@($parent)
    $children=@(Get-ChildItem -LiteralPath $parent.FullName -Directory)
    if (-not @(Get-ChildItem -LiteralPath $parent.FullName -File -Filter '*.csv').Count) { $groups=$children }
    elseif (@($children|Where-Object { @(Get-ChildItem -LiteralPath $_.FullName -File -Filter '*.csv').Count }).Count) { throw '同一目录既有本轮 CSV 又有含 CSV 的试验子目录，请选择单轮目录或整理分组' }
    if ($groups.Count -eq 0) { throw '目录中没有一轮 CSV 或重复试验子目录' }
    $results=@(foreach ($group in $groups) {
        $r=[ordered]@{Directory=$group.FullName;Round=$null;Records=@();Status='';SkewPoints=$null;NominalUs=$null;OffsetsFromP=@();Error=$null}
        try {
            $files=@(Get-ChildItem -LiteralPath $group.FullName -File -Filter '*.csv')
            if ($files.Count -ne $ids.Count) { throw "期望 $($ids.Count) 个整卡 CSV，实际 $($files.Count) 个" }
            $seen=@(); $legacyAttempts=@()
            foreach ($file in $files) {
                if ($file.Name -notmatch '^第([1-5])(?:槽|张卡)_第([1-9][0-9]*)轮\.csv$') { throw "请选择保存全部生成的标准文件：$($file.Name)" }
                $id=[int]$Matches[1]; $num=[int]$Matches[2]
                if ($ids -notcontains $id -or $seen -contains $id -or ($r.Round -and $r.Round -ne $num) -or ($Round -and $Round -ne $num)) { throw '卡号集或轮次不匹配' }
                $seen += $id; $r.Round=$num
                $record=[FieldCsv]::Read($file.FullName,$id,$num,$N,$chs,$MeasureChannel,$Edge,[double]$ThresholdMv)
                if ($null -ne $record.CaptureAttempt) { $legacyAttempts+=$record.CaptureAttempt }
                $r.Records+= $record | Select-Object * -ExcludeProperty CaptureAttempt
            }
            $r.Status='CSV 结构通过'
            if (@($legacyAttempts | Select-Object -Unique).Count -gt 1) { throw '组内旧版 CSV 的采集序号不一致，请选择同一次采集的数据' }
            if ($Edge -ne 'None') {
                if ($legacyAttempts.Count -gt 0 -and @($r.Records | Where-Object { $null -eq $_.TotalAcquisitions }).Count -gt 0) { throw '旧版 CSV 缺少采集序号，无法核实来自同一次采集' }
                foreach ($record in $r.Records) {
                    if ($record.Crossings -ne 1) { throw "卡 $($record.Card) 检出 $($record.Crossings) 个指定边沿，无法唯一配对" }
                    $r.OffsetsFromP+=@{Card=$record.Card;Index=$record.EdgeIndex;OffsetPoints=$record.EdgeIndex-$P}
                }
                $span=$r.Records | Measure-Object EdgeIndex -Minimum -Maximum
                $r.SkewPoints=[int]($span.Maximum-$span.Minimum)
                $r.NominalUs=$r.SkewPoints*1000000.0/$Rate
                $r.Status='已测量，未设卡间允差'
                if ($MaxSkewPoints -ge 0) {
                    if ($r.SkewPoints -gt $MaxSkewPoints) { throw "卡间偏差 $($r.SkewPoints) 点超过 $MaxSkewPoints 点" }
                    $r.Status='卡间偏差通过'
                }
            }
        } catch { $r.Status='失败或无法判定'; $r.Error=$_.Exception.Message }
        Write-Host "$($group.Name)  轮=$($r.Round)  $($r.Status)  卡间差(点)=$($r.SkewPoints)  $($r.Error)"
        if ($Edge -eq 'None') {
            foreach ($rec in $r.Records) {
                for ($i=0;$i -lt $chs.Count;$i++) { Write-Host ("  卡{0} CH{1} 最小/平均/最大 = {2:G6} / {3:G6} / {4:G6} mV" -f $rec.Card,$chs[$i],$rec.MinMv[$i],$rec.MeanMv[$i],$rec.MaxMv[$i]) }
            }
        }
        foreach ($v in $r.OffsetsFromP) { Write-Host "  卡 $($v.Card) 边沿序号 $($v.Index)，相对 P 为 $($v.OffsetPoints) 点" }
        [pscustomobject]$r
    })
    $valid=@($results | Where-Object {$null -ne $_.SkewPoints})
    $worst=if ($valid.Count) { ($valid|Measure-Object SkewPoints -Maximum).Maximum } else { $null }
    $report=[ordered]@{Time=(Get-Date -Format o);Source='操作者提供的 CSV，采集来源及接线由现场确认';Cards=$ids;Channels=$chs;Points=$N;PreTrigger=$P;NominalHz=$Rate;Master=$Master;RequestedRound=$Round;MeasureChannel=$MeasureChannel;Edge=$Edge;ThresholdMv=$ThresholdMv;MaxSkewPoints=$MaxSkewPoints;MeasuredGroups=$valid.Count;WorstMeasuredPoints=$worst;Groups=$results}
    $name='csv-'+[guid]::NewGuid().ToString('N').Substring(0,8)+'.json'; Json $report $name
    Write-Host "报告 $out\$name"
    if ($valid.Count) { Write-Host "可测组 $($valid.Count)/$($groups.Count)，最差卡间差 $worst 点" }
    if (@($results|Where-Object Error).Count) { throw '存在失败或不可判定的试验，详见报告' }
}
function Dispatch($selected) {
    switch ($selected) {
        Detect { $eligible=@(Detect); if (-not $eligible.Count -or (FrameworkRelease) -lt 528040) { throw '真实运行环境尚未就绪' } }
        {$_ -in 'Launch','ProbeCards'} {
            if ($selected -eq 'ProbeCards') { $script:verifiedResources=$null }
            $eligible=@(Detect)
            $arch=if ($Architecture -eq 'Auto') {$eligible|Select-Object -First 1} else {$Architecture}
            if ((FrameworkRelease) -lt 528040 -or -not $arch -or $eligible -notcontains $arch) { throw '所选架构未通过运行库预检' }
            if ($selected -eq 'Launch') {
                $p=LaunchApp $arch '' $null; Write-Host "已启动真实采集 $arch，进程 $($p.Id)"; $p.Dispose()
            } else {
                $names=@($DmcResources -split ',' | ForEach-Object {$_.Trim()})
                if ($names -contains '' -or $names.Count -gt 5 -or @($names | Sort-Object -Unique).Count -ne $names.Count) { throw '请输入一至五个互不相同的 DMC 资源名，用英文逗号分隔' }
                $exePath=Exe $arch; $hostExe=ProbeHost $arch
                Json @{Names=$names} 'requested.json'
                $reportPath=Join-Path $out ('devices-'+[guid]::NewGuid().ToString('N').Substring(0,8)+'.json')
                & $hostExe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $kit 'ProbeRuntime.ps1') -Exe $exePath -Report $reportPath -ResourcesFile (Join-Path $out 'requested.json')
                if ($LASTEXITCODE) {throw "资源探测子进程失败 $LASTEXITCODE"}
                $r=Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8 | ConvertFrom-Json
                foreach ($item in $r.Resources) { Write-Host "$($item.Name)  init=$($item.InitCode)  close=$($item.CloseCode)  通过=$($item.Passed) $($item.Error)" }
                if ($r.Resources.Count -ne $names.Count -or @($r.Resources|Where-Object {-not $_.Passed}).Count) { throw "资源检查未全部通过，见 $reportPath" }
                $script:verifiedResources=$names -join ','
            }
        }
        Simulate { Simulate 'x64' }
        Analyze { Analyze }
    }
}
function Interactive {
    while ($true) {
        Write-Host "`n1 x64 环境检查   2 启动真实采集   3 自动模拟   4 检查 CSV   5 核对 DMC 资源   0 退出"
        try {
            switch (Read-Host '选择') {
                '0' { return }
                '1' { Dispatch Detect }
                '2' { Dispatch Launch }
                '5' { $DmcResources=Read-Host '请先结束采集并关闭占用设备的面板，再输入 DMC 资源名（英文逗号分隔）'; Dispatch ProbeCards }
                '3' { Dispatch Simulate }
                '4' {
                    $CsvDir=(Read-Host '本轮 CSV 目录或一组重复试验的父目录').Trim('"')
                    $Cards=Read-Host '预期已完成的界面卡号，如 1,2,3,4,5'
                    $Channels=Read-Host '启用通道编号，如 0,2'
                    $N=[int](Read-Host '每通道点数 N')
                    $Round=[int](Read-Host '期望轮号（重复试验轮号不同时填 0）')
                    $Edge=Read-Host '只查数据填 None，检查共同上升沿填 Rise，下降沿填 Fall'
                    if ($Edge -notin 'None','Rise','Fall') { throw '边沿无效' }
                    $Edge=@{none='None';rise='Rise';fall='Fall'}[$Edge]
                    $P=-1;$Rate=0;$Master=0;$MeasureChannel=-1;$ThresholdMv=$null;$MaxSkewPoints=-1
                    if ($Edge -ne 'None') {
                        $P=[int](Read-Host '预触发点数 P'); $Rate=[double](Read-Host '设置的采样率 Hz')
                        $Master=[int](Read-Host '本组主卡号'); $MeasureChannel=[int](Read-Host '各卡共同边沿所在的 CH 编号')
                        $level=Read-Host '该模拟测量波形的越阈电压 mV'
                        if ([string]::IsNullOrWhiteSpace($level)) {throw '请输入阈值'}
                        $ThresholdMv=[double]$level
                        $limit=Read-Host '现场约定的卡间允差（点），留空仅测量'
                        if ($limit.Trim()) {$MaxSkewPoints=[int]$limit}
                    }
                    Analyze
                }
            }
        } catch { Write-Host "检查结果：$($_.Exception.Message)" }
    }
}
try {
    if ($Mode -eq 'Menu') { Interactive } else { Dispatch $Mode }
} catch {
    $message=$_.Exception.Message
    Json @{Time=(Get-Date -Format o);Mode=$Mode;Error=$message} 'last-error.json'
    Write-Host "检查失败：$message"; exit 1
}
