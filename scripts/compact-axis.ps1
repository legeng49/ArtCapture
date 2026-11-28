# Compare the actual GDI+ axis with complete glyphs rendered by the same installed font.
function Get-AxisMask($bitmap, $width, $dark = $false) {
    for ($y = 0; $y -lt $bitmap.Height; $y++) {
        $pixels = [char[]]::new($width)
        for ($x = 0; $x -lt $width; $x++) {
            $brightness = $bitmap.GetPixel($x,$y).GetBrightness()
            $pixels[$x] = if (($dark -and $brightness -gt 0.45) -or (!$dark -and $brightness -lt 0.65)) { '#' } else { '.' }
        }
        -join $pixels
    }
}

function Find-AxisText($raster, $font, $theme, $text, $top, $bottom, $kind = 'Y', $minX = 0) {
    $stamp = [Drawing.Bitmap]::new(120,42)
    $g = [Drawing.Graphics]::FromImage($stamp)
    $brush = [Drawing.SolidBrush]::new($theme.TextSecondary)
    $format = if ($kind -eq 'Unit') { [Drawing.StringFormat]::GenericTypographic } else { [Drawing.StringFormat]::GenericDefault }
    $format.Alignment = if ($kind -eq 'X') { 'Center' } else { 'Far' }
    if ($kind -eq 'Y') { $format.LineAlignment = 'Center' }
    try {
        $g.SmoothingMode = 'AntiAlias'
        $g.TextRenderingHint = 'ClearTypeGridFit'
        foreach ($fraction in 0,0.25,0.5,0.75) {
            $g.Clear($theme.CanvasBack)
            $g.DrawString($text,$font,$brush,[Drawing.PointF]::new(78+$fraction,18+$fraction),$format)
            $mask = @(Get-AxisMask $stamp $stamp.Width $theme.IsDark | Where-Object { $_.Contains('#') })
            $left = ($mask | ForEach-Object { $_.IndexOf('#') } | Measure-Object -Minimum).Minimum
            $right = ($mask | ForEach-Object { $_.LastIndexOf('#') } | Measure-Object -Maximum).Maximum
            $width = [int]($right - $left + 1)
            $rows = @($mask | ForEach-Object { $_.Substring($left,$width) })
            for ($y = $top; $y + $rows.Count -le $bottom; $y++) {
                $x = $raster[$y].IndexOf($rows[0],$minX)
                while ($x -ge 0) {
                    $match = $true
                    for ($i = 1; $i -lt $rows.Count; $i++) {
                        if ($raster[$y+$i].Substring($x,$width) -ne $rows[$i]) { $match = $false; break }
                    }
                    if ($match) { return [Drawing.Rectangle]::new($x,$y,$width,$rows.Count) }
                    $x = $raster[$y].IndexOf($rows[0],$x+1)
                }
            }
        }
    } finally {
        $format.Dispose(); $brush.Dispose(); $g.Dispose(); $stamp.Dispose()
    }
}

# Inspect the actual files from the asynchronous export in compare-stage.
function Assert-ExportAxisUnits($directory, $assembly) {
    $font = [Drawing.Font]::new('Consolas',11)
    try {
        $anchor = $null
        foreach ($name in 'single','vertical','overlay') {
            $image = [Drawing.Bitmap]::new((Join-Path $directory "$name.png"))
            try {
                $palette = if ($image.GetPixel(0,0).GetBrightness() -lt 0.5) { 'Dark' } else { 'Light' }
                $theme = $assembly.GetType('ArtCapture.UiTheme').GetField($palette).GetValue($null)
                $count = if ($name -eq 'vertical') { 5 } else { 1 }
                $rowHeight = [int][Math]::Floor(($image.Height-88)/$count)
                for ($i=1; $i -le $count; $i++) {
                    $rowEnd = 88+$i*$rowHeight
                    $corner = $image.Clone([Drawing.Rectangle]::new(0,$rowEnd-64,116,64),$image.PixelFormat)
                    try {
                        $raster = @(Get-AxisMask $corner $corner.Width $theme.IsDark)
                        $unit = Find-AxisText $raster $font $theme 'mV' 24 $corner.Height 'Unit'
                        if (!$unit) { throw "$name.png 图框 $i 的 X 轴刻度行缺少完整 mV 单位" }
                        if ($null -eq $anchor) { $anchor = $unit.Location }
                        if ($unit.Location -ne $anchor) { throw "$name.png 图框 $i 的 mV 单位坐标不一致" }
                    } finally { $corner.Dispose() }
                }
            } finally { $image.Dispose() }
        }
    } finally { $font.Dispose() }
}

function Test-MillivoltLabels($frames, $outputDirectory) {
    $ranges = 200,500,1000,5000,10000
    $firstOffset = $null
    for ($i=0; $i -lt $frames.Count; $i++) {
        $frame = $frames[$i]
        $canvas = Field $frame canvas
        $area = $frame.GetType().GetMethod('PlotArea',$private).Invoke($frame,@())
        $view = $frame.Snapshot()
        $range = $ranges[$i]
        $view.FixedMin = -[double]$range
        $view.FixedMax = [double]$range
        $view.TimeAxis = $false
        $font = $view.Theme.GetType().GetField('Hint').GetValue($null)
        $image = [Drawing.Bitmap]::new($canvas.ClientSize.Width,$canvas.ClientSize.Height)
        $g = [Drawing.Graphics]::FromImage($image)
        try {
            $g.Clear($view.Theme.CanvasBack)
            [double]$low = 0; [double]$high = 0
            $area = $view.DrawMeasured($g,$area,$font,$false,[ref]$low,[ref]$high)
            if ($range -eq 10000) {
                $image.Save((Join-Path $outputDirectory 'axis-range-10000.png'),[Drawing.Imaging.ImageFormat]::Png)
            }
            $raster = @(Get-AxisMask $image ($area.Left + 36))
            $half = [int]($image.Height / 2)
            $positive = Find-AxisText $raster $font $view.Theme "$range" 0 $half
            $negative = Find-AxisText $raster $font $view.Theme "-$range" $half $image.Height
            $unit = Find-AxisText $raster $font $view.Theme 'mV' ($area.Bottom+1) $image.Height 'Unit'
            $firstTick = Find-AxisText $raster $font $view.Theme '0' ($area.Bottom+1) $image.Height 'X' ($area.Left-2)
            Check ($null -ne $positive) "+$range mV 纵轴最高刻度字形缺失、裁切或被遮挡"
            Check ($null -ne $negative) "-$range mV 纵轴最低刻度字形缺失、裁切或被遮挡"
            Check ($null -ne $firstTick) "±$range mV 首个 X 刻度字形缺失或被遮挡"
            Check ($null -ne $unit) "±$range mV 单位未完整显示在 X 轴刻度行"
            if ($unit) {
                # Card heights may differ by a pixel after dividing the workspace into five rows.
                $offset = [Drawing.Point]::new($unit.Right,$unit.Top - $area.Bottom)
                if ($null -eq $firstOffset) { $firstOffset = $offset }
                Check ($firstOffset -eq $offset) "±$range mV 单位在五卡之间错位"
                Check ([Math]::Abs($unit.Right - ($area.Left-6)) -le 2) "±$range mV 单位没有右对齐到纵轴"
                if ($negative) { Check (!$negative.IntersectsWith($unit)) "mV 与 -$range 刻度重叠" }
                if ($firstTick) { Check ($unit.Right -lt $firstTick.Left) 'mV 与首个 X 刻度重叠' }
            }
        } finally {
            $g.Dispose(); $image.Dispose()
        }
    }
}
