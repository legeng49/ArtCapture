# These checks share the five acquired records and reflection helpers from compare-stage.
. (Join-Path $PSScriptRoot 'gesture-frame.ps1')
. (Join-Path $PSScriptRoot 'gesture-overlay.ps1')

function Test-VerticalReadKeys {
    $frame=$frames[0]; $plot=Field $frame canvas; $area=Call $frame PlotArea @()
    $event=[Windows.Forms.MouseEventArgs]::new('Left',1,$area.Left+[int]($area.Width/2),$area.Top+2,0)
    Call $frame OnCanvasDown @($plot,$event); Call $frame OnCanvasUp @($plot,$event)
    [void](Field $frame focusButton).Focus()
    $start=Field $frame cursorSample
    foreach($key in @([Windows.Forms.Keys]::Right,([Windows.Forms.Keys]::Shift -bor [Windows.Forms.Keys]::Left))){
        [void](Call $form ProcessCmdKey @([Windows.Forms.Message]::new(),$key))
        $expected=if($key -eq [Windows.Forms.Keys]::Right){$start+1}else{$start-9}
        foreach($f in $frames){if((Field $f cursorSample) -ne $expected){throw "纵向键盘步进或联动失效，期望 $expected"}}
    }
    $received=@{}
    $sink=[Action[string]]{param($s) $received.value=$s}
    $copy=[Windows.Forms.Keys]::Control -bor [Windows.Forms.Keys]::C
    if(-not (Call $form HandleReadoutKey @($copy,$sink))){throw '活动光标没有处理 Ctrl+C'}
    $lines=$received.value.TrimEnd() -split '\r?\n'
    if($lines.Length -ne ($frames.Count+1)){throw '纵向复制缺少卡行'}
    foreach($f in $frames){
        $r=$f.ShownRecord
        $fields=$lines[$r.CardIndex] -split "`t"
        if($fields.Length -ne 5 -or [int]$fields[0] -ne $r.CardIndex -or [int]$fields[2] -ne $expected -or
            $fields[3] -ne 'CH0' -or [Math]::Abs([double]$fields[4]-$f.CursorVoltage($expected)) -gt 1e-9){throw '纵向复制没有使用各卡同一序号的真实电压'}
    }
    $editor=Field $frame readBox
    [void]$editor.Focus()
    if(Call $form HandleReadoutKey @($copy,$sink)){throw '复制抢占了下拉框'}
    if(Call $form HandleReadoutKey @([Windows.Forms.Keys]::Left,$sink)){throw '箭头抢占了下拉框'}
    [void](Field $frame focusButton).Focus()
    Call $frame OnCanvasLeave @($plot,[EventArgs]::Empty)
    if(Call $form HandleReadoutKey @($copy,$sink)){throw '光标关闭后仍拦截复制'}
}
function Test-OverlayHudBand {
    $view = $overlay.Snapshot()
    if (!$view.TriggerLines -or $null -eq $view.ReferenceIndex) { throw '叠加浮窗验收缺少触发线或 A 参考点' }
    $off = [Drawing.Bitmap]::new($overlay.Width,$overlay.Height)
    $on = [Drawing.Bitmap]::new($overlay.Width,$overlay.Height)
    $graphics = [Drawing.Graphics]::FromImage($on)
    try {
        Call $overlay OnMouseLeave @([EventArgs]::Empty)
        $overlay.DrawToBitmap($off,$overlay.ClientRectangle)
        $area = $overlay.GetType().GetProperty('Area',$private).GetValue($overlay)
        $font = $view.Theme.GetType().GetField('Mono').GetValue($null)
        $labelBottom = $area.Top + [int][Math]::Ceiling($font.GetHeight($graphics)) + 6
        # Place the readout across the trigger and A labels, away from the crosshair itself.
        $pointer = $area.Left + [int]($area.Width * 0.12)
        $move = [Windows.Forms.MouseEventArgs]::new('None',0,$pointer,$area.Top+40,0)
        Call $overlay OnMouseMove @($move)
        $overlay.DrawToBitmap($on,$overlay.ClientRectangle)
        $cursorX = $view.X($area,$view.Index($area,$pointer))
        $changed = 0
        for ($y=$area.Top; $y -lt $labelBottom+12; $y++) {
            for ($x=$area.Left; $x -lt $area.Right; $x+=4) {
                if ([Math]::Abs($x-$cursorX) -lt 3 -or $off.GetPixel($x,$y) -eq $on.GetPixel($x,$y)) { continue }
                if ($y -lt $labelBottom) { throw "叠加读数遮挡顶部参考标签，浮窗像素 y=$y，标签带底部 $labelBottom" }
                $changed++
            }
        }
        if ($changed -lt 10) { throw '参考标签下方未绘制叠加读数浮窗' }
    } finally {
        Call $overlay OnMouseLeave @([EventArgs]::Empty)
        $graphics.Dispose(); $on.Dispose(); $off.Dispose()
    }
}

function Test-OverlayReadKeys {
    $v=$overlay.Snapshot()
    $index=400
    $culture=[Globalization.CultureInfo]::InvariantCulture
    $diff=$v.Traces[1].Data[$index]-$v.Traces[0].Data[$index]
    $signed=$diff.ToString('+0.###;-0.###;0',$culture)
    $text=Call $overlay ReadValues @($index)
    if(-not ($text -split '\n')[2].Contains("($signed)") -or $text -notmatch 'ΔMax-Min'){throw '叠加缺少相对首张可见卡的偏差和极差'}
    $menu=$overlay.ContextMenuStrip
    if($null -eq $menu){throw '叠加区缺少右键菜单'}
    $menu.Show($overlay,[Drawing.Point]::new(110,100))
    try{
        $group=$menu.Items | Where-Object Text -eq '设为基准卡'
        if($group.DropDownItems.Count -ne $v.Traces.Count){throw '可选基准卡与可见卡不符'}
        $group.DropDownItems[1].PerformClick()
    }finally{$menu.Close()}
    $text=Call $overlay ReadValues @($index)
    if(($text -split '\n')[2] -notmatch '\(0\)$' -or ($text -split '\n')[0] -notmatch '基准.*2'){throw '右键切换基准卡失败'}
    # At one axis sample before trigger, card 2 maps to -0.25 outside its acquired data.
    $ref=$v.Reference; $second=$v.Traces[1].Record
    $oldRef=$ref.SampleRateHertz; $oldRate=$second.SampleRateHertz; $oldP=$second.PreTriggerPoints
    $wasTime=$v.TimeAxis
    try{
        $v.TimeAxis=$true; $ref.SampleRateHertz=800000; $second.SampleRateHertz=1000000; $second.PreTriggerPoints=1
        $outside=[int]($ref.PreTriggerPoints-1)
        $mixed=(Call $overlay ReadValues @($outside)) -split '\n'
        if($mixed[2] -notmatch '—\s+\(—\)$' -or $mixed[1] -notmatch 'mV\s+\(—\)$'){throw '基准无覆盖时仍给出了基准值或相对偏差'}
        $tsv=(Call $overlay FormatReadValues @($outside,"`t")) -split '\r?\n'
        if($tsv[1] -notmatch "mV`t\(—\)$" -or $tsv[2] -notmatch "`t—`t\(—\)$"){throw '混合采样率复制错标卡间偏差'}
    }finally{$v.TimeAxis=$wasTime; $ref.SampleRateHertz=$oldRef; $second.SampleRateHertz=$oldRate; $second.PreTriggerPoints=$oldP}
    $strip=Field $overlay strip
    $pills=@($strip.Controls|Where-Object {$_ -is [Windows.Forms.CheckBox]})
    $pills[1].Checked=$false
    if(((Call $overlay ReadValues @($index)) -split '\n')[1] -notmatch '\(0\)$'){throw '隐藏基准卡后没有换用首张可见卡'}
    $pills[1].Checked=$true
    $originalSize=$form.ClientSize
    try{
        $form.ClientSize=[Drawing.Size]::new(550,490); Pump
        $narrow=$overlay.GetType().GetProperty('Area',$private).GetValue($overlay)
        $font=$asm.GetType('ArtCapture.UiTheme').GetField('Mono').GetValue($null)
        $g=$overlay.CreateGraphics()
        try{
            $lines=(Call $overlay ReadValues @($index)) -split '\n'
            $height=6+3*($lines.Length-1)
            foreach($row in $lines){
                $height += [Math]::Ceiling($g.MeasureString($row,$font,$narrow.Width-12).Height)
                if([Math]::Ceiling($g.MeasureString($row,$font).Width)+12 -gt $narrow.Width){throw "550 叠加读数超过绘图区宽度：$row"}
            }
            if($height -gt $narrow.Height -or $lines.Length -ne 7){throw "550 叠加五卡读数被裁切 $height/$($narrow.Height)"}
        }finally{$g.Dispose()}
    }finally{$form.ClientSize=$originalSize; Pump}
    $a=$overlay.GetType().GetProperty('Area',$private).GetValue($overlay)
    $ev=[Windows.Forms.MouseEventArgs]::new('Left',1,$a.Left+[int]($a.Width/2),$a.Top+9,0)
    Call $overlay OnMouseDown @($ev); Call $overlay OnMouseUp @($ev)
    $start=$v.Index($a,$ev.X)
    $copy=[Windows.Forms.Keys]::Control -bor [Windows.Forms.Keys]::C
    $received=@{}
    $sink=[Action[string]]{param($s) $received.value=$s}
    foreach($key in @([Windows.Forms.Keys]::Right,([Windows.Forms.Keys]::Shift -bor [Windows.Forms.Keys]::Left))){
        if(-not (Call $form HandleReadoutKey @($key,$sink))){throw '叠加视图没有处理步进'}
        $expected=if($key -eq [Windows.Forms.Keys]::Right){$start+1}else{$start-9}
        if(-not (Call $form HandleReadoutKey @($copy,$sink))){throw '叠加视图没有处理复制'}
        $rows=$received.value.TrimEnd() -split '\r?\n'
        if($rows.Length -ne 7 -or $rows[0] -notmatch "^#$expected\s" -or $rows[1] -notmatch "`t" -or
            $rows[-1] -notmatch 'ΔMax-Min'){throw '叠加复制缺少 TSV 数据或精确样点'}
    }
    Call $overlay OnMouseLeave @([EventArgs]::Empty)
}
