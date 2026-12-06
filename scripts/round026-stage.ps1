param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe')
)
$ErrorActionPreference = 'Stop'
if (![Environment]::Is64BitProcess) { throw '请用 x64 Windows PowerShell 运行。' }
$env:ARTCAPTURE_NO_PREFS = '1'
$env:ARTCAPTURE_NO_UPDATE = '1'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Round026Handles {
    [DllImport("user32.dll")] public static extern int GetGuiResources(IntPtr process, int flags);
}
'@
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
public sealed class Round026PngInfo {
    public int Width, Height;
    public int CornerMin, CornerMax, Ink, Blue, Red, Green, Orange;
    public string Probe;
}
public static class Round026Png {
    public static Round026PngInfo Inspect(string path) {
        using (var image = Image.FromFile(path)) {
            if (image.Width != 1600 || image.Height != 540)
                throw new InvalidOperationException("PNG 尺寸 " + image.Width + "x" + image.Height + "，应为 1600x540");
            using (var bmp = new Bitmap(image)) {
                var info = new Round026PngInfo { Width = bmp.Width, Height = bmp.Height, CornerMax = 255 };
                int min = 255, max = 0;
                int[] xs = { 2, bmp.Width / 2, bmp.Width - 3 };
                int[] ys = { 2, bmp.Height / 2, bmp.Height - 3 };
                foreach (int y in ys)
                    foreach (int x in xs) {
                        Color c = bmp.GetPixel(x, y);
                        int v = Math.Max(c.R, Math.Max(c.G, c.B));
                        min = Math.Min(min, v);
                        max = Math.Max(max, v);
                    }
                foreach (var probe in new[] { new Point(200, 300), new Point(bmp.Width - 200, 300), new Point(80, bmp.Height - 30) }) {
                    Color c = bmp.GetPixel(probe.X, probe.Y);
                    int v = Math.Max(c.R, Math.Max(c.G, c.B));
                    min = Math.Min(min, v);
                    max = Math.Max(max, v);
                }
                info.CornerMin = min; info.CornerMax = max;
                var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
                BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try {
                    int stride = data.Stride;
                    byte[] bytes = new byte[stride * bmp.Height];
                    System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                    for (int y = 0; y < bmp.Height; y++) {
                        int row = y * stride;
                        for (int x = 0; x < bmp.Width; x++) {
                            int at = row + x * 4;
                            int b = bytes[at], g = bytes[at + 1], r = bytes[at + 2];
                            if (r < 240 || g < 240 || b < 240) info.Ink++;
                            if (b > 120 && b > r + 50 && b > g + 40) info.Blue++;
                            else if (r > 150 && r > g + 70 && r > b + 70) info.Red++;
                            else if (g > 100 && g > r + 50 && g > b + 40) info.Green++;
                            else if (r > 180 && g > 80 && g < 185 && b < 85) info.Orange++;
                        }
                    }
                } finally { bmp.UnlockBits(data); }
                info.Probe = string.Format("{0}x{1} cornerMin={2} cornerMax={3} ink={4} blue={5} red={6} green={7} orange={8}",
                    info.Width, info.Height, info.CornerMin, info.CornerMax, info.Ink, info.Blue, info.Red, info.Green, info.Orange);
                return info;
            }
        }
    }
}
'@

$exe = (Resolve-Path -LiteralPath $Exe).Path
$root = Split-Path -Parent $PSScriptRoot
$build = [IO.Directory]::CreateDirectory((Join-Path $root 'build\round026')).FullName
$asm = [Reflection.Assembly]::LoadFrom($exe)
$flags = [Reflection.BindingFlags]'Instance,NonPublic,Public'
$static = [Reflection.BindingFlags]'Static,NonPublic,Public'
$themeType = $asm.GetType('ArtCapture.UiTheme', $true)
$modeType = $asm.GetType('ArtCapture.ThemeMode', $true)

function Field($object, [string]$name) { ,$object.GetType().GetField($name, $flags).GetValue($object) }
function StaticField([string]$name) { ,$asm.GetType('ArtCapture.MainForm').GetField($name, $static).GetValue($null) }
function Call($object, [string]$name, [object[]]$arguments) { ,$object.GetType().GetMethod($name, $flags).Invoke($object, $arguments) }
function Check([bool]$ok, [string]$message) { if (!$ok) { throw $message } }
function Pump([int]$milliseconds = 0) {
    [Windows.Forms.Application]::DoEvents()
    if ($milliseconds -gt 0) { Start-Sleep -Milliseconds $milliseconds }
}
function PumpUntil([scriptblock]$condition, [string]$label, [int]$seconds = 45) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        Pump 10
        if (& $condition) { return }
    } while ($clock.Elapsed.TotalSeconds -lt $seconds)
    throw "等待超时：$label"
}
function Select-Theme([string]$name) {
    $themeType.GetMethod('Select').Invoke($null, @([Enum]::Parse($modeType, $name)))
    Pump
}
function Is-Dark { return [bool]$themeType.GetField('Current').GetValue($null).IsDark }
function Csv([string]$slot, [int]$round) { return "第${slot}槽_第${round}轮.csv" }
function Png([string]$slot, [int]$round) { return "第${slot}槽_第${round}轮.png" }
function Meta([string]$slot, [int]$round) { return "第${slot}槽_第${round}轮.artcapture.json" }
function New-Card([int]$count, [string]$fault = '', [int]$points = 1000) {
    $request = [Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'), $true)
    $request.Simulate = $true
    $request.Cards = $count
    $request.SimStepMs = 10
    $request.SimLastMs = 40
    $request.InitialPoints = $points
    $request.InitialPreTrigger = [Math]::Min(200, [Math]::Max(4, [int]($points / 5)))
    if ($fault) { $request.SimFaults.Add($fault) }
    $session = $asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null, @($request))
    $form = [Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'), @($session))
    return @{ Form = $form; Session = $session; Request = $request }
}
function CardBox($form, [int]$number) {
    $matches = $form.Controls.Find("participateCard$number", $true)
    Check ($matches.Count -eq 1 -and $matches[0] -is [Windows.Forms.CheckBox]) "缺少参与开关 participateCard$number"
    return $matches[0]
}
function Device-Id($form, [int]$number) {
    $card = @($form.GetType().GetField('session', $flags).GetValue($form).Cards | Where-Object { $_.Index -eq $number })
    Check ($card.Count -eq 1) "无法唯一定位第 $number 张卡"
    return $card[0].DeviceId
}
function FormAction($form, [string]$handler) {
    [void]$form.GetType().GetMethod($handler, $flags).Invoke($form, @($form, [EventArgs]::Empty))
}
function Enable-AutoSave($form, [string]$directory) {
    Check (Call $form SetAutoSaveDirectory @($directory)) '设置自动保存目录失败'
    $auto = Field $form autoSaveCsv
    if (!$auto.Checked) { $auto.PerformClick(); Pump }
    Check ($auto.Checked) '自动保存未能开启'
}
function Enable-Channels($form) {
    $boxes = Field $form channelBoxes
    for ($i = 0; $i -lt $boxes.Count; $i++) { $boxes[$i].Checked = $i -lt 4 }
    Pump
}
function Wait-Export($form, [string]$directory, [int]$round, [int]$cards, [int]$seconds = 30) {
    PumpUntil {
        $ok = $true
        foreach ($slot in 1..$cards) {
            if (!(Test-Path -LiteralPath (Join-Path $directory (Png $slot $round)))) { $ok = $false; break }
        }
        $ok -and (Field $form activeExports) -eq 0 -and !(Field $form writingAutomaticCsv)
    } "第 $round 轮 $cards 张 PNG 写出" $seconds
}
function Wait-Published($form, [int]$count, [int]$seconds = 30) {
    $rounds = Field $form rounds
    PumpUntil { !$rounds.CanEndWait -and $rounds.LastPublished().Count -eq $count } "发布 $count 张卡" $seconds
}

$temp = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('ArtCapture-round026-' + [guid]::NewGuid().ToString('N'))))
$failed = $true
$form = $null
try {
    # ---- 1. Lightweight summary and memory release ---------------------------------
    $created = New-Card 5
    $form = $created.Form
    $script:form = $form
    $script:created = $created
    $form.Show()
    Pump
    $form.ClientSize = [Drawing.Size]::new(1360, 860)
    Pump
    $form.PerformLayout()
    Enable-Channels $form
    $data = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'memory')).FullName
    Enable-AutoSave $form $data
    $dated = Join-Path $data ([DateTime]::Now.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture))
    (Field $form startButton).PerformClick()
    Pump
    Wait-Export $form $dated 1 5
    $summaries = Field $form lastAutoSaveSummaries
    Check ($null -ne $summaries -and $summaries.Count -eq 5) "自动保存摘要数量错误：$($summaries.Count)"
    $summaryType = $summaries[0].GetType()
    Check ($summaryType.Name -eq 'AutoSavePngSummary') "摘要类型不是 AutoSavePngSummary：$($summaryType.FullName)"
    foreach ($field in $summaryType.GetFields([Reflection.BindingFlags]'Instance,NonPublic,Public')) {
        $typeName = $field.FieldType.FullName
        Check ($typeName -notmatch 'PlotView|StoredRecord|WaveTrace|Double\[\]') "摘要字段 $($field.Name) 仍持有重对象：$typeName"
    }
    Check ($summaries[0].Channels.Count -eq 4 -and $summaries[0].Labels.Count -eq 4) '轻量摘要没有记录通道与标签'
    Check ($summaries[0].IsLightTheme -and $summaries[0].First -eq 0 -and $summaries[0].Last -eq 999) '轻量摘要缺少浅色或完整区间标记'
    $rounds = Field $form rounds
    $record = $rounds.LastPublished()[0].psobject.BaseObject
    $weak = [WeakReference]::new($record, $true)
    $recordsMap = $rounds.GetType().GetField('records', $flags).GetValue($rounds)
    $history = $rounds.GetType().GetField('history', $flags).GetValue($rounds)
    $lastPublished = $rounds.GetType().GetField('lastPublished', $flags).GetValue($rounds)
    $activeSlots = $rounds.GetType().GetField('activeSlots', $flags).GetValue($rounds)
    $recordsMap.Clear(); $history.Clear(); $lastPublished.Clear(); $activeSlots.Clear()
    Call $form SwitchWaveRecords @($null)
    Pump
    Check ($null -eq (Field $form lastAutoSaveSummaries)) 'SwitchWaveRecords 后摘要未清空'
    $record = $null
    $summaries = $null
    $rounds = $null
    for ($i = 0; $i -lt 4; $i++) {
        [GC]::Collect(); [GC]::WaitForPendingFinalizers(); Start-Sleep -Milliseconds 80
    }
    Check (!$weak.IsAlive) '上一轮 StoredRecord 仍被强引用，自动保存摘要可能泄漏了采样缓冲区'
    Write-Output 'PASS 自动保存摘要仅含轻量标量/小数组，SwitchWaveRecords 后记录可回收'
    $form.Dispose(); $form = $null

    # ---- 2. Four of five cards, EndWait writes only four cards -----------------------
    $created = New-Card 5 '5=never'
    $form = $created.Form
    $script:form = $form
    $form.Show(); Pump
    Enable-Channels $form
    $data = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'partial')).FullName
    Enable-AutoSave $form $data
    $dated = Join-Path $data ([DateTime]::Now.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture))
    (Field $form startButton).PerformClick()
    Pump
    $rounds = Field $form rounds
    PumpUntil {
        $rows = Field $form rows
        $complete = $true
        foreach ($i in 0..3) {
            if ($rows[$i].StatusText -notmatch '读取完成') { $complete = $false; break }
        }
        $complete -and $rounds.CanEndWait
    } '5 卡中 4 张读取完成并保持等待' 30
    Check ($rounds.CanEndWait) '4/5 卡等待状态下 CanEndWait 未保持'
    FormAction $form OnEndWaitClick
    PumpUntil { !$rounds.CanEndWait -and (Field $form activeExports) -eq 0 } '4/5 卡结束等待并导出' 30
    $records = $rounds.LastPublished()
    Check ($records.Count -eq 4) "4/5 卡结束等待发布了 $($records.Count) 张卡"
    Check ((($records | ForEach-Object CardIndex | Sort-Object) -join ',') -eq '1,2,3,4') '4/5 卡发布的卡号不是 1..4'
    foreach ($i in 1..4) {
        Check (Test-Path -LiteralPath (Join-Path $dated (Csv $i 1))) "4/5 卡缺少第 $i 槽 CSV"
        Check (Test-Path -LiteralPath (Join-Path $dated (Png $i 1))) "4/5 卡缺少第 $i 槽 PNG"
        Check ((Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $dated (Png $i 1))).Hash.Length -eq 64) "第 $i 槽 PNG 哈希无效"
    }
    Check (!(Test-Path -LiteralPath (Join-Path $dated (Csv 5 1)))) '未参与的第 5 槽写了 CSV'
    Check (!(Test-Path -LiteralPath (Join-Path $dated (Png 5 1)))) '未参与的第 5 槽写了 PNG'
    Check ((Field $form actionNote).Text -match 'CSV 4 份、PNG 4 张') "4/5 卡完成提示不完整：$((Field $form actionNote).Text)"
    Write-Output 'PASS 4/5 卡结束等待仅写出 4 份 CSV + 4 张浅色 PNG'
    $form.Dispose(); $form = $null

    # ---- 3. Five rounds x five cards, parallel PNG and handles -----------------------
    $created = New-Card 5
    $form = $created.Form
    $script:form = $form
    $form.Show(); Pump
    $form.ClientSize = [Drawing.Size]::new(1360, 860)
    Pump
    Enable-Channels $form
    $data = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'stress')).FullName
    Enable-AutoSave $form $data
    $dated = Join-Path $data ([DateTime]::Now.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture))
    Select-Theme 'Dark'
    Check (Is-Dark) '压力测试未切换到深色主题'
    # Warm up the first round so the five persistent waveform frames are already allocated
    # before the handle baseline; the measured loop then runs five consecutive rounds.
    (Field $form startButton).PerformClick()
    Pump
    Wait-Export $form $dated 1 5 40
    $process = [Diagnostics.Process]::GetCurrentProcess()
    [GC]::Collect(); [GC]::WaitForPendingFinalizers(); [Windows.Forms.Application]::DoEvents()
    $g0 = [Round026Handles]::GetGuiResources($process.Handle, 0)
    $u0 = [Round026Handles]::GetGuiResources($process.Handle, 1)
    $times = New-Object System.Collections.Generic.List[long]
    foreach ($round in 2..6) {
        (Field $form startButton).PerformClick()
        Pump
        Wait-Export $form $dated $round 5 40
        $parallel = [bool](StaticField 'LastAutoSavePngParallel')
        $ms = [long](StaticField 'LastAutoSavePngMilliseconds')
        Check ($parallel) "第 $round 轮 PNG 未走并行路径"
        Check ($ms -gt 0) "第 $round 轮未记录 PNG 耗时"
        $times.Add($ms)
        foreach ($i in 1..5) {
            Check (Test-Path -LiteralPath (Join-Path $dated (Png $i $round))) "压力测试缺少第 $i 槽第 $round 轮 PNG"
        }
    }
    Check ($times.Count -eq 5) '压力测试没有收集到 5 轮耗时'
    $sum = 0L
    foreach ($t in $times) { $sum += $t }
    $avg = [Math]::Round($sum / 5.0, 1)
    $min = ($times | Measure-Object -Minimum).Minimum
    $max = ($times | Measure-Object -Maximum).Maximum
    Check (Is-Dark) '压力测试后主界面不再是深色主题'
    [GC]::Collect(); [GC]::WaitForPendingFinalizers(); [Windows.Forms.Application]::DoEvents()
    $g1 = [Round026Handles]::GetGuiResources($process.Handle, 0)
    $u1 = [Round026Handles]::GetGuiResources($process.Handle, 1)
    Check (($g1 - $g0) -le 10 -and ($u1 - $u0) -le 10) "5 轮后句柄持续增长 GDI=$g0→$g1 USER=$u0→$u1"
    $pngCount = 0
    $minInk = [int]::MaxValue
    $maxInk = 0
    foreach ($round in 2..6) {
        foreach ($i in 1..5) {
            $info = [Round026Png]::Inspect((Join-Path $dated (Png $i $round)))
            Check ($info.CornerMin -ge 245 -and $info.CornerMax -ge 245) "第 $i 槽第 $round 轮 PNG 背景不是浅色：$($info.Probe)"
            Check ($info.Ink -gt 1500) "第 $i 槽第 $round 轮 PNG 近似空白：$($info.Probe)"
            $minInk = [Math]::Min($minInk, $info.Ink)
            $maxInk = [Math]::Max($maxInk, $info.Ink)
            $pngCount++
        }
    }
    Check ($pngCount -eq 25) "压力测试 PNG 数量不是 25：$pngCount"
    Check ((Field $form actionNote).Text -match 'CSV 5 份、PNG 5 张') "第 5 轮完成提示不完整：$((Field $form actionNote).Text)"
    Write-Output ("PASS 5 轮 x 5 卡并行 PNG：{0} 张，耗时 min={1}ms max={2}ms avg={3}ms；GDI {4}->{5}，USER {6}->{7}；ink {8}..{9}" -f $pngCount, $min, $max, $avg, $g0, $g1, $u0, $u1, $minInk, $maxInk)

    # Serial reference on the same render path: five single-card rounds, sum the PNG loop.
    (Field $form modeCombo).SelectedIndex = 1
    $targetCombo = Field $form targetCombo
    $targetIndex = $targetCombo.FindString('第1张卡')
    Check ($targetIndex -ge 0) '目标卡列表没有第1张卡'
    $targetCombo.SelectedIndex = $targetIndex
    $serialTimes = New-Object System.Collections.Generic.List[long]
    foreach ($round in 7..11) {
        (Field $form startButton).PerformClick()
        Pump
        Wait-Export $form $dated $round 1 30
        Check (![bool](StaticField 'LastAutoSavePngParallel')) "单卡第 $round 轮误走并行路径"
        $serialTimes.Add([long](StaticField 'LastAutoSavePngMilliseconds'))
    }
    $serialSum = 0L
    foreach ($t in $serialTimes) { $serialSum += $t }
    Write-Output ("SERIAL_REF 5 次单卡 PNG 合计={0}ms（{1}）" -f $serialSum, (($serialTimes | ForEach-Object { $_.ToString() }) -join ','))
    $process.Dispose()
    $form.Dispose(); $form = $null

    # ---- 4. Text modes and metadata conflict ---------------------------------------
    $created = New-Card 1
    $form = $created.Form
    $script:form = $form
    $form.Show(); Pump
    Enable-Channels $form
    $data = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'text')).FullName
    Enable-AutoSave $form $data
    $dated = Join-Path $data ([DateTime]::Now.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture))
    $auto = Field $form autoSaveCsv
    $menuItem = $auto.ContextMenuStrip.Items['autoSavePngMenuItem']
    $menuItem.Checked = $false
    Pump
    Check ((Field $form actionNote).Text -match '自动保存模式：仅 CSV。') "关闭 PNG 没有即时提示：$((Field $form actionNote).Text)"
    (Field $form modeCombo).SelectedIndex = 1
    $combo = Field $form targetCombo
    $combo.SelectedIndex = 0
    (Field $form startButton).PerformClick()
    Pump
    $rounds = Field $form rounds
    PumpUntil { !$rounds.CanEndWait -and (Field $form activeExports) -eq 0 -and (Test-Path -LiteralPath (Join-Path $dated (Csv 1 1))) } '仅 CSV 单卡导出' 30
    $note = (Field $form actionNote).Text
    Check ($note -match '自动保存导出 1 份 CSV（仅 CSV）' -and $note -notmatch 'PNG 0 张') "仅 CSV 完成提示不清晰：$note"
    Check (!(Test-Path -LiteralPath (Join-Path $dated (Png 1 1)))) '关闭 PNG 后生成了 PNG'
    $menuItem.Checked = $true
    Pump
    Check ((Field $form actionNote).Text -match '自动保存模式：CSV \+ 分卡浅色波形 PNG。') "开启 PNG 没有即时提示：$((Field $form actionNote).Text)"
    $meta = Join-Path $dated (Meta 1 2)
    $metaBytes = [Text.Encoding]::UTF8.GetBytes('round026-sentinel-metadata')
    [IO.File]::WriteAllBytes($meta, $metaBytes)
    $metaHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $meta).Hash
    (Field $form startButton).PerformClick()
    Pump
    PumpUntil {
        @(Get-ChildItem -LiteralPath $dated -Directory -Filter '本轮-*' -ErrorAction SilentlyContinue).Count -eq 1 -and
        (Field $form activeExports) -eq 0
    } '仅同名元数据触发防覆盖子目录' 30
    $conflict = @(Get-ChildItem -LiteralPath $dated -Directory -Filter '本轮-*')[0].FullName
    Check ((Get-FileHash -Algorithm SHA256 -LiteralPath $meta).Hash -eq $metaHash) '同名 .artcapture.json 被覆盖'
    Check (-not (Test-Path -LiteralPath (Join-Path $dated (Csv 1 2)))) '元数据冲突时仍在日期目录写了 CSV'
    Check (Test-Path -LiteralPath (Join-Path $conflict (Csv 1 2))) '元数据冲突子目录缺少 CSV'
    Check (Test-Path -LiteralPath (Join-Path $conflict (Png 1 2))) '元数据冲突子目录缺少 PNG'
    Check (Test-Path -LiteralPath (Join-Path $conflict (Meta 1 2))) '元数据冲突子目录缺少伴随元数据'
    Check (@(Get-ChildItem -LiteralPath $conflict -File).Count -eq 3) "元数据冲突子目录文件数异常：$(@(Get-ChildItem -LiteralPath $conflict -File).Name -join ',')"
    Check ((Field $form actionNote).Text.Contains($conflict)) '元数据冲突完成提示没有指向子目录'
    Write-Output "PASS 仅 CSV 文案与 .artcapture.json 防覆盖（$([IO.Path]::GetFileName($conflict))）"
    $form.Dispose(); $form = $null

    $failed = $false
    Write-Output 'ROUND 026 OK'
} finally {
    if ($form) { $form.Dispose() }
    if (!$failed) { try { $temp.Delete($true) } catch { } }
    else { Write-Output "ROUND 026 现场保留：$($temp.FullName)" }
}
