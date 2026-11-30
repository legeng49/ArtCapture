param([string]$Exe=(Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),[string]$Output=(Join-Path $PSScriptRoot '..\build\round019'))
$ErrorActionPreference='Stop'
$env:ARTCAPTURE_NO_PREFS='1'
$env:ARTCAPTURE_NO_UPDATE='1'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class CardDragInput {
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    public static void Mouse(IntPtr hwnd, uint message, int y) {
        int keys = message == 0x202 ? 0 : 1;
        SendMessage(hwnd, message, (IntPtr)keys, (IntPtr)(6 | ((y & 0xffff) << 16)));
    }
}
'@
[Windows.Forms.Application]::EnableVisualStyles()
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$flags=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$static=[Reflection.BindingFlags]'Static,Public,NonPublic'
$out=[IO.Directory]::CreateDirectory($Output).FullName
function Field($o,$n){,$o.GetType().GetField($n,$flags).GetValue($o)}
function Call($o,$n,[object[]]$a=@()){,$o.GetType().GetMethod($n,$flags).Invoke($o,$a)}
function Check($ok,$message){if(!$ok){throw $message}}
function Pump{[Windows.Forms.Application]::DoEvents()}
function Until([scriptblock]$test,[string]$message){
    $clock=[Diagnostics.Stopwatch]::StartNew()
    do{Pump;if(&$test){return};Start-Sleep -Milliseconds 15}while($clock.Elapsed.TotalSeconds -lt 15)
    throw $message
}
function Button($name){$form.Controls.Find($name,$true)[0].PerformClick();Pump}
function Shot($name){
    $bmp=[Drawing.Bitmap]::new($form.Width,$form.Height)
    try{$form.DrawToBitmap($bmp,[Drawing.Rectangle]::new(0,0,$bmp.Width,$bmp.Height))
        $bmp.Save((Join-Path $out "$name.png"))}finally{$bmp.Dispose()}
}
function Digest($record){
    $sha=[Security.Cryptography.SHA256]::Create()
    $mem=[IO.MemoryStream]::new()
    try{
        foreach($data in $record.Samples){$raw=[byte[]]::new($data.Length*8);[Buffer]::BlockCopy($data,0,$raw,0,$raw.Length);$mem.Write($raw,0,$raw.Length)}
        $mem.Position=0;[BitConverter]::ToString($sha.ComputeHash($mem)).Replace('-','')
    }finally{$sha.Dispose();$mem.Dispose()}
}
function SelectChannel($frame,[int]$ch){(Field $frame readBox).SelectedItem="CH$ch"}
function Start-Capture{
    (Field $form startButton).PerformClick()
    Until { (Field $form rounds).CanSave -and !(Field $form rounds).CanEndWait } 'simulator did not publish'
}
function Order {(@((Field $form rows)|ForEach-Object DeviceId) -join ',')}
function FlowOrder {(@((Field $form cardFlow).Controls|Where-Object { $_.GetType().Name -eq 'CardRow' }|ForEach-Object DeviceId) -join ',')}
$request=[Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'),$true)
$request.Simulate=$true; $request.Cards=5; $request.SimStepMs=20; $request.SimLastMs=50
$request.InitialPoints=4096; $request.InitialPreTrigger=256
$session=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($request))
$form=[Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session))
try{
    $form.ClientSize=[Drawing.Size]::new(1680,900)
    $form.Show(); Pump
    $rows=Field $form rows
    $flow=Field $form cardFlow
    $fromOrder=Order
    $indicator=Field $form dragIndicator
    $moved=$rows[2]
    Check (Call $form BeginCardDrag @($moved)) 'begin drag'
    $target=$rows[0]; $y=$target.Top+3
    Call $form UpdateCardDrag @($flow.PointToScreen([Drawing.Point]::new(12,$y)))
    Check ($indicator.Visible -and $indicator.Text -eq '↑ 上移至第 1 位' -and (Order) -eq $fromOrder -and (FlowOrder) -eq $fromOrder) 'upward preview'
    Check ((Field $form dropEdgeCard) -eq $target -and (Field $target dropEdgeBottom) -eq $false) 'insertion line was not at the upper edge of the target'
    Shot 'drag-up'
    Call $form EndCardDrag @($true)
    Check ($rows[0] -eq $moved -and (FlowOrder) -eq (Order) -and $null -ne (Field $form cardAnimation)) 'release did not commit exactly once'
    $landing=(Field $form cardAnimationTargets)[$moved]
    Until { $null -eq (Field $form cardAnimation) } 'card animation timer still active'
    Check ($moved.Top -eq $landing -and (Field $moved dragHighlight) -eq 0) 'animation did not align'
    (Field $form themeButton).PerformClick();Pump
    $target=$rows[2]
    Check (Call $form BeginCardDrag @($moved)) 'second drag'
    Call $form UpdateCardDrag @($flow.PointToScreen([Drawing.Point]::new(12,($target.Bottom-3))))
    Check ($indicator.Text -eq '↓ 下移至第 3 位' -and $rows[0] -eq $moved) 'downward preview'
    Check ((Field $form dropEdgeCard) -eq $target -and (Field $target dropEdgeBottom) -eq $true) 'insertion line was not at the lower edge of the target'
    Shot 'drag-down'
    Call $form EndCardDrag @($true)
    Until { $null -eq (Field $form cardAnimation) } 'downward animation timer still active'
    Check ((Order) -eq $fromOrder -and (FlowOrder) -eq $fromOrder) 'downward commit'
    Check (Call $form BeginCardDrag @($rows[0])) 'escape test begin'
    Call $form UpdateCardDrag @($flow.PointToScreen([Drawing.Point]::new(10,($rows[2].Bottom-2))))
    Check (Call $form ProcessCmdKey @([Windows.Forms.Message]::new(),[Windows.Forms.Keys]::Escape)) 'Escape did not cancel'
    Check ((Order) -eq $fromOrder -and !$indicator.Visible -and (Field $rows[0] dragHighlight) -eq 0) 'cancel changed card order or left a highlight'
    $handle=Field $rows[0] dragButton
    [CardDragInput]::Mouse($handle.Handle,0x201,6)
    [CardDragInput]::Mouse($handle.Handle,0x200,($rows[2].Bottom-$rows[0].Top-16))
    Check ($indicator.Visible -and $handle.Capture) 'native drag never captured'
    $handle.Capture=$false;Pump
    Check ((Order) -eq $fromOrder -and !$indicator.Visible) 'lost capture committed a move'
    [CardDragInput]::Mouse($handle.Handle,0x201,6)
    [CardDragInput]::Mouse($handle.Handle,0x200,($rows[1].Bottom-$rows[0].Top-16))
    $nativeTarget=Field $form dragTargetIndex
    Check ($nativeTarget -eq 1) 'native drag target did not change'
    [CardDragInput]::Mouse($handle.Handle,0x202,($rows[1].Bottom-$rows[0].Top-16))
    Check ($rows[1].DeviceId -eq $fromOrder.Split(',')[0]) 'native mouse release cancelled before committing'
    Until { $null -eq (Field $form cardAnimation) } 'native timer not cleaned up'
    Call $form DragCard @($rows[1],$flow.PointToScreen([Drawing.Point]::new(3,($rows[0].Top+1))))
    Check ((Order) -eq $fromOrder -and $null -eq (Field $form cardAnimation)) 'direct DragCard did not apply synchronously'
    'PASS drag previews, native capture and release, positions, commit, cleanup and Escape'
    (Field $form themeButton).PerformClick();Pump

    Button 'channelMode4'
    Start-Capture
    $frames=Field $form waveFrames
    $frame=$frames[$rows[0].DeviceId]; $other=$frames[$rows[1].DeviceId]
    $record=$frame.ShownRecord
    $raw=$record.Samples[1]; $original=Digest $record; $otherRecord=$other.ShownRecord; $otherHash=Digest $otherRecord
    $before=$frame.Snapshot(); $track=@($before.Traces|Where-Object Channel -eq 1)[0]
    $bounds=@($track.psobject.BaseObject,[int]0,[int]0,[double]0,[double]0)
    Check ($before.GetType().GetMethod('Limits').Invoke($before,$bounds)) 'raw limits'
    $box=$form.Controls.Find('legend1CH1',$true)[0]
    $menu=$box.ContextMenuStrip
    $menu.Show($box,0,$box.Height);Pump
    Check (!$menu.Items['invertChannel'].Checked -and !$menu.Items['clearCardInvert'].Enabled) 'initial inversion menu'
    $menu.Items['invertChannel'].PerformClick();$menu.Close();Pump
    $after=$frame.Snapshot();$trace=@($after.Traces|Where-Object Channel -eq 1)[0]
    $limits=@($trace.psobject.BaseObject,[int]0,[int]0,[double]0,[double]0)
    Check ($after.GetType().GetMethod('Limits').Invoke($after,$limits)) 'inverted limits'
    Check ($trace.Inverted -and [object]::ReferenceEquals($trace.Data,$raw) -and $limits[3] -eq -$bounds[4] -and $limits[4] -eq -$bounds[3]) 'not zero-copy exact inversion'
    Check ($box.Text -eq 'CH1(反)' -and $other.InvertedMask -eq 0 -and !$after.Traces[0].Inverted) 'inversion affected another card or channel'
    SelectChannel $frame 1
    $area=Call $frame PlotArea
    $canvas=Field $frame canvas
    $click=[Windows.Forms.MouseEventArgs]::new('Left',1,($area.Left+20),($area.Top+15),0)
    Call $frame OnCanvasDown @($canvas,$click)
    Call $frame OnCanvasUp @($canvas,$click)
    $index=$frame.ReadoutIndex
    Check ($index -ge 0 -and $frame.CursorVoltage($index) -eq -$raw[$index] -and (Field $frame readout).Text -match '光标 CH1\(反\)') 'cursor polarity or caption'
    Shot 'inverted-single-light'
    (Field $form themeButton).PerformClick();Pump;Shot 'inverted-single-dark'
    (Field $form themeButton).PerformClick();Pump
    $env:ARTCAPTURE_PNG_EXPORT_PATH=Join-Path $out 'polarity-single.png'
    Call $form ExportPng @($frame)
    Until { (Field $form activeExports) -eq 0 } 'single PNG'
    Check (Test-Path $env:ARTCAPTURE_PNG_EXPORT_PATH) 'single PNG was not written'

    Call $form OpenAnalysis @($frame)
    $view=Field $form analysis
    Until { $null -ne $view.GetType().GetProperty('Main',$flags).GetValue($view) } 'analysis result missing'
    $measured=$view.GetType().GetProperty('Main',$flags).GetValue($view)
    Check ($measured.Trace.Name -eq '卡1·CH1(反)' -and $measured.Trace.Data[17] -eq -$raw[17]) 'analysis input polarity'
    $measure=$asm.GetType('ArtCapture.SignalAnalysis').GetMethod('Run',$static)
    $traces=[Array]::CreateInstance($measured.Trace.GetType(),1)
    $positive=[Activator]::CreateInstance($measured.Trace.GetType(),$true)
    $positive.Record=$record;$positive.Channel=1
    $traces.SetValue($positive,0)
    $options=Call $view Options
    $rawResult=$measure.Invoke($null,@($traces,$positive,$options,[Threading.CancellationToken]::None))[0]
    Check ([math]::Abs($rawResult.Stats.Mean+$measured.Stats.Mean) -lt 1e-8 -and
        [math]::Abs($rawResult.Stats.SignedIntegralMvUs+$measured.Stats.SignedIntegralMvUs) -lt 1e-6 -and
        $rawResult.Stats.AbsPeakIndex -eq $measured.Stats.AbsPeakIndex -and
        $measured.Trace.Data[$measured.Stats.AbsPeakIndex] -eq -$raw[$rawResult.Stats.AbsPeakIndex]) 'analysis means, integral or peak did not invert'
    $bundle=Call $view WriteAnalysisBundle @($out)
    Check ((Get-Content -Raw -Encoding UTF8 (Join-Path $bundle 'report.txt')).Contains('卡1·CH1(反)')) 'analysis report lost polarity label'
    Call $form CloseAnalysis
    Check ((Digest $record) -eq $original) 'analysis mutated raw samples'

    # A known damped cosine must exchange the signs of its fitted extrema.
    $pulseRecord=[Activator]::CreateInstance($record.GetType(),$true)
    $pulseRecord.Channels=[Collections.Generic.List[int]]::new()
    $pulseRecord.Channels.Add(1)
    $count=1800;$sampleRate=10000000.0
    $samples=[double[]]::new($count)
    foreach($i in 0..($count-1)){
        $sec=$i/$sampleRate
        $samples[$i]=12+840*[math]::Exp(-$sec*51500)*[math]::Cos(2*[math]::PI*257000*$sec+0.7)
    }
    $pulseRecord.Samples=[double[][]]::new(1)
    $pulseRecord.Samples[0]=$samples
    $pulse=[Activator]::CreateInstance($measured.Trace.GetType(),$true)
    $pulse.Record=$pulseRecord;$pulse.Channel=1
    $pulseHash=Digest $pulseRecord
    $fit=$asm.GetType('ArtCapture.SignalAnalysis').GetMethod('FitDampedSine',$static)
    $originalFit=$fit.Invoke($null,@($samples,$null,[int]0,[int]($count-1),[double]$sampleRate,[Threading.CancellationToken]::None))
    Call $pulse InvertForAnalysis
    $reverseFit=$fit.Invoke($null,@($pulse.Data,$null,[int]0,[int]($count-1),[double]$sampleRate,[Threading.CancellationToken]::None))
    Check ($originalFit.IsReliable -and $reverseFit.IsReliable -and
        [math]::Abs($originalFit.NegativePeak+$reverseFit.PositivePeak) -lt 1e-3 -and
        [math]::Abs($originalFit.PositivePeak+$reverseFit.NegativePeak) -lt 1e-3 -and
        $pulseHash -eq (Digest $pulseRecord)) 'damped fit first peaks did not exchange polarity'
    "PASS damped pulse original negative=$($originalFit.NegativePeak), positive=$($originalFit.PositivePeak); inverted negative=$($reverseFit.NegativePeak), positive=$($reverseFit.PositivePeak); SHA256=$pulseHash"

    $csvDir=[IO.Directory]::CreateDirectory((Join-Path $out 'raw-csv')).FullName
    $env:ARTCAPTURE_EXPORT_DIR=$csvDir
    (Field $form saveButton).PerformClick()
    Until { (Field $form activeExports) -eq 0 } 'csv export timed out'
    $csv=Get-Content (Join-Path $csvDir '第1张卡_第1轮.csv')
    Check ([double]$csv[2].Split(',')[2] -eq $raw[0]) 'raw CSV did not preserve voltage'
    $env:ARTCAPTURE_EXPORT_DIR=$null

    Button 'compareView'
    $overlay=Field $form overlay
    $strip=Field $overlay strip
    @($strip.Controls|Where-Object Text -eq 'CH1')[0].PerformClick();Pump
    $ovTrace=@($overlay.Snapshot().Traces|Where-Object {$_.Record.CardIndex -eq 1})[0]
    Check ($ovTrace.Inverted -and $ovTrace.Label.EndsWith('CH1(反)')) 'overlay inversion did not follow card'
    $hud=Call $overlay ReadValues @([int]0)
    Check ($hud.Contains('CH1(反)') -and $hud.Contains(([string](-$raw[0])+' mV'))) 'overlay HUD does not reflect polarity'
    Call $form SetReference @([int]10,$frame)
    $hud=Call $overlay ReadValues @([int]20)
    $delta=(-$raw[20]+$raw[10]).ToString('0.###',[Globalization.CultureInfo]::InvariantCulture)
    Check ($hud.Contains("A→B ΔV $delta mV")) 'overlay A/B does not use inverted samples'
    Shot 'inverted-overlay-light'
    (Field $form themeButton).PerformClick();Pump;Shot 'inverted-overlay-dark'
    $env:ARTCAPTURE_PNG_EXPORT_PATH=Join-Path $out 'polarity-overlay.png'
    Call $form ExportPng @($null)
    Until { (Field $form activeExports) -eq 0 } 'overlay PNG'
    Check (Test-Path $env:ARTCAPTURE_PNG_EXPORT_PATH) 'overlay PNG was not written'

    # The next published simulated round must keep the real UI selection.
    Start-Capture
    Check ($frame.ShownRecord.RoundNumber -eq 2 -and $frame.InvertedMask -eq 2) 'polarity did not survive round'
    $picker=$overlay.Controls.Find('overlayChannelPicker',$true)[0]
    $picker.PerformClick();Pump
    $pickMenu=$picker.ContextMenuStrip
    $unflip=$pickMenu.Items.Find('overlayInvert1CH1',$true)[0]
    Check ($unflip.Checked) 'overlay menu lost checkbox'
    $unflip.PerformClick();$pickMenu.Close();Pump
    Check ($frame.InvertedMask -eq 0 -and $form.Controls.Find('legend1CH1',$true)[0].Text -eq 'CH1') 'overlay inversion did not synchronize back'
    Check ((Digest $record) -eq $original -and (Digest $otherRecord) -eq $otherHash) 'raw samples hash mismatch'

    # Offline data uses the same tools and a separate, record-scoped mask.
    $type=[Collections.Generic.List[object]].GetGenericTypeDefinition().MakeGenericType($record.GetType())
    $offline=[Activator]::CreateInstance($type)
    $offline.Add($record)
    Button 'compareView'
    Call $form ShowOfflineRecords @(,$offline)
    $frames=Field $form waveFrames
    $frame=$frames[$record.DeviceId]
    $box=$form.Controls.Find('legend1CH1',$true)[0]
    $menu=$box.ContextMenuStrip;$menu.Show($box,0,$box.Height);Pump;$menu.Items['invertChannel'].PerformClick();$menu.Close();Pump
    Check ($frame.InvertedMask -eq 2 -and (Digest $record) -eq $original) 'offline inversion not applied'
    Check ((Call $form CapturePreset).Cards[0].InvertedChannels -eq 0) 'offline inversion contaminated hardware preset'
    Call $form ReturnToCapture
    Check ((Field $form waveFrames)[$record.DeviceId].InvertedMask -eq 0) 'live inversion mask leaked from offline playback'
    "PASS per-card CH1, signed extrema/cursor/analysis/PNG, two simulated rounds, raw CSV and offline SHA256=$original"
}finally{
    $env:ARTCAPTURE_PNG_EXPORT_PATH=$null
    $env:ARTCAPTURE_EXPORT_DIR=$null
    $form.Dispose()
}
