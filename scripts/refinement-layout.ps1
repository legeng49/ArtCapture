function Assert-RefinedLayout($window, $cards) {
    $failures = @()
    Assert-CompareDividerRows $window
    $window.ClientSize = [Drawing.Size]::new(550,490); Pump
    foreach ($card in $cards) {
        $title = Field $card title
        if ($title.DisplayCaption -notmatch '^卡\d+·R\d+ · .+ · .+$') {
            $failures += "550 标题未统一使用紧凑格式：$($title.DisplayCaption)"
        }
        $canvas = Field $card canvas
        if ($canvas.Height -lt [Math]::Round(96*$card.DeviceDpi/96)) {
            $failures += "窄窗口画布高度 $($canvas.Height)"
        }
    }
    $frame = $cards[0]
    $tools = Field $frame tools
    $before = @($tools.Controls | ForEach-Object { "$($_.Text) $($_.Bounds)" }) -join '|'
    [void](Call $frame ArrangeHeader @(1600,$false))
    $after = @($tools.Controls | ForEach-Object { "$($_.Text) $($_.Bounds)" }) -join '|'
    if ($before -ne $after) { $failures += '仅测量宽屏图头时改变了窄屏实际控件' }
    $scale = $window.DeviceDpi/96
    $required = (Field $window settingsButton).Width + (Field $window sourceBadge).Width +
        (Field $window modeLabel).PreferredWidth + (Field $window modeCombo).Width +
        (Field $window targetCaption).PreferredWidth + [Math]::Round(140*$scale) +
        6*[Math]::Round(8*$scale) + [Math]::Round(7*$scale)
    foreach ($b in (Field $window toolbarActions).Controls) {
        $logical = if ($b -eq (Field $window saveButton)) {106} else {86}
        $required += [Math]::Round($logical*$scale) + $b.Margin.Horizontal
    }
    if (!(Call $window NeedsStackedToolbar @([int]($required-1)))) { $failures += '阈值错误地使用了上一次的窄按钮宽度' }
    $window.ClientSize = [Drawing.Size]::new(1060,720); Pump
    $bar = $window.Controls.Find('toolbar',$true)[0]
    $items = @($bar.Controls | Where-Object Visible)
    foreach ($i in 0..($items.Count-1)) {
        if (!$bar.ClientRectangle.Contains($items[$i].Bounds)) { $failures += "工具栏裁切 $($items[$i].Name)" }
        for ($j=0;$j -lt $i;$j++) {
            if ($items[$i].Bounds.IntersectsWith($items[$j].Bounds)) { $failures += "工具栏重叠 $($items[$i].Name)/$($items[$j].Name)" }
        }
    }
    $actions = Field $window toolbarActions
    if ($actions.Top -lt (Field $window targetCombo).Bottom) { $failures += '550→1060 后未按标准按钮宽度折行' }
    if ((Field $window actionNote).Width -lt 200) { $failures += '状态行被遮挡' }
    $window.ClientSize = [Drawing.Size]::new(550,490); Pump
    (Field $frame focusButton).PerformClick(); Pump
    if ((Field $frame title).DisplayCaption -ne (Field $frame title).Text) { $failures += '单图未恢复完整标题' }
    (Field $frame focusButton).PerformClick(); Pump
    if ($failures.Count) { throw ($failures -join [Environment]::NewLine) }
}

function Assert-CompareDividerRows($window) {
    $bar = Field $window compareBar
    foreach ($palette in 1,2) {
        foreach ($shape in @(@(550,490),@(1680,900))) {
            $window.ClientSize = [Drawing.Size]::new($shape[0],$shape[1]); Pump
            $visible = @($bar.Controls | Where-Object Visible)
            $dividers = @($visible | Where-Object Name -like 'compareDivider*')
            if ($shape[0] -eq 1680 -and $dividers.Count -ne 3) { throw '宽屏没有恢复三条分隔线' }
            foreach ($divider in $dividers) {
                $i = [array]::IndexOf($visible,$divider)
                foreach ($neighbor in ($i-1),($i+1)) {
                    if ($neighbor -lt 0 -or $neighbor -ge $visible.Count -or
                        $visible[$neighbor].Name -like 'compareDivider*' -or
                        [Math]::Abs($divider.Top - $visible[$neighbor].Top) -ge $visible[$neighbor].Height / 2) {
                        throw "$($shape -join 'x') 对比栏出现孤立分隔线 $($divider.Name)"
                    }
                }
            }
        }
        (Field $window themeButton).PerformClick(); Pump
    }
}

function Assert-ResourceLayout($window) {
    $box = $window.Controls.Find('dmcResource',$true)[0]
    $hint = Field $window emptyHint
    $open = Field $window openButton
    $batch = Field $window batchButton
    $frame = $window.Controls.Find('dmcResourceBorder',$true) | Select-Object -First 1
    $visual = if ($frame) { $frame } else { $box }
    $failures = @()
    $bounds = @($visual,$open,$batch | ForEach-Object { $_.RectangleToScreen($_.ClientRectangle) })
    if (@($bounds | ForEach-Object Y | Sort-Object -Unique).Count -ne 1 -or
        @($bounds | ForEach-Object Height | Sort-Object -Unique).Count -ne 1) { $failures += '资源名和核对按钮未等高对齐' }
    if ($visual.PointToScreen([Drawing.Point]::Empty).X -ne $hint.PointToScreen([Drawing.Point]::Empty).X) { $failures += '资源提示与工具条起点不同' }
    if (!$frame) { $failures += '资源名主题边框缺失' }
    else {
        foreach ($palette in 1,2) {
            $bmp = [Drawing.Bitmap]::new($frame.Width,$frame.Height)
            try {
                $frame.DrawToBitmap($bmp,$frame.ClientRectangle)
                $t = $window.GetType().Assembly.GetType('ArtCapture.UiTheme').GetField('Current').GetValue($null)
                if ($bmp.GetPixel(1,0).ToArgb() -ne $t.Border.ToArgb()) { $failures += '资源名主题边框颜色不符' }
            } finally { $bmp.Dispose() }
            (Field $window themeButton).PerformClick(); Pump
        }
        # Exercise the real hardware resource strip at the two smallest sidebar widths.
        $originalWidth = (Field $window workBody).Width
        $flow = Field $window cardFlow
        try {
            foreach ($sidebarWidth in 316,326) {
                $width = [int](Call $window Px @($sidebarWidth)) - [Windows.Forms.SystemInformation]::VerticalScrollBarWidth - 2
                Call $window LayoutSettings @($width)
                Pump
                $lastRight = -1
                foreach ($control in $frame,$open,$batch) {
                    $pos = $flow.RectangleToClient($control.RectangleToScreen($control.ClientRectangle))
                    if (!$control.Visible -or $pos.Left -lt $lastRight -or !$flow.ClientRectangle.Contains($pos) -or
                        $control.Top -ne $frame.Top -or $control.Height -ne $frame.Height) {
                        $failures += "${sidebarWidth}px 侧栏 DMC 核对栏裁切、折行或重叠 $($control.Text)"
                    }
                    $lastRight = $pos.Right
                }
                foreach ($button in $open,$batch) {
                    if ($button.Width -lt [Windows.Forms.TextRenderer]::MeasureText($button.Text,$button.Font).Width) {
                        $failures += "${sidebarWidth}px 侧栏核对按钮文字裁切 $($button.Text)"
                    }
                }
            }
        } finally {
            Call $window LayoutSettings @($originalWidth)
            Pump
        }
    }
    if ($failures.Count) { throw ($failures -join [Environment]::NewLine) }
}
