param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),
    [string]$Evidence = $env:ARTCAPTURE_ROUND025_EVIDENCE
)
$ErrorActionPreference = 'Stop'
if (![Environment]::Is64BitProcess) { throw '请用 x64 Windows PowerShell 运行。' }
$env:ARTCAPTURE_NO_PREFS = '1'
$env:ARTCAPTURE_NO_UPDATE = '1'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @'
using System;
using System.Drawing;
using System.Runtime.InteropServices;
public static class Round025Registry {
    [DllImport("advapi32.dll")] public static extern int RegOverridePredefKey(IntPtr key, IntPtr replacement);
}
'@
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
public sealed class Round025PngInfo {
    public int Width, Height;
    public int CornerMin;      // darkest channel value among the canvas probes (0..255)
    public int CornerMax;      // brightest channel value among nine canvas probes (0..255)
    public int Ink;            // sampled pixels that are not near white
    public int Blue, Red, Green, Orange;
    public string Probe;
}
public static class Round025Png {
    public static Round025PngInfo Inspect(string path) {
        using (var image = Image.FromFile(path)) {
            if (image.Width != 1600 || image.Height != 540)
                throw new InvalidOperationException("PNG 尺寸 " + image.Width + "x" + image.Height + "，应为 1600x540");
            using (var bmp = new Bitmap(image)) {
                var info = new Round025PngInfo { Width = bmp.Width, Height = bmp.Height, CornerMax = 255 };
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
                info.CornerMin = min;
                info.CornerMax = max;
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
$build = [IO.Directory]::CreateDirectory((Join-Path $root 'build\round025')).FullName
if (!$Evidence) { $Evidence = $build }
$evidence = [IO.Directory]::CreateDirectory($Evidence).FullName
$asm = [Reflection.Assembly]::LoadFrom($exe)
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$static = [Reflection.BindingFlags]'Static,NonPublic'
$themeType = $asm.GetType('ArtCapture.UiTheme', $true)
$modeType = $asm.GetType('ArtCapture.ThemeMode', $true)

function Field($object, [string]$name) { ,$object.GetType().GetField($name, $flags).GetValue($object) }
function Call($object, [string]$name, [object[]]$arguments) { ,$object.GetType().GetMethod($name, $flags).Invoke($object, $arguments) }
function Check([bool]$ok, [string]$message) { if (!$ok) { throw $message } }
function Pump([int]$milliseconds = 0) {
    [Windows.Forms.Application]::DoEvents()
    if ($milliseconds -gt 0) { Start-Sleep -Milliseconds $milliseconds }
}
function PumpUntil([scriptblock]$condition, [string]$label, [int]$seconds = 40) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        Pump 10
        if (& $condition) { return }
    } while ($clock.Elapsed.TotalSeconds -lt $seconds)
    throw "等待超时：$label（$((Field $script:form actionNote).Text)）"
}
function Select-Theme([string]$name) {
    $themeType.GetMethod('Select').Invoke($null, @([Enum]::Parse($modeType, $name)))
    Pump
}
function Is-Dark { return [bool]$themeType.GetField('Current').GetValue($null).IsDark }
function Csv([string]$slot, [int]$round) { return "第${slot}槽_第${round}轮.csv" }
function Png([string]$slot, [int]$round) { return "第${slot}槽_第${round}轮.png" }
function New-Card([int]$count) {
    $request = [Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'), $true)
    $request.Simulate = $true
    $request.Cards = $count
    $request.SimStepMs = 20
    $request.SimLastMs = 60
    $request.InitialPoints = 1000
    $request.InitialPreTrigger = 200
    $session = $asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null, @($request))
    $form = [Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'), @($session))
    return @{ Form = $form; Session = $session; Request = $request }
}
function Device-Id($form, [int]$number) {
    $card = @($form.GetType().GetField('session', $flags).GetValue($form).Cards | Where-Object { $_.Index -eq $number })
    Check ($card.Count -eq 1) "无法唯一定位第 $number 张卡"
    return $card[0].DeviceId
}
function Choose-Target($form, [int]$number) {
    $combo = Field $form targetCombo
    $index = $combo.FindString("第${number}张卡")
    Check ($index -ge 0) "目标卡列表没有第 $number 张卡：$($combo.Items -join ',')"
    $combo.SelectedIndex = $index
}
function Save-FormShot([string]$path) {
    $bitmap = New-Object Drawing.Bitmap($script:form.Width, $script:form.Height)
    try {
        $script:form.DrawToBitmap($bitmap, [Drawing.Rectangle]::new(0, 0, $bitmap.Width, $bitmap.Height))
        $bitmap.Save($path, [Drawing.Imaging.ImageFormat]::Png)
    } finally { $bitmap.Dispose() }
}
function Save-MenuShot([string]$path) {
    $menu = (Field $script:form autoSaveCsv).ContextMenuStrip
    $button = Field $script:form autoSaveCsv
    $menu.Show($button, [Drawing.Point]::new(0, $button.Height))
    Pump 150
    try {
        $menuBitmap = New-Object Drawing.Bitmap([Math]::Max(1, $menu.Width), [Math]::Max(1, $menu.Height))
        try {
            $menu.DrawToBitmap($menuBitmap, [Drawing.Rectangle]::new(0, 0, $menuBitmap.Width, $menuBitmap.Height))
            $formBitmap = New-Object Drawing.Bitmap($script:form.Width, $script:form.Height)
            try {
                $script:form.DrawToBitmap($formBitmap, [Drawing.Rectangle]::new(0, 0, $formBitmap.Width, $formBitmap.Height))
                $origin = $script:form.PointToClient($button.PointToScreen([Drawing.Point]::new(0, 0)))
                $x = $origin.X
                if ($x + $menuBitmap.Width -gt $formBitmap.Width) {
                    $x = $origin.X + $button.Width - $menuBitmap.Width
                }
                $x = [Math]::Max(4, [Math]::Min($formBitmap.Width - $menuBitmap.Width - 4, $x))
                $y = $origin.Y + $button.Height + 2
                if ($y + $menuBitmap.Height -gt $formBitmap.Height) { $y = $origin.Y - $menuBitmap.Height - 2 }
                if ($y -lt 4) { $y = 4 }
                $graphics = [Drawing.Graphics]::FromImage($formBitmap)
                try {
                    $graphics.DrawImage($menuBitmap, $x, $y)
                    $pen = New-Object Drawing.Pen([Drawing.Color]::FromArgb(180, 148, 163, 184))
                    try {
                        $graphics.DrawRectangle($pen, $x - 1, $y - 1, $menuBitmap.Width + 1, $menuBitmap.Height + 1)
                    } finally { $pen.Dispose() }
                } finally { $graphics.Dispose() }
                $formBitmap.Save($path, [Drawing.Imaging.ImageFormat]::Png)
            } finally { $formBitmap.Dispose() }
        } finally { $menuBitmap.Dispose() }
    } finally { $menu.Close() }
}

$temp = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('ArtCapture-round025-' + [guid]::NewGuid().ToString('N'))))
$failed = $true
$form = $null
try {
    $created = New-Card 5
    $form = $created.Form
    $session = $created.Session
    $script:form = $form
    $form.Show()
    Pump
    $form.ClientSize = [Drawing.Size]::new(1360, 860)
    Pump
    $form.PerformLayout()
    Pump

    # ---- 1. menu shape, default and toggle -------------------------------------------
    $auto = Field $form autoSaveCsv
    $menu = $auto.ContextMenuStrip
    $menuItem = $menu.Items['autoSavePngMenuItem']
    Check ($menu.Items.Count -eq 2) "自动保存菜单应有两项，实际 $($menu.Items.Count)"
    Check ($menu.Items[0].Text -match '更改自动保存目录') "右键菜单首项不是更改自动保存目录：$($menu.Items[0].Text)"
    Check ($menuItem -is [Windows.Forms.ToolStripMenuItem] -and $menuItem.Text -match '浅色背景') '缺少同时自动保存波形 PNG 菜单项'
    Check ($menuItem.CheckOnClick -and $menuItem.Checked) 'PNG 自动保存菜单项默认未勾选或不可点击切换'
    $menuItem.PerformClick()
    Pump
    Check (!$menuItem.Checked) '单击没有取消 PNG 自动保存'
    Check ((Field $form toolbarTips).GetToolTip($auto) -match '仅 CSV') '关闭 PNG 后提示未显示仅 CSV'
    $menuItem.PerformClick()
    Pump
    Check ($menuItem.Checked) '再次单击没有恢复 PNG 自动保存'
    Check ((Field $form toolbarTips).GetToolTip($auto) -match '分卡浅色波形 PNG') '开启 PNG 后提示未显示保存模式'

    $data = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'data')).FullName
    Check (Call $form SetAutoSaveDirectory @($data)) '设置自动保存目录失败'
    Check (!$auto.Checked) '设置目录意外开启了自动保存'
    $auto.PerformClick()
    Pump
    Check ($auto.Checked) '自动保存未能开启'
    Check (((Field $form toolbarTips).GetToolTip($auto)).Contains($data)) '启用后的提示没有当前自动保存目录'
    $dated = Join-Path $data ([DateTime]::Now.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture))

    # Dark theme evidence before acquiring, with the real menu open.
    Select-Theme 'Dark'
    Check (Is-Dark) '主界面未切到深色主题'
    Save-FormShot (Join-Path $evidence 'dark-autosave-main.png')
    Save-MenuShot (Join-Path $evidence 'dark-autosave-menu.png')
    foreach ($w in 0..3) { (Field $form channelBoxes)[$w].Checked = $true }
    Pump

    # ---- 2. five cards, round 1, dark theme, light PNGs ------------------------------
    (Field $form startButton).PerformClick()
    Pump
    PumpUntil {
        (Get-ChildItem -LiteralPath $dated -Filter '*.csv' -ErrorAction SilentlyContinue).Count -eq 5 -and
        (Get-ChildItem -LiteralPath $dated -Filter '*.png' -ErrorAction SilentlyContinue).Count -eq 5 -and
        (Field $form activeExports) -eq 0
    } '第 1 轮 5 份 CSV 与 5 张 PNG'
    Check ((Field $form actionNote).Text -match 'CSV 5 份、PNG 5 张') "第 1 轮完成提示不完整：$((Field $form actionNote).Text)"
    Check (Is-Dark) '自动保存后主界面不再是深色主题'
    $roundOne = @{}
    foreach ($i in 1..5) {
        Check (Test-Path -LiteralPath (Join-Path $dated (Csv $i 1))) "缺少第 $i 槽第 1 轮 CSV"
        $png = Join-Path $dated (Png $i 1)
        Check (Test-Path -LiteralPath $png) "缺少第 $i 槽第 1 轮 PNG"
        $info = [Round025Png]::Inspect($png)
        Check ($info.CornerMin -ge 245 -and $info.CornerMax -ge 245) "第 $i 槽 PNG 背景不是浅色：$($info.Probe)"
        Check ($info.Ink -gt 1500) "第 $i 槽 PNG 近似空白：$($info.Probe)"
        Check (($info.Blue + $info.Red + $info.Green + $info.Orange) -gt 100) "第 $i 槽 PNG 没有通道曲线颜色：$($info.Probe)"
        $roundOne[$i] = $info
        Write-Output "PASS 第${i}槽_第1轮.png $($info.Probe)"
    }
    $summaries1 = Field $form lastAutoSaveSummaries
    Check ($summaries1.Count -eq 5) "第 1 轮轻量摘要应为 5 张，实际 $($summaries1.Count)"
    foreach ($summary in $summaries1) {
        Check ($summary.Channels.Count -eq 4) "第 $($summary.CardIndex) 槽摘要应包含 4 个通道，实际 $($summary.Channels.Count)"
        Check ($summary.IsLightTheme) '第 1 轮摘要未标记浅色主题'
        Check ($summary.First -eq 0 -and $summary.Last -eq 999) "第 1 轮摘要区间不是 0..999：$($summary.First)..$($summary.Last)"
        Check ($summary.Labels.Count -eq 4) '第 1 轮摘要缺少通道图例标签'
    }
    Copy-Item -LiteralPath (Join-Path $dated (Png 1 1)) -Destination (Join-Path $evidence 'dark-5cards-card1-light.png') -Force

    # ---- 3. hide CH1/CH3 on card 1, invert CH0, then round 2 on card 1 only ----------
    $waves = Field $form waveFrames
    $frameOne = $waves[(Device-Id $form 1)]
    Check ($null -ne $frameOne -and $frameOne.ShownRecord.RoundNumber -eq 1) '第 1 张卡未显示第 1 轮波形'
    $boxes = Field $frameOne boxes
    $boxes[0].Checked = $true
    $boxes[1].Checked = $false
    $boxes[2].Checked = $true
    $boxes[3].Checked = $false
    Pump
    Call $form SetRecordInversions @($frameOne, 1)
    Pump
    Check (($frameOne.DisplayedChannels() -join ',') -eq '0,2') "图框通道显隐未生效：$($frameOne.DisplayedChannels() -join ',')"

    (Field $form modeCombo).SelectedIndex = 1
    Choose-Target $form 1
    Check ((Field $form startButton).Enabled) "单卡第 2 轮无法开始：$((Field $form actionNote).Text)"
    (Field $form startButton).PerformClick()
    Pump
    PumpUntil {
        (Test-Path -LiteralPath (Join-Path $dated (Csv 1 2))) -and
        (Test-Path -LiteralPath (Join-Path $dated (Png 1 2))) -and
        (Field $form activeExports) -eq 0
    } '第 2 轮第 1 槽 CSV 与 PNG'
    foreach ($i in 2..5) {
        Check (-not (Test-Path -LiteralPath (Join-Path $dated (Csv $i 2)))) "未参与第 2 轮的第 $i 槽写了 CSV"
        Check (-not (Test-Path -LiteralPath (Join-Path $dated (Png $i 2)))) "未参与第 2 轮的第 $i 槽写了 PNG"
    }
    $summaries = Field $form lastAutoSaveSummaries
    Check ($null -ne $summaries -and $summaries.Count -eq 1) "第 2 轮轻量摘要应为 1 张，实际 $($summaries.Count)"
    $summary = $summaries[0]
    Check ($summary.RoundNumber -eq 2 -and $summary.CardIndex -eq 1) "自动保存摘要不是本轮第 1 槽：第$($summary.CardIndex)槽第$($summary.RoundNumber)轮"
    Check ($summary.First -eq 0 -and $summary.Last -eq 999) '自动保存摘要没有使用完整采样区间'
    Check ($summary.IsLightTheme) '自动保存摘要未标记浅色主题'
    $channels = @($summary.Channels)
    Check (($channels -join ',') -eq '0,2') "自动保存摘要通道不是 0,2：$($channels -join ',')"
    Check ((@($summary.InvertedChannels) -join ',') -eq '0') "自动保存摘要反转通道不是 0：$(@($summary.InvertedChannels) -join ',')"
    Check ((@($summary.Labels) -join ',') -eq 'CH0(反),CH2') "极性图例标题错误：$(@($summary.Labels) -join ',')"
    $roundTwo = [Round025Png]::Inspect((Join-Path $dated (Png 1 2)))
    Check ($roundTwo.CornerMin -ge 245 -and $roundTwo.CornerMax -ge 245) "第 2 轮 PNG 背景不是浅色：$($roundTwo.Probe)"
    Check ($roundTwo.Red -lt 150 -and $roundTwo.Red -lt [Math]::Floor($roundOne[1].Red / 5)) "第 2 轮 PNG 仍画出了已隐藏的 CH1：$($roundTwo.Probe)"
    Check ($roundTwo.Orange -lt 150) "第 2 轮 PNG 仍画出了已隐藏的 CH3：$($roundTwo.Probe)"
    Check ($roundTwo.Blue -gt 200 -and $roundTwo.Green -gt 150) "第 2 轮 PNG 缺少 CH0/CH2：$($roundTwo.Probe)"
    Write-Output "PASS 第1槽_第2轮.png $($roundTwo.Probe)"
    Copy-Item -LiteralPath (Join-Path $dated (Png 1 2)) -Destination (Join-Path $evidence 'dark-round2-card1-ch0ch2-light.png') -Force

    # ---- 4. all channels hidden on card 2: CSV only, PNG skipped ---------------------
    $frameTwo = $waves[(Device-Id $form 2)]
    $twoBoxes = Field $frameTwo boxes
    foreach ($index in 0..3) { $twoBoxes[$index].Checked = $false }
    Pump
    Check ($frameTwo.DisplayedChannels().Count -eq 0) '第 2 张卡未能隐藏全部通道'
    Check ((Field $form autoSaveCsv).Checked) '全通道隐藏测试前自动保存被关闭'
    Choose-Target $form 2
    (Field $form startButton).PerformClick()
    Pump
    PumpUntil {
        (Test-Path -LiteralPath (Join-Path $dated (Csv 2 3))) -and
        (Field $form activeExports) -eq 0
    } '第 3 轮第 2 槽 CSV'
    Check (-not (Test-Path -LiteralPath (Join-Path $dated (Png 2 3)))) '全通道隐藏仍生成了 PNG'
    $note = (Field $form actionNote).Text
    Check ($note -match '跳过 1 张无开启通道的卡' -and $note -match 'PNG 0 张') "全通道隐藏提示不完整：$note"
    Check ($null -eq (Field $form lastAutoSaveSummaries)) '全通道隐藏仍保留了自动保存摘要'
    $csvLines = [IO.File]::ReadAllLines((Join-Path $dated (Csv 2 3)))
    Check ($csvLines[0] -eq '第2槽,第3轮,总采集轮次,3' -and $csvLines[1] -eq '采样点序号,CH0(mV),CH1(mV),CH2(mV),CH3(mV)') "全通道隐藏时 CSV 不受影响的要求被破坏：$($csvLines[0]) / $($csvLines[1])"
    Write-Output 'PASS 全通道隐藏仅写出 CSV 并提示跳过'

    # ---- 5. existing PNG with the same name forces a conflict subdirectory ----------
    (Field $form modeCombo).SelectedIndex = 1
    Choose-Target $form 3
    $sentinel = Join-Path $dated (Png 3 4)
    $sentinelBytes = [Text.Encoding]::UTF8.GetBytes('round025-sentinel-png')
    [IO.File]::WriteAllBytes($sentinel, $sentinelBytes)
    $sentinelHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $sentinel).Hash
    (Field $form startButton).PerformClick()
    Pump
    PumpUntil {
        @(Get-ChildItem -LiteralPath $dated -Directory -Filter '本轮-*' -ErrorAction SilentlyContinue).Count -eq 1 -and
        (Field $form activeExports) -eq 0
    } 'PNG 同名冲突子目录'
    $conflict = @(Get-ChildItem -LiteralPath $dated -Directory -Filter '本轮-*')[0].FullName
    Check ((Get-FileHash -Algorithm SHA256 -LiteralPath $sentinel).Hash -eq $sentinelHash) '同名 PNG 被覆盖'
    Check (-not (Test-Path -LiteralPath (Join-Path $dated (Csv 3 4)))) '冲突时仍在日期目录写出了 CSV'
    Check (Test-Path -LiteralPath (Join-Path $conflict (Csv 3 4))) '冲突子目录缺少 CSV'
    Check (Test-Path -LiteralPath (Join-Path $conflict (Png 3 4))) '冲突子目录缺少 PNG'
    Check (@(Get-ChildItem -LiteralPath $conflict -File).Count -eq 3) "冲突子目录文件数异常：$(@(Get-ChildItem -LiteralPath $conflict -File).Name -join ',')"
    $conflictPng = [Round025Png]::Inspect((Join-Path $conflict (Png 3 4)))
    Check ($conflictPng.CornerMin -ge 245 -and $conflictPng.CornerMax -ge 245 -and $conflictPng.Ink -gt 1500) "冲突子目录 PNG 无效：$($conflictPng.Probe)"
    Check ((Field $form actionNote).Text.Contains($conflict)) '完成提示没有指向冲突子目录'
    Write-Output "PASS 同名 PNG 冲突进入 $([IO.Path]::GetFileName($conflict)) 且原文件保留"

    # ---- 6. switching PNG auto-save off writes CSV only -----------------------------
    $menuItem.Checked = $false
    Pump
    Choose-Target $form 4
    (Field $form startButton).PerformClick()
    Pump
    PumpUntil {
        (Test-Path -LiteralPath (Join-Path $dated (Csv 4 5))) -and
        (Field $form activeExports) -eq 0
    } '第 5 轮第 4 槽 CSV（仅 CSV）'
    Check (-not (Test-Path -LiteralPath (Join-Path $dated (Png 4 5)))) '关闭 PNG 自动保存后仍生成了 PNG'
    Check (@(Get-ChildItem -LiteralPath $dated -Directory -Filter '本轮-*').Count -eq 1) '关闭 PNG 后仍创建了冲突子目录'
    Check ($null -eq (Field $form lastAutoSaveSummaries)) '关闭 PNG 后仍保留了自动保存摘要'
    $note = (Field $form actionNote).Text
    Check ($note -match '自动保存导出 1 份 CSV（仅 CSV）' -and $note -notmatch 'PNG 0 张') "仅 CSV 提示不完整：$note"
    Write-Output 'PASS 关闭 PNG 自动保存后仅写 CSV'

    # ---- 7. registry persistence including missing-key default ----------------------
    $hiveName = 'Software\ArtCapture-Round025-' + [guid]::NewGuid().ToString('N')
    $hive = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($hiveName)
    $oldNoPrefs = $env:ARTCAPTURE_NO_PREFS
    try {
        if ([Round025Registry]::RegOverridePredefKey([IntPtr](-2147483647), $hive.Handle.DangerousGetHandle()) -ne 0) {
            throw '无法重定向 HKCU 供自动保存偏好测试'
        }
        $env:ARTCAPTURE_NO_PREFS = $null
        $session.Simulated = $false
        $autoDir = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'prefs')).FullName
        $null = Call $form SetAutoSaveDirectory @($autoDir)
        $auto.Checked = $true
        $menuItem.Checked = $false
        Call $form SaveAutoSavePreferences @()
        $prefs = $hive.OpenSubKey('Software\ArtCapture', $true)
        Check ($null -ne $prefs) 'AutoSavePng 未写入 HKCU\Software\ArtCapture'
        $stored = $prefs.GetValue('AutoSavePng')
        Check ($stored -eq 0) "AutoSavePng 未写入 0：$stored"
        # Re-arm the UI without persisting, then restore from the registry value 0.
        $env:ARTCAPTURE_NO_PREFS = '1'
        $menuItem.Checked = $true
        $form.GetType().GetField('autoSaveDirectory', $flags).SetValue($form, $null)
        $auto.Checked = $false
        $env:ARTCAPTURE_NO_PREFS = $null
        Call $form RestoreAutoSavePreferences @()
        Check (!$menuItem.Checked) 'AutoSavePng=0 未恢复为关闭'
        Check ((Field $form autoSaveDirectory) -eq $autoDir) '恢复 AutoSavePng=0 时清空了自动保存目录偏好'
        Check ($auto.Checked) 'AutoSavePng=0 时未同时恢复自动保存开关'
        $prefs.DeleteValue('AutoSavePng', $false)
        $env:ARTCAPTURE_NO_PREFS = '1'
        $menuItem.Checked = $false
        $env:ARTCAPTURE_NO_PREFS = $null
        Call $form RestoreAutoSavePreferences @()
        Check ($menuItem.Checked) '缺少 AutoSavePng 时未默认为开启'
        $menuItem.Checked = $true
        Call $form SaveAutoSavePreferences @()
        Check ($prefs.GetValue('AutoSaveEnabled') -eq 1 -and $prefs.GetValue('AutoSavePng') -eq 1) '自动保存偏好未一并写入'
        $auto.Checked = $false
        Call $form RestoreAutoSavePreferences @()
        Check ($auto.Checked -and $menuItem.Checked) '自动保存开关与 PNG 开关未能一起恢复'
        Write-Output 'PASS 菜单项与 AutoSavePng 注册表持久化（含缺省为 1）'
    } finally {
        [void][Round025Registry]::RegOverridePredefKey([IntPtr](-2147483647), [IntPtr]::Zero)
        $hive.Dispose()
        try { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($hiveName) } catch { }
        $env:ARTCAPTURE_NO_PREFS = $oldNoPrefs
        $session.Simulated = $true
        $menuItem.Checked = $false
    }

    $failed = $false
    Write-Output "ROUND 025 OK evidence=$evidence"
} finally {
    if ($form) { $form.Dispose() }
    if (!$failed) { try { $temp.Delete($true) } catch { } }
    else { Write-Output "ROUND 025 现场保留：$($temp.FullName)" }
}
