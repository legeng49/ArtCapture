param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),
    [string]$Output = (Join-Path $PSScriptRoot '..\build\overlay-selection')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
. (Join-Path $PSScriptRoot 'overlay-cursor-style.ps1')
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Exe))
$private = [Reflection.BindingFlags]'Instance,NonPublic'
function Field($object, $name) { ,$object.GetType().GetField($name,$private).GetValue($object) }
function Pump { [Windows.Forms.Application]::DoEvents() }
function Wait-For($description, [scriptblock]$condition) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        Pump
        if (& $condition) { return }
        Start-Sleep -Milliseconds 15
    } while ($timer.Elapsed.TotalSeconds -lt 20)
    throw "等待超时：$description"
}
function Click($id) { $form.Controls.Find($id,$true)[0].PerformClick(); Pump }
function Choose-Channel([int]$number) {
    $button = @($strip.Controls | Where-Object Text -eq "CH$number")
    if ($button.Count -ne 1 -or !$button[0].Enabled) { throw "无法切换叠加通道 CH$number" }
    $button[0].PerformClick()
    Pump
}
function Card-Pill([int]$number) {
    $pill = @($strip.Controls | Where-Object {
        $_ -is [Windows.Forms.CheckBox] -and $_.ColorIndex -eq ($number-1)
    })
    if ($pill.Count -ne 1) { throw "未找到唯一的第 $number 张卡选择开关" }
    $pill[0]
}
function Open-ChannelPicker {
    $picker = $overlay.Controls.Find('overlayChannelPicker',$true)
    if ($picker.Count -ne 1 -or !$picker[0].Visible -or !$picker[0].Enabled) {
        throw '当前叠加图中无法打开逐卡通道选择'
    }
    $picker[0].PerformClick()
    Pump
    $menu = $picker[0].ContextMenuStrip
    if (!$menu -or !$menu.Visible) { throw '点击选通道后未显示逐卡通道菜单' }
    ,$menu
}
function Toggle-OverlayChannel([int]$card, [int]$channel, [bool]$wasChecked) {
    $menu = Open-ChannelPicker
    try {
        $items = $menu.Items.Find("overlayCard${card}CH${channel}",$true)
        if ($items.Count -ne 1 -or !$items[0].Enabled -or $items[0].Checked -ne $wasChecked) {
            throw "选通道菜单的第 ${card} 卡 CH${channel} 可用态或勾选状态错误"
        }
        $items[0].PerformClick()
        Pump
    } finally { if (!$menu.IsDisposed) { $menu.Close(); Pump } }
    $legend = $form.Controls.Find("legend${card}CH${channel}",$true)
    if ($legend.Count -ne 1 -or $legend[0].Checked -eq $wasChecked) {
        throw "叠加编辑第 ${card} 卡 CH${channel} 后，纵向图例未同步"
    }
}
function Assert-Traces([int]$channel, [int[]]$numbers) {
    $view = $overlay.Snapshot()
    $actual = @()
    if ($null -ne $view) {
        foreach ($trace in $view.Traces) {
            if ($trace.ChannelStyle -ne 0) { throw "仅显示 CH$channel 时每条曲线均应使用实线，实际线型 $($trace.ChannelStyle)" }
            if ($trace.Channel -ne $channel -or $trace.ColorIndex -ne ($trace.Record.CardIndex-1)) {
                throw '叠加通道或原卡颜色错误'
            }
            $actual += $trace.Record.CardIndex
        }
    }
    if (($actual -join ',') -ne ($numbers -join ',')) {
        throw "CH$channel 应叠加卡 [$numbers]，实际为 [$actual]"
    }
    if ($numbers.Count -and $view.Reference.CardIndex -notin $numbers) {
        throw "时间轴使用了未选中卡 $($view.Reference.CardIndex)"
    }
}
function Assert-Readout([int[]]$numbers, [int]$channel) {
    $view = $overlay.Snapshot()
    $text = $overlay.GetType().GetMethod('ReadValues',$private).Invoke($overlay,@([int]20))
    $cardLines = [regex]::Matches($text,'(?m)^第(\d+)卡 · R\d+ · CH(\d+)')
    $actual = @($cardLines | ForEach-Object {$_.Groups[1].Value})
    if (($actual -join ',') -ne ($numbers -join ',')) { throw "光标读数与选卡不符：$text" }
    if (@($cardLines | Where-Object {$_.Groups[2].Value -ne "$channel"}).Count -or
        $text -notmatch ('基准 卡'+$numbers[0]+'(?:\s|$)')) { throw "读数通道或默认基准卡错误：$text" }
    $spread = '—'
    if ($numbers.Count -ge 2) {
        $bounds = $view.Traces | ForEach-Object {$_.Data[20]} | Measure-Object -Minimum -Maximum
        $spread = ($bounds.Maximum-$bounds.Minimum).ToString('0.###',[Globalization.CultureInfo]::InvariantCulture)+' mV'
    }
    if ($text -notmatch ('ΔMax-Min\s+'+[regex]::Escape($spread)+'$')) { throw "应显示极差 $spread，实际为 $text" }
}
function Assert-MixedSelection([int]$first, [int]$second) {
    $view = $overlay.Snapshot()
    $expected = @("$first/0","$first/2","$second/2")
    $actual = @($view.Traces | ForEach-Object { "$($_.Record.CardIndex)/$($_.Channel)" } | Sort-Object)
    if (($actual -join ',') -ne ($expected -join ',')) {
        throw "已显示CH模式应叠加 [$expected]，实际为 [$actual]"
    }
    foreach ($trace in $view.Traces) {
        $i = $trace.Record.Channels.IndexOf($trace.Channel)
        if ($trace.Data[20] -ne $trace.Record.Samples[$i][20] -or
            $trace.ColorIndex -ne ($trace.Record.CardIndex-1) -or $trace.ChannelStyle -ne $trace.Channel) {
            throw "曲线的采样值、原卡颜色或通道线型错误：$($trace.Label)"
        }
    }
    $text = $overlay.GetType().GetMethod('ReadValues',$private).Invoke($overlay,@([int]20))
    foreach ($channel in 0,2) {
        $section = [regex]::Match($text,"(?ms)^CH$channel[ ]+基准 卡$first[^\n]*\n(.*?)(?=^CH\d|\z)")
        if (!$section.Success) { throw "缺少 CH$channel 独立基准：$text" }
        $numbers = [regex]::Matches($section.Groups[1].Value,"(?m)^第(\d+)卡 · R\d+ · CH$channel") |
            ForEach-Object { $_.Groups[1].Value }
        $wanted = if ($channel -eq 0) { "$first" } else { "$first,$second" }
        if (($numbers -join ',') -ne $wanted) { throw "CH$channel 读数卡号错误：$text" }
        $spread = '—'
        if ($channel -eq 2) {
            $values = $view.Traces | Where-Object Channel -eq 2 | ForEach-Object { $_.Data[20] }
            $spread = [Math]::Abs($values[0]-$values[1]).ToString('0.###',[Globalization.CultureInfo]::InvariantCulture)+' mV'
        }
        if ($section.Groups[1].Value -notmatch ('ΔMax-Min\s+'+[regex]::Escape($spread)+'\s*$')) {
            throw "CH$channel 应有独立极差 $spread，实际为 $text"
        }
    }
    $area = $overlay.GetType().GetProperty('Area',$private).GetValue($overlay)
    $move = [Windows.Forms.MouseEventArgs]::new('None',0,$area.Left+20,$area.Top+25,0)
    [void]$overlay.GetType().GetMethod('OnMouseMove',$private).Invoke($overlay,@($move))
    $tsv = $overlay.CopyReadout()
    $tsvRows = [regex]::Matches($tsv,'(?m)^第(\d+)卡 · R\d+ · CH(\d+)\t')
    $pairs = @($tsvRows | ForEach-Object { $_.Groups[1].Value+'/'+$_.Groups[2].Value } | Sort-Object)
    if (($pairs -join ',') -ne ($expected -join ',') -or [regex]::Matches($tsv,'(?m)^ΔMax-Min\t').Count -ne 2) {
        throw "复制的 TSV 没有完整保留三条已显示曲线及两个通道的极差：$tsv"
    }
}
function Write-OverlayExport([string]$path) {
    $env:ARTCAPTURE_PNG_EXPORT_PATH = $path
    Click 'exportPng'
    Wait-For '叠加 PNG' { (Field $form activeExports) -eq 0 }
    if ((Field $form actionNote).Text -ne ('已导出 '+$path)) { throw "叠加 PNG 导出失败：$((Field $form actionNote).Text)" }
}
function Assert-Export([string]$path,[int[]]$numbers) {
    Write-OverlayExport $path
    $bmp = [Drawing.Bitmap]::new($path)
    try {
        if ($bmp.Width -ne 1800 -or $bmp.Height -ne 960) { throw '叠加导出尺寸错误' }
        # The single-channel legend has dots; the multi-channel legend has 48px patterned lines.
        $view = $overlay.Snapshot()
        $palette = $view.Theme.Channels
        $y = if (@($view.Traces | ForEach-Object Channel | Sort-Object -Unique).Count -gt 1) { 99 } else { 98 }
        $swatches = @{}
        $lastX = @{}
        for ($x=28; $x -lt $bmp.Width-30; $x++) {
            $color = $bmp.GetPixel($x,$y).ToArgb()
            if (!$lastX.ContainsKey($color) -or $x-$lastX[$color] -gt 50) { $swatches[$color]++ }
            $lastX[$color]=$x
        }
        foreach ($card in 1..5) {
            $expected = @($numbers | Where-Object {$_ -eq $card}).Count
            if ([int]$swatches[$palette[$card-1].ToArgb()] -ne $expected) {
                throw "导出 PNG 图例中的第 $card 卡与当前选卡不符"
            }
        }
    } finally { $bmp.Dispose() }
}

function Assert-CardChecks($menu, [int]$card, [int[]]$checkedChannels, [int[]]$acquired) {
    $parent = $menu.Items["overlayChannelCard$card"]
    $summary = if ($checkedChannels.Count) { "$($checkedChannels.Count)/$($acquired.Count)" } else { '已隐藏' }
    if (!$menu.Visible -or $parent.Text -ne "第${card}卡 ($summary)") {
        throw "菜单打开时第 $card 卡应回显 ($summary)，实际为 $($parent.Text)"
    }
    foreach ($ch in $acquired) {
        $item = $parent.DropDownItems["overlayCard${card}CH${ch}"]
        if (!$item -or $item.Checked -ne ($ch -in $checkedChannels)) { throw "菜单第 $card 卡 CH$ch 的勾选未刷新" }
    }
}
function Test-BulkSelection([int]$other) {
    $menu = Open-ChannelPicker
    try {
        $p = $menu.Items['overlayChannelCard1']
        $p.Select(); $p.ShowDropDown(); Pump
        Assert-CardChecks $menu 1 @(0,1,2,3) @(0,1,2,3)
        $p.DropDownItems['overlayCard1HideAll'].PerformClick(); Pump
        if (!$p.DropDown.Visible) { throw '隐藏该卡后子菜单被关闭' }
        Assert-CardChecks $menu 1 @() @(0,1,2,3)
        Assert-CardChecks $menu $other @(1,2,3) @(0,1,2,3)
        if ($overlay.Snapshot().Traces.Record.CardIndex -contains 1) { throw '隐藏该卡后仍绘制卡1' }
        $p.DropDownItems['overlayCard1ShowAll'].PerformClick(); Pump
        Assert-CardChecks $menu 1 @(0,1,2,3) @(0,1,2,3)
        $p.DropDownItems['overlayCard1CH2'].PerformClick(); Pump
        Assert-CardChecks $menu 1 @(0,1,3) @(0,1,2,3)
        $p.HideDropDown()
        $menu.Items['overlayShowAllChannels'].PerformClick(); Pump
        foreach ($card in 1..$other) { Assert-CardChecks $menu $card @(0,1,2,3) @(0,1,2,3) }
        if ($overlay.Snapshot().Traces.Count -ne 4*$other) { throw '全部卡显示所有通道后曲线数量不符' }
    } finally { $menu.Close(); Pump }
    Choose-Channel 2
    $menu = Open-ChannelPicker
    try {
        $menu.Items['overlayOnlyChannel'].PerformClick(); Pump
        foreach ($card in 1..$other) { Assert-CardChecks $menu $card @(2) @(0,1,2,3) }
        Assert-Traces 2 @(1..$other)
        $menu.Items['overlayShowAllChannels'].PerformClick(); Pump
    } finally { $menu.Close(); Pump }
    Click 'overlayVisibleChannels'
    Toggle-OverlayChannel $other 0 $true
    # The live round acquired four SDK channels. Select the sparse pair for mixed-view cases.
    foreach ($card in 1..$other) {
        Toggle-OverlayChannel $card 1 $true
        Toggle-OverlayChannel $card 3 $true
    }
}

function Find-HorizontalTrace([Drawing.Bitmap]$bitmap, [Drawing.Color]$color) {
    # A solid constant CH0 signal is drawn at the exact upper/lower limit. Locate the
    # centre of its full-width horizontal stroke, independently of legend or margin sizes.
    $rows = @(for ($y=88; $y -lt $bitmap.Height; $y++) {
        $hits = 0
        foreach ($x in 287,479,697,883,1081,1309,1511,1693) {
            if ($bitmap.GetPixel($x,$y).ToArgb() -eq $color.ToArgb()) { $hits++ }
        }
        if ($hits -ge 6) { $y }
    })
    if (!$rows.Count -or $rows[-1]-$rows[0] -gt 4) { throw "无法从 PNG 的实际水平曲线辨认绘图区边界 ($color)" }
    return ($rows[0] + $rows[-1]) / 2.0
}
function Test-DenseExport([string]$directory) {
    $type = $assembly.GetType('ArtCapture.StoredRecord')
    $show = $form.GetType().GetMethod('ShowOfflineRecords',$private)
    $records = [Activator]::CreateInstance($show.GetParameters()[0].ParameterType)
    foreach ($card in 1..5) {
        $record = [Activator]::CreateInstance($type,$true)
        $record.CardIndex=$card; $record.DeviceId="csv-$card"; $record.RoundNumber=9
        $record.Model='PXIe8586'; $record.SlotLabel="模拟槽$card"; $record.ModeName='离线 CSV'
        $record.TotalPoints=331; $record.SampleCount=331; $record.PreTriggerPoints=33; $record.SampleRateHertz=1000000
        $data=[double[][]]::new(8)
        foreach ($ch in 0..7) {
            $record.Channels.Add($ch)
            $line=[double[]]::new($record.TotalPoints)
            for ($i=0; $i -lt $line.Length; $i++) {
                $line[$i] = if ($ch -eq 0 -and $card -eq 1) { -1000 } elseif ($ch -eq 0 -and $card -eq 2) { 1000 }
                    else { ($card-3)*210 + ($ch-3)*45 + 120*[Math]::Sin($i/31.0 + $ch) }
            }
            $data[$ch]=$line
        }
        $record.Samples=$data
        $records.Add($record)
    }
    $argsShow = [object[]]::new(1)
    $argsShow[0]=$records.PSObject.BaseObject
    [void]$show.Invoke($form,$argsShow); Pump
    $view=$overlay.Snapshot()
    if ($view.Traces.Count -ne 40) { throw '导出前叠加图应包含 5×8 条真实曲线' }
    Choose-Channel 0
    foreach ($n in 4,5) {
        (Card-Pill 5).Checked=($n -eq 5)
        Assert-Traces 0 @(1..$n)
        $small=Join-Path $directory "overlay-$n-CH0.png"
        Write-OverlayExport $small
        $bmp=[Drawing.Bitmap]::new($small)
        try {
            if ($bmp.Width -ne 1800 -or $bmp.Height -ne 960) { throw "$n 条曲线叠加应保留 1800×960" }
        } finally { $bmp.Dispose() }
    }
    Click 'overlayVisibleChannels'
    $setA=$form.GetType().GetMethod('SetReference',$private)
    [void]$setA.Invoke($form,@([int]37,$null))
    $dense=Join-Path $directory 'overlay-40-A37.png'
    Write-OverlayExport $dense
    # Using an equal-width second index leaves all 40 legend entries in the same
    # layout. Any amber text change within the legend must belong to the A index.
    [void]$setA.Invoke($form,@([int]68,$null))
    $alternate=Join-Path $directory 'overlay-40-A68.png'
    Write-OverlayExport $alternate
    $bmp=[Drawing.Bitmap]::new($dense)
    $other=[Drawing.Bitmap]::new($alternate)
    try {
        if ($bmp.Width -ne 1800 -or $bmp.Height -le 960 -or $other.Size -ne $bmp.Size) { throw "40条曲线PNG没有按内容增高：$($bmp.Size)" }
        $bottom=Find-HorizontalTrace $bmp $view.Theme.Channels[0]
        $top=Find-HorizontalTrace $bmp $view.Theme.Channels[1]
        $plotHeight=$bottom-$top
        if ($plotHeight -lt 640) { throw "40条曲线PNG实测绘图区仅 $plotHeight px，要求至少640 px" }
        $digits=0
        for ($y=[int]$top-40; $y -lt [int]$top-6; $y++) {
            for ($x=28; $x -lt $bmp.Width-28; $x++) {
                $p=$bmp.GetPixel($x,$y); $q=$other.GetPixel($x,$y)
                if ($p.ToArgb() -ne $q.ToArgb() -and (($p.R-$p.B -gt 80) -or ($q.R-$q.B -gt 80))) { $digits++ }
            }
        }
        if ($digits -lt 6) { throw '叠加图例尾部没有反映 A #37 → A #68 的琥珀色标尺编号' }
        Write-Output "PASS 40条PNG $($bmp.Width)×$($bmp.Height)，实测绘图区 $plotHeight px (y=$top..$bottom)，标尺图例差异 $digits px；五曲线1800×960"
    } finally { $other.Dispose(); $bmp.Dispose() }
}

function Test-OfflineOverlay([string]$directory) {
    $inputs = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('ArtCapture-overlay-'+[guid]::NewGuid())))
    $recordType = $assembly.GetType('ArtCapture.StoredRecord')
    $writer = $assembly.GetType('ArtCapture.CsvExport').GetMethod('TryWriteFile',
        [type[]]@($recordType,[string],[string].MakeByRefType()))
    $files = [Collections.Generic.List[string]]::new()
    $sourceRecords = [Collections.Generic.List[object]]::new()
    function Add-CsvInput($record,[string]$name) {
        $path = Join-Path $inputs.FullName $name
        $argsOut = [object[]]@($record.PSObject.BaseObject,$path.PSObject.BaseObject,$null)
        if (!$writer.Invoke($null,$argsOut) -or !(Test-Path ([IO.Path]::ChangeExtension($path,'.artcapture.json')))) {
            throw "CSV 或时间元数据写入失败：$($argsOut[2])"
        }
        $files.Add($path)
    }
    $form = $null
    $dialogGuard = [Windows.Forms.Timer]::new()
    try {
        foreach ($card in 4,5) {
            $r = [Activator]::CreateInstance($recordType,$true)
            $r.CardIndex=$card; $r.RoundNumber=$card+3
            $r.SampleRateHertz = if ($card -eq 4) { 1000000 } else { 500000 }
            $r.TotalPoints = if ($card -eq 4) { 640 } else { 320 }
            $r.PreTriggerPoints = $r.TotalPoints/4
            $r.SampleCount = $r.TotalPoints
            if ($card -eq 4) { $r.Channels.Add(0) }
            $r.Channels.Add(2)
            $data = [double[][]]::new($r.Channels.Count)
            for ($c=0; $c -lt $r.Channels.Count; $c++) {
                $values = [double[]]::new($r.TotalPoints)
                for ($i=0; $i -lt $values.Length; $i++) {
                    $x=($i-$r.PreTriggerPoints)*1000000.0/$r.SampleRateHertz
                    $values[$i] = if ($card -eq 5) { -375+120*[Math]::Sin($x/31) }
                        elseif ($r.Channels[$c] -eq 0) { 380+115*[Math]::Sin($x/52) }
                        else { -35+210*[Math]::Exp(-[Math]::Pow(($x-135)/65,2)) }
                }
                $data[$c]=$values
            }
            $r.Samples=$data
            $sourceRecords.Add($r)
            Add-CsvInput $r "card-$card.csv"
        }
        $request = [Activator]::CreateInstance($assembly.GetType('ArtCapture.LaunchRequest'),$true)
        $request.Simulate=$true; $request.Cards=5
        $session = $assembly.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($request))
        $form = [Activator]::CreateInstance($assembly.GetType('ArtCapture.MainForm'),@($session))
        $form.Show(); $form.ClientSize=[Drawing.Size]::new(1440,860); Pump
        $dialogGuard.Interval = 100
        $dialogGuard.add_Tick({
            foreach ($dialog in @([Windows.Forms.Application]::OpenForms | Where-Object Text -eq '确认离线波形时间轴')) {
                $dialog.DialogResult=[Windows.Forms.DialogResult]::Cancel
            }
        })
        $dialogGuard.Start()
        $parameters = [object[]]::new(1)
        $parameters[0]=$files.ToArray()
        $task = $form.GetType().GetMethod('LoadCsvFiles',$private).Invoke($form,$parameters)
        Wait-For '读取两份离线 CSV' { $task.IsCompleted }
        $null=$task.GetAwaiter().GetResult()
        if ((Field $form sourceBadge).Text -ne '离线 CSV' -or (Field $form waveFrames).Count -ne 2) {
            throw "离线载入失败：$((Field $form actionNote).Text)"
        }
        Click 'compareView'
        $overlay = Field $form overlay
        $strip = Field $overlay strip
        Assert-MixedSelection 4 5
        $menu = Open-ChannelPicker
        try {
            $missing = @($menu.Items.Find('overlayCard5CH0',$true) | Where-Object Enabled)
            if ($missing.Count) { throw '离线第5卡未采集的 CH0 仍可勾选' }
        } finally { $menu.Close(); Pump }
        Toggle-OverlayChannel 4 0 $true
        Assert-Traces 2 @(4,5)
        Toggle-OverlayChannel 4 0 $false
        Assert-MixedSelection 4 5
        Choose-Channel 0
        Assert-Traces 0 @(4)
        if ((Card-Pill 5).Enabled) { throw '第5卡未采集 CH0，仍可加入单通道对比' }
        Click 'overlayVisibleChannels'
        Click 'xAxis'
        $view=$overlay.Snapshot()
        $card4=$view.Traces[0].Record
        if (!$view.TimeAxis -or $card4.CardIndex -ne 4 -or $view.Reference.CardIndex -ne 5 -or
            $view.ToSample($card4,100) -ne 200 -or $view.ToAxis($card4,200) -ne 100) {
            throw '两份不同采样率/P的离线曲线未对齐到相同触发时刻'
        }
        Assert-Export (Join-Path $directory 'offline-cards-4-5.png') @(4,4,5)
        Test-OverlayCursorStyle
        (Card-Pill 4).Checked=$false
        Assert-Traces 2 @(5)
        # New CSV files and new rounds, same hardware IDs.
        $files.Clear()
        foreach ($r in $sourceRecords) {
            $r.RoundNumber+=10
            Add-CsvInput $r "next-batch-$($r.CardIndex).csv"
        }
        $parameters[0]=$files.ToArray()
        $reload = $form.GetType().GetMethod('LoadCsvFiles',$private).Invoke($form,$parameters)
        Wait-For '重新导入同编号的离线卡' { $reload.IsCompleted }
        $null=$reload.GetAwaiter().GetResult()
        if (!(Card-Pill 4).Checked -or !(Card-Pill 5).Checked) { throw '新离线批次继承了旧批次的隐藏卡' }
        if ((@($overlay.Snapshot().Traces | ForEach-Object { $_.Record.RoundNumber }) -join ',') -ne '17,17,18') {
            throw '新离线批次没有恢复三条曲线'
        }
        Test-DenseExport $directory
        Write-Output 'PASS 离线 CSV 回看：第4卡 CH0/CH2、第5卡 CH2，跨时钟时间轴及三线 PNG'
    } finally {
        $dialogGuard.Dispose()
        if ($form) { $form.Dispose() }
        foreach ($file in $inputs.GetFiles()) { $file.Delete() }
        $inputs.Delete()
    }
}

$oldPrefs = $env:ARTCAPTURE_NO_PREFS
$oldPng = $env:ARTCAPTURE_PNG_EXPORT_PATH
try {
    $env:ARTCAPTURE_NO_PREFS = '1'
    $directory = (New-Item -ItemType Directory -Force -Path $Output).FullName
    foreach ($count in 5,4) {
        $request = [Activator]::CreateInstance($assembly.GetType('ArtCapture.LaunchRequest'),$true)
        $request.Simulate=$true; $request.Cards=$count
        $request.SimStepMs=20; $request.SimLastMs=50; $request.InitialPoints=128; $request.InitialPreTrigger=16
        $session = $assembly.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($request))
        $form = [Activator]::CreateInstance($assembly.GetType('ArtCapture.MainForm'),@($session))
        try {
            $form.Show()
            $form.ClientSize = [Drawing.Size]::new(1440,860)
            Pump
            $form.Controls.Find('channel2',$true)[0].Checked = $true
            (Field $form startButton).PerformClick()
            Wait-For '模拟波形' { (Field $form waveFrames).Count -eq $count }
            $selected = @(($count-1)..$count)
            $lastCardLegend = $form.Controls.Find("legend$($count)CH0",$true)[0]
            $lastCardLegend.Checked = $false
            Click 'compareView'
            $overlay = Field $form overlay
            $strip = Field $overlay strip
            Test-BulkSelection $count
            foreach ($card in 1..($count-2)) { (Card-Pill $card).Checked=$false }
            Assert-MixedSelection ($count-1) $count
            $firstCard = $count-1
            Toggle-OverlayChannel $firstCard 0 $true
            Assert-Traces 2 $selected
            Assert-Readout $selected 2
            Assert-Export (Join-Path $directory "cards-$($selected -join '-')-picker.png") $selected
            Toggle-OverlayChannel $firstCard 2 $true
            Assert-Traces 2 @($count)
            Toggle-OverlayChannel $count 2 $true
            Assert-Traces 2 @()
            Toggle-OverlayChannel $firstCard 2 $false
            Toggle-OverlayChannel $count 2 $false
            Toggle-OverlayChannel $firstCard 0 $false
            Assert-MixedSelection $firstCard $count
            if ($lastCardLegend.Checked -or !$form.Controls.Find('channel0',$true)[0].Checked -or
                !$form.Controls.Find('channel2',$true)[0].Checked) { throw '叠加图内勾选 CH 改变了其他卡的图例或公共采集通道' }
            Assert-Export (Join-Path $directory "cards-$($selected -join '-')-mixed.png") @(($count-1),($count-1),$count)
            Choose-Channel 2
            Assert-Traces 2 $selected
            Assert-Readout $selected 2
            Assert-Export (Join-Path $directory "cards-$($selected -join '-')-CH2.png") $selected
            Choose-Channel 0
            Assert-Traces 0 @($count-1)
            Assert-Readout @($count-1) 0
            if ((Card-Pill $count).Enabled) { throw "纵向已隐藏 CH0 的卡 $count 仍可加入叠加" }
            Click 'overlayVisibleChannels'
            Assert-MixedSelection ($count-1) $count
            Choose-Channel 0
            Click 'compareView'
            $lastCardLegend.Checked = $true
            Click 'compareView'
            Assert-Traces 0 $selected
            foreach ($card in $selected) { (Card-Pill $card).Checked=$false }
            Assert-Traces 0 @()
            $env:ARTCAPTURE_PNG_EXPORT_PATH=Join-Path $directory ([Guid]::NewGuid().ToString('N')+'.png')
            Click 'exportPng'
            if ((Field $form activeExports) -or (Test-Path -LiteralPath $env:ARTCAPTURE_PNG_EXPORT_PATH)) {
                throw '空选择仍执行了叠加导出'
            }
            (Card-Pill $count).Checked=$true
            Assert-Traces 0 @($count)
            Assert-Readout @($count) 0
            foreach ($card in 1..$count) {
                if (!$form.Controls.Find("participateCard$card",$true)[0].Checked) { throw '叠加选卡改变了采集参与状态' }
            }
            if ($count -eq 5) {
                # Publishing in both layouts exercises the inactive-overlay bitmap release path as well.
                foreach ($vertical in $false,$true) {
                    if ($vertical) { Click 'compareView' }
                    $lastFrame=(Field $form waveFrames).Values | Where-Object { $_.ShownRecord.CardIndex -eq $count }
                    $round=$lastFrame.ShownRecord.RoundNumber
                    (Field $form startButton).PerformClick()
                    Wait-For '发布下一实时轮次' { $lastFrame.ShownRecord.RoundNumber -gt $round }
                    if ($vertical) { Click 'compareView' }
                    Assert-Traces 0 @($count)
                    if ((Card-Pill 1).Checked) { throw '实时轮次替换后丢失用户隐藏卡选择' }
                }
            }
            Write-Output "PASS $count 卡：叠加图内独立勾选CH、保留卡号、读数、极差、PNG、全不选及恢复"
        } finally { $form.Dispose() }
    }
    Test-OfflineOverlay $directory
    Write-Output 'OVERLAY SELECTION OK'
} finally {
    $env:ARTCAPTURE_NO_PREFS=$oldPrefs
    $env:ARTCAPTURE_PNG_EXPORT_PATH=$oldPng
}
