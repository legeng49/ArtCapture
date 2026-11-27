# Uses the five-card simulated fixture in compare-stage.ps1.
. (Join-Path $PSScriptRoot 'wheel-focus.ps1')
function Frame-GestureEvent($frame, $method, $button, $x, $y) {
    $event = [Windows.Forms.MouseEventArgs]::new($button, 1, $x, $y, 0)
    Call $frame $method @((Field $frame canvas), $event)
}

function Send-PlotWheel($screen,$delta) {
    $coords=([long]($screen.X -band 65535)) -bor ([long]($screen.Y -band 65535) -shl 16)
    $target=Field $form modeCombo
    $msg=[Windows.Forms.Message]::Create($target.Handle,0x20A,[IntPtr]([long]$delta -shl 16),[IntPtr]$coords)
    $form.PreFilterMessage([ref]$msg)
}

function Test-FrameWheel {
    $plot = Field $first canvas
    $area = Call $first PlotArea @()
    $left = $plot.PointToScreen([Drawing.Point]::new(1, $area.Top+1))
    $right = $plot.PointToScreen([Drawing.Point]::new($plot.Width-1, $area.Top+1))
    $title = (Field $first heading).PointToScreen([Drawing.Point]::new(4,4))
    $full = $first.ShownRecord.TotalPoints
    Assert-WheelTestWindowActive $form
    Click 'linkZoom'
    $handled=Send-PlotWheel $left 120
    if(!$handled -or $first.Last -ge $full-1 -or $frames[1].Last -ne $full-1){
        $scroll=Field $form plotScroll
        throw "消息过滤器没有按鼠标位置独立缩放：活动窗体=$([Windows.Forms.Form]::ActiveForm -eq $form)，命中=$handled，联动=$(Field $form linkZoom)，鼠标=$left，画布=$($plot.RectangleToScreen($plot.ClientRectangle))，滚动区=$($scroll.RectangleToScreen($scroll.ClientRectangle))，末点=$($first.Last)/$($frames[1].Last)"
    }
    if(Send-PlotWheel $title 120){throw '消息过滤器拦截了标题栏滚动'}
    if(!(Send-PlotWheel $left -120) -or $first.Last -ne $full-1 -or !(Send-PlotWheel $left -120)){throw '消息过滤器没有在满量程消费滚轮'}
    Click 'linkZoom'
    if ($first.WheelAt($title,120)) {throw '图头滚轮穿入画布'}
    foreach ($delta in 120,60,240) {
        $before = 1+$first.Last-$first.First
        if (!$first.WheelAt($left,$delta)) {throw '纵向画布边缘未接收滚轮'}
        $expected = [int][Math]::Round($before*[Math]::Pow(0.65,$delta/120.0))
        if ($first.First -ne 0 -or $first.Last -ne $expected-1) {throw "左端点滚轮锚点或倍率异常 delta=$delta"}
        foreach ($f in $frames) {if ($f.First -ne 0 -or $f.Last -ne $first.Last) {throw '边缘滚轮未联动'}}
    }
    [void]$first.WheelAt($left,-2400)
    if ($first.First -ne 0 -or $first.Last -ne $full-1) {throw '下滚未恢复全范围'}
    $plot.Refresh()
    $cached = Field $first waveImage
    if (!$first.WheelAt($left,-120) -or !$cached -or ![Object]::ReferenceEquals($cached,(Field $first waveImage))) {throw '全范围下滚未拦截或无意义重绘'}
    [void]$first.WheelAt($right,12000)
    if ($first.Last -ne $full-1 -or $first.First -ne $full-4) {throw '最小四点或右端点锚定失败'}
    Click 'resetViews'
}

function Test-FrameMiddlePan {
    $plot = Field $first canvas
    $area = Call $first PlotArea @()
    $x = $area.Left+[int]($area.Width/2); $y=$area.Top+3
    [void]$first.WheelAt($plot.PointToScreen([Drawing.Point]::new($x,$y)),120)
    $start=$first.First; $span=$first.Last-$start
    foreach ($linked in $true,$false) {
        if (!$linked) {Click 'linkZoom'}
        Frame-GestureEvent $first OnCanvasDown 'Middle' $x $y
        if (!$plot.Capture -or $plot.Cursor -ne [Windows.Forms.Cursors]::SizeWE) {throw '纵向中键未捕获或缺少水平平移指针'}
        foreach ($move in 4,80,-70) {
            Frame-GestureEvent $first OnCanvasMove 'Middle' ($x+$move) $y
            $expected=$start-[int][Math]::Round($move*$span/[double]$area.Width)
            if ($first.First -ne $expected -or $first.Last -ne $expected+$span) {throw '中键拖动方向、起点或死区错误'}
            for ($i=1;$i -lt $frames.Count;$i++) {
                $peerStart=if($linked){$expected}else{$start}
                if ($frames[$i].First -ne $peerStart) {throw '平移联动开关失效'}
            }
        }
        Frame-GestureEvent $first OnCanvasMove 'Middle' $x $y
        if ($linked) {Frame-GestureEvent $first OnCanvasUp 'Middle' $x $y}
        else {$plot.Capture=$false}
        Frame-GestureEvent $first OnCanvasMove 'None' ($x-60) $y
        if ($plot.Capture -or $plot.Cursor -ne [Windows.Forms.Cursors]::Default -or $first.First -ne $start -or
            (Field $first cursorLive) -or $null -ne $first.ReferenceA -or $plot.ContextMenuStrip.Visible) {throw '中键松开/捕获丢失后未结束手势，或误触读数、标尺、菜单'}
        if (!$linked) {Click 'linkZoom'}
    }
    Click 'resetViews'
    Frame-GestureEvent $first OnCanvasDown 'Middle' $x $y
    Frame-GestureEvent $first OnCanvasMove 'Middle' ($x+80) $y
    Frame-GestureEvent $first OnCanvasUp 'Middle' ($x+80) $y
    if ($first.First -ne 0 -or $first.Last -ne $first.ShownRecord.TotalPoints-1) {throw '全范围中键越界'}
    $hint=$plot.ContextMenuStrip.Items[$plot.ContextMenuStrip.Items.Count-1]
    if ($hint.Enabled -or $hint.Text -ne '滚轮缩放 · 中键/左键拖拽平移 · Shift+左键框选 · 双击复位 · ←/→步进') {throw '纵向手势提示未就位'}
    $standalone=[Activator]::CreateInstance($first.GetType(),$true)
    try {
        $standalone.ShowRecord($first.ShownRecord)
        Frame-GestureEvent $standalone OnCanvasDown 'Middle' 50 30
        if ((Field $standalone canvas).Capture -or $standalone.IsReadoutSource) {throw '独立波形框误启中键'}
    } finally {$standalone.Dispose()}
}

function Test-FrameGestures {
    Test-FrameWheel
    Test-FrameMiddlePan
}
