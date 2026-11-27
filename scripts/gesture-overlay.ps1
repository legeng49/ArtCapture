# Exercise the live overlay after the compare fixture has five channels' traces and A = 350.
function Test-OverlayGestures {
    $a=$overlay.GetType().GetProperty('Area',$private).GetValue($overlay)
    $s=$overlay.PointToScreen([Drawing.Point]::new(2,$strip.Bottom+2))
    $mid=[Drawing.Point]::new($a.Left+[int]($a.Width/2),$a.Top+5)
    $middle=[Windows.Forms.MouseButtons]::Middle
    $ev={param($dx) [Windows.Forms.MouseEventArgs]::new($middle,1,$mid.X+$dx,$mid.Y,0)}
    $failures=@()
    try{
        if($overlay.Snapshot().ReferenceIndex -ne 350){$failures+='叠加画布未显示 A #350'}
        $overlay.ResetView()
        $full=$overlay.Snapshot()
        if($overlay.WheelAt($overlay.PointToScreen([Drawing.Point]::new(2,2)),120)){$failures+='图例拦截了滚轮'}
        if(-not $overlay.WheelAt($s,-120) -or $overlay.Snapshot() -ne $full){$failures+='全量程向下滚动穿透或刷新了画布'}
        $hit=$overlay.WheelAt($s,120)
        if(-not $hit -or $overlay.Snapshot().First -ne 0 -or $overlay.Snapshot().Last -ne 649){$failures+='叠加画布左侧边缘缩放或锚点错误'}
        if($hit){
            [void]$overlay.WheelAt($s,-120)
            if($overlay.Snapshot().First -ne 0 -or $overlay.Snapshot().Last -ne 999){$failures+='叠加反向滚轮未还原'}
        }
        $overlay.ResetView()
        $s=$overlay.PointToScreen($mid)
        [void]$overlay.WheelAt($s,60)
        $expected=[int][Math]::Round(1000*[Math]::Pow(.65,.5))
        $v=$overlay.Snapshot()
        if($v.Last-$v.First+1 -ne $expected){$failures+='叠加高精度滚轮比例错误'}
        Call $overlay OnMouseDown @((& $ev 0))
        if(-not $overlay.Capture -or $overlay.Cursor -ne [Windows.Forms.Cursors]::SizeWE){$failures+='中键没有立即捕获并切换指针'}
        foreach($dx in 3,-40,2000,-2000){
            Call $overlay OnMouseMove @((& $ev $dx))
            $span=$v.Last-$v.First
            $want=[Math]::Max(0,[Math]::Min(999-$span,$v.First-[int][Math]::Round($dx*$span/[double]$a.Width)))
            if($overlay.Snapshot().First -ne $want -or $null -ne $overlay.CopyReadout()){$failures+="中键平移或 HUD 错误，dx=$dx"}
        }
        $before=$overlay.Snapshot()
        [void]$overlay.WheelAt($s,120)
        $after=$overlay.Snapshot()
        if ($after.Last-$after.First -ge $before.Last-$before.First){$failures+='按住中键时未响应绘图区滚轮'}
        Call $overlay OnMouseMove @((& $ev 3))
        if($overlay.Snapshot().Last-$overlay.Snapshot().First -ne $after.Last-$after.First){$failures+='中键拖动还原了刚缩放的视窗'}
        Call $overlay OnMouseUp @((& $ev 0))
        if($overlay.Capture -or $overlay.Cursor -ne [Windows.Forms.Cursors]::Default -or $null -ne $overlay.CopyReadout()){$failures+='松开中键未退出平移'}
        $overlay.ResetView()
        Call $overlay OnMouseDown @((& $ev 0))
        $v=$overlay.Snapshot()
        Call $overlay OnMouseMove @((& $ev 70))
        if($overlay.Snapshot() -ne $v){$failures+='全量程平移刷新了叠加图'}
        $overlay.Capture=$false
        if($overlay.Cursor -ne [Windows.Forms.Cursors]::Default){$failures+='捕获丢失后平移指针仍保留'}
        if($overlay.ContextMenuStrip.Items[-1].Enabled -or $overlay.ContextMenuStrip.Items[-1].Text -notmatch '中键/左键拖拽平移'){$failures+='手势提示缺失'}
        Click 'resetViews'
        if($null -ne $overlay.Snapshot().ReferenceIndex){$failures+='复位后仍有 A 线'}
    }finally{
        $overlay.Capture=$false
        $overlay.ResetView()
        Call $form SetReference @([int]350,$first)
    }
    if($failures.Count){throw ($failures -join '；')}
}

function Test-OverlayGesturePng {
    $bmp=[Drawing.Bitmap]::FromFile((Join-Path $Output 'overlay.png'))
    try{
        $v=$overlay.Snapshot()
        $x=[int][Math]::Round(94+(350-$v.First)*($bmp.Width-150)/($v.Last-$v.First))
        $lineCount=0;$labelCount=0
        for($y=200;$y -lt 510;$y++){
            foreach($col in ($x-1),$x,($x+1)){
                $p=$bmp.GetPixel($col,$y)
                if($p.R -gt 130 -and $p.G -gt 80 -and $p.B -lt 70 -and $p.R -gt $p.G){$lineCount++;break}
            }
        }
        for($y=128;$y -lt 191;$y++){
            for($col=$x+4;$col -lt $x+20;$col++){
                $p=$bmp.GetPixel($col,$y)
                if($p.R -gt 190 -and $p.G -gt 100 -and $p.G -lt 210 -and $p.B -lt 85){$labelCount++}
            }
        }
        if($lineCount -lt 40 -or $labelCount -lt 3){throw "叠加 PNG 在 A #350 缺少竖线或 A 标签（$lineCount/$labelCount）"}
    }finally{$bmp.Dispose()}
}
