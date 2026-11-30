# Invoked by compare-stage after it has populated five cards with distinct CH0 and CH2 signals.
function Test-MultiRead {
    $source = $frames[0]
    $follower = $frames[1]
    $original = $source.ShownRecord
    $originalSize = $form.ClientSize
    $culture = [Globalization.CultureInfo]::InvariantCulture
    $clipboard = @{}
    $sink = [Action[string]]{param($value) $clipboard.text = $value}

    function Open-Choices($frame) {
        $entry = $frame.Controls.Find(('readChannels' + $frame.ShownRecord.CardIndex),$true)
        if ($entry.Count -ne 1 -or !$entry[0].Visible -or !$entry[0].Enabled) {throw '图框标题栏缺少可用的多选读数入口'}
        $entry[0].PerformClick(); Pump
        $menu = Field $frame readMenu
        if (!$menu.Visible) {throw '点击多选读数没有打开菜单'}
        return $menu
    }
    function Toggle-Choice($frame,[int]$channel) {
        $menu = Open-Choices $frame
        try {
            $item = $menu.Items.Find("readCH$channel",$false)
            if ($item.Count -ne 1 -or !$item[0].Available -or !$item[0].Enabled) {throw "无法选择读取 CH$channel"}
            $item[0].PerformClick()
        } finally { $menu.Close(); Pump }
    }
    function Assert-Choices($frame,[string]$wanted) {
        $actual = $frame.ReadChannels() -join ','
        if ($actual -ne $wanted) {throw "读取通道应为 [$wanted]，实际 [$actual]"}
    }
    function Activate-Source {
        $plot = Field $source canvas
        $area = Call $source PlotArea @()
        $ev = [Windows.Forms.MouseEventArgs]::new('Left',1,$area.Left+[int]($area.Width*0.64),$area.Top+3,0)
        Call $source OnCanvasDown @($plot,$ev); Call $source OnCanvasUp @($plot,$ev)
        [void](Field $source focusButton).Focus()
        if (!$source.IsReadoutSource) {throw '点击源卡波形后未进入读点模式'}
    }
    function Assert-ReadValues([string]$text,$frame,[int]$index,[int]$reference,[int[]]$channels) {
        $r = $frame.ShownRecord
        foreach ($ch in $channels) {
            $sample = $r.Samples[$r.Channels.IndexOf($ch)]
            $value = $sample[$index].ToString('0.###',$culture)
            $delta = ($sample[$index] - $sample[$reference]).ToString('0.###',$culture)
            $row = [regex]::Match($text,"(?s)\bCH$ch\b(.*?)(?=\bCH\d+\b|$)").Groups[1].Value
            if ($row -notmatch ('(?<![\d.-])' + [regex]::Escape($value) + '(?![\d.])') -or
                $row -notmatch ('ΔV\s*[=:：]?\s*\+?' + [regex]::Escape($delta) + '(?![\d.])')) {
                throw "第$($r.CardIndex)卡 CH$ch 序号 $index 预期 $value mV、ΔV $delta，读数为 [$text]"
            }
        }
    }
    function Assert-CopiedReadings([int]$index) {
        $copy = [Windows.Forms.Keys]::Control -bor [Windows.Forms.Keys]::C
        if (!(Call $form HandleReadoutKey @($copy,$sink))) {throw '多通道读数未处理 Ctrl+C'}
        $lines = $clipboard.text.TrimEnd() -split '\r?\n'
        $expected = @{}
        foreach ($f in $frames) {
            $r = $f.ShownRecord
            foreach ($ch in $f.ReadChannels()) {
                $expected["$($r.CardIndex)/$($r.RoundNumber)/CH$ch"] = $r.Samples[$r.Channels.IndexOf($ch)][$index]
            }
        }
        if ($lines.Length -ne $expected.Count+1) {throw '复制的行数与各卡所选通道数之和不符'}
        foreach ($line in $lines[1..($lines.Length-1)]) {
            $cells = $line -split ([char]9)
            $key = "$($cells[0])/$($cells[1])/$($cells[3])"
            if ($cells.Count -ne 5 -or [int]$cells[2] -ne $index -or !$expected.ContainsKey($key) -or
                [Math]::Abs([double]::Parse($cells[4],$culture)-$expected[$key]) -gt 1e-9) {throw "TSV 行错配或精度丢失 [$line]"}
            $expected.Remove($key)
        }
    }
    function Read-TestRecord([int[]]$channels) {
        $r = [Activator]::CreateInstance($original.GetType(),$true)
        foreach ($f in $r.GetType().GetFields()) { $f.SetValue($r,$f.GetValue($original)) }
        $r.Channels = [Collections.Generic.List[int]]::new()
        $r.Samples = [double[][]]::new($channels.Length)
        $r.RoundNumber++
        for ($c=0; $c -lt $channels.Length; $c++) {
            $ch = $channels[$c]
            $r.Channels.Add($ch)
            $r.Samples[$c] = [double[]]::new($r.TotalPoints)
            for ($i=0; $i -lt $r.TotalPoints; $i++) { $r.Samples[$c][$i] = ($ch+1)*0.127*$i-13*$ch }
        }
        return $r
    }
    try {
        $focusEntry = $form.Controls.Find('focusTrigger',$true)
        if ($focusEntry.Count -ne 1) {throw '对比条缺少聚焦触发入口'}
        $focusEntry[0].PerformClick()
        foreach ($f in $frames) {
            $p = $f.ShownRecord.PreTriggerPoints
            if ($f.Last - $f.First -ge $f.ShownRecord.TotalPoints-1 -or
                [Math]::Abs(($f.First+$f.Last)*0.5-$p) -gt 1) {throw '聚焦没有在本卡的触发点附近居中'}
        }
        Click 'compareView'
        if (!(Call $form ProcessCmdKey @([Windows.Forms.Message]::new(),([Windows.Forms.Keys]'Control,T')))) {throw 'Ctrl+T 未处理'}
        $v = (Field $form overlay).Snapshot()
        if ($v.Last-$v.First -ge $original.TotalPoints-1 -or [Math]::Abs(($v.First+$v.Last)*0.5-$v.Reference.PreTriggerPoints) -gt 1) {throw '叠加视图未聚焦触发'}
        Click 'compareView'; Click 'resetViews'
        $ch2box = $source.Controls.Find('legend1CH2',$true)[0]
        function Channel-Command($id) {
            $menu = $ch2box.ContextMenuStrip
            $menu.Show($ch2box,0,$ch2box.Height); Pump
            try { $menu.Items[$id].PerformClick() } finally { $menu.Close(); Pump }
        }
        Channel-Command onlyChannel
        foreach ($f in $frames) {if ((Field $f boxes)[0].Checked -or !(Field $f boxes)[2].Checked) {throw '跨卡仅显示 CH2 失败'}}
        $ch2box.Checked = $false
        Channel-Command syncChannel
        foreach ($f in $frames) {if ((Field $f boxes)[2].Checked) {throw '跨卡同步 CH2 显隐失败'}}
        Channel-Command showAllChannels
        foreach ($f in $frames) {
            $shown=Field $f boxes
            if (@(0..3 | Where-Object { !$shown[$_].Checked }).Count -or $shown[4].Checked) {throw '显示所有已采通道失败'}
        }
        Assert-Choices $source '0'
        $menu = Open-Choices $source
        try {
            $live = @($menu.Items | Where-Object {$_.Available -and $_.Name -match '^readCH[0-7]$'} | ForEach-Object Name)
            if (($live -join ',') -ne 'readCH0,readCH1,readCH2,readCH3' -or !$menu.Items['readCH0'].Checked -or $menu.Items['readCH2'].Checked) {
                throw '菜单选项与当前已采且显示的通道或默认读数不符'
            }
        } finally { $menu.Close(); Pump }
        Toggle-Choice $source 2
        Assert-Choices $source '0,2'
        Assert-Choices $follower '0'
        Toggle-Choice $follower 2
        # Keep CH0 and CH2 visible for the sparse-readout assertions below.
        (Field $source boxes)[1].Checked = $false
        (Field $source boxes)[3].Checked = $false
        $b0 = $source.Controls.Find('legend1CH0',$true)[0]
        $b2 = $source.Controls.Find('legend1CH2',$true)[0]
        $b2.Checked = $false; Assert-Choices $source '0'
        $b0.Checked = $false; Assert-Choices $source ''
        $b0.Checked = $true; $b2.Checked = $true; Assert-Choices $source '0,2'
        Activate-Source
        $ref = 173
        Call $form SetReference @($ref,$source)
        $previous = $source.ReadoutIndex
        foreach ($key in @([Windows.Forms.Keys]::Right,([Windows.Forms.Keys]::Shift -bor [Windows.Forms.Keys]::Left))) {
            if (!(Call $form HandleReadoutKey @($key,$sink))) {throw '多通道读取时键盘步进失效'}
            $index = $source.ReadoutIndex
            $offset = if ($key -eq [Windows.Forms.Keys]::Right) {1} else {-10}
            if ($index -ne $previous+$offset -or $follower.ReadoutIndex -ne $index) {throw '多通道采样点步进或跨卡联动错误'}
            foreach ($f in $source,$follower) { Assert-ReadValues (Call $f CursorHudText @($false)) $f $index $ref @(0,2) }
            Assert-ReadValues (Field $form multiReadValues).Text $source $index $ref @(0,2)
            Assert-CopiedReadings $index
            $previous = $index
        }
        Shot 'multi-read-ab'
        $source.ShowRecord((Read-TestRecord @(2,4)))
        Assert-Choices $source '2'
        $source.ShowRecord((Read-TestRecord @(0..7)))
        $combo = Field $source readBox
        $combo.SelectedItem = 'CH0'
        Assert-Choices $source '0'
        foreach ($ch in 1..7) { Toggle-Choice $source $ch }
        Assert-Choices $source '0,1,2,3,4,5,6,7'
        $form.ClientSize = [Drawing.Size]::new(550,490); Pump
        Activate-Source
        Call $form SetReference @($ref,$source)
        $strip = Field $form multiReadPanel
        $label = Field $form multiReadValues
        if (!$strip.Visible -or !$label.Visible -or $strip.Height -le 0) {throw '窄窗未显示多通道完整读数区'}
        Assert-ReadValues $label.Text $source $source.ReadoutIndex $ref @(0..7)
        if (!$strip.ClientRectangle.Contains($label.Bounds)) {throw '550 窄窗读取区未排下八路数值及差值'}
        $lines = $label.Text -split '\r?\n'
        if ($lines.Length -ne 5) {throw '八路读数应为标题及四行双列'}
        foreach ($i in 0..3) {
            if ($lines[$i+1] -notmatch ("CH"+$i+"\b.*CH"+($i+4)+"\b")) {throw "双列读数行顺序错误：$($lines[$i+1])"}
        }
        $copyEntry = $strip.Controls['copyMultiRead']
        if ($null -eq $copyEntry -or !$copyEntry.Enabled -or !$strip.ClientRectangle.Contains($copyEntry.Bounds)) {throw '窄窗缺少可用的复制读数按钮'}
        Assert-CopiedReadings $source.ReadoutIndex
        $expectedTsv = $clipboard.text
        $stripHeight = $strip.Height
        foreach ($name in 'tools','legend') {
            $flow = Field $source $name
            foreach ($c in $flow.Controls) {
                if ($c.Visible -and !$flow.ClientRectangle.Contains($c.Bounds)) {throw "八通道窄窗布局裁切 $($c.Name)"}
            }
        }
        Shot 'multi-read-550'
        Call $source OnCanvasLeave @((Field $source canvas),[EventArgs]::Empty)
        $clipboard.text = ''
        Call $form CopyPanelReadout @($sink)
        if ($clipboard.text -cne $expectedTsv -or !$copyEntry.Enabled) {throw '离开画布移动到复制按钮后，复制结果与 Ctrl+C 不一致'}
        if ((Field $source readout).Text -ne '光标关闭' -or $label.Text -match '\bmV\b' -or $strip.Height -ne $stripHeight) {
            throw '离开波形后仍保留过时读数，或读数区高度使布局抖动'
        }
        'MULTI READ OK'
    } finally {
        $form.ClientSize = $originalSize
        $source.ShowRecord($original)
        foreach ($f in $source,$follower) {
            $combo = Field $f readBox
            $combo.SelectedItem = 'CH2'; $combo.SelectedItem = 'CH0'
        }
        Call $form ResetViews @(); Pump
    }
}
