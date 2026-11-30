param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),
    [string]$Output = (Join-Path $PSScriptRoot '..\build\compare')
)
$ErrorActionPreference = 'Stop'
$env:ARTCAPTURE_NO_PREFS = '1'
. (Join-Path $PSScriptRoot 'card-header-stage.ps1')
. (Join-Path $PSScriptRoot 'compact-axis.ps1')
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$private = [Reflection.BindingFlags]'Instance,NonPublic'
function Field($control, $name) { ,$control.GetType().GetField($name,$private).GetValue($control) }
function Call($control,$name,[object[]]$values) { $control.GetType().GetMethod($name,$private).Invoke($control,$values) }
function BoundsOnScreen($control) { $control.RectangleToScreen($control.ClientRectangle) }
function Px([int]$number) { $form.GetType().GetMethod('Px',$private).Invoke($form,@($number)) }
function Check([bool]$ok, [string]$message) { if (!$ok) { $errors.Add($message) } }
function ResizeWindow([int]$width, [int]$height) {
    $form.ClientSize = [Drawing.Size]::new($width,$height)
    [Windows.Forms.Application]::DoEvents()
}
function SwitchView {
    $form.Controls.Find('compareView',$true)[0].PerformClick()
    [Windows.Forms.Application]::DoEvents()
}
function Test-SettingsHint([bool]$sidebar) {
    $hint = Field $form modeHint
    Check ($hint.Text -ceq '一次开始后，全部在用卡分别按各自的触发条件等待。') '模式说明原文改变'
    if (!$sidebar) {
        Check ($hint.Font.SizeInPoints -eq 9 -and $hint.Parent.Font.SizeInPoints -eq 10.5) '全宽设置页未使用 9pt 说明和 10.5pt 正文层级'
        return
    }
    $natural = $hint.GetPreferredSize([Drawing.Size]::Empty)
    $constrained = $hint.GetPreferredSize([Drawing.Size]::new($hint.Width,0))
    Check ($hint.Font.SizeInPoints -eq 9 -and $natural.Width -le $hint.Width -and
        $constrained.Height -eq $natural.Height -and $hint.Height -le $natural.Height + (Px 2)) "$($form.ClientSize.Width)px 侧栏模式说明没有完整排成单行"
}

function Test-CardGroupDividers {
    $button = Field $form themeButton
    $themeField = $asm.GetType('ArtCapture.UiTheme').GetField('Current')
    $originalTheme = $themeField.GetValue($null)
    try {
        foreach ($pass in 1,2) {
            $divider = $themeField.GetValue($null).Divider.ToArgb()
            $expectedColumn = $null
            foreach ($row in $rows) {
                $identity = Field $row top
                $editors = Field $row bottom
                $bitmap = [Drawing.Bitmap]::new($row.Width,$row.Height)
                try {
                    $row.DrawToBitmap($bitmap,$row.ClientRectangle)
                    $middle = [int]($row.Height / 2)
                    $lines = @(for ($x=$identity.Right; $x -lt $editors.Left; $x++) {
                        if ($bitmap.GetPixel($x,$middle).ToArgb() -eq $divider -and
                            $bitmap.GetPixel($x,$middle-3).ToArgb() -eq $divider -and
                            $bitmap.GetPixel($x,$middle+3).ToArgb() -eq $divider) { $x }
                    })
                    Check ($lines.Count -eq 1) "$($row.Name) 单行身份区与参数区之间缺少 1px 主题分隔线"
                    if ($lines.Count -eq 1) {
                        if ($null -eq $expectedColumn) { $expectedColumn = $lines[0] }
                        Check ($expectedColumn -eq $lines[0]) "$($row.Name) 的单行分隔列未对齐"
                    }
                } finally { $bitmap.Dispose() }
            }
            if ($pass -eq 1) { $button.PerformClick(); [Windows.Forms.Application]::DoEvents() }
        }
    } finally {
        if ($themeField.GetValue($null) -ne $originalTheme) { $button.PerformClick(); [Windows.Forms.Application]::DoEvents() }
    }
}
function Test-SidebarEditors {
    $sidebarWidth = $workScroll.Width
    $rate = Field $form sampleRate
    Check ($rate.Width -ge (Px 126)) "宽 $sidebarWidth 的侧栏采样率输入框过窄"
    $unit=Field $form sampleRateUnit
    $savedUnit=$unit.SelectedItem
    $savedHz=Call $form CurrentSampleRateHertz @()
    try {
        $unit.SelectedItem='Hz'
        Call $form SetSampleRateHertz @([int]100000000)
        $edit=@($rate.Controls | Where-Object {$_ -is [Windows.Forms.TextBox]})[0]
        $ink=[Windows.Forms.TextRenderer]::MeasureText('100000000',$edit.Font).Width
        Check ($edit.Text -eq '100000000' -and $ink -le $edit.Width) '侧栏 Hz 的九位输入裁切'
        $numbers=Field $form numbers
        $right=$rate.Parent.Left+$unit.Right
        Check ($right -le $numbers.Width) '侧栏频率单位超出表单'
        foreach ($name in 'totalPoints','preTrigger','triggerWait') {
            $editor=Field $form $name
            Check (($editor.Parent.Left+$editor.Right) -eq $right) "侧栏 $name 与单位框右边缘未对齐"
        }
    } finally {
        $unit.SelectedItem=$savedUnit
        Call $form SetSampleRateHertz @([int]$savedHz)
    }
    try { Assert-CardHeader $form } catch { $errors.Add($_.Exception.Message) }
    foreach ($row in $rows) {
        $lines = 0
        foreach ($band in @((Field $row top),(Field $row bottom))) {
            $lastTop = -100
            foreach ($top in @($band.Controls | Where-Object Visible | ForEach-Object Top | Sort-Object -Unique)) {
                if ($top - $lastTop -gt $row.Font.Height / 2) { $lines++; $lastTop = $top }
            }
            foreach ($item in $band.Controls) {
                if ($item.Visible) {
                    Check ($band.ClientRectangle.Contains($item.Bounds)) "宽 $sidebarWidth 的侧栏 $($row.Name) 参数越界"
                }
            }
        }
        Check ($lines -le 4) "宽 $sidebarWidth 的侧栏 $($row.Name) 占 $lines 行，超过四行"
    }
}
function Test-SidebarDivider {
    ResizeWindow 1680 900
    $divider = $form.Controls.Find('sidebarDivider',$true) | Select-Object -First 1
    Check ($null -ne $divider) '缺少侧栏拖动分隔条'
    if (!$divider) { return }
    $initial = $workScroll.Width
    Check ($initial -ge (Px 326) -and $initial -le (Px 346)) '宽屏默认侧栏宽度超出范围'
    Check ($divider.Visible -and $divider.Width -eq (Px 5)) '宽屏侧栏未显示 5px 分隔条'
    $palette = $asm.GetType('ArtCapture.UiTheme').GetField('Current').GetValue($null)
    function Check-DividerPaint([bool]$active) {
        $image = [Drawing.Bitmap]::new($divider.Width,$divider.Height)
        try {
            $divider.DrawToBitmap($image,$divider.ClientRectangle)
            $x = [int][Math]::Floor($divider.Width/2)
            $ink = if ($active) { $palette.Primary } else { $palette.Divider }
            Check ($image.GetPixel($x,2).ToArgb() -eq $ink.ToArgb()) "分隔条颜色未反映悬停/拖动状态 $active"
            if ($active) {
                $bands = 0; $previous = $false
                for ($y=0; $y -lt $divider.Height; $y++) {
                    $dot = $image.GetPixel($x-1,$y).ToArgb() -eq $ink.ToArgb() -or $image.GetPixel($x+1,$y).ToArgb() -eq $ink.ToArgb()
                    if ($dot -and !$previous) { $bands++ }
                    $previous = $dot
                }
                Check ($bands -eq 3) '分隔条高亮时没有三个独立握把圆点'
            }
        } finally { $image.Dispose() }
    }
    [Windows.Forms.Control].GetMethod('OnMouseEnter',$private).Invoke($divider,@([EventArgs]::Empty))
    Check-DividerPaint $true
    [Windows.Forms.Control].GetMethod('OnMouseLeave',$private).Invoke($divider,@([EventArgs]::Empty))
    Check-DividerPaint $false
    foreach ($limit in 440,316) {
        $destination = if ($limit -eq 440) { Px 660 } else { Px -660 }
        foreach ($event in 'MouseDown','MouseMove','MouseUp') {
            $x = if ($event -eq 'MouseDown') { 2 } else { $destination }
            $mouse = [Windows.Forms.MouseEventArgs]::new('Left',1,$x,10,0)
            [Windows.Forms.Control].GetMethod("On$event",$private).Invoke($divider,@($mouse))
            if ($limit -eq 440 -and $event -eq 'MouseDown') { Check-DividerPaint $true }
        }
        [Windows.Forms.Application]::DoEvents()
        Check ($workScroll.Width -eq (Px $limit)) "侧栏拖动没有钳位至 $limit，实际 $($workScroll.Width)"
        Check (!$divider.Capture) '侧栏拖动完成后仍捕获鼠标'
        if ($limit -eq 316) { Test-SidebarEditors }
        if ($limit -eq 440) {
            ResizeWindow 840 700
            if (!$workScroll.Visible) { (Field $form settingsButton).PerformClick(); [Windows.Forms.Application]::DoEvents() }
            Check ($workScroll.Visible -and $plotScroll.Visible -and $plotScroll.Width -ge (Px 460)) '840×700 保留侧栏时波形视区不足 460px'
            ResizeWindow 1680 900
            Check ($workScroll.Width -eq (Px 440)) '重新加宽窗口没有恢复用户设置的 440px 侧栏'
            $form.GetType().GetField('showSidebar',$private).SetValue($form,$null)
        }
    }
    # WinForms raises DoubleClick followed by MouseDoubleClick on the second click.
    [Windows.Forms.Control].GetMethod('OnDoubleClick',$private).Invoke($divider,@([EventArgs]::Empty))
    $doubleClick = [Windows.Forms.MouseEventArgs]::new('Left',2,2,10,0)
    [Windows.Forms.Control].GetMethod('OnMouseDoubleClick',$private).Invoke($divider,@($doubleClick))
    [Windows.Forms.Application]::DoEvents()
    Check ($workScroll.Width -eq $initial) '双击分隔条未恢复响应式默认宽度'
}

function Test-AllChannelHeaders {
    ResizeWindow 1680 900
    foreach ($channel in 0..7) { $form.Controls.Find("channel$channel",$true)[0].Checked = $true }
    (Field $form startButton).PerformClick()
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        [Windows.Forms.Application]::DoEvents()
        $cards = @((Field $form plotHost).Controls | Where-Object { $_.ShownRecord.Channels.Count -eq 8 })
        if ($cards.Count -eq 5) { break }
        if ($timer.Elapsed.TotalSeconds -gt 20) { throw '等待五卡八通道模拟轮次超时' }
        Start-Sleep -Milliseconds 15
    } while ($true)
    foreach ($window in @(@(1200,700,90),@(1680,900,130))) {
        ResizeWindow $window[0] $window[1]
        $label = "$($window[0])×$($window[1]) 八通道"
        Check (!$plotScroll.VerticalScroll.Visible) "$label 应完整显示五张卡"
        foreach ($card in $cards) {
            $heading = Field $card heading
            $tools = Field $card tools
            $legend = Field $card legend
            $caption = Field $card title
            $stats = Field $card statLabel
            Check ($heading.Height -le $tools.Height+2) "$label $($card.Name) 图头换行（图头 $($heading.Size)，工具 $($tools.Bounds)，图例 $($legend.Bounds)，标题 $($caption.Width)，统计 $($stats.Text)）"
            Check ((Field $card canvas).Height -ge (Px $window[2])) "$label $($card.Name) 画布低于 $($window[2])"
            Check ($caption.Visible -and $stats.Visible) "$label $($card.Name) 标题或统计被隐藏"
            Check ($caption.Width -ge ([Windows.Forms.TextRenderer]::MeasureText($caption.DisplayCaption,$caption.Font).Width+$caption.Padding.Horizontal)) "$label $($card.Name) 标题文字裁切"
            Check (@($legend.Controls | Where-Object Visible).Count -eq 8) "$label $($card.Name) 未显示八个通道胶囊"
            $readBox = Field $card readBox
            $reference = $readBox.Parent.RectangleToScreen($readBox.Bounds)
            $faces = @($caption,$stats,(Field $card focusButton)) + @($legend.Controls) + @($tools.Controls)
            foreach ($face in $faces) {
                $box = $face.Parent.RectangleToScreen($face.Bounds)
                Check (($box.Height -eq $reference.Height) -and ($box.Top -eq $reference.Top)) "$label $($card.Name) 图头 $($face.Text) 顶边/高度为 $($box.Top)/$($box.Height)，读取框为 $($reference.Top)/$($reference.Height)"
            }
            foreach ($parent in $heading,$tools,$legend) {
                $visible = @($parent.Controls | Where-Object Visible)
                for ($i=0; $i -lt $visible.Count; $i++) {
                    $child = $visible[$i]
                    Check ($parent.ClientRectangle.Contains($child.Bounds)) "$label $($card.Name) $($child.Name) 越界"
                    for ($j=0; $j -lt $i; $j++) {
                        Check (!$child.Bounds.IntersectsWith($visible[$j].Bounds)) "$label $($card.Name) $($child.Name) 与 $($visible[$j].Name) 重叠"
                    }
                }
            }
        }
    }
    SwitchView
    try {
        $strip = Field (Field $form overlay) strip
        $height = $strip.Controls[0].Height
        Check ($height -ge (Px 24) -and $height -le (Px 28)) '叠加视图通道按钮高度不协调'
        foreach ($face in $strip.Controls) {
            Check ($face.Height -eq $height) "叠加视图 $($face.Text) 高度 $($face.Height) 与通道按钮高度 $height 不一致"
        }
    } finally { SwitchView }
}

$errors = [Collections.Generic.List[string]]::new()
$metrics = [Collections.Generic.List[object]]::new()
[void](New-Item -ItemType Directory -Force $Output)
$request = [Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'),$true)
$request.Simulate = $true
$request.Cards = 5
$request.SimStepMs = 20
$request.SimLastMs = 50
$request.InitialPoints = 1000
$request.InitialPreTrigger = 250
$session = $asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($request))
$form = [Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session))
try {
    $form.StartPosition = 'Manual'
    $form.ShowInTaskbar = $false
    $form.Location = [Drawing.Point]::new(-4000,0)
    $form.Show()
    ResizeWindow 1200 700
    $workScroll = Field $form workScroll
    $viewport = BoundsOnScreen $workScroll
    $rows = Field $form rows
    Check ($rows.Count -eq 5) '全宽设置页必须包含五张卡'
    foreach ($row in $rows) {
        $top = Field $row top
        $bottom = Field $row bottom
        $centers = @(
            foreach ($band in @($top,$bottom)) {
                foreach ($child in $band.Controls) {
                    if ($child.Visible) {
                        $rect = BoundsOnScreen $child
                        Check ((BoundsOnScreen $row).Contains($rect)) "$($row.Name) 子控件越界 $($child.Name)"
                        $rect.Top + [int]($rect.Height/2)
                    }
                }
            }
        ) | Measure-Object -Minimum -Maximum
        Check (($centers.Maximum - $centers.Minimum) -lt $row.Font.Height) "1200×700 $($row.Name) 卡信息和参数未排成同一行"
        Check ($viewport.Contains((BoundsOnScreen $row))) "1200×700 $($row.Name) 未完整显示在设置区内"
    }
    Check (!$workScroll.VerticalScroll.Visible) '1200×700 全宽设置默认需要滚动'
    Test-SettingsHint $false
    Test-CardGroupDividers
    $form.Controls.Find('channel2',$true)[0].Checked = $true
    if ((($form.Controls.Find('channel0',$true)[0].Checked) -and $form.Controls.Find('channel1',$true)[0].Checked -and
        $form.Controls.Find('channel3',$true)[0].Checked -and !$form.Controls.Find('channel4',$true)[0].Checked) -ne $true) {
        throw 'CH2 did not select the four-channel SDK mode'
    }
    (Field $form startButton).PerformClick()
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ((Field $form waveFrames).Count -ne 5) {
        if ($timer.Elapsed.TotalSeconds -gt 20) { throw '等待五张模拟卡采集超时' }
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 15
    }
    $frames = (Field $form plotHost).Controls
    $plotScroll = Field $form plotScroll
    $overlay = Field $form overlay
    foreach ($size in @(@(1680,900),@(1440,860),@(1200,700),@(1120,720),@(760,600),@(550,490))) {
        ResizeWindow $size[0] $size[1]
        $width = $size[0]
        $label = "$($size[0])×$($size[1])"
        $sidebar = $workScroll.Visible
        Check ($sidebar -eq ($width -ge 1440)) "$label 侧栏默认显示状态异常"
        if ($sidebar) { Test-SidebarEditors; Test-SettingsHint $true }
        $viewport = BoundsOnScreen $plotScroll
        $total = 0; $visible = 0; $canvasPixels = 0; $minHeight = [int]::MaxValue
        foreach ($frame in $frames) {
            $canvas = Field $frame canvas
            $area = $frame.GetType().GetMethod('PlotArea',$private).Invoke($frame,@())
            if ($frame -eq $frames[0]) { $firstCanvas = $canvas.ClientSize; $firstArea = $area }
            $minHeight = [Math]::Min($minHeight,$canvas.ClientSize.Height)
            $canvasPixels += $canvas.ClientSize.Width * $canvas.ClientSize.Height
            $total += $area.Width * $area.Height
            $clip = [Drawing.Rectangle]::Intersect($viewport,$canvas.RectangleToScreen($area))
            $visible += $clip.Width * $clip.Height
            if ($width -eq 1680) {
                Check ($area.Left -le (Px 64)) "$label $($frame.Name) 纵轴左侧预留 $($area.Left) 超过 64"
            }
            foreach ($group in @((Field $frame tools),(Field $frame legend))) {
                foreach ($child in $group.Controls) {
                    if ($child.Visible) {
                        Check ($group.ClientRectangle.Contains($child.Bounds)) "$label $($frame.Name) 的 $($child.Name) 超出 $($group.Name)"
                    }
                }
            }
        }
        if ($width -eq 1680) {
            Check ($minHeight -ge (Px 130)) "$label 最小画布高度 $minHeight 小于 130"
            Check (!$plotScroll.VerticalScroll.Visible) "$label 五卡对照出现纵向滚动"
        }
        if ($width -eq 1200) {
            Check ($minHeight -ge (Px 90)) "$label 最小画布高度 $minHeight 小于 90"
            Test-MillivoltLabels $frames $Output
        }
        if ($width -lt 800) { Check ($minHeight -ge (Px 96)) "$label 最小画布高度 $minHeight 小于 96" }
        $scrolled = $plotScroll.VerticalScroll.Visible
        SwitchView
        Check ($overlay.Visible) "$label 未切换到叠加视图"
        $overlayArea = $overlay.GetType().GetProperty('Area',$private).GetValue($overlay,$null)
        Check ($overlay.ClientRectangle.Contains($overlayArea)) "$label 叠加绘图区越界"
        $metrics.Add([pscustomobject][ordered]@{
            Resolution = $label; Dpi = $form.DeviceDpi; Sidebar = $sidebar; VerticalScroll = $scrolled
            CanvasWidth = $firstCanvas.Width; CanvasHeight = $firstCanvas.Height; MinimumCanvasHeight = $minHeight
            PlotLeft = $firstArea.Left; PlotWidth = $firstArea.Width; PlotHeight = $firstArea.Height
            FiveCanvasPixels = $canvasPixels; FivePlotPixels = $total; VisiblePlotPixels = $visible
            OverlayWidth = $overlayArea.Width; OverlayHeight = $overlayArea.Height
            OverlayPixels = $overlayArea.Width * $overlayArea.Height
        })
        SwitchView
    }
    Test-SidebarDivider
    $report = Join-Path $Output 'compact-layout.csv'
    $metrics | Export-Csv -NoTypeInformation -Encoding UTF8 -LiteralPath $report
    Test-AllChannelHeaders
    ResizeWindow 550 490
    (Field $form settingsButton).PerformClick()
    [Windows.Forms.Application]::DoEvents()
    Check ($workScroll.Visible) '未切回全宽设置页'
    Test-SettingsHint $false
    if ($errors.Count) { throw ($errors -join [Environment]::NewLine) }
    Write-Output "COMPACT LAYOUT OK $report"
} finally {
    $form.Dispose()
}
