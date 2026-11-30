param([string]$Exe=(Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),
      [string]$Output=(Join-Path $PSScriptRoot '..\build\compare'), [switch]$HardwareLayout)
$ErrorActionPreference='Stop'
$env:ARTCAPTURE_NO_PREFS='1'
. (Join-Path $PSScriptRoot 'refinement-layout.ps1')
. (Join-Path $PSScriptRoot 'refinement-interaction.ps1')
. (Join-Path $PSScriptRoot 'multi-read-stage.ps1')
. (Join-Path $PSScriptRoot 'refinement-plots.ps1')
. (Join-Path $PSScriptRoot 'compact-axis.ps1')
. (Join-Path $PSScriptRoot 'card-header-stage.ps1')
. (Join-Path $PSScriptRoot 'card-edits-stage.ps1')
. (Join-Path $PSScriptRoot 'channel-brush-stage.ps1')
powershell -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'disabled-appearance-stage.ps1') -Exe $Exe
if($LASTEXITCODE){throw '关闭与禁用态主题验收失败'}
powershell -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'view-preferences-stage.ps1') -Exe $Exe
if($LASTEXITCODE){throw '视图偏好与分组验收失败'}
powershell -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'compact-layout-stage.ps1') -Exe $Exe -Output $Output
if($LASTEXITCODE){throw '紧凑布局与画布面积验收失败'}
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$req=[Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'),$true)
$req.Simulate=$true
$req.Cards=5
$req.SimStepMs=20
$req.SimLastMs=50
$req.InitialPoints=1000
$req.InitialPreTrigger=250
$session=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($req))
$form=[Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session))
$private=[Reflection.BindingFlags]'Instance,NonPublic'
function Field($c,$n){,$c.GetType().GetField($n,$private).GetValue($c)}
function Call($c,$n,[object[]]$arglist){$c.GetType().GetMethod($n,$private).Invoke($c,$arglist)}
function Pump{[Windows.Forms.Application]::DoEvents()}
function Click($id){$form.Controls.Find($id,$true)[0].PerformClick();Pump}
function Until($predicate){$sw=[Diagnostics.Stopwatch]::StartNew();while(-not (& $predicate)){if($sw.Elapsed.TotalSeconds -gt 20){throw ("等待界面超时 "+(Get-PSCallStack|Out-String)+" 状态 "+(Field $form actionNote).Text+" 导出数 "+(Field $form activeExports))};Pump;Start-Sleep -Milliseconds 20}}
function Shot($name,$window=$form){
    $bmp=New-Object Drawing.Bitmap $window.Width,$window.Height
    try{$window.DrawToBitmap($bmp,[Drawing.Rectangle]::new(0,0,$bmp.Width,$bmp.Height));$bmp.Save((Join-Path $Output "$name.png"),[Drawing.Imaging.ImageFormat]::Png)}finally{$bmp.Dispose()}
}
function SavePng($button,$name,$w,$h){
    $env:ARTCAPTURE_PNG_EXPORT_PATH=Join-Path $Output "$name.png"
    Write-Output "PNG $name 开始";Click $button
    Until {(Field $form activeExports) -eq 0};Write-Output "PNG $name 完成"
    if((Field $form actionNote).Text -ne ('已导出 '+$env:ARTCAPTURE_PNG_EXPORT_PATH)){throw ('未完成导出 '+(Field $form actionNote).Text)}
    $im=[Drawing.Image]::FromFile($env:ARTCAPTURE_PNG_EXPORT_PATH)
    try{if ($im.Width -ne $w -or $im.Height -ne $h){throw "PNG尺寸异常 $name"}}finally{$im.Dispose()}
}
[void](New-Item -ItemType Directory -Force $Output)
$Output=(Resolve-Path $Output).Path
$oldPath=$env:ARTCAPTURE_PNG_EXPORT_PATH
$oldCsvDir=$env:ARTCAPTURE_EXPORT_DIR
try{
    $env:ARTCAPTURE_EXPORT_DIR=$null
    if($HardwareLayout){
        $realReq=[Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'),$true)
        $realSession=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($realReq))
        $realForm=[Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($realSession))
        try{
            $realForm.Show();$realForm.ClientSize=[Drawing.Size]::new(1120,720);Pump
            Assert-ResourceLayout $realForm
            Assert-CardHeader $realForm
            Shot 'hardware-1120x720' $realForm
        }finally{$realForm.Dispose()}
    }
    $form.Show();Pump
    $form.ClientSize=[Drawing.Size]::new(1200,700);Pump
    Assert-CardHeader $form
    Shot 'settings-light'
    Test-ChannelBrush $false
    $rows=Field $form rows
    Test-LinkedCardEdits
    (Field $rows[0] rangeBox).SelectedIndex=1
    (Field $rows[0] thresholdBox).Value=125
    Click 'syncCards'
    if((Field $rows[2] thresholdBox).Value -ne 125 -or (Field $rows[1] rangeBox).SelectedIndex -ne 0 -or (Field $rows[1] thresholdBox).Value -ne 0){throw '兼容量程或触发参数同步错误'}
    (Field $rows[0] rangeBox).SelectedIndex=0
    (Field $rows[0] thresholdBox).Value=0
    Click 'syncCards'
    (Field $form detailsButton).PerformClick();Pump
    if((Field $form detailsPanel).Height -eq 0){throw '运行明细未展开'}
    (Field $form detailsButton).PerformClick();Pump
    if((Field $form detailsPanel).Height -ne 0){throw '运行明细未收起'}
    $form.Controls.Find('channel2',$true)[0].Checked=$true
    if ((($form.Controls.Find('channel0',$true)[0].Checked) -and $form.Controls.Find('channel1',$true)[0].Checked -and
        $form.Controls.Find('channel3',$true)[0].Checked -and !$form.Controls.Find('channel4',$true)[0].Checked) -ne $true) {
        throw 'CH2 did not select the four-channel SDK mode'
    }
    # The time-axis fixtures below expect one microsecond per sample.
    Call $form SetSampleRateHertz @([int]1000000)
    (Field $form startButton).PerformClick()
    Until {(Field $form waveFrames).Count -eq 5}
    $frames=@((Field $form plotHost).Controls)
    # Known synthetic signals with card-dependent gain and delay make overlaid traces distinguishable.
    foreach($f in $frames){
        $r=$f.ShownRecord
        $r.ModeName='模拟 · 五卡独立触发'
        for($j=0;$j -lt $r.Channels.Count;$j++){
            for($i=0;$i -lt $r.TotalPoints;$i++){
                $x=($i-$r.PreTriggerPoints-5*$r.CardIndex)*0.019
                $r.Samples[$j][$i]=(270+39*$r.CardIndex)*[Math]::Sin($x+$j)*[Math]::Exp(-[Math]::Abs($x)*0.085)+($r.CardIndex-3)*45
            }
        }
        $f.ShowRecord($r)
    }
    $first=$frames[0];$form.ClientSize=[Drawing.Size]::new(1680,900);Pump
    Test-CardHeaderSizes $form
    Test-ChannelBrush $true
    Test-MultiRead
    Test-VerticalReadKeys
    Test-FrameGestures
    $canvas=Field $first canvas
    $area=Call $first PlotArea @()
    $point=[Drawing.Point]::new($area.Left+[int]($area.Width*0.48),$area.Top+8)
    if(-not $first.WheelAt($canvas.PointToScreen($point),120) -or $first.Last -ge 999){throw '滚轮缩放失败'}
    $before=$first.First
    $ev=[Windows.Forms.MouseEventArgs]::new('Left',1,$point.X,$point.Y,0)
    Call $first OnCanvasDown @($canvas,$ev)
    $ev=[Windows.Forms.MouseEventArgs]::new('Left',1,$point.X+50,$point.Y,0)
    Call $first OnCanvasMove @($canvas,$ev);Call $first OnCanvasUp @($canvas,$ev)
    if($first.First -ge $before -or $frames[4].First -ne $first.First){throw '平移联动失败'}
    Call $first OnCanvasDown @($canvas,$ev)
    $first.GetType().GetField('selecting',$private).SetValue($first,$true)
    $end=[Windows.Forms.MouseEventArgs]::new('Left',1,$point.X+180,$point.Y,0)
    Call $first OnCanvasMove @($canvas,$end);Call $first OnCanvasUp @($canvas,$end)
    if($first.Last-$first.First -ge 500){throw '框选区间未生效'}
    Click 'resetViews';Click 'zoomIn1'
    foreach($f in $frames){if($f.First -ne $first.First -or $f.Last -ne $first.Last -or $f.Last -ge 999){throw '缩放联动失败'}}
    Click 'linkZoom';Click 'zoomIn1'
    if($frames[1].First -eq $first.First){throw '独立缩放失败'}
    Click 'linkZoom';Click 'resetViews';Click 'verticalAxis'
    foreach($f in $frames){if($f.AxisMin -ne $first.AxisMin -or $null -eq $f.AxisMin){throw '纵轴统一失败'}}
    Click 'verticalAxis'
    if($first.AxisMax -ne 1000){throw '按量程缩放失败'}
    Click 'verticalAxis';Click 'xAxis'
    if($first.Snapshot().XLabel(250) -ne '0 s' -or $first.Snapshot().XLabel(249) -notmatch '^-1 µs$'){throw '相对触发时间错误'}
    Click 'triggerLines'
    if($first.Snapshot().TriggerLines){throw '触发线未关闭'}
    Click 'triggerLines'
    $area=Call $first PlotArea @()
    $canvas=Field $first canvas
    $ev=[Windows.Forms.MouseEventArgs]::new('Left',1,$area.Left+[int]($area.Width/2),$area.Top+2,0)
    Call $first OnCanvasDown @($canvas,$ev);Call $first OnCanvasUp @($canvas,$ev)
    if((Field $frames[4] cursorSample) -ne (Field $first cursorSample)){throw '光标未联动'}
    Call $form SetReference @([int]250,$first)
    foreach($f in $frames){
        if($f.ReferenceVoltage -ne $f.CursorVoltage(250) -or $f.ReferenceSeconds -ne $f.CursorSeconds(250)){throw '参考点没有使用本卡数据'}
    }
    $readBox=Field $frames[1] readBox
    $readBox.SelectedIndex=1;Pump
    $r=$frames[1].ShownRecord
    $extent=$r.Samples[1] | Measure-Object -Minimum -Maximum
    $expected=($extent.Maximum-$extent.Minimum).ToString('0.###',[Globalization.CultureInfo]::InvariantCulture)
    if((Field $frames[1] statLabel).Text -notlike "*Vpp $expected mV" -or $frames[1].ReferenceVoltage -ne $r.Samples[1][250]){throw '切换读取通道后统计或参考点错误'}
    $readBox.SelectedIndex=0;Pump
    $ev=[Windows.Forms.MouseEventArgs]::new('None',0,$area.Left+[int]($area.Width*0.7),$area.Top+2,0)
    Call $first OnCanvasMove @($canvas,$ev)
    if((Field $form delta).Text -notmatch 'ΔN.*Δt.*ΔV'){throw 'A/B 读数缺失'}
    Test-CursorRoles
    Test-GestureRendering
    Test-XAxisTicks
    Shot 'cursor-ab'
    $form.ClientSize=[Drawing.Size]::new(1440,860);Pump
    (Field $form detailsButton).PerformClick();Pump
    $area=Call $first PlotArea @()
    $ev=[Windows.Forms.MouseEventArgs]::new('None',0,$area.Left+[int]($area.Width*0.55),$area.Top+3,0)
    Call $first OnCanvasMove @($canvas,$ev);Pump
    $bar=Field $form compareBar
    $ab=Field $form delta
    if($ab.Top -gt $bar.Controls[0].Bottom -or $ab.Right -gt $bar.ClientSize.Width){throw '1440 A/B 读数折行或越界'}
    Shot '1440-ab-details'
    $on=New-Object Drawing.Bitmap $canvas.Width,$canvas.Height
    $off=New-Object Drawing.Bitmap $canvas.Width,$canvas.Height
    try{
        $rect=$canvas.ClientRectangle
        $canvas.DrawToBitmap($on,$rect)
        Call $first OnCanvasLeave @($canvas,[EventArgs]::Empty);Pump
        $canvas.DrawToBitmap($off,$rect)
        foreach($band in @([Drawing.Rectangle]::FromLTRB(0,$area.Bottom+2,$rect.Right,$rect.Bottom),
                            [Drawing.Rectangle]::FromLTRB(0,0,$area.Left-2,$rect.Bottom))){
            for($y=$band.Top;$y -lt $band.Bottom;$y++){
                for($x=$band.Left;$x -lt $band.Right;$x++){
                    if($on.GetPixel($x,$y) -ne $off.GetPixel($x,$y)){throw "光标遮挡坐标轴 ($x,$y)"}
                }
            }
        }
    }finally{$on.Dispose();$off.Dispose()}
    (Field $form detailsButton).PerformClick();Pump
    $rate=Field $form sampleRate
    $savedRate=Call $form CurrentSampleRateHertz @()
    $unit=Field $form sampleRateUnit
    $unit.SelectedItem='Hz'
    Call $form SetSampleRateHertz @([int]100000000)
    Pump
    $card=$rows[0]
    $lineCount=0
    foreach($name in 'top','bottom'){
        $lastTop=-100
        foreach($y in @((Field $card $name).Controls|Where-Object Visible|ForEach-Object Top|Sort-Object -Unique)){
            if($y-$lastTop -gt $card.Font.Height/2){$lineCount++;$lastTop=$y}
        }
    }
    Write-Output "侧栏宽 $((Field $form workScroll).Width)，卡行数 $lineCount，输入宽 $($rate.Width)"
    if($lineCount -gt 4 -or $rate.Width -lt 126){throw '采集卡行未压缩到四行或采样率输入框过窄'}
    Shot '1440-sidebar-100MHz'
    $unit.SelectedItem='MHz';Pump
    if($rate.Value -ne 100 -or $unit.Right -gt $unit.Parent.ClientSize.Width){throw 'MHz 单位或频率值裁切'}
    foreach($f in $frames){
        $label=Field $f title
        $measured=[Windows.Forms.TextRenderer]::MeasureText($label.DisplayCaption,$label.Font).Width+$label.Padding.Horizontal
        if($label.Text -notmatch '^第\d+张卡  第\d+轮' -or $label.DisplayCaption -notmatch '模拟槽\d+$'){throw "标题丢失卡号、轮次或槽位：$($label.DisplayCaption)"}
        if($measured -gt $label.Width -or (Field $f heading).Height -gt (Field $f tools).Height+2){throw "1440 标题裁切或折行 $($label.Text) $measured/$($label.Width)"}
    }
    Call $form SetSampleRateHertz @([int]$savedRate)
    Call $first OnCanvasLeave @($canvas,[EventArgs]::Empty);Click 'resetViews'
    foreach($theme in 'light','dark'){
        if($theme -eq 'dark'){(Field $form themeButton).PerformClick();Pump}
        foreach($shape in @(@(1680,900),@(1200,700),@(1120,720),@(760,600),@(550,490))){
            $form.ClientSize=[Drawing.Size]::new($shape[0],$shape[1]);Pump
            $actions=Field $form toolbarActions
            $target=Field $form targetCombo
            if($target.Bounds.IntersectsWith($actions.Bounds) -or $actions.Left -lt 0){throw '工具栏控件重叠'}
            if($shape[0] -eq 1120 -and $actions.Top -gt $target.Bottom){throw '1120 工具栏提前折行'}
            if(@($frames|ForEach-Object CompactStats|Sort-Object -Unique).Count -ne 1){throw '多卡统计密度不一致'}
            foreach($f in $frames){
                $badge=Field $f statLabel
                if(-not $badge.Visible -or ($f.CompactStats -and $badge.Text -notmatch '^Vpp ')){throw '多卡统计徽章不可见或格式不一致'}
            }
            if($shape[0] -eq 1680){
                $badge=Field $first statLabel
                if(-not $badge.Visible -or $badge.Text -notmatch 'Vpp' -or $badge.Left -lt (Field $first title).Right){throw '宽屏统计角标缺失或与卡标题重叠'}
                if($theme -eq 'dark'){
                    $boxes=@((Field $form modeCombo),(Field $form targetCombo))
                    foreach($row in $rows){
                        foreach($id in 'modelBox','rangeBox','sourceBox','channelBox','edgeBox'){$boxes+=Field $row $id}
                    }
                    foreach($f in $frames){$boxes+=Field $f readBox}
                    foreach($box in $boxes){
                        if($box -isnot [Windows.Forms.ComboBox]){throw '原生下拉框类型被替换'}
                        $sidebar=Field $form workScroll
                        if($sidebar.Contains($box)){$sidebar.ScrollControlIntoView($box);Pump}
                        $bmp=New-Object Drawing.Bitmap $box.Width,$box.Height
                        try{
                            $box.DrawToBitmap($bmp,[Drawing.Rectangle]::new(0,0,$bmp.Width,$bmp.Height))
                            $themeColors=$asm.GetType('ArtCapture.UiTheme').GetField('Current').GetValue($null)
                            $expected=if($box.Enabled){$themeColors.CanvasBack}else{$themeColors.SubHeaderBack}
                            if($bmp.GetPixel(3,2).ToArgb() -ne $expected.ToArgb() -or
                               $bmp.GetPixel($bmp.Width-4,2).ToArgb() -ne $expected.ToArgb()){throw "深色下拉框底色异常 $($box.Name)"}
                        }finally{$bmp.Dispose()}
                    }
                    $sidebar.AutoScrollPosition=[Drawing.Point]::Empty;Pump
                }
            }
            Shot "$theme-$($shape -join 'x')"
        }
    }
    Assert-RefinedLayout $form $frames
    (Field $first focusButton).PerformClick();Pump
    if($first.CompactStats -or -not (Field $first statLabel).Visible -or (Field $first statLabel).Text -notmatch 'Min.*Max.*Vpp'){
        throw '窄窗展开单图未恢复完整统计'
    }
    (Field $first focusButton).PerformClick();Pump
    $form.ClientSize=[Drawing.Size]::new(1680,900);Pump
    (Field $form detailsButton).PerformClick();Pump
    $drawer=Field $form detailsPanel
    $logRows=@($drawer.Controls | Where-Object {$_ -is [Windows.Forms.Label]})
    if ($logRows.Count -ne 6) {throw '运行明细行数异常'}
    foreach($row in $logRows){
        if(-not $row.AutoEllipsis -or $row.Bottom -gt $drawer.ClientSize.Height){throw "日志裁切 $($row.Name)"}
    }
    foreach ($name in 'openLogDirectory','copyDetails') {
        $button=$drawer.Controls.Find($name,$true)[0]
        if (!$button.Visible -or !$drawer.ClientRectangle.Contains($button.Bounds) -or $logRows[0].Bounds.IntersectsWith($button.Bounds)) {throw "明细按钮布局错误 $name"}
    }
    Shot 'details-expanded'
    (Field $form detailsButton).PerformClick();Pump

    # Exercise validation inside the modal loop, then capture the actual feedback control.
    foreach($singleRecord in $false,$true){
        $timer=New-Object Windows.Forms.Timer
        $timer.Interval=150
        $capture=@{error=$null;done=$false}
        $timer.Add_Tick({
            $dialog=[Windows.Forms.Application]::OpenForms | Where-Object Modal | Select-Object -First 1
            if($null -eq $dialog){return}
            $timer.Stop()
            try{
                $feedbackId=if($singleRecord){'saveFeedback'}else{'exportFeedback'}
                $label=$dialog.Controls.Find($feedbackId,$true)[0]
                $palette=$asm.GetType('ArtCapture.UiTheme').GetField('Current').GetValue($null)
                if ($label.ForeColor -ne $palette.TextSecondary){throw '初始导出预览颜色异常'}
                if($singleRecord){
                    ($dialog.Controls | Where-Object AccessibleName -eq '导出文件名输入').Text='bad.csv'
                }else{$dialog.Controls.Find('exportDirectory',$true)[0].Text=''}
                $dialog.AcceptButton.PerformClick()
                $dialog.Refresh()
                if($label.ForeColor -ne $palette.Danger -or [string]::IsNullOrWhiteSpace($label.Text)){throw 'CSV 校验提示没有显示为错误色'}
                $shotName=if($singleRecord){'csv-single-error'}else{'csv-bulk-error'}
                Shot $shotName $dialog
                $capture.done=$true
            }catch{$capture.error=$_}
            finally{$dialog.CancelButton.PerformClick()}
        })
        try{
            $timer.Start()
            if($singleRecord){Call $form SaveFrameRecord @($first.ShownRecord)}
            else{(Field $form saveButton).PerformClick()}
        }finally{$timer.Dispose()}
        if($capture.error){throw $capture.error}
        if(-not $capture.done){throw 'CSV 校验弹窗未完成'}
    }
    (Field $form themeButton).PerformClick();Pump
    Call $form SetReference @([int]350,$first)
    SavePng 'png1' 'single' 1600 540
    SavePng 'exportPng' 'vertical' 1800 1610
    Test-ExportRulers
    $form.ClientSize=[Drawing.Size]::new(1440,860);Pump
    Click 'compareView'
    foreach($id in 'linkZoom','linkCursor'){if($form.Controls.Find($id,$true)[0].Enabled){throw "叠加视图 $id 仍启用"}}
    $overlay=Field $form overlay
    $strip=Field $overlay strip
    if(@($strip.Controls|ForEach-Object Top|Sort-Object -Unique).Count -ne 1){throw '1440 叠加图例折行'}
    $ch2=@($strip.Controls|Where-Object Text -eq 'CH2')[0];$ch2.PerformClick();Pump
    if($overlay.Snapshot().Traces[0].Channel -ne 2){throw '叠加通道切换失败'}
    $pill=@($strip.Controls|Where-Object {$_ -is [Windows.Forms.CheckBox]})[0];$pill.Checked=$false
    if($overlay.Snapshot().Traces.Count -ne 4){throw '叠加隐藏板卡失败'}
    $pill.Checked=$true;(@($strip.Controls|Where-Object Text -eq 'CH0')[0]).PerformClick();Pump
    $v=$overlay.Snapshot()
    if($v.Traces.Count -ne 5){throw '叠加曲线数不符'}
    $vals=@($v.Traces|ForEach-Object {$_.Data[400]})
    $spread=($vals|Measure-Object -Maximum).Maximum-($vals|Measure-Object -Minimum).Minimum
    $txt=Call $overlay ReadValues @([int]400)
    if(-not $txt.Contains($spread.ToString('0.###',[Globalization.CultureInfo]::InvariantCulture))){throw '跨卡极差错误'}
    Test-OverlayReadKeys
    Test-OverlayGestures
    Test-OverlayHudBand
    $a=$overlay.GetType().GetProperty('Area',$private).GetValue($overlay)
    $ev=[Windows.Forms.MouseEventArgs]::new('None',0,$a.Left+[int]($a.Width*0.55),$a.Top+50,0)
    Call $overlay OnMouseMove @($ev);Pump;Shot 'overlay-light'
    (Field $form themeButton).PerformClick();Pump;Shot 'overlay-dark'
    SavePng 'exportPng' 'overlay' 1800 960
    Assert-ExportAxisUnits $Output $asm
    Test-OverlayGesturePng
    # Check the conversion with mixed historical settings. A 150 µs offset is 75 samples at 500 kHz.
    $other=$v.Traces[1].Record
    $savedRate=$other.SampleRateHertz;$savedP=$other.PreTriggerPoints
    try {
        $other.SampleRateHertz=500000;$other.PreTriggerPoints=80
        if($v.ToSample($other,400) -ne 155 -or $v.ToAxis($other,155) -ne 400){throw '不同采样率或预触发点的时间轴换算错误'}
    } finally {$other.SampleRateHertz=$savedRate;$other.PreTriggerPoints=$savedP}
    # Publish just card 1 while the overlay is hidden. Its previous bitmap, traces and
    # legend must release old records; a snapshot already handed to PNG export stays valid.
    (@($strip.Controls|Where-Object Text -eq 'CH2')[0]).PerformClick();Pump
    $savedView=$overlay.Snapshot()
    Click 'compareView'
    $form.Controls.Find('channel2',$true)[0].Checked=$true
    (Field $form modeCombo).SelectedIndex=1
    (Field $form targetCombo).SelectedIndex=0
    (Field $form startButton).PerformClick()
    Until {$first.ShownRecord.RoundNumber -eq 2}
    if($null -ne $overlay.Snapshot() -or (Field $overlay records).Count -or $strip.Controls.Count -or $null -ne (Field $overlay image)){
        throw '隐藏的叠加视图仍保留上一轮波形或图例'
    }
    Click 'compareView'
    $updated=$overlay.Snapshot().Traces
    if($updated.Count -ne 5 -or $updated[0].Record.RoundNumber -ne 2 -or
       @($updated|Where-Object {$_.Record.RoundNumber -eq 1}).Count -ne 4 -or
       @($updated|Where-Object Channel -ne 2).Count -or $savedView.Traces[0].Record.RoundNumber -ne 1){
        throw '切回叠加时未恢复选中通道、各卡最新数据或原导出快照'
    }
    'COMPARE OK '+$Output
} finally {$env:ARTCAPTURE_PNG_EXPORT_PATH=$oldPath;$env:ARTCAPTURE_EXPORT_DIR=$oldCsvDir;$form.Dispose()}
