param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$wave = $assembly.GetType('ArtCapture.WaveFrame',$true)
$recordType = $assembly.GetType('ArtCapture.StoredRecord',$true)
$flags = [Reflection.BindingFlags]'NonPublic,Instance'
function Field($frame,$name) { ,$wave.GetField($name,$flags).GetValue($frame) }
function Action($frame,$name,[object[]]$values) { $wave.GetMethod($name,$flags).Invoke($frame,$values) }
function Render($canvas,$bitmap) { $canvas.DrawToBitmap($bitmap,$canvas.ClientRectangle) }
Add-Type @"
using System;
public static class CursorData {
    public static double[] Channel(int points, int channel) {
        var data = new double[points];
        for (int i=0; i<points; i++) data[i] = 125.01234567890123 * Math.Sin(i * 0.001 + channel);
        return data;
    }
}
"@
foreach ($cards in 4,5) {
    $hostForm = New-Object Windows.Forms.Form
    $hostForm.Size = New-Object Drawing.Size 1000,650
    $hostForm.AutoScroll = $true
    try {
        foreach ($id in 1..$cards) {
            $record = [Activator]::CreateInstance($recordType,$true)
            $record.TotalPoints = 100003
            $record.SampleCount = $record.TotalPoints
            $record.RoundNumber = 1
            $record.CardIndex = $id
            $record.Samples = [double[][]]::new(4)
            foreach ($ch in 0..3) {
                $record.Channels.Add($ch)
                $record.Samples[$ch] = [CursorData]::Channel($record.TotalPoints,$ch)
            }
            $frame = [Activator]::CreateInstance($wave,$true)
            $hostForm.Controls.Add($frame)
            $frame.Top = ($id-1) * $frame.Height
            $frame.ShowRecord($record)
        }
        $hostForm.Show()
        foreach ($frame in $hostForm.Controls) {
            $canvas = Field $frame canvas
            $record = $frame.ShownRecord
            $bitmap = New-Object Drawing.Bitmap $canvas.Width,$canvas.Height
            try {
                Render $canvas $bitmap
                $cache = Field $frame waveImage
                $area = Action $frame PlotArea @()
                $y = $area.Top + 8
                $event = [Windows.Forms.MouseEventArgs]::new('Left',1,$area.Left,$y,0)
                Action $frame OnCanvasDown @($canvas,$event)
                Action $frame OnCanvasUp @($canvas,$event)
                $selector = Field $frame readBox
                $selector.SelectedItem = 'CH2'
                $bounds = $frame.Bounds
                $readout = Field $frame readout
                $invalid = [Collections.Generic.List[Drawing.Rectangle]]::new()
                $handler = [Windows.Forms.InvalidateEventHandler]{ param($sender,$e) $invalid.Add($e.InvalidRect) }
                $canvas.add_Invalidated($handler)
                try {
                    foreach ($step in 1..160) {
                        $x = $area.Left + [int]($area.Width * $step / 161)
                        $event = [Windows.Forms.MouseEventArgs]::new('None',0,$x,$y,0)
                        Action $frame OnCanvasMove @($canvas,$event)
                        $idx = [int][Math]::Round(($x-$area.Left)/$area.Width*($record.TotalPoints-1))
                        $value = $record.Samples[2][$idx].ToString('R',[Globalization.CultureInfo]::InvariantCulture)
                        if ($readout.Text -ne "光标 CH2 序号$idx $value mV") { throw "原始点读数异常 $($readout.Text)" }
                        if ($step % 16 -eq 0) { Render $canvas $bitmap }
                        if ($frame.Bounds -ne $bounds -or -not [object]::ReferenceEquals($cache,(Field $frame waveImage))) { throw '移动时重排或重建波形' }
                    }
                    Action $frame OnCanvasLeave @($canvas,[EventArgs]::Empty)
                } finally { $canvas.remove_Invalidated($handler) }
                if ($invalid.Count -lt 160 -or @($invalid | Where-Object { $_.Width -gt 11 -or $_.Height -gt 11 }).Count) { throw '光标未局部刷新' }
                if ($readout.Text -ne '光标关闭') { throw '移出未关闭' }
                Render $canvas $bitmap
                foreach ($px in 0..30) {
                    $x = $area.Left + [int]($area.Width*$px/30)
                    if ($bitmap.GetPixel($x,$y) -ne $cache.GetPixel($x,$y)) { throw '移出后背景未恢复' }
                }
                $boxes = Field $frame boxes
                if ($boxes[4].Enabled) { throw '未采通道可操作' }
                $boxes[2].Checked = $false
                Render $canvas $bitmap
                if ([object]::ReferenceEquals($cache,(Field $frame waveImage)) -or $selector.Items.Contains('CH2')) { throw '隐藏曲线未刷新' }
                $boxes[2].Checked = $true
                Action $frame ZoomIn @($frame,[EventArgs]::Empty)
                Render $canvas $bitmap
                if ((Field $frame viewLast) -ge $record.TotalPoints-1) { throw '放大失败' }
                Action $frame ShowAll @($frame,[EventArgs]::Empty)
                Render $canvas $bitmap
                if ((Field $frame viewFirst) -ne 0 -or (Field $frame viewLast) -ne $record.TotalPoints-1) { throw '全图恢复失败' }
            } finally { $bitmap.Dispose() }
        }
        Write-Output "$cards 卡通过，每卡四通道、100003 点、160 次移动，逐点 mV 与局部重绘均吻合"
    } finally { $hostForm.Dispose() }
}
