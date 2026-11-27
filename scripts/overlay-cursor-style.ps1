function Test-OverlayCursorStyle {
    # The offline fixture has two channels on card 4 and a second CH2 on card 5.
    $view=$overlay.Snapshot()
    $type=$overlay.GetType()
    $hud=$type.GetMethod('HudChannel',$private)
    if (!$hud) { throw '缺少叠加键盘步进的固定读点通道' }
    $move=$type.GetMethod('OnMouseMove',$private)
    $leave=$type.GetMethod('OnMouseLeave',$private)
    $themeToggle=Field $form themeButton
    $initialDark=$view.Theme.IsDark
    function Panel-Bitmap {
        $bmp=[Drawing.Bitmap]::new($overlay.Width,$overlay.Height)
        $overlay.DrawToBitmap($bmp,$overlay.ClientRectangle)
        ,$bmp
    }
    try {
        foreach ($themeName in 'light','dark') {
            if ($overlay.Snapshot().Theme.IsDark -ne ($themeName -eq 'dark')) { $themeToggle.PerformClick(); Pump }
            $view=$overlay.Snapshot()
            [void]$leave.Invoke($overlay,@([EventArgs]::Empty))
            $off=Panel-Bitmap
            try {
                $area=$type.GetProperty('Area',$private).GetValue($overlay)
                # The immutable waveform bitmap excludes the live legend. Compare the two images
                # inside the plot, where a resting mouse should leave only the style key.
                $baseImage=Field $overlay image
                $legendPixels=0
                for ($y=$area.Top;$y -lt [Math]::Min($area.Top+100,$area.Bottom);$y+=2) {
                    for ($x=$area.Left;$x -lt $area.Right;$x+=3) {
                        if ($off.GetPixel($x,$y).ToArgb() -eq $baseImage.GetPixel($x,$y).ToArgb()) { continue }
                        if ($x -lt $area.Left+$area.Width/2 -or $y -lt $area.Top+12) {
                            throw "$themeName 实时线型图例越入左侧 HUD 或顶部参考线标签区域"
                        }
                        $legendPixels++
                    }
                }
                if ($legendPixels -lt 18) { throw "$themeName 多通道实时画布缺少线型图例" }
                $min=Field $overlay plotMin; $max=Field $overlay plotMax
                $card4ch2=@($view.Traces | Where-Object {$_.Record.CardIndex -eq 4 -and $_.Channel -eq 2})[0]
                $idx=[int]($view.First+($view.Last-$view.First)*0.36)
                $px=[int][math]::Round($view.X($area,$idx)); $idx=$view.Index($area,$px)
                $py=[int][math]::Round($area.Bottom-($card4ch2.Data[[int][math]::Round($view.ToSample($card4ch2.Record,$idx))]-$min)*$area.Height/($max-$min))
                [void]$move.Invoke($overlay,@([Windows.Forms.MouseEventArgs]::new('None',0,$px,$py,0)))
                if ($hud.Invoke($overlay,@([int]$idx)) -ne 2) { throw '鼠标附近应读取 CH2' }
                $on=Panel-Bitmap
                try {
                    $on.Save((Join-Path $directory "live-style-$themeName.png"),[Drawing.Imaging.ImageFormat]::Png)
                    foreach ($trace in @($view.Traces | Where-Object Channel -eq 2)) {
                        $value=$trace.Data[[int][math]::Round($view.ToSample($trace.Record,$idx))]
                        $y=[int][math]::Round($area.Bottom-($value-$min)*$area.Height/($max-$min))
                        $newInk=0
                        for ($dy=-4;$dy -le 4;$dy++) {
                            for ($dx=-4;$dx -le 4;$dx++) {
                                $pixel=$on.GetPixel($px+$dx,$y+$dy)
                                if ($pixel.ToArgb() -eq $view.Theme.Channels[$trace.ColorIndex].ToArgb() -and
                                    $pixel.ToArgb() -ne $off.GetPixel($px+$dx,$y+$dy).ToArgb()) { $newInk++ }
                            }
                        }
                        if ($newInk -lt 2) { throw "$themeName 第 $($trace.Record.CardIndex) 卡 CH2 缺少光标交点圆点" }
                    }
                } finally { $on.Dispose() }
            } finally { $off.Dispose() }
        }
        # Hold the mouse between CH0 and CH2 at a pair of samples where their midpoint moves.
        # Without a channel lock the nearest trace would switch after Shift+Right.
        $c0=@($view.Traces | Where-Object Channel -eq 0)[0]
        $c2=@($view.Traces | Where-Object {$_.Channel -eq 2 -and $_.Record.CardIndex -eq 4})[0]
        $found=$false
        for ($i=$view.First+12;$i -lt $view.Last-12;$i+=3) {
            $px=[int][math]::Round($view.X($area,$i)); $from=$view.Index($area,$px); $to=$from+10
            $ys=foreach ($at in @($from,$to)) {
                $k=[int][math]::Round($view.ToSample($c0.Record,$at))
                $mid=($c0.Data[$k]+$c2.Data[$k])/2
                $area.Bottom-($mid-$min)*$area.Height/($max-$min)
            }
            if ([math]::Abs($ys[0]-$ys[1]) -lt 4) { continue }
            $y=[int][math]::Round(($ys[0]+$ys[1])/2)
            [void]$move.Invoke($overlay,@([Windows.Forms.MouseEventArgs]::new('None',0,$px,$y,0)))
            $before=$hud.Invoke($overlay,@([int]$from)); $after=$hud.Invoke($overlay,@([int]$to))
            if ($before -eq $after) { continue }
            if (!$overlay.StepReadout(10) -or $hud.Invoke($overlay,@([int]$to)) -ne $before) { throw '步进 10 点后 HUD 跳到了其他 CH' }
            $nextX=[int][math]::Round($view.X($area,$to))
            [void]$move.Invoke($overlay,@([Windows.Forms.MouseEventArgs]::new('None',0,$nextX,$y,0)))
            if ($hud.Invoke($overlay,@([int]$to)) -ne $after) { throw '鼠标移动后仍锁定旧 CH' }
            $found=$true; break
        }
        if (!$found) { throw '离线用例未覆盖最近通道发生变化的采样位置' }
        Write-Output 'OVERLAY STYLE/CURSOR OK light and dark markers, keyboard channel lock and mouse release'
    } finally {
        [void]$leave.Invoke($overlay,@([EventArgs]::Empty))
        if ($overlay.Snapshot().Theme.IsDark -ne $initialDark) { $themeToggle.PerformClick(); Pump }
    }
}
