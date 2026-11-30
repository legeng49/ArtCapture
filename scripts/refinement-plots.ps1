# Assertions run with the five-card fixture in compare-stage.ps1.
function Test-GestureRendering {
    $plotType=$asm.GetType('ArtCapture.PlotView')
    $themeType=$asm.GetType('ArtCapture.UiTheme')
    $theme=$themeType.GetField('Current').GetValue($null)
    $font=$themeType.GetField('Mono').GetValue($null)
    $bmp=[Drawing.Bitmap]::new(620,90)
    $g=[Drawing.Graphics]::FromImage($bmp)
    $errors=@()
    try {
        $sample='CH0  #699  36.013 mV'
        $rect=[Drawing.Rectangle]::new(8,5,590,78)
        $plotType.GetMethod('Hud').Invoke($null,@($g,$rect,20,15,$sample,$theme))
        $used=@(for($x=0;$x -lt $bmp.Width;$x++){if($bmp.GetPixel($x,25).A -gt 16){$x}})
        $measured=[int][Math]::Ceiling($g.MeasureString($sample,$font).Width)
        if(!$used.Count -or $used[-1]-$used[0]+1 -lt $measured+17){$errors+='光标浮窗左右留白不足'}
        $wheel=$plotType.GetMethod('WheelSpan')
        if(!$wheel){$errors+='没有统一的连续滚轮缩放'}else{
            foreach($case in @(@(999,999,120,649),@(649,999,-120,999),@(799,999,240,337),@(999,999,60,805),@(3,999,120,3),@(2,2,240,2),@(999,999,-32768,999),@(649,999,0,649))){
                $result=$wheel.Invoke($null,[object[]]@($case[0],$case[1],$case[2]))
                if($result -ne $case[3]){$errors+="滚轮跨度 $($case -join '/') 得到 $result"}
            }
        }
        if($errors.Count){throw ($errors -join '；')}
    } finally {$g.Dispose();$bmp.Dispose()}
}

function Test-CursorRoles {
    $text=(Field $form delta).Text
    if($text -notmatch '^卡1 A→B\s+ΔN.*Δt.*ΔV.*mV$'){throw "对比栏未标明源卡 $text"}
    $full=Call $first CursorHudText @($false)
    if($full -notmatch '(?s)CH0.*#\d+.*mV.*ΔN.*Δt.*ΔV'){throw "源卡浮窗不完整 $full"}
    foreach($f in $frames[1..4]){
        $short=Call $f CursorHudText @($false)
        $idx=Field $f cursorSample
        $want=($f.CursorVoltage($idx)-$f.ReferenceVoltage).ToString('0.###',[Globalization.CultureInfo]::InvariantCulture)
        if($short -ne "ΔV $want mV"){throw "联动浮窗未使用本卡单行差值 $short"}
    }
    # At the left/right endpoints the marker itself must also stay inside the axes.
    $f=$frames[1]
    $canvas=Field $f canvas
    $bounds=Call $f PlotArea @()
    $saved=Field $f cursorSample
    $off=[Drawing.Bitmap]::new($canvas.Width,$canvas.Height)
    $on=[Drawing.Bitmap]::new($canvas.Width,$canvas.Height)
    try{
        $f.SetLinkedCursor($null);$canvas.DrawToBitmap($off,$canvas.ClientRectangle)
        foreach($idx in $f.First,$f.Last){
            $f.SetLinkedCursor([int]$idx);$canvas.DrawToBitmap($on,$canvas.ClientRectangle)
            foreach($x in ($bounds.Left-2),($bounds.Right+2)){
                for($y=$bounds.Top;$y -le $bounds.Bottom;$y++){
                    if($on.GetPixel($x,$y) -ne $off.GetPixel($x,$y)){throw "联动端点标记越过绘图区 $idx ($x,$y)"}
                }
            }
        }
    }finally{$f.SetLinkedCursor([int]$saved);$on.Dispose();$off.Dispose()}
}

function Test-XAxisTicks {
    $plot=$first.Snapshot()
    $plot.TimeAxis=$false
    $plot.First=103
    $plot.Last=917
    $ticks=@($plot.XTicks($false))
    if($ticks.Count -lt 4 -or $ticks.Count -gt 8){throw '横坐标刻度数量错误'}
    foreach($tick in $ticks){
        if($tick.Key -lt 103 -or $tick.Key -gt 917 -or $tick.Key%50 -ne 0 -or $tick.Value -ne [string]$tick.Key){throw "采样点未取整 $tick"}
    }
    $plot.TimeAxis=$true
    $plot.First=17
    $ticks=@($plot.XTicks($true))
    if($ticks.Count -lt 4 -or $ticks.Count -gt 8 -or @($ticks|Where-Object {$_.Value -eq '0 s' -and $_.Key -eq 250}).Count -ne 1){throw '相对时间 0 点错位或刻度数异常'}
    foreach($tick in $ticks){if($tick.Value -notmatch '^-?\d+ (ns|µs|ms|s)$'){throw "时间刻度未取整 $tick"}}
    $savedRate=$plot.Reference.SampleRateHertz
    try{
        $plot.Reference.SampleRateHertz=100000000
        $plot.First=246;$plot.Last=255
        $ticks=@($plot.XTicks($false))
        if($ticks.Count -lt 4 -or $ticks.Count -gt 8){throw '100 MHz 小区间刻度密度错误'}
        foreach($tick in $ticks){
            $ns=[int][Math]::Round(($tick.Key-250)*10)
            $expected=if($ns -eq 0){'0 s'}else{"$ns ns"}
            if($tick.Value -ne $expected){throw "100 MHz 小区间实际位置和标注不符 $tick"}
        }
        $plot.First=250;$plot.Last=251
        foreach($tick in $plot.XTicks($false)){
            if($tick.Value -notmatch '^(0 s|\d+ ns)$'){throw "两点区间出现非整数刻度 $tick"}
        }
    }finally{$plot.Reference.SampleRateHertz=$savedRate}

    # A and P coincide, once on each boundary. Inspect the A glyph to the
    # outside of the trigger-label box, where it cannot obscure the trigger text.
    $plot.ReferenceIndex=250
    $im=[Drawing.Bitmap]::new(310,105)
    $g=[Drawing.Graphics]::FromImage($im)
    try{
        $font=$asm.GetType('ArtCapture.UiTheme').GetField('Mono').GetValue($null)
        $area=[Drawing.Rectangle]::new(76,14,195,50)
        $triggerWidth=[int][Math]::Ceiling($g.MeasureString('T=0 (P)',$font).Width+4)
        foreach($start in 240,250){
            $plot.First=$start;$plot.Last=$start+10
            $g.Clear([Drawing.Color]::White)
            [double]$low=0;[double]$high=0
            $plot.Draw($g,$area,$font,$false,[ref]$low,[ref]$high)
            $x=if($start -eq 250){$area.Left+$triggerWidth+3}else{$area.Right-$triggerWidth-23}
            $found=$false
            for($y=$area.Top;$y -lt $area.Top+$font.Height+2;$y++){
                for($j=$x;$j -lt $x+21;$j++){
                    $p=$im.GetPixel($j,$y)
                    if($p.R -gt 195 -and $p.G -gt 95 -and $p.G -lt 180 -and $p.B -lt 50){$found=$true;break}
                }
            }
            if(-not $found){throw "A 与 P 在采样边界 $start 重合时缺少错位 A 标签"}
        }
    }finally{$g.Dispose();$im.Dispose()}
}

function Test-ExportRulers {
    foreach($name in 'single','vertical'){
        $bmp=[Drawing.Bitmap]::FromFile((Join-Path $Output "$name.png"))
        try{
            $rows=if($name -eq 'single'){1}else{5}
            $height=[int][Math]::Floor(($bmp.Height-88)/$rows)
            $x=[int][Math]::Round(94+350*($bmp.Width-150)/999)
            for($i=0;$i -lt $rows;$i++){
                $legend=88+$i*$height
                if($rows -gt 1){$legend+=24}
                # Four single-card legend entries wrap at 1600 px. At 1800 px they fit on one row.
                if($rows -eq 1){$legend+=27}
                $top=$legend+40
                $checks=@(
                    [Drawing.Rectangle]::new($x-1,$top+20,3,100),
                    [Drawing.Rectangle]::new($x+2,$top,20,19),
                    $(if($rows -eq 1){[Drawing.Rectangle]::new(420,$legend,100,24)}
                      else{[Drawing.Rectangle]::new(1600,$legend,145,24)}))
                foreach($rect in $checks){
                    $found=$false
                    for($y=$rect.Top;$y -lt $rect.Bottom -and -not $found;$y++){
                        for($px=$rect.Left;$px -lt $rect.Right;$px++){
                            $p=$bmp.GetPixel($px,$y)
                            if($p.R -gt 195 -and $p.G -gt 95 -and $p.G -lt 190 -and $p.B -lt 90){$found=$true;break}
                        }
                    }
                    if(-not $found){throw "导出缺少 A 线、标签或图例 $name 行 $i 区域 $rect"}
                }
            }
        }finally{$bmp.Dispose()}
    }
}
