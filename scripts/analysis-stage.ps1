param([string]$Exe,[string]$Output,[switch]$TruthOnly,[switch]$NativeDpi,[switch]$HeadlessOnly,[string]$ReferenceArchive,[string]$ReferenceEntry="reference.csv")
$ErrorActionPreference='Stop'
if(!$Exe){$Exe=Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'}
$archive=$ReferenceArchive
function ReadRealSamples016 {
    if([string]::IsNullOrWhiteSpace($archive)){return}
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip=[IO.Compression.ZipFile]::OpenRead($archive)
    try{
        $entry=$zip.GetEntry($ReferenceEntry);if(!$entry){throw '真实样本条目缺失'}
        $reader=[IO.StreamReader]::new($entry.Open());$samples=[Collections.Generic.List[double]]::new()
        try{while(!$reader.EndOfStream){
            $cells=$reader.ReadLine().Split(',');$t=0.0;$v=0.0
            if($cells.Length -ge 2 -and [double]::TryParse($cells[0],'Float',[Globalization.CultureInfo]::InvariantCulture,[ref]$t) -and [double]::TryParse($cells[1],'Float',[Globalization.CultureInfo]::InvariantCulture,[ref]$v)){$samples.Add(1000*$v)}
        }}finally{$reader.Dispose()}
    }finally{$zip.Dispose()}
    return ,$samples.ToArray()
}
$realSamples016=ReadRealSamples016
& (Join-Path $PSScriptRoot 'analysis-numeric-stage.ps1') -Exe $Exe -RealSamples $realSamples016
if($HeadlessOnly){return}
if(!$Output){$Output=Join-Path $PSScriptRoot '..\build\analysis-stage'}
$outDir=[IO.Directory]::CreateDirectory($Output).FullName
$temp=[IO.Directory]::CreateDirectory((Join-Path (Split-Path $PSScriptRoot) ('build\analysis-fixture-'+[guid]::NewGuid().ToString('N')))).FullName
$env:ARTCAPTURE_NO_PREFS='1'
$env:ARTCAPTURE_NO_UPDATE='1'
Add-Type -AssemblyName System.Drawing,System.Windows.Forms
if($NativeDpi){
    Add-Type -Path (Join-Path $PSScriptRoot 'fixtures\VisualWindows.cs') -ReferencedAssemblies System.Drawing
    [void][VisualWindows]::SetThreadDpiAwarenessContext([IntPtr](-4))
}
[Windows.Forms.Application]::EnableVisualStyles()
Add-Type @'
using System;
using System.Security.Cryptography;
public static class AnalysisFixture {
    [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window,IntPtr dc,uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool GetKeyboardState(byte[] state);
    [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetKeyboardState(byte[] state);
    public static double[] Tone(int n,int pre,double main,double noise){
        var x=new double[n];var rng=new Random(1249);
        for(int i=0;i<n;i++){
            double t=2*Math.PI*i/1e6;
            double normal=Math.Sqrt(-2*Math.Log(1-rng.NextDouble()))*Math.Cos(2*Math.PI*rng.NextDouble());
            x[i]=200+3*normal+60*Math.Sin(noise*t)+(i<pre?0:300*Math.Sin(main*t)+30*Math.Sin(2*main*t));
        }return x;
    }
    public static double[] Delay(double[] x,int d){
        var y=new double[x.Length];for(int i=0;i<x.Length;i++)y[i]=400+(i<d?x[0]:x[i-d]);return y;
    }
    public static string Hash(double[] x){
        byte[] b=new byte[8*x.Length];Buffer.BlockCopy(x,0,b,0,b.Length);
        using(var h=SHA256.Create())return Convert.ToBase64String(h.ComputeHash(b));
    }
    public static double Error(double[] x,int p){
        double sum=0;int count=0;
        for(int i=p+200;i<x.Length-200;i++){double t=2*Math.PI*i/1e6;double v=x[i]-200-300*Math.Sin(10000*t)-30*Math.Sin(20000*t);sum+=v*v;count++;}
        return Math.Sqrt(sum/count);
    }
    public static double[] Pulse(){
        var x=new double[8000];for(int i=0;i<x.Length;i++){int k=i%1000;x[i]=k<100?0:k<120?(k-100)*5:k<500?100:k<520?(520-k)*5:0;if(k==120)x[i]=110;}
        return x;
    }
}
'@
Add-Type -ReferencedAssemblies System.Drawing @'
using System;
using System.Drawing;
public static class FitInkProbe {
    public static int[] Count(Bitmap on,Bitmap off,Rectangle area,int first,int last,Color ink){
        var result=new int[3];
        for(int x=area.Left;x<area.Right;x++)for(int y=area.Top;y<area.Bottom;y++){
            Color p=on.GetPixel(x,y);
            if(p.ToArgb()!=off.GetPixel(x,y).ToArgb() && Math.Abs(p.R-ink.R)<42 &&
               Math.Abs(p.G-ink.G)<42 && Math.Abs(p.B-ink.B)<42)
                result[x<first?0:x<=last?1:2]++;
        }
        return result;
    }
}
'@
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Exe).Path)
$flags=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$static=[Reflection.BindingFlags]'NonPublic,Public,Static'
function NewInternal($name){,[Activator]::CreateInstance($asm.GetType("ArtCapture.$name"),$true)}
function Field($c,$n){,$c.GetType().GetField($n,$flags).GetValue($c)}
function Call($c,$n,[object[]]$par=@()){,$c.GetType().GetMethod($n,$flags).Invoke($c,$par)}
function Check($ok,[string]$why){if(!$ok){throw $why}}
function Record([int]$card,[int[]]$channels,[double[][]]$samples){
    $r=NewInternal StoredRecord
    $r.TotalPoints=$r.SampleCount=$samples[0].Length;$r.SampleRateHertz=1000000;$r.PreTriggerPoints=8192
    $r.CardIndex=$card;$r.DeviceId="Dev$card";$r.Stamp=1;$r.RoundNumber=1;$r.Model='PXIe8586';$r.SlotLabel="模拟槽$card"
    $r.Unit='mV';$r.Range='±1 V';$r.ModeName='模拟';$r.Samples=$samples
    foreach($ch in $channels){$r.Channels.Add($ch)}
    return $r
}
function Trace($rec,$ch){$t=NewInternal AnalysisTrace;$t.Record=$rec;$t.Channel=$ch;$t.ViewFirst=10000;$t.ViewLast=15000;return $t}
function Run($opt){
    ,$engine.GetMethod('Run',$static).Invoke($null,@($tracks,$tracks[0],$opt,[Threading.CancellationToken]::None))
}
function PumpUntil($condition){
    $sw=[Diagnostics.Stopwatch]::StartNew()
    do{[Windows.Forms.Application]::DoEvents();if(&$condition){return};Start-Sleep -Milliseconds 15}while($sw.Elapsed.TotalSeconds -lt 30)
    throw ('等待超时 '+(Get-PSCallStack|Out-String))
}
function Shot($name){
    $bitmap=[Drawing.Bitmap]::new($form.Width,$form.Height)
    try{$form.DrawToBitmap($bitmap,[Drawing.Rectangle]::new(0,0,$bitmap.Width,$bitmap.Height));$bitmap.Save((Join-Path $outDir $name),[Drawing.Imaging.ImageFormat]::Png)}
    finally{$bitmap.Dispose()}
}
function Click($name){$form.Controls.Find($name,$true)[0].PerformClick();[Windows.Forms.Application]::DoEvents()}
function MeasureCurveInk($plot,$ink){
    $area=$plot.GetType().GetProperty('Area',$flags).GetValue($plot,$null)
    $bitmap=[Drawing.Bitmap]::new($plot.Width,$plot.Height)
    $count=0
    try{
        $plot.DrawToBitmap($bitmap,$plot.ClientRectangle)
        for($xx=$area.Left+4;$xx -lt $area.Right-4;$xx+=3){
            for($yy=$area.Top+4;$yy -lt $area.Bottom-4;$yy+=3){
                $pixel=$bitmap.GetPixel($xx,$yy)
                if([Math]::Abs([int]$pixel.R-$ink.R) -lt 20 -and
                   [Math]::Abs([int]$pixel.G-$ink.G) -lt 20 -and
                   [Math]::Abs([int]$pixel.B-$ink.B) -lt 20){$count++}
            }
        }
    }finally{$bitmap.Dispose()}
    return $count
}
function BundleFileHash([string]$path) {
    $stream=[IO.File]::OpenRead($path)
    $hash=[Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-','') }
    finally { $hash.Dispose(); $stream.Dispose() }
}
function CheckBundleFiles([string]$folder,[string[]]$names) {
    $actual=@(Get-ChildItem -LiteralPath $folder)
    Check ($actual.Count -eq $names.Count -and !(Compare-Object $names $actual.Name)) "分析包文件清单 $folder"
    foreach($f in $actual){Check (!$f.PSIsContainer -and $f.Length -gt 0) "分析包空文件 $f"}
    $png=[Drawing.Image]::FromFile((Join-Path $folder 'analysis.png'))
    try{Check ($png.RawFormat.Guid -eq [Drawing.Imaging.ImageFormat]::Png.Guid -and $png.Width -gt 100 -and $png.Height -gt 100) '分析图 PNG'}finally{$png.Dispose()}
    $path=Join-Path $folder 'report.txt'
    $bytes=[IO.File]::ReadAllBytes($path);Check (($bytes[0..2] -join ',') -eq '239,187,191') '中文报告 BOM'
    $report=[IO.File]::ReadAllText($path)
    $list=@(($report -split '【导出文件清单】')[-1].Trim() -split '\r?\n')
    Check ($list.Count -eq $names.Count -and !(Compare-Object $names $list)) '报告文件清单与目录不同'
    foreach($word in ("ArtCapture "+$asm.GetName().Version.ToString()),'导出时间','主参考通道','预触发 P','公共选段','相对触发时间','ENBW','SNR','SINAD','THD','去偏基准','脉冲能量','谐波仅统计 2–5 次（计入失真 THD）'){
        Check ($report.Contains($word)) "报告缺少 $word"
    }
    return $report
}
function Ready{PumpUntil {!(Field $view running)};Check ((Field $view Results).Count -gt 0) ('分析未完成 '+(Field $view status).Text)}
$engine=$asm.GetType('ArtCapture.SignalAnalysis')
$x=[AnalysisFixture]::Tone(32768,8192,10000,85000)
$y=[AnalysisFixture]::Tone(32768,8192,15000,120000)
$z=[AnalysisFixture]::Delay($x,12)
$r1=Record 1 @(0,2) @($x,$y)
$r2=Record 2 @(0) @(,$z)
$tracks=[Array]::CreateInstance($asm.GetType('ArtCapture.AnalysisTrace'),3)
$tracks[0]=Trace $r1 0;$tracks[1]=Trace $r1 2;$tracks[2]=Trace $r2 0
$hash=@($x,$y,$z)|ForEach-Object {[AnalysisFixture]::Hash($_)}
$o=NewInternal AnalysisOptions
$o.Filter='Notch';$o.NotchHz=85000
$result=Run $o
$s=$result[0].Spectrum
$measure=$engine.GetMethod('MeasureBand',$static)
$interference=$measure.Invoke($null,@($s,80000.0,90000.0))
$fundamental=$measure.Invoke($null,@($s,5000.0,15000.0))
Check ([Math]::Abs($interference.BandRms-60/[Math]::Sqrt(2)) -lt .5 -and [Math]::Abs($fundamental.BandRms-300/[Math]::Sqrt(2)) -lt 1) '单边频带 RMS 真值'
Check ($interference.BinCount -eq 41 -and [Math]::Abs($interference.PeakHz-85000) -le $s.Df -and [Math]::Abs($interference.PeakAmplitude-60) -lt 3) '闭合频带频点与峰值'
Check ($interference.PowerFraction -gt 3.6 -and $interference.PowerFraction -lt 4.1 -and $fundamental.PowerFraction -gt 94) 'AC 功率占比'
"Band RMS: 80-90 kHz $($interference.BandRms) mVrms ($($interference.PowerFraction)%); 5-15 kHz $($fundamental.BandRms) mVrms ($($fundamental.PowerFraction)%)"
$dc=NewInternal AnalysisSpectrum;$dc.Df=1;$dc.BinPower=[double[]](100,9,16);$dc.Amplitude=[double[]](10,3,4)
$ac=$measure.Invoke($null,@($dc,1.0,2.0))
Check ($ac.BinCount -eq 2 -and $ac.BandRms -eq 5 -and $ac.PowerFraction -eq 100 -and $ac.PeakHz -eq 2) 'DC 应排除在 AC 分母外，Nyquist 应计入'
Check ($measure.Invoke($null,@($dc,.1,.9)).BinCount -eq 0) '空频带'
Check ([Math]::Abs($s.Main.Hz-10000) -lt 50 -and [Math]::Abs($s.Main.Amplitude-300) -lt 12) '主频校准'
Check (@($s.Peaks|Where-Object {$_.Harmonic -eq 2 -and [Math]::Abs($_.Hz-20000) -lt 110}).Count -eq 1) '二次谐波识别'
Check ([Math]::Abs($s.Noise.Hz-85000) -lt 200 -and [Math]::Abs($s.Thd-10) -lt 1) '噪声首峰或 THD'
Check ([AnalysisFixture]::Error($result[0].Filtered,8192) -lt .2*[AnalysisFixture]::Error($x,8192)) '陷波后误差'
Check ([Math]::Abs($result[1].Spectrum.Main.Hz-15000) -lt 75 -and [Math]::Abs($result[1].Spectrum.Noise.Hz-120000) -lt 200) 'CH2 独立分析'
Check ([Math]::Abs($result[2].Lag-12) -lt .2 -and $result[2].Correlation -gt .99) '去直流相关时延'
Check ([Math]::Abs($result[2].Phase+43.2) -lt 1 -and [Math]::Abs($result[2].Ratio-1) -lt .01) '主频相位与幅比'
Check ($s.BroadbandRms -gt 2 -and $s.BroadbandRms -lt 5 -and $s.NoiseRms -gt 40) '宽带底噪与窄带干扰功率混淆'
"主频 $($s.Main.Hz) Hz, 幅值 $($s.Main.Amplitude) mVpk, 干扰 $($s.Noise.Hz) Hz, THD $($s.Thd) %, ΔN $($result[2].Lag), r $($result[2].Correlation)"
$o.Filter='Off';$o.Range='All';$whole=Run $o;Check ($s.Snr -gt $whole[0].Spectrum.Snr) '选段 SNR'
$o.Range='Before';$pre=Run $o;Check ($pre[0].Last -eq 8191 -and [Math]::Abs($pre[0].Spectrum.Main.Hz-85000) -lt 200) '纯底噪段'
$o.Range='Custom';$o.First=9000;$o.Last=10010;$custom=Run $o;Check ($custom[0].First -eq 9000 -and $custom[0].Last -eq 10010 -and $custom[0].Spectrum.UsedPoints -eq 1011) '自定义区间'
$o.Range='View';$viewRange=Run $o;Check ($viewRange[1].First -eq 10000 -and $viewRange[1].Last -eq 15000) '当前视野'
$o.Range='After';$o.Welch=$false;$o.Window='BlackmanHarris';$single=Run $o;Check ($single[0].Spectrum.Windows -eq 1 -and [Math]::Abs($single[0].Spectrum.Main.Hz-10000) -lt 50) '单窗 FFT'
$o.PreNoiseCompare=$true
$reference=(Run $o)[0]
Check ($reference.PreNoise.Df -eq $reference.Spectrum.Df -and $reference.PreNoise.UsedPoints -eq 8192) '短参考段 FFT 补零网格'
$refBin=[int][Math]::Round(85000/$reference.Spectrum.Df)
Check ([Math]::Abs($reference.PreNoise.Amplitude[$refBin]-60) -lt 2) '触发前 85 kHz 干扰峰 mVpk 标定'
$o.Welch=$true;$o.Window='Hann'
$reference=Run $o
Check ($reference[0].PreNoise.Windows -eq 3 -and $reference[0].PreNoise.Df -eq $reference[0].Spectrum.Df -and !$reference[2].PreNoise) '主通道 Welch 参考窗口'
$o.PreNoiseCompare=$false
$pulse=[AnalysisFixture]::Pulse()
$v=$engine.GetMethod('Measure',$static).Invoke($null,@($pulse,0,$pulse.Length,[double]1e6,[Threading.CancellationToken]::None))
Check ([Math]::Abs($v.Rise-16e-6) -lt 1e-6 -and [Math]::Abs($v.Width-400e-6) -lt 1e-6 -and [Math]::Abs($v.Overshoot-10) -lt 1) '脉冲计量'
Check ([double]::IsNaN($result[0].Stats.Rise)) '非脉冲误测'
$after=@($x,$y,$z)|ForEach-Object {[AnalysisFixture]::Hash($_)}
Check (!(Compare-Object $hash $after -SyncWindow 0)) '改写原始样本'
$o.Range='Custom';$o.First=301;$o.Last=306
try { [void](Run $o);throw '过短区间被接受' } catch {if($_.Exception.GetBaseException().Message -notmatch '16'){throw}}
$o.Range='After';$o.Welch=$true
foreach($filterName in 'LowPass','HighPass','BandPass'){
    $o.Filter=$filterName;$o.Cut1=8000;$o.Cut2=13500
    $ab=Run $o
    Check ($ab[0].FilterStats.Rms -gt 0 -and !$ab[1].Filtered -and $ab[0].Filtered.Length -eq 32768) "滤波 $filterName"
}
$one=Record 1 @(0) @(,([AnalysisFixture]::Tone(1000000,0,10000,85000)))
$singleTrace=[Array]::CreateInstance($asm.GetType('ArtCapture.AnalysisTrace'),1)
$singleTrace[0]=Trace $one 0
$o.Filter='Off';$o.Range='All';$o.Welch=$false;$o.Window='Rectangular'
$timer=[Diagnostics.Stopwatch]::StartNew()
$large=$engine.GetMethod('Run',$static).Invoke($null,@($singleTrace,$singleTrace[0],$o,[Threading.CancellationToken]::None))
Check ($large[0].Spectrum.UsedPoints -eq 131072 -and $large[0].Last -eq 999999) '百万点单窗上限'
"百万点单通道：实际频谱点数 131072，含全段时域统计 $($timer.ElapsedMilliseconds) ms"
$cancel=[Threading.CancellationTokenSource]::new();$cancel.Cancel()
try{[void]$engine.GetMethod('Run',$static).Invoke($null,@($singleTrace,$singleTrace[0],$o,$cancel.Token));throw '未取消'}catch{if($_.Exception.GetBaseException() -isnot [OperationCanceledException]){throw}}finally{$cancel.Dispose()}
'PASS 分段、幅值、Welch/FFT、滤波、脉冲、互相关与字节完整性'
function PulseRecord([double[]]$data,[int]$rate){
    $record=Record 1 @(0) @(,$data)
    $record.SampleRateHertz=$rate;$record.PreTriggerPoints=0
    return ,$record
}
function PulseAnalysis($record,$options){
    $trace=Trace $record 0
    $group=[Array]::CreateInstance($asm.GetType('ArtCapture.AnalysisTrace'),1);$group[0]=$trace
    $answer=$engine.GetMethod('Run',$static).Invoke($null,@($group,$trace,$options,[Threading.CancellationToken]::None))
    return $answer[0]
}
function BurstWindow($data,$fs){
    return $engine.GetMethod('LocateBurst',$static,$null,[type[]]@([double[]],[double]),$null).Invoke($null,@($data,[double]$fs))
}
function MakeBurst([int]$fs,[bool]$ring,[double]$ringDecay=.15e-6,[double]$ringAmplitude=510){
    $wave=[double[]]::new([int]($fs*50e-6))
    $on=[int]($fs*10e-6)
    for($i=0;$i -lt $wave.Length;$i++){
        $u=($i-$on)/[double]$fs;$wave[$i]=25+1.2e6*$u
        if($u -lt 0){continue}
        $wave[$i]+=300*[Math]::Exp(-165000*$u)*[Math]::Cos(2*[Math]::PI*257000*$u+.4)
        if($ring){$wave[$i]+=$ringAmplitude*[Math]::Exp(-$u/$ringDecay)*[Math]::Cos(2*[Math]::PI*10e6*$u+.2)}
    }
    return ,$wave
}
function FitBurst($record){
    $bounds=BurstWindow $record.Samples[0] $record.SampleRateHertz
    Check ($bounds.Count -eq 2) '放电起跳未定位'
    $opt=NewInternal AnalysisOptions;$opt.Filter='LowPass';$opt.Cut1=1250000
    $opt.Range='Custom';$opt.First=$bounds[0];$opt.Last=$bounds[1];$opt.EnableDampedFit=$true
    return PulseAnalysis $record $opt
}
# Use 50 MS/s for a genuinely resolved 10 MHz component. At 10 MS/s test 3 MHz;
# sampling a 10 MHz cosine at 10 MS/s aliases it into its baseband envelope.
foreach($fs in 10000000,50000000){
    $hf=if($fs -eq 10000000){3e6}else{10e6}
    $n=5000;$tone=[double[]]::new($n)
    for($i=0;$i -lt $n;$i++){$tone[$i]=[Math]::Sin(2*[Math]::PI*$hf*$i/$fs)}
    $opt=NewInternal AnalysisOptions;$opt.Range='All';$opt.Filter='LowPass';$opt.Cut1=1250000
    $resp=PulseAnalysis (PulseRecord $tone $fs) $opt
    $power=0;for($i=200;$i -lt $n-200;$i++){$power+=$resp.Filtered[$i]*$resp.Filtered[$i]}
    $atten=-10*[Math]::Log10(2*$power/($n-400))
    Check ($atten -gt 35) "低通抑制不足 $atten"
    "Low-pass fs=$fs Hz, tone=$hf Hz, rejection=$atten dB"
    # Project onto both quadratures over complete cycles and exclude the reflection padding.
    $periodCount=257;$n=[int]($fs*.001);$carrier=[double[]]::new($n+400)
    for($i=0;$i -lt $carrier.Length;$i++){$carrier[$i]=[Math]::Sin(2*[Math]::PI*257000*$i/$fs)}
    $pass=PulseAnalysis (PulseRecord $carrier $fs) $opt;$inPhase=0;$quadrature=0
    for($i=200;$i -lt $n+200;$i++){
        $angle=2*[Math]::PI*$periodCount*$i/$n
        $inPhase+=$pass.Filtered[$i]*[Math]::Sin($angle);$quadrature+=$pass.Filtered[$i]*[Math]::Cos($angle)
    }
    $gain=2*[Math]::Sqrt($inPhase*$inPhase+$quadrature*$quadrature)/$n
    Check ([Math]::Abs($gain-1) -lt .001 -and [Math]::Abs([Math]::Atan2($quadrature,$inPhase)) -lt .001) '通带幅值/相位'
}
$short=[double[]]::new(120)
for($i=0;$i -lt 120;$i++){$short[$i]=300*[Math]::Sin(2*[Math]::PI*257000*$i/1e7)}
$opt=NewInternal AnalysisOptions;$opt.Range='All';$opt.Welch=$false;$opt.RemoveMean=$false
$specShort=(PulseAnalysis (PulseRecord $short 10000000) $opt).Spectrum
$weighted=0;$norm=0
for($i=0;$i -lt 120;$i++){$w=.5-.5*[Math]::Cos(2*[Math]::PI*$i/120);$weighted+=[Math]::Pow($w*$short[$i],2);$norm+=$w*$w}
$band=$measure.Invoke($null,@($specShort,0.0,5e6))
Check ($specShort.UsedPoints -eq 120 -and $specShort.Db.Length -eq 2049 -and [Math]::Abs($specShort.Main.Hz/257000-1) -lt .01 -and [Math]::Abs($band.BandRms-[Math]::Sqrt($weighted/$norm)) -lt 1e-7) '短窗主频/Parseval'
"120 points, df=$($specShort.Df) Hz, peak=$($specShort.Main.Hz) Hz, RMS=$($band.BandRms) mV, Parseval=$([Math]::Sqrt($weighted/$norm))"
foreach($fs in 10000000,50000000){
    $pulse=PulseRecord (MakeBurst $fs $true) $fs;$before=[AnalysisFixture]::Hash($pulse.Samples[0])
    $burst=FitBurst $pulse;$fit=$burst.Fit
    "Synthetic fs=$fs samples=$($burst.First)..$($burst.Last) fd=$($fit.FdHz) Hz, alpha=$($fit.AlphaPerSec), tau=$($fit.DecayTimeSec*1e6) us, R2=$($fit.RSquared)"
    Check ($fit -and [Math]::Abs($fit.FdHz/257000-1) -lt .005 -and [Math]::Abs($fit.AlphaPerSec/165000-1) -lt .03 -and [Math]::Abs($fit.DecayTimeSec*165000-1) -lt .03 -and $fit.RSquared -gt .99) '欠阻尼合成真值'
    Check ($before -eq [AnalysisFixture]::Hash($pulse.Samples[0])) '合成样本被改写'
}
# Longer co-sampled ringing has a baseband envelope at 10 MS/s. Report actual
# residuals for this case as well as the genuinely resolved 50 MS/s waveform.
foreach($fs in 10000000,50000000){
    $stress=FitBurst (PulseRecord (MakeBurst $fs $true .25e-6) $fs)
    "Longer ringing 0.25 us, fs=$fs, window=$($stress.First)..$($stress.Last), fd=$($stress.Fit.FdHz), R2=$($stress.Fit.RSquared)"
    if($fs -eq 50000000){
        Check ($stress.Fit.RSquared -gt .99 -and [Math]::Abs($stress.Fit.FdHz/257000-1) -lt .02 -and ($stress.Last-$stress.First+1)*257000/$fs -ge 3) '可分辨的长振铃及三个主振荡周期'
    }
}
function DirectFit($data,$first,$last,$fs,$filtered=$null){
    $engine.GetMethod('FitDampedSine',$static).Invoke($null,@($data,$filtered,[int]$first,[int]$last,[double]$fs,[Threading.CancellationToken]::None))
}
function FitTiming($data,$first,$last,$fs,$filtered=$null){
    $elapsed=@(foreach($attempt in 1..9){
        $watch=[Diagnostics.Stopwatch]::StartNew()
        $null=DirectFit $data $first $last $fs $filtered
        $watch.Stop();$watch.Elapsed.TotalMilliseconds
    })
    ($elapsed|Sort-Object)[4]
}
$strong=MakeBurst 50000000 $true .15e-6 540
$strongHash=[AnalysisFixture]::Hash($strong)
$bounds=BurstWindow $strong 50000000
# Include the switching transient itself when testing the unfiltered fit.
$rawFit=DirectFit $strong 500 $bounds[1] 50000000
$fdError=[math]::Abs($rawFit.FdHz/257000-1);$tauError=[math]::Abs($rawFit.DecayTimeSec*165000-1)
$median=FitTiming $strong 500 $bounds[1] 50000000
"012 unfiltered fd=$($rawFit.FdHz) tau_us=$($rawFit.DecayTimeSec*1e6) fdError=$fdError tauError=$tauError R2=$($rawFit.RSquared) median_ms=$median window=$bounds"
Check ($median -lt 15) "典型未滤波拟合耗时中位数超限 $median ms"
Check ($fdError -lt .02 -and $tauError -lt .1 -and $rawFit.RSquared -ge .85 -and $strongHash -eq [AnalysisFixture]::Hash($strong)) '未滤波强振铃拟合或原样本完整性'
foreach($freq in 80000,800000){
    $fs=10000000;$tau=if($freq -eq 80000){20e-6}else{1.5e-6}
    $data=[double[]]::new(1500);$data[40]=900
    for($i=200;$i -lt $data.Length;$i++){
        $t=($i-200)/[double]$fs
        $data[$i]=300*[Math]::Exp(-$t/$tau)*[Math]::Cos(2*[Math]::PI*$freq*$t)
    }
    $hash=[AnalysisFixture]::Hash($data);$bounds=BurstWindow $data $fs
    $fit=DirectFit $data $bounds[0] $bounds[1] $fs
    $us=($bounds[1]-$bounds[0]+1)*1e6/$fs
    "012 locate Hz=$freq first=$($bounds[0]) last=$($bounds[1]) us=$us fd=$($fit.FdHz) tau_us=$($fit.DecayTimeSec*1e6)"
    Check ($bounds[0] -eq 204 -and (($freq -eq 80000 -and $us -ge 30) -or ($freq -eq 800000 -and $us -le 12)) -and [Math]::Abs($fit.FdHz/$freq-1) -lt .02 -and $hash -eq [AnalysisFixture]::Hash($data)) '毛刺或自适应选段回归'
}
$clean=MakeBurst 10000000 $false
$clipped=[double[]]$clean.Clone()
for($i=101;$i -lt 111;$i++){$clipped[$i]=1000}
$opt=NewInternal AnalysisOptions;$opt.Range='All'
Check ((PulseAnalysis (PulseRecord $clipped 10000000) $opt).Stats.Clipped -and !(PulseAnalysis (PulseRecord $clean 10000000) $opt).Stats.Clipped) '削顶检测与正常对照'
if($realSamples016){
    Check ($realSamples016.Length -eq 1000) "真实样本点数 $($realSamples016.Length)"
    $real=PulseRecord $realSamples016 10000000;$real.Range='未记录';'RigolDS4 Range=未记录';$h=[AnalysisFixture]::Hash($real.Samples[0])
    $whole=PulseAnalysis $real $opt;$part=FitBurst $real;$fit=$part.Fit
    $median=FitTiming $real.Samples[0] $part.First $part.Last 10000000 $part.Filtered
    "012 Rigol median_ms=$median"
    Check ($median -lt 15) "真实样本拟合中位数超限 $median ms"
    Check ($fit.RSquared -ge .995 -and $fit.DecayTimeSec -le 6.7e-6) '012 真实拟合精度'
    "RigolDS4 full ClippedRun=$($whole.Stats.ClippedRun), fit-window ClippedRun=$($part.Stats.ClippedRun); window=$($part.First)..$($part.Last); fd=$($fit.FdHz) Hz; tau=$($fit.DecayTimeSec*1e6) us; R2=$($fit.RSquared); RMSE=$($fit.RmseMv) mV; SHA256=$h"
    Check ($whole.Stats.Clipped -and $fit.FdHz -ge 255000 -and $fit.FdHz -le 260000 -and $fit.DecayTimeSec -ge 5.5e-6 -and $fit.DecayTimeSec -le 6.8e-6 -and $fit.RSquared -gt .99 -and $h -eq [AnalysisFixture]::Hash($real.Samples[0])) '真实波形交叉核验'
}
# A resolved 10 MHz interference component in a short, drifting pulse must still be
# classified after excluding DC-window leakage. Keep this separate from the clipped UI fixture.
$resolved=[double[]]::new(625)
for($k=0;$k -lt $resolved.Length;$k++){
    $tSec=$k/50e6
    $resolved[$k]=.5*$k+300*[Math]::Exp(-165000*$tSec)*[Math]::Cos(2*[Math]::PI*257000*$tSec)+60*[Math]::Cos(2*[Math]::PI*10e6*$tSec)
}
$resolvedOptions=NewInternal AnalysisOptions;$resolvedOptions.Range='All'
$resolvedSpectrum=(PulseAnalysis (PulseRecord $resolved 50000000) $resolvedOptions).Spectrum
Check ($resolvedSpectrum.Noise -and [Math]::Abs($resolvedSpectrum.Noise.Hz-10e6) -lt $resolvedSpectrum.Df) '可分辨的 10 MHz 干扰峰'
"011R1 resolved interference: $($resolvedSpectrum.Noise.Hz) Hz"
# Round 013. Frame peaks are read from the exported representation (frames x bins).
function FramePeak($s,[int]$frame){
    $peak=1;$offset=$frame*$s.Bins
    for($b=2;$b -lt $s.Bins;$b++){if($s.Db[$offset+$b] -gt $s.Db[$offset+$peak]){$peak=$b}}
    return $peak*$s.Df
}
$fs=50000000;$switchWave=[double[]]::new(800)
for($i=0;$i -lt 800;$i++){
    $t=$i/[double]$fs
    if($i -lt 100){$switchWave[$i]=350*[Math]::Cos(2*[Math]::PI*10e6*$t)}
    else{$switchWave[$i]=100*[Math]::Exp(-($t-2e-6)/8e-6)*[Math]::Cos(2*[Math]::PI*257000*($t-2e-6))}
}
$switchHash=[AnalysisFixture]::Hash($switchWave)
$switchRecord=PulseRecord $switchWave $fs
$opt=NewInternal AnalysisOptions;$opt.Range='All'
Check (!(PulseAnalysis $switchRecord $opt).Spectrogram) 'STFT 默认不计算'
$opt.EnableSpectrogram=$true
$spec013=(PulseAnalysis $switchRecord $opt).Spectrogram
$early=FramePeak $spec013 0
$latePeaks=@(for($f=0;$f -lt $spec013.Frames;$f++){
    if($spec013.FrameCenters[$f]-[int]($spec013.WindowLength/2) -ge 100){FramePeak $spec013 $f}
})
$late=($latePeaks|Sort-Object)[[int][Math]::Floor($latePeaks.Count/2)]
$earlyPeaks=@(for($f=0;$f -lt $spec013.Frames -and $spec013.FrameCenters[$f] -lt 100;$f++){FramePeak $spec013 $f})
Check (!@($earlyPeaks|Where-Object {$_ -lt 9.2e6 -or $_ -gt 10.8e6}).Count -and !@($latePeaks|Where-Object {$_ -lt 200000 -or $_ -gt 320000}).Count) '前沿或衰减段逐帧主峰越界'
Check ($spec013.FrameCenters[0] -lt 100 -and $early -ge 9.2e6 -and $early -le 10.8e6 -and $late -ge 200000 -and $late -le 320000 -and $spec013.MaxDb-$spec013.MinDb -eq 80 -and $spec013.SourceName -eq '原始') '分段 STFT 真值'
$compute=$engine.GetMethod('ComputeSpectrogram',$static)
# Compare edge leakage with a single decaying carrier and no injected high-frequency component.
$edgeInput=[double[]]::new(800)
for($i=0;$i -lt $edgeInput.Length;$i++){
    $edgeInput[$i]=100*[Math]::Exp(-$i/400.0)*[Math]::Cos(2*[Math]::PI*257000*$i/$fs)
}
$edgeHash=[AnalysisFixture]::Hash($edgeInput)
$edgeSpec=$compute.Invoke($null,@($edgeInput,0,799,[double]$fs,$opt,[Threading.CancellationToken]::None))
$margins=foreach($frame in ($edgeSpec.Frames-5)..($edgeSpec.Frames-1)){
    $off=$frame*$edgeSpec.Bins;$cut=[int][Math]::Ceiling(5e6/$edgeSpec.Df)
    $carrier=($edgeSpec.Db[($off+1)..($off+$cut-1)]|Measure-Object -Maximum).Maximum
    $leak=($edgeSpec.Db[($off+$cut)..($off+$edgeSpec.Bins-1)]|Measure-Object -Maximum).Maximum
    Check ($edgeSpec.FrameCenters[$frame]+$edgeSpec.WindowLength/2 -gt 799) '泄露夹具应覆盖截断帧'
    $gap=$carrier-$leak;Check ($gap -gt 55) "末端帧 $frame 高频抑制仅 $gap dB";$gap
}
# Independent direct DFT in a complete Hann frame (one-sided RMS normalization).
$f=[int]($edgeSpec.Frames/2);$n=$edgeSpec.WindowLength;$start=$edgeSpec.FrameCenters[$f]-[int]($n/2)
$fft=2*($edgeSpec.Bins-1);$mean=($edgeInput[$start..($start+$n-1)]|Measure-Object -Average).Average
$maxErr=[double]0
foreach($k in 1,5,9,17){
    $re=0.;$im=0.;$gain=0.
    for($j=0;$j -lt $n;$j++){
        $w=.5-.5*[Math]::Cos(2*[Math]::PI*$j/$n);$gain+=$w
        $v=($edgeInput[$start+$j]-$mean)*$w;$phase=2*[Math]::PI*$k*$j/$fft
        $re+=$v*[Math]::Cos($phase);$im-=$v*[Math]::Sin($phase)
    }
    $db=20*[Math]::Log10([Math]::Sqrt(2*($re*$re+$im*$im))/$gain)
    $maxErr=[Math]::Max($maxErr,[Math]::Abs($db-$edgeSpec.Db[$f*$edgeSpec.Bins+$k]))
}
Check ($maxErr -lt 1e-8 -and [AnalysisFixture]::Hash($edgeInput) -ceq $edgeHash) '完整帧直接 DFT 或样本完整性'
"014 edge_suppression_dB=$($margins -join ',') internal_DFT_error_dB=$maxErr"
foreach($n in 120,800,100001){
    $x=[double[]]::new($n)
    for($k=0;$k -lt $n;$k++){$x[$k]=$switchWave[$k%800]}
    $args013=@($x,0,[int]($n-1),[double]$fs,$opt,[Threading.CancellationToken]::None)
    $times=@(foreach($repeat in 1..7){
        $clock=[Diagnostics.Stopwatch]::StartNew();$testHeat=$compute.Invoke($null,$args013);$clock.Stop();$clock.Elapsed.TotalMilliseconds
    })
    $median=($times|Sort-Object)[3]
    Check ($testHeat.Frames -ge 8 -and $testHeat.Frames -le 145 -and $testHeat.Db.Length -eq $testHeat.Bins*$testHeat.Frames -and $median -lt 30) "STFT 形状或耗时 $n"
    "013 STFT n=$n window=$($testHeat.WindowLength) frames=$($testHeat.Frames) bins=$($testHeat.Bins) median_ms=$median"
}
Check (!$compute.Invoke($null,@($switchWave,0,30,[double]$fs,$opt,[Threading.CancellationToken]::None))) '少于32点仍计算STFT'
# Match the existing spectrum's dBmV normalization for DC, interior frequencies and Nyquist.
foreach($win in 'Rectangular','BlackmanHarris','Hann'){
    $opt.Window=$win
    $specInput=[double[]]::new(120);[Array]::Copy($switchWave,$specInput,120)
    $args013=@($specInput,0,119,[double]$fs,$opt,[Threading.CancellationToken]::None)
    $heat=$compute.Invoke($null,$args013);$n=$heat.WindowLength;$fft=2*($heat.Bins-1)
    $frame=0;while($heat.FrameCenters[$frame] -lt $n/2){$frame++}
    $start=$heat.FrameCenters[$frame]-[int]($n/2)
    $ref013=$engine.GetMethod('ComputeSpectrum',$static).Invoke($null,@($specInput,[int]$start,$n,[double]$fs,$opt,[Threading.CancellationToken]::None,$n,$fft,$true))
    foreach($bin in 0,1,51,128){Check ([Math]::Abs($heat.Db[$frame*$heat.Bins+$bin]-$ref013.Db[$bin]) -lt 1e-8) "STFT 标定 $win bin=$bin"}
}
if($real){
    $realHeat=(PulseAnalysis $real $opt).Spectrogram
    Check ($realHeat -and $realHeat.Frames -ge 8 -and $realHeat.PeakHz -gt 0 -and [AnalysisFixture]::Hash($real.Samples[0]) -eq $h) '真实 STFT 或原始样本 SHA-256'
    "013 Rigol frames=$($realHeat.Frames) bins=$($realHeat.Bins) window=$($realHeat.WindowLength) df=$($realHeat.Df) peakHz=$($realHeat.PeakHz) peakSample=$($realHeat.PeakSample) db=$($realHeat.PeakDb) sha256=$h"
}
"013 switching firstPeak_Hz=$early lateMedian_Hz=$late earlyFrames=$($earlyPeaks.Count) lateFrames=$($latePeaks.Count) lateMin_Hz=$(($latePeaks|Measure-Object -Minimum).Minimum) lateMax_Hz=$(($latePeaks|Measure-Object -Maximum).Maximum) df=$($spec013.Df) SHA256=$switchHash"
$half=[double[]]::new(1101)
for($i=0;$i -lt $half.Length;$i++){$half[$i]=25;if($i -ge 100){$half[$i]+=100*[Math]::Sin([Math]::PI*($i-100)/1000)}}
$pulseIntegral=PulseRecord $half 100000000;$pulseIntegral.PreTriggerPoints=100
$opt=NewInternal AnalysisOptions;$opt.Range='After';$stats013=(PulseAnalysis $pulseIntegral $opt).Stats
$expectedArea=2000/[Math]::PI
Check ([Math]::Abs($stats013.BaselineOffset-25) -lt 1e-6 -and $stats013.AbsPeak -eq 125 -and $stats013.AbsPeakIndex -eq 600) '触发前基线与绝对峰值'
foreach($value in $stats013.SignedIntegralMvUs,$stats013.AbsAreaMvUs){Check ([Math]::Abs($value/$expectedArea-1) -lt .0001) '半正弦去偏积分或绝对面积'}
Check ([Math]::Abs($stats013.EnergyMv2Us/50000-1) -lt .001) '半正弦脉冲能量'
"013 half-sine baseline=$($stats013.BaselineOffset) absPeak=$($stats013.AbsPeak) index=$($stats013.AbsPeakIndex) integral=$($stats013.SignedIntegralMvUs) absArea=$($stats013.AbsAreaMvUs) energy=$($stats013.EnergyMv2Us)"
$fallback=[double[]]@(1..120|ForEach-Object {if($_ -le 20){12.0}else{-88.0}})
$opt.Range='Custom';$opt.First=10;$opt.Last=109
$fall=(PulseAnalysis (PulseRecord $fallback 1000000) $opt).Stats
Check ($fall.BaselineOffset -eq 12 -and $fall.AbsPeak -eq 88 -and $fall.AbsPeakIndex -eq 20 -and $fall.SignedIntegralMvUs -eq -8950 -and $fall.AbsAreaMvUs -eq 8950) '无预触发的选段基线或负向积分'
if($TruthOnly){return}
$req=NewInternal LaunchRequest;$req.Simulate=$true;$req.Cards=4;$req.SimStepMs=10;$req.SimLastMs=20;$req.InitialPoints=2048;$req.InitialPreTrigger=512
$session=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($req))
$form=[Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session))
try{
    $form.Show();$scale=$form.DeviceDpi/96.0;$form.ClientSize=[Drawing.Size]::new([int](1490*$scale),[int](840*$scale));[Windows.Forms.Application]::DoEvents()
    "工作台窗口 DPI=$($form.DeviceDpi)"
    [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Forms.WindowsFormsSynchronizationContext]::new())
    Check (!(Field $form analysis) -and !$form.Controls.Find('openAnalysis',$true)[0].Visible) '首次显示'
    (Field $form startButton).PerformClick();PumpUntil {(Field $form waveFrames).Count -eq 4}
    $frame=@((Field $form waveFrames).Values)[0];$frame.ChangeRange(100,900,$false)
    $menu=Field $frame waveMenu
    ($menu.Items | Where-Object Text -eq '在数据分析中打开…').PerformClick()
    $view=Field $form analysis;Ready
    Check ((Field $view Primary).Record -eq $frame.ShownRecord) '右键入口选错卡'
    Check ($view.Visible -and !(Field $form plotScroll).Visible -and !(Field $form workScroll).Visible) '未切换工作区'
    Click backFromAnalysis;Check ($frame.First -eq 100 -and $frame.Last -eq 900 -and (Field $form plotScroll).Visible) '返回波形视野变更'
    Click openAnalysis;$view=Field $form analysis;Ready
    $message=[Windows.Forms.Message]::new()
    Check (Call $form ProcessCmdKey @($message,[Windows.Forms.Keys]::Escape)) 'Esc 未消费'
    Check (!(Field $form analysis) -and $frame.First -eq 100 -and $frame.Last -eq 900) 'Esc 未保留视野'
    $paths=[Collections.Generic.List[string]]::new()
    $writer=$asm.GetType('ArtCapture.CsvExport').GetMethods($static)|Where-Object {$_.Name -eq 'TryWriteFile' -and $_.GetParameters().Length -eq 3}
    foreach($r in $r1,$r2){$path=Join-Path $temp ("卡"+$r.CardIndex+".csv");$argList=[object[]]@($r,[string]$path,$null)
        Check ($writer.Invoke($null,$argList)) ("CSV fixture "+$argList[2]);$paths.Add($path)}
    $task=Call $form LoadCsvFiles @(,$paths.ToArray());PumpUntil {$task.IsCompleted};$task.GetAwaiter().GetResult()
    Check ((Field $form offlineRecords).Count -eq 2) '离线 CSV'
    Click openAnalysis;$view=Field $form analysis;Ready
    $av=Field $view available
    $originalSamples=@($av | ForEach-Object {[AnalysisFixture]::Hash($_.Data)})
    $menu15=[Windows.Forms.ContextMenuStrip]::new()
    try{
        Call $view FillExportMenu @($menu15)
        $last=$menu15.Items.Count-1
        Check ($menu15.Items[$last].Text -ceq '导出分析包…' -and $menu15.Items[$last].Enabled -and $menu15.Items[$last-1] -is [Windows.Forms.ToolStripSeparator]) '末尾分析包菜单项及分隔线'
    }finally{$menu15.Dispose()}
    $baseFiles=@('analysis.png','spectrum.csv','summary.csv','report.txt')
    $root15=Join-Path $temp '015 同名留档'
    Click preNoiseCompare;Ready
    $basic=Call $view WriteAnalysisBundle @([string]$root15)
    $txt15=CheckBundleFiles $basic $baseFiles
    $primary15=(Field $view Primary).Name
    Check ($txt15.Contains($primary15) -and !$txt15.Contains('【时频图摘要】') -and !$txt15.Contains('【多通道欠阻尼拟合摘要】')) '精简报告条件章节'
    Check ((Get-Content -LiteralPath (Join-Path $basic 'spectrum.csv') -TotalCount 1 -Encoding UTF8).EndsWith(',PreNoise_mVpk,PreNoise_dBmV')) '精简包底噪谱列'
    $firstHashes=@(Get-ChildItem -LiteralPath $basic -File | ForEach-Object {BundleFileHash $_.FullName})
    # Reserve candidate timestamps across a minute, so a slow test crossing a second still tests suffix allocation.
    $clock15=Get-Date
    for($sec=-1;$sec -le 60;$sec++){
        $leaf15='Analysis_'+$primary15+'_'+$clock15.AddSeconds($sec).ToString('yyyyMMdd_HHmmss')
        [void][IO.Directory]::CreateDirectory((Join-Path $root15 $leaf15))
    }
    $basic2=Call $view WriteAnalysisBundle @([string]$root15)
    Check ($basic2 -ne $basic -and $basic2 -match '_2$') '已存在的时间戳目录应追加 _2'
    [void](CheckBundleFiles $basic2 $baseFiles)
    Check (!(Compare-Object $firstHashes @(Get-ChildItem -LiteralPath $basic -File|ForEach-Object {BundleFileHash $_.FullName}) -SyncWindow 0)) '重复导出覆盖首次包'
    Check (!(Compare-Object $originalSamples @($av|ForEach-Object {[AnalysisFixture]::Hash($_.Data)}) -SyncWindow 0)) '精简包改写原始波形'
    $basicParent=[IO.Directory]::CreateDirectory((Join-Path $outDir 'bundles-minimal')).FullName
    Copy-Item -LiteralPath $basic -Destination $basicParent -Recurse
    "PASS 015 minimal=$(Split-Path $basic -Leaf) collision=$(Split-Path $basic2 -Leaf) files=4 sampleSha256=$($originalSamples -join ',')"
    Click preNoiseCompare;Ready
    [Windows.Forms.Control]::CheckForIllegalCrossThreadCalls=$true
    $preButton=$view.Controls.Find('preNoiseCompare',$true)[0]
    Check ($preButton.Enabled -and !$preButton.Checked) '前段底噪默认状态'
    $rec=(Field $view Primary).Record;$savedP=$rec.PreTriggerPoints
    try{
        $rec.PreTriggerPoints=63;Call $view Recalculate;Ready
        Check (!$preButton.Enabled -and $preButton.Text.Contains('64')) '短预触发未提示'
        $rec.PreTriggerPoints=64;Call $view Recalculate;Ready
        Check $preButton.Enabled '64 点预触发必须可用'
    }finally{$rec.PreTriggerPoints=$savedP}

    Call $view SelectChannels @(,$av);Ready
    Check ((Field $view Results).Count -eq 3) '三路并行展示'
    Click primary1;Ready;Check ((Field $view Primary).Channel -eq 2 -and (Field $view metric)[0].Text -match '15') '切换主通道 KPI'
    Click primary0;Ready
    $time=Field $view TimePlot;$spec=Field $view SpectrumPlot
    foreach($plot in $time,$spec){
        $area=$plot.GetType().GetProperty('Area',$flags).GetValue($plot,$null)
        $unit=$plot.GetType().GetProperty('UnitBounds',$flags).GetValue($plot,$null)
        $topTick=Call $plot TickBounds @($area.Top)
        Check ($topTick.Top -gt $unit.Bottom) "纵轴顶刻度与单位重叠 DPI=$($plot.DeviceDpi)"
        "轴间距 $($plot.Name) DPI=$($plot.DeviceDpi) 单位底=$($unit.Bottom) 顶刻度起=$($topTick.Top)"
    }
    $floorButton=$view.Controls.Find('noiseFloor',$true)[0]
    Check ($floorButton.Checked -and (Field $spec Floor)) '底噪线默认应开启'
    $occupied=[Collections.Generic.List[Drawing.Rectangle]]::new()
    $plotArea=[Drawing.Rectangle]::new(0,0,180,60)
    $anchor=[Drawing.Rectangle]::new(124,0,56,18)
    $place=$spec.GetType().GetMethod('PlacePeakLabel',$static)
    foreach($n in 1..5){
        $labelRect=$place.Invoke($null,@($plotArea,$anchor,$occupied))
        Check (!$labelRect.IsEmpty -and $plotArea.Contains($labelRect)) '近邻峰标越界'
        foreach($other in $occupied){Check (!$labelRect.IntersectsWith($other)) '近邻峰标重叠'}
        $occupied.Add($labelRect)
    }
    Click noiseFloor;Check (!(Field $spec Floor)) '底噪线无法关闭';Click noiseFloor
    $filter=$view.Controls.Find('analysisFilter',$true)[0]
    foreach($mode in 0..4){
        $filter.SelectedIndex=$mode;Ready
        $allowed=@($mode -in 1,2,3; $mode -eq 3; $mode -eq 4; $mode -eq 4)
        $fields='cut1','cut2','q','topK'
        for($i=0;$i -lt 4;$i++){
            $editor=Field $view $fields[$i]
            $caption=$editor.Parent.Controls[0]
            Check ($caption.GetType().Name -eq 'FieldLabel') "滤波参数标签仍使用系统禁用绘制：$($fields[$i])"
            Check ($editor.Enabled -eq $allowed[$i] -and $caption.Enabled -eq $allowed[$i]) "滤波模式 $mode 参数 $($fields[$i])"
        }
        if($mode -in 1,2,3){
            $label=(Field $view cut1).Parent.Controls[0].Text
            Check ($label -eq $(if($mode -eq 3){'低截止 Hz'}else{'截止 Hz'})) '截止频率标签'
        }
    }
    $peakTable=Field $view peaks
    $noiseRow=@($peakTable.Rows | Where-Object {$_.Tag.Harmonic -eq 0})[0]
    $clickArgs=[Windows.Forms.DataGridViewCellEventArgs]::new(5,$noiseRow.Index)
    Call $peakTable OnCellClick @($clickArgs);Ready
    Check ((Field $view comparison).Text -match '指定陷波.*kHz') '陷波频点未回显'
    $clear=$view.Controls.Find('clearNotch',$true)[0]
    Check $clear.Enabled '指定陷波后应允许清除'
    Click clearNotch;Ready
    Check (!(Field $view notch) -and !$clear.Enabled -and $filter.SelectedIndex -eq 4) '未切回自动 Top K'
    $filter.SelectedIndex=0;Ready;Click recommendFilter;Ready
    $recommended=(Field $view Results)[0]
    Check ($filter.SelectedIndex -eq 4 -and (Field $view q).Value -eq 15 -and
        (Field $view topK).Value -eq [Math]::Min(3,@($recommended.Spectrum.Peaks | Where-Object Harmonic -eq 0).Length) -and
        $recommended.Preview.Snr -gt $recommended.Spectrum.Snr+6) '推荐陷波参数或 SNR 收益'
    "推荐陷波 SNR $($recommended.Spectrum.Snr) -> $($recommended.Preview.Snr) dB"
    $previewSnr=(Field $view Results)[0].Preview.Snr.ToString('0.###',[Globalization.CultureInfo]::InvariantCulture)
    Check ((Field $view detail)[2].Text.Contains("滤后 SNR $previewSnr dB")) '信噪比卡缺少滤后实测 SNR'
    $palette=$asm.GetType('ArtCapture.UiTheme').GetField('Current',$static).GetValue($null)
    Click showFiltered
    $originalInk=MeasureCurveInk $time $palette.Primary
    Click showFiltered
    $mutedInk=MeasureCurveInk $time $palette.Primary
    $filteredInk=MeasureCurveInk $time $palette.Success
    Check ($originalInk -gt 20 -and $mutedInk -lt $originalInk/2 -and $filteredInk -gt 20) "滤波叠加退色：原色 $originalInk / $mutedInk，滤波色 $filteredInk"
    Call $time SetCursor @(9002)
    $read=(Call $time Readout) -join ' '
    Check ($read -match '原始' -and $read -match '滤波后' -and $read -notmatch '噪声残差') '可见项读数'
    function HudValue($lines,$label){
        $line=@($lines | Where-Object {$_ -match ('^'+$label+'\s')})
        Check ($line.Count -eq 1 -and $line[0] -match ('^'+$label+'\s+(-?\d+(?:\.\d{1,3})?) mV$')) "HUD 精度或标签 $label [$($lines -join ' | ')] cursor=$(Field $time CursorIndex)"
        return [double]::Parse($Matches[1],[Globalization.CultureInfo]::InvariantCulture)
    }
    $expected=(Field $view Results)[0];$lines=Call $time Readout
    $raw=HudValue $lines '原始';$filtered=HudValue $lines '滤波后'
    Check ([Math]::Abs($raw-$expected.Trace.Data[9002]) -le .000501 -and [Math]::Abs($filtered-$expected.Filtered[9002]) -le .000501) '三位小数原始与滤波读点'
    Click showResidual
    Call $time SetCursor @(9002)
    $residual=HudValue (Call $time Readout) '噪声残差'
    Check ([Math]::Abs($raw-$filtered-$residual) -le .002 -and [Math]::Abs($residual-$expected.Residual[9002]) -le .000501) '残差读点容差'
    Click showRaw;Check (((Call $time Readout) -join ' ') -notmatch '原始') '关闭原始后仍读取'
    Click showFiltered;Click showResidual;Check ((Call $time Readout).Length -eq 0 -and (Field $time CursorIndex) -eq -1) '全部关闭后仍有光标'
    Click showRaw;Click showFiltered;Click showResidual
    $mouse=[Windows.Forms.MouseButtons]::Left
    $area=$time.GetType().GetProperty('Area',$flags).GetValue($time,$null)
    $left=$area.Left+[int]($area.Width*.31);$right=$area.Left+[int]($area.Width*.82);$mid=$area.Top+[int]($area.Height*.6)
    Call $time OnMouseDown @([Windows.Forms.MouseEventArgs]::new($mouse,1,$left,$mid,0))
    Call $time OnMouseMove @([Windows.Forms.MouseEventArgs]::new($mouse,0,$right,$mid,0))
    Shot 'analysis-drag.png'
    Call $time OnMouseUp @([Windows.Forms.MouseEventArgs]::new($mouse,1,$right,$mid,0));Ready
    Check ($view.Controls.Find('analysisRange',$true)[0].SelectedIndex -eq 4 -and (Field $view Results)[0].First -gt 9000 -and (Field $view Results)[0].Last -lt 30000) '左键框选没有生效'
    Call $time OnMouseWheel @([Windows.Forms.MouseEventArgs]::new([Windows.Forms.MouseButtons]::None,0,$right,$mid,120))
    Check ((Field $time last)-(Field $time first) -lt 32767) '滚轮缩放'
    Call $time SetCursor @(16000);Call $time OnKeyDown @([Windows.Forms.KeyEventArgs]::new([Windows.Forms.Keys]::Right))
    Check ((Field $time CursorIndex) -eq 16001) '键盘逐点'
    foreach($plot in $time,$spec){
        $area=$plot.GetType().GetProperty('Area',$flags).GetValue($plot,$null)
        $pos=[Drawing.Point]::new($area.Left+$area.Width/2,$area.Top+$area.Height/2)
        if($plot -eq $spec){Call $plot OnMouseWheel @([Windows.Forms.MouseEventArgs]::new([Windows.Forms.MouseButtons]::None,0,$pos.X,$pos.Y,120))}
        $zoomFirst=Field $plot first;$zoomLast=Field $plot last
        if($plot -eq $time){
            $leftClick=[Windows.Forms.MouseEventArgs]::new([Windows.Forms.MouseButtons]::Left,1,$pos.X,$pos.Y,0)
            Call $plot OnMouseDown @($leftClick);Call $plot OnMouseUp @($leftClick)
            Check (Field $plot locked) '左键未锁定时域光标'
        }
        $rightClick=[Windows.Forms.MouseEventArgs]::new([Windows.Forms.MouseButtons]::Right,1,$pos.X,$pos.Y,0)
        Call $plot OnMouseDown @($rightClick);Call $plot OnMouseUp @($rightClick)
        Check (!(Field $plot locked) -and (Field $plot CursorIndex) -eq -1 -and (Field $plot first) -eq $zoomFirst -and (Field $plot last) -eq $zoomLast) '右键未解除光标或意外改变缩放'
        $doubleClick=[Windows.Forms.MouseEventArgs]::new([Windows.Forms.MouseButtons]::Left,2,$pos.X,$pos.Y,0)
        Call $plot OnMouseDoubleClick @($doubleClick)
        Check ((Field $plot first) -eq 0 -and ((Field $plot first) -lt $zoomFirst -or (Field $plot last) -gt $zoomLast)) '双击未复位'
    }
    Call $time OnMouseWheel @([Windows.Forms.MouseEventArgs]::new([Windows.Forms.MouseButtons]::None,0,$right,$mid,120))
    Call $time SetCursor @(16001)
    Call $spec SetCursor @(348)
    $hud=(Call $spec Readout) -join ' '
    Check ($hud -match '卡1·CH2' -and $hud -match '卡2·CH0' -and $hud -match 'dBmV' -and $hud -match 'Δ') '频谱多通道 HUD'
    # Paint the actual chart with and without its HUD at the noise peak. The label ink
    # outside the cursor stroke must survive unchanged, including where the old HUD lay.
    $noise=(Field $spec Main).Spectrum.Noise
    $area=$spec.GetType().GetProperty('Area',$flags).GetValue($spec,$null)
    $cursorX=Call $spec X @($noise.Bin)
    $before=[Drawing.Bitmap]::new($spec.Width,$spec.Height)
    $after=[Drawing.Bitmap]::new($spec.Width,$spec.Height)
    $scratch=[Drawing.Bitmap]::new($spec.Width,$spec.Height)
    $graphics=[Drawing.Graphics]::FromImage($scratch)
    try{
        Call $spec SetCursor @(-1);$spec.DrawToBitmap($before,$spec.ClientRectangle)
        Call $spec SetCursor @($noise.Bin);$spec.DrawToBitmap($after,$spec.ClientRectangle)
        $legend=Call $spec DrawSpectrumLegend @($graphics,$area,$true,$true)
        $floorOnly=Call $spec DrawSpectrumLegend @($graphics,$area,$true,$false)
        $filterOnly=Call $spec DrawSpectrumLegend @($graphics,$area,$false,$true)
        $empty=Call $spec DrawSpectrumLegend @($graphics,$area,$false,$false)
        Check ($empty.IsEmpty -and $floorOnly.Width -gt 0 -and $filterOnly.Width -gt 0 -and $legend.Width -gt $floorOnly.Width -and $area.Contains($legend)) '频谱图例开关或边界'
        $badgeInk=0;$dashInk=0
        for($yy=$area.Top;$yy -lt $area.Bottom;$yy++){
            for($xx=[Math]::Max($area.Left,[int]$cursorX-60);$xx -lt [Math]::Min($area.Right,[int]$cursorX+65);$xx++){
                if([Math]::Abs($xx-$cursorX) -lt 5){continue}
                if($before.GetPixel($xx,$yy).ToArgb() -eq $palette.Warning.ToArgb()){
                    $badgeInk++
                    Check ($after.GetPixel($xx,$yy).ToArgb() -eq $palette.Warning.ToArgb()) '频谱 HUD 遮挡噪声峰标'
                }
            }
        }
        for($yy=$legend.Top+2;$yy -lt $legend.Bottom-2;$yy++){
            for($xx=$legend.Left+2;$xx -lt $legend.Right-2;$xx++){
                $pixel=$before.GetPixel($xx,$yy)
                if($pixel.ToArgb() -eq $palette.Success.ToArgb()){$dashInk++}
                Check ($pixel.ToArgb() -eq $after.GetPixel($xx,$yy).ToArgb()) '频谱 HUD 遮挡图例'
            }
        }
        Check ($badgeInk -gt 10 -and $dashInk -gt 0) "未检出噪声标签或滤波虚线图例 ($badgeInk/$dashInk)"
    }finally{$graphics.Dispose();$scratch.Dispose();$before.Dispose();$after.Dispose()}
    Call $spec SetCursor @(348)
    $inkOff=MeasureCurveInk $spec $palette.Warning
    Click preNoiseCompare;Ready;Call $spec SetCursor @(348)
    $ref=(Field $view Results)[0]
    $refDb=$ref.PreNoise.Db[348];$diff=$ref.Spectrum.Db[348]-$refDb
    $refLine=@((Call $spec Readout) | Where-Object {$_ -match '^前段底噪'})
    Check ($refLine.Count -eq 1 -and $refLine[0] -match '前段底噪 ([-\d.]+) dBmV \(Δ ([+\-\d.]+) dB\)') '参考读点格式'
    Check ([Math]::Abs([double]$Matches[1]-$refDb) -le .00051 -and [Math]::Abs([double]$Matches[2]-$diff) -le .00051) '前段底噪 HUD 数值'
    # Locate the reference dot using the same visible units, but derive the expected
    # pixel independently from the exported spectrum arrays and chart axes.
    $markerBin=825;Call $spec SetCursor @($markerBin)
    $bounds=[Collections.Generic.List[double]]::new()
    foreach($traceResult in (Field $view Results)){
        $bounds.Add([Linq.Enumerable]::Min($traceResult.Spectrum.Db));$bounds.Add([Linq.Enumerable]::Max($traceResult.Spectrum.Db))
    }
    foreach($data in $ref.Spectrum.Floor,$ref.PreNoise.Db,$ref.Preview.Db){
        $bounds.Add([Linq.Enumerable]::Min($data));$bounds.Add([Linq.Enumerable]::Max($data))
    }
    $max=[Linq.Enumerable]::Max($bounds);$min=[Math]::Max([Linq.Enumerable]::Min($bounds),$max-110)
    $pad=($max-$min)*.07
    $my=[int][Math]::Round($area.Bottom-($ref.PreNoise.Db[$markerBin]-$min+$pad)/($max-$min+2*$pad)*$area.Height)
    $mx=[int](Call $spec X @($markerBin))
    $markImage=[Drawing.Bitmap]::new($spec.Width,$spec.Height)
    try{
        $spec.DrawToBitmap($markImage,$spec.ClientRectangle)
        $amber=0;foreach($dx in -1..1){foreach($dy in -1..1){if($markImage.GetPixel(($mx+$dx),($my+$dy)).ToArgb() -eq $palette.Warning.ToArgb()){$amber++}}}
        Check ($amber -ge 6) "参考谱光标圆点位置或颜色错误 ($mx,$my, $amber/9)"
    }finally{$markImage.Dispose()}
    Call $spec SetCursor @(348)
    $inkOn=MeasureCurveInk $spec $palette.Warning
    Check ($inkOn -gt $inkOff+10) "未绘制参考曲线 $inkOff -> $inkOn"
    $bm=[Drawing.Bitmap]::new($spec.Width,$spec.Height);$g=[Drawing.Graphics]::FromImage($bm)
    try{$withRef=Call $spec DrawSpectrumLegend @($g,$area,$false,$false)
        Check (!$withRef.IsEmpty -and $area.Contains($withRef)) '前段底噪独立图例'
    }finally{$g.Dispose();$bm.Dispose()}
    Click preNoiseCompare;Ready;Call $spec SetCursor @(348)
    Check (((Call $spec Readout) -join ' ') -notmatch '前段底噪' -and !(Field $view Results)[0].PreNoise) '关闭后仍读取参考谱'
    $offPath=Join-Path $temp 'spectrum-off.csv';Call $view WriteExport @('叠加频谱',[string]$offPath)
    Check ((Get-Content $offPath -Encoding UTF8 -TotalCount 1) -cmatch ',Floor_dBmV,Class$') '关闭前段底噪时旧表头发生变化'
    Click preNoiseCompare;Ready;Call $time SetCursor @(16001);Call $spec SetCursor @(348)
    $sizeBox=$view.Controls.Find('stftSize',$true)[0]
    Check (!$sizeBox.Enabled -and $sizeBox.Text -ceq '自动') 'STFT selector default'
    Click spectrogramMode;Ready
    Check ($sizeBox.Enabled) 'STFT selector disabled in heat mode'
    $sizeBox.SelectedItem='4096';Ready
    Check ((Field $spec Main).Spectrogram.WindowLength -eq 4096) 'STFT selection did not recompute'
    $sizeBox.SelectedIndex=0;Ready
    Check (!$preButton.Enabled -and $preButton.Checked -and !(Field $spec Main).PreNoise) '时频期间应暂停参考谱并保留偏好'
    Click spectrogramMode;Ready
    Check (!$sizeBox.Enabled) 'STFT selector active in curve mode'
    Check ($preButton.Enabled -and $preButton.Checked -and (Field $spec Main).PreNoise) '切回曲线时应恢复可用的前段参考谱'
    $apply=$view.Controls.Find('applyBandPass',$true)[0]
    Check (!$apply.Enabled) '未选频带时带通按钮应禁用'
    function DragBand($low,$high){
        $df=(Field $spec Main).Spectrum.Df
        $x1=[int](Call $spec X @([int][Math]::Round($low/$df)))
        $x2=[int](Call $spec X @([int][Math]::Round($high/$df)))
        $currentArea=$spec.GetType().GetProperty('Area',$flags).GetValue($spec,$null)
        $y=$currentArea.Top+[int]($currentArea.Height/2)
        # Focus first: native activation can reset a keyboard state injected on the UI thread.
        [void]$spec.Focus();[Windows.Forms.Application]::DoEvents()
        $keys=[byte[]]::new(256);Check ([AnalysisFixture]::GetKeyboardState($keys)) '无法读取键盘状态'
        $shift=$keys.Clone();$shift[16]=128
        try{
            Check ([AnalysisFixture]::SetKeyboardState($shift)) 'Shift 状态注入失败'
            Call $spec OnMouseDown @([Windows.Forms.MouseEventArgs]::new('Left',1,$x1,$y,0))
        }finally{[void][AnalysisFixture]::SetKeyboardState($keys)}
        Call $spec OnMouseMove @([Windows.Forms.MouseEventArgs]::new('Left',0,$x2,$y,0))
        Call $spec OnMouseUp @([Windows.Forms.MouseEventArgs]::new('Left',1,$x2,$y,0))
    }
    DragBand 90000 80000
    Check ($apply.Enabled -and (Field $view comparison).Text -match '带内 RMS .*mVrms.*占总AC' -and (Field $view comparison).Text.Contains('带内峰值')) "反向 Shift 拖选及带内摘要：band=$(Field $spec BandFirst)..$(Field $spec BandLast) enabled=$($apply.Enabled) text=$((Field $view comparison).Text)"
    $lo=(Field $spec BandFirst)*$ref.Spectrum.Df;$hi=(Field $spec BandLast)*$ref.Spectrum.Df
    Check ([Math]::Abs($lo-80000) -lt 750 -and [Math]::Abs($hi-90000) -lt 750) '鼠标频率映射'
    $bandBundle=Call $view WriteAnalysisBundle @([string](Join-Path $temp '015 选带'))
    $bandReport=[IO.File]::ReadAllText((Join-Path $bandBundle 'report.txt'))
    Check ($bandReport.Contains('【频带积分】') -and $bandReport.Contains('带内 RMS') -and $bandReport.Contains('占总 AC') -and $bandReport.Contains('带内峰值')) '分析包频带积分'
    Click applyBandPass;Ready
    Check ((Field $view filter).SelectedIndex -eq 3 -and [Math]::Abs((Field $view cut1).Value-$lo) -le .00051 -and [Math]::Abs((Field $view cut2).Value-$hi) -le .00051 -and (Field $spec Main).Preview) '带通截止频率或预览'
    Click resetSpectrum;Check (!$apply.Enabled -and !(Field $view comparison).Text.Contains('带内 RMS')) '复位未清除选带'
    Click recommendFilter;Ready;DragBand 80000 90000;Call $spec SetCursor @(348);Call $time SetCursor @(16001)
    $hint=$view.Controls.Find('analysisShortcuts',$true)[0];$status=Field $view status
    Check ($hint.Visible -and $hint.Text.Contains('右键解锁') -and $hint.Left -ge $status.Right -and $status.PreferredWidth -le $status.Width) '底栏提示覆盖摘要'
    Check ($hint.GetPreferredSize([Drawing.Size]::new($hint.Width,0)).Height -le $hint.Height) '底栏快捷提示折行'
    foreach($dark in $false,$true){
        if($dark){(Field $form themeButton).PerformClick();[Windows.Forms.Application]::DoEvents()}
        foreach($i in 0,1,2){
            Click ("analysisTab"+$i)
            if($i -eq 0){
                $theme=$asm.GetType('ArtCapture.UiTheme').GetField('Current',$static).GetValue($null)
                foreach($name in 'peaks','matrix','stats'){
                    $style=(Field $view $name).ColumnHeadersDefaultCellStyle
                    Check ($style.SelectionBackColor -eq $theme.SubHeaderBack -and $style.SelectionForeColor -eq $theme.TextSecondary) "表头选中色 $name"
                }
                $hscroll=@($peakTable.Controls | Where-Object {$_ -is [Windows.Forms.HScrollBar] -and $_.Visible})
                Check (!$hscroll.Count) "峰表出现横向滚动条 DPI=$($view.DeviceDpi)，表宽 $($peakTable.Width)"
                foreach($col in $peakTable.Columns){
                    $visible=$peakTable.GetColumnDisplayRectangle($col.Index,$true)
                    Check ($visible.Width -ge $col.Width -and $visible.Right -le $peakTable.ClientSize.Width) "峰表列 $($col.Index) 未完整显示"
                }
                $peakTable.FirstDisplayedScrollingColumnIndex=5
                $bitmap=[Drawing.Bitmap]::new($peakTable.Width,$peakTable.Height)
                try{
                    $peakTable.DrawToBitmap($bitmap,$peakTable.ClientRectangle)
                    foreach($row in $peakTable.Rows){
                        $bounds=$peakTable.GetCellDisplayRectangle(5,$row.Index,$true)
                        Check ($bounds.Width -gt 6 -and $bounds.Height -gt 6) '陷波操作列不可见'
                        $sample=[Drawing.Rectangle]::Inflate($bounds,-3,-3)
                        $warn=0;$white=0;$base=0;$total=$sample.Width*$sample.Height
                        foreach($xx in $sample.Left..($sample.Right-1)){
                            foreach($yy in $sample.Top..($sample.Bottom-1)){
                                $pixel=$bitmap.GetPixel($xx,$yy)
                                if($pixel.ToArgb() -eq $theme.WarningSoft.ToArgb()){$warn++}
                                if($pixel.R -gt 230 -and $pixel.G -gt 230 -and $pixel.B -gt 230){$white++}
                                if($pixel.ToArgb() -in $theme.SurfaceBack.ToArgb(),$theme.InfoSoft.ToArgb()){$base++}
                            }
                        }
                        if($row.Tag.Harmonic -eq 0){Check ($warn -gt 4) '噪声行缺主题陷波胶囊'}
                        else{Check ($base -gt .95*$total -and $warn -eq 0) '主频或谐波行出现按钮框'}
                        if($dark){Check ($white -eq 0) '深色陷波列出现白色像素'}
                    }
                }finally{$bitmap.Dispose();$peakTable.FirstDisplayedScrollingColumnIndex=0}
            }elseif($i -eq 1){
                $matrix=Field $view matrix
                $row=@($matrix.Rows | Where-Object {$_.Tag.Trace.Name -eq '卡2·CH0'})[0]
                $matrix.CurrentCell=$row.Cells[0]
                $card=$view.Controls.Find('channelCompareDetail',$true)[0];$text=$card.Controls[0].Text
                Check ($card.Visible -and $text -match '卡2·CH0.*相对 卡1·CH0' -and $text -match 'ΔN ([-\d.]+) 点') '详情未跟随选中通道'
                Check ([Math]::Abs([double]$Matches[1]-12) -lt .2 -and $text -match '· r ([\d.]+)' -and [double]$Matches[1] -gt .99) '详情时延与相关系数'
                Check ($text -match 'Δφ ([-\d.]+)° · 幅比 ([\d.]+) 倍' -and [Math]::Abs([double]$Matches[1]+43.2) -lt 1 -and [Math]::Abs([double]$Matches[2]-1) -lt .01) '详情幅比与相位'
                $rect=$matrix.GetColumnDisplayRectangle(5,$false)
                Check ($rect.Width -gt 0 -and $rect.Right -le $matrix.ClientSize.Width) '汇总前六列未完全显示'
                $matrix.FirstDisplayedScrollingColumnIndex=8
                Check ($matrix.GetColumnDisplayRectangle(8,$true).Width -gt 0) '汇总后续列不能滚动查看'
                $matrix.FirstDisplayedScrollingColumnIndex=0
                $matrix.HorizontalScrollingOffset=0
                Check ($matrix.GetColumnDisplayRectangle(0,$true).Width -eq $matrix.Columns[0].Width) '恢复汇总表首列可见范围'
            }
            Shot ("analysis-"+@('light','dark')[[int]$dark]+"-tab"+($i+1)+".png")
        }
    }
    'PASS 双主题陷波操作列、默认底噪与峰标避让、滤波叠加退色、HUD 舍入与残差、五种参数联动、汇总前六列'
    "PASS 分析页轴间距、表头色与六列峰表、FieldLabel、滤后 KPI 与虚线图例、HUD 避让及右键解锁 DPI=$($view.DeviceDpi)"
    foreach($kind in '叠加频谱','多通道汇总','滤波波形','分析图'){
        $file=Join-Path $outDir (@{'分析图'='analysis-export.png';'叠加频谱'='spectrum.csv';'多通道汇总'='summary.csv';'滤波波形'='preview_filtered.csv'}[$kind])
        if($kind -eq '滤波波形' -and (Test-Path $file)){$file=Join-Path $temp 'preview_filtered.csv'}
        Call $view WriteExport @($kind,[string]$file)
        Check ((Get-Item $file).Length -gt 50) '导出为空'
        if($kind -eq '叠加频谱'){Check ((Get-Content -LiteralPath $file -TotalCount 1 -Encoding UTF8) -match 'Frequency_Hz,.*CH2_mVpk,.*Floor_dBmV,Class') '频谱列'}
        if($kind -eq '多通道汇总'){Check (@(Import-Csv -LiteralPath $file -Encoding UTF8).Count -eq 3) '汇总行数'}
        if($kind -eq '分析图'){$im=[Drawing.Image]::FromFile($file);try{Check ($im.Width -gt 400 -and $im.Height -gt 300) 'PNG尺寸'}finally{$im.Dispose()}}
    }
    $spectralCsv=@(Import-Csv (Join-Path $outDir 'spectrum.csv') -Encoding UTF8)
    $names=@($spectralCsv[0].PSObject.Properties.Name)
    Check ($names[-2] -ceq 'PreNoise_mVpk' -and $names[-1] -ceq 'PreNoise_dBmV') '参考谱列名称或位置'
    $reference=Field $spec Main
    Check ($spectralCsv.Count -eq $reference.PreNoise.Db.Length) '导出频点数'
    foreach($idx in 0,348,($spectralCsv.Count-1)){
        Check ([Math]::Abs([double]$spectralCsv[$idx].PreNoise_mVpk-$reference.PreNoise.Amplitude[$idx]) -lt 1e-9 -and [Math]::Abs([double]$spectralCsv[$idx].PreNoise_dBmV-$reference.PreNoise.Db[$idx]) -lt 1e-9) '参考谱导出数值'
    }
    Click analysisTab1
    $matrix=Field $view matrix
    $peer=@($matrix.Rows | Where-Object {$_.Tag.Trace.Name -eq '卡2·CH0'})[0]
    Call $matrix OnCellDoubleClick @([Windows.Forms.DataGridViewCellEventArgs]::new(0,$peer.Index))
    Ready;Check ((Field $view Primary).Name -eq '卡2·CH0') '双击汇总行未切换主参考'
    $form.ClientSize=[Drawing.Size]::new([int](550*$scale),[int](490*$scale));[Windows.Forms.Application]::DoEvents()
    Check ((Field $view columns).Orientation -eq 'Horizontal' -and (Field $view kpis).ColumnCount -eq 2) '窄窗自适应'
    Check (!$hint.Visible -and $status.Width -gt $view.Width*.85) '窄窗快捷提示挤占摘要'
    $finalSamples=@($av | ForEach-Object {[AnalysisFixture]::Hash($_.Data)})
    Check (!(Compare-Object $originalSamples $finalSamples -SyncWindow 0)) '交互或导出改写原始 StoredRecord.Samples SHA-256'
    "PASS 前段底噪谱与 HUD、推荐滤波及自动 Top K、跨通道详情、快捷提示与三路样本 SHA-256"
    Shot 'analysis-narrow.png'
    Click backFromAnalysis;Check (!(Field $form analysis) -and (Field $form compareBar).Visible) '退出离线视图'
    $form.ClientSize=[Drawing.Size]::new([int](1490*$scale),[int](840*$scale))
    [Windows.Forms.Application]::DoEvents()
    $broad=[AnalysisFixture]::Tone(32768,8192,10000,0)
    $quiet=[double[]]::new($broad.Length)
    $extra=Record 1 @(0,1) @($broad,$quiet);$extraPath=Join-Path $temp '宽带与静默.csv'
    $writeArgs=[object[]]@($extra,[string]$extraPath,$null);Check ($writer.Invoke($null,$writeArgs)) '宽带样本导出'
    $import=Call $form LoadCsvFiles @(,[string[]]@($extraPath));PumpUntil {$import.IsCompleted};$import.GetAwaiter().GetResult()
    Click openAnalysis;$view=Field $form analysis;Ready
    $spectrum=(Field $view Results)[0].Spectrum
    $cut=[Math]::Round([Math]::Min(.45e6,[Math]::Max(3.5*$spectrum.Main.Hz,$spectrum.Main.Hz+4*$spectrum.Df)))
    Click recommendFilter;Ready
    Check ((Field $view filter).SelectedIndex -eq 1 -and (Field $view cut1).Value -eq $cut) '高频宽带未推荐正确的低通截止频率'
    $channels=Field $view available;Call $view SelectChannels @(,$channels);Ready;Click primary1;Ready
    Click recommendFilter
    Check ((Field $view status).Text -match '保留当前设置' -and (Field $view filter).SelectedIndex -eq 1 -and (Field $view cut1).Value -eq $cut) '静默通道不应更改参数'
    $window=Field $view window;$window.SelectedIndex=2;Ready
    Click analysisEstimator;Ready;Click analysisDC;Ready;Click noiseFloor;Click linearAmplitude;Click logFrequency
    if(!(Field $view preNoiseCompare).Checked){Click preNoiseCompare;Ready}
    Click backFromAnalysis;Click openAnalysis;$view=Field $form analysis;Ready
    $spec=Field $view SpectrumPlot
    Check (!(Field $view welch) -and !(Field $view removeMean) -and (Field $view window).SelectedIndex -eq 2 -and !(Field $spec Floor) -and (Field $spec Linear) -and (Field $spec LogX) -and (Field $spec Main).PreNoise) '七项会话偏好未恢复'
    Check ((Field $view Results).Count -eq 1 -and (Field $view notch) -eq 0 -and (Field $spec BandFirst) -eq -1 -and (Field $view range).SelectedIndex -eq 0) '通道、选带或选段泄漏到新页面'
    $record=(Field $view Primary).Record;Click backFromAnalysis;$savedP=$record.PreTriggerPoints
    try{
        $record.PreTriggerPoints=63;Click openAnalysis;$view=Field $form analysis;Ready
        Check (!(Field $view preNoiseCompare).Enabled -and !(Field $view preNoiseCompare).Checked -and !(Field (Field $view SpectrumPlot) Main).PreNoise) '新记录 P<64 未回落'
    }finally{$record.PreTriggerPoints=$savedP}
    Click backFromAnalysis;$asm.GetType('ArtCapture.AnalysisView').GetMethod('ResetSessionPreferences',$static).Invoke($null,@())
    Click openAnalysis;$view=Field $form analysis;Ready
    Check ((Field $view welch) -and (Field $view removeMean) -and (Field $view window).SelectedIndex -eq 0 -and (Field (Field $view SpectrumPlot) Floor) -and !(Field (Field $view SpectrumPlot) Linear) -and !(Field (Field $view SpectrumPlot) LogX) -and !(Field $view preNoiseCompare).Checked) '会话偏好复位未恢复默认值'
    "PASS 频带拖选、带通预览、参考谱 CSV、会话偏好与 SHA-256"
    "PASS 宽带推荐低通 $cut Hz，静默样本保留参数"
    'PASS 采集/离线入口、视野恢复、三通道主从切换、选段、逐点读取、双主题三 Tab 与导出'
    Click backFromAnalysis
    $wave=MakeBurst 50000000 $true
    for($i=0;$i -lt $wave.Length;$i++){$wave[$i]=[Math]::Max(-170,$wave[$i])}
    $second=[double[]]@($wave | ForEach-Object {$_*.7+12})
    $pulse=Record 1 @(0,1) @($wave,$second);$pulse.SampleRateHertz=50000000;$pulse.PreTriggerPoints=0;$pulsePath=Join-Path $temp 'synthetic-pulse.csv'
    Check ($writer.Invoke($null,[object[]]@($pulse,[string]$pulsePath,$null))) '脉冲夹具导出'
    $import=Call $form LoadCsvFiles @(,[string[]]@($pulsePath));PumpUntil {$import.IsCompleted};$import.GetAwaiter().GetResult()
    Click openAnalysis;$view=Field $form analysis;Ready
    $channels=Field $view available;Call $view SelectChannels @(,$channels);Ready
    $hashes=@($channels|ForEach-Object {[AnalysisFixture]::Hash($_.Data)})
    Check (((Call $view Summary @(',')).Split([char]10)[0].Split(',')).Count -eq 13) '无拟合汇总应有13列'
    $ref=(Field $view Results)[0];Click recommendFilter;Ready
    "Pulse recommendation main=$($ref.Spectrum.Main.Hz) filter=$((Field $view filter).Text) cutoff=$((Field $view cut1).Value)"
    Check ((Field $view filter).SelectedIndex -eq 1 -and (Field $view cut1).Value -gt 5e5 -and (Field $view cut1).Value -lt 2e6) '高频突发振铃应推荐低通'
    Click locateBurst;Ready
    $ref=(Field $view Results)[0];Check ((Field $view range).SelectedIndex -eq 4 -and $ref.First -ge 519 -and $ref.First -le 522 -and $ref.Last -ge 1143) '一键定位范围'
    Check ($ref.Stats.Clipped -and (Field $view clipNotice).Text -match '平顶') '两处削顶告警'
    Click analysisTab2
    $show=Field $view showDampedFit;Check (!$show.Enabled -and !$ref.Fit) '默认不应计算拟合'
    Click enableDampedFit;Ready;Check ($show.Enabled -and (Field $view copyFit).Enabled -and (Field $view fitSummary).Text -match '首负峰') '欠阻尼拟合显示'
    Check ($show.Checked -and (Field (Field $view TimePlot) ShowFit)) '开启拟合未自动显示曲线'
    $results=Field $view Results
    Check ($results.Count -eq 2 -and $results[0].Fit -and $results[1].Fit -and !$results[1].Filtered -and [Math]::Abs($results[0].Fit.FdHz/$results[1].Fit.FdHz-1) -lt .001) '各通道独立拟合'
    $peerInput=$results[1].Fit.FitCurve[690]+$results[1].Fit.FitResidual[690]
    Check ([Math]::Abs($peerInput-($results[0].Filtered[690]*.7+12)) -lt 1e-8) '非主通道拟合目标应为该通道的独立滤波值'
    $summary=Call $view Summary @(',')
    Check ($summary.Contains('拟合fd_Hz,拟合f0_Hz,衰减时间_s,阻尼比,拟合R2,首负峰_mV,首正峰_mV') -and ($summary.Split([char]10)[2].Split(',')).Count -eq 20) '多通道拟合汇总列'
    Call $view WriteExport @('多通道汇总',[string](Join-Path $outDir 'pulse-summary.csv'))
    $fitFile=Join-Path $temp 'primary_fit.csv'
    foreach($file in @((Join-Path $temp 'capture.csv'),$fitFile,$fitFile)){
        $shouldWrite=($file -eq $fitFile -and !(Test-Path $fitFile));$refused=$false
        try{Call $view WriteExport @('拟合曲线',[string]$file)}catch{
            if($_.Exception.GetBaseException() -isnot [IO.IOException]){throw};$refused=$true
        }
        Check ($refused -ne $shouldWrite) '拟合CSV后缀和防覆盖'
    }
    $csv=@(Import-Csv -Encoding UTF8 $fitFile)
    Check ($csv.Count -eq $wave.Length -and ($csv[0].PSObject.Properties.Name -join ',') -ceq 'Sample,Time_s,Source_mV,Fit_mV,Baseline_mV,FitResidual_mV') '拟合 CSV 格式'
    $maxError=0.0
    for($k=0;$k -lt $csv.Count;$k++){
        $row=$csv[$k]
        Check ([double]$row.Source_mV -eq $results[0].Filtered[$k]) '拟合输入未使用滤波值'
        if($k -lt $results[0].First){Check (!$row.Fit_mV -and !$row.FitResidual_mV -and !$row.Baseline_mV -and [double]::IsNaN($results[0].Fit.FitResidual[$k])) '选段前应留空';continue}
        $maxError=[Math]::Max($maxError,[Math]::Abs([double]$row.Source_mV-[double]$row.Fit_mV-[double]$row.FitResidual_mV))
    }
    Check ($maxError -lt 1e-9 -and !(Compare-Object $hashes @($channels|ForEach-Object {[AnalysisFixture]::Hash($_.Data)}) -SyncWindow 0)) '拟合残差与源样本完整性'
    Copy-Item $fitFile (Join-Path $outDir 'primary_fit.csv') -Force
    "012 fitted channels=$($results.Count) summary columns=20 exported samples=$($csv.Count) max residual error=$maxError mV"
    Click showDampedFit
    $time=Field $view TimePlot;Call $time SetCursor @(690)
    Check (((Call $time Readout) -join ' ') -notmatch '拟合曲线') '关闭拟合曲线时仍然读点'
    Click showDampedFit
    Check (((Call $time Readout) -join ' ') -match '拟合曲线' -and (Field $view Results)[0].Fit.FitCurve.Length -eq $wave.Length) '开启拟合曲线后缺失读数'
    Click showDampedFit;Check (((Call $time Readout) -join ' ') -notmatch '拟合曲线') '关闭后仍然读点';Click showDampedFit
    # Compare rendered bitmaps with the fit hidden and visible; axis ticks and the
    # trigger line are present in both images. Count only newly painted fit ink.
    $current=(Field $view Results)[0]
    $missing=0
    for($k=0;$k -lt $current.First;$k++){
        if(![double]::IsNaN($current.Fit.FitCurve[$k]) -or ![double]::IsNaN($current.Fit.BaselineCurve[$k])){$missing++}
    }
    $afterFinite=$true
    for($k=$current.First;$k -le $current.Fit.FitCurve.Length-1;$k++){
        if([double]::IsNaN($current.Fit.FitCurve[$k]) -or [double]::IsInfinity($current.Fit.FitCurve[$k]) -or
           [double]::IsNaN($current.Fit.BaselineCurve[$k]) -or [double]::IsInfinity($current.Fit.BaselineCurve[$k])){$afterFinite=$false;break}
    }
    Call $time SetCursor @([int]($current.First/2))
    $noFitLine=@((Call $time Readout) | Where-Object {$_ -match '^拟合曲线'})
    $area=$time.GetType().GetProperty('Area',$flags).GetValue($time,$null)
    $startX=[int][Math]::Ceiling((Call $time X @($current.First)))
    $endX=[int][Math]::Ceiling((Call $time X @($current.Last)))
    $t=$asm.GetType('ArtCapture.UiTheme').GetField('Current',$static).GetValue($null)
    $on=[Drawing.Bitmap]::new($time.Width,$time.Height);$off=[Drawing.Bitmap]::new($time.Width,$time.Height)
    try{
        $time.DrawToBitmap($on,$time.ClientRectangle);Click showDampedFit
        $time.DrawToBitmap($off,$time.ClientRectangle);Click showDampedFit
        $xCursor=[int](Call $time X @([int]($current.First/2)))
        $probe=[Drawing.Rectangle]::new($xCursor-3,$area.Top,7,$area.Height)
        $dot=[FitInkProbe]::Count($on,$off,$probe,$startX,$endX,$t.Danger)[0]
        Call $time SetCursor @(-1)
        $time.DrawToBitmap($on,$time.ClientRectangle);Click showDampedFit
        $time.DrawToBitmap($off,$time.ClientRectangle);Click showDampedFit
        $ink=[FitInkProbe]::Count($on,$off,$area,$startX,$endX,$t.Danger)
    }finally{$on.Dispose();$off.Dispose()}
    $windowPoints=$current.Last-$current.First+1
    $guard=[int][Math]::Ceiling(2*($current.Spectrum.Db.Length-1)*2.0/$windowPoints)
    $noise=$current.Spectrum.Noise
    "011R1 prefixViolations=$missing HUD=$noFitLine preCursorInk=$dot redPixels(pre/inside/post)=$($ink -join '/') DCGuard=$guard noiseBin=$($noise.Bin) noiseHz=$($noise.Hz)"
    Check ($missing -eq 0 -and $afterFinite -and $dot -eq 0 -and $noFitLine.Count -eq 1 -and $noFitLine[0] -ceq '拟合曲线 —' -and $ink[0] -eq 0 -and $ink[1] -gt 5 -and $ink[2] -gt 5) '拟合起点、HUD 或红色像素边界'
    Check ($noise -and $noise.Bin -gt $guard -and !@($current.Spectrum.Peaks|Where-Object Bin -le $guard).Count) '脉冲噪声峰落入 DC 保护带'
    (Field $view units).PerformClick()
    Check ((Field $time ShowTimeAxis) -and (Call $time TickLabel @(0)) -eq '0 µs') '时域时间轴未联动'
    Click showFitResidual
    Call $time SetCursor @(0)
    Check ((Call $time Readout) -contains '拟合残差 —') '选段前残差读数'
    Call $time SetCursor @(690);[void](Call $time Step @(0));Call $time SetHover @(740)
    $expected=$current.Filtered[740]-$current.Filtered[690]
    $delta=$expected.ToString('+0.###;-0.###;0',[Globalization.CultureInfo]::InvariantCulture)
    $read=Call $time Readout
    Check ($read[-1] -ceq ("Δ #+50 · Δt +1 µs · 1 MHz · ΔV "+$delta+" mV") -and ($read -match '^拟合残差 .+ mV')) '双游标差值或残差'
    Call $time SetHover @(640)
    Check ((Call $time Readout)[-1] -match '^Δ #-50 · Δt -1 µs · 1 MHz') '反向测量差值'
    $null=Call $time Step @(1)
    Check ((Field $time hoverIndex) -eq -1 -and (Field $time CursorIndex) -eq 691) '逐点步进应清除参考线'
    Call $time SetCursor @(690);Call $time SetHover @(740)
    Call $time OnMouseLeave @([EventArgs]::Empty)
    Check ((Field $time hoverIndex) -eq -1 -and (Field $time CursorIndex) -eq 690) '移出应保留主游标'
    Call $time SetHover @(740)
    $right=[Windows.Forms.MouseEventArgs]::new('Right',1,$area.Left+2,$area.Top+2,0)
    Call $time OnMouseDown @($right)
    Check ((Field $time hoverIndex) -eq -1 -and (Field $time CursorIndex) -eq -1) '右键应清除游标'
    Call $time SetCursor @(690);[void](Call $time Step @(0));Call $time SetHover @(740)
    foreach($name in 'dark','light'){
        if($name -eq 'light'){(Field $form themeButton).PerformClick();[Windows.Forms.Application]::DoEvents()}
        foreach($i in 0..2){
            Click ("analysisTab"+$i)
            if($i -eq 0){
                $t=$asm.GetType('ArtCapture.UiTheme').GetField('Current',$static).GetValue($null)
                $ordinary=Field $view comparison;$warning=Field $view estimateClipNotice
                Check ($ordinary.Text -notmatch '削顶' -and $ordinary.ForeColor -eq $t.TextPrimary -and $warning.Visible -and $warning.ForeColor -eq $t.Warning -and $warning.Text -eq (Field $view clipNotice).Text) "独立告警色 $name"
                Check ($ordinary.Bottom -lt $warning.Top -and $warning.Bottom -le $ordinary.Parent.ClientSize.Height -and $warning.Right -le $ordinary.Parent.ClientSize.Width -and $warning.Height -ge $warning.PreferredHeight) "削顶告警布局 $name"
                "011R1 $name comparisonBottom=$($ordinary.Bottom) warningTop=$($warning.Top) warningBottom=$($warning.Bottom) cardHeight=$($ordinary.Parent.Height)"
            }
            if($i -eq 1){
                $grid=Field $view matrix
                $grid.CurrentCell=$grid.Rows[1].Cells[0];$grid.Rows[1].Selected=$true
                $details=(Field $view compareText).Text
                Check ($details -match '拟合 fd.*τ.*ζ.*R².*首负/正峰') "详情缺少拟合参数 [$details]"
                Call $time SetCursor @(690);[void](Call $time Step @(0));Call $time SetHover @(740)
            }
            Shot ("pulse-"+$name+"-tab"+($i+1)+".png")
        }
    }
    Call $view WriteExport @('分析图',[string](Join-Path $outDir 'pulse-export.png'))
    if($form.DeviceDpi -eq 144){
        $wa=[Windows.Forms.Screen]::FromControl($form).WorkingArea
        $form.Bounds=[Drawing.Rectangle]::new($wa.Left,$wa.Top,[Math]::Min($wa.Width,$form.Width),[Math]::Min($wa.Height,$form.Height))
        [Windows.Forms.Application]::DoEvents()
        $desk=[Drawing.Bitmap]::new($form.Width,$form.Height)
        $g=[Drawing.Graphics]::FromImage($desk)
        try{
            $dc=$g.GetHdc()
            try{Check ([AnalysisFixture]::PrintWindow($form.Handle,$dc,2)) '按窗口句柄截取原生拟合页'}finally{$g.ReleaseHdc($dc)}
            $desk.Save((Join-Path $outDir 'pulse-native-144.png'),[Drawing.Imaging.ImageFormat]::Png)
        }finally{$g.Dispose();$desk.Dispose()}
    }
    "PASS 放电定位、四阶低通推荐、拟合曲线开关、削顶提示及浅深三 Tab"
    Click spectrogramMode;Ready
    $peerResults=Field $view Results
    Click overlayTime
    foreach($control in 'showFiltered','showDampedFit','showResidual','showFitResidual'){
        if(!$form.Controls.Find($control,$true)[0].Checked){Click $control}
    }
    Call $time SetCursor @(690);[void](Call $time Step @(0));Call $time SetHover @(740)
    $multiDerived=Call $time Readout
    foreach($label in '滤波后','拟合曲线','噪声残差','拟合残差'){
        Check (@($multiDerived -match ("^"+$label+" +[-0-9.]+ mV$")).Count -eq 1) "叠加缺主通道派生读数 $label"
    }
    Check ($multiDerived[-1] -ceq ("Δ #+50 · Δt +1 µs · 1 MHz · ΔV "+$delta+" mV")) '叠加时双游标应优先主通道滤后曲线'
    Check ($peerResults[0].Spectrogram.SourceName -eq '滤波后' -and !$peerResults[1].Spectrogram) '仅主通道计算滤后时频图'
    # Capture a non-full viewport; the STFT file must still contain the full matrix.
    $plot15=Field $view SpectrumPlot;$heat15=$peerResults[0].Spectrogram
    Call $plot15 SetSpectrogramView @(2,9,1,8)
    $bundleHashes=@($peerResults|ForEach-Object {[AnalysisFixture]::Hash($_.Trace.Data)})
    $bundle=Call $view WriteAnalysisBundle @([string](Join-Path $outDir 'bundles-full'))
    $safe=$peerResults[0].Trace.Name;$fullNames=$baseFiles+@(($safe+'_filtered.csv'), ($safe+'_fit.csv'), ($safe+'_stft.csv'))
    $report15=CheckBundleFiles $bundle $fullNames
    foreach($word in '【多通道欠阻尼拟合摘要】','【时频图摘要】','【削顶告警】','全局非 DC 峰值','滤后 SNR','可视时间','可视频率','滤波后 |','残差 |','RMSE'){
        Check ($report15.Contains($word)) "完整报告缺少 $word"
    }
    foreach($a15 in $peerResults){Check ($report15.Contains($a15.Trace.Name+' | ')) "报告缺失通道拟合 $($a15.Trace.Name)"}
    $baseReportTime=$heat15.FrameCenters[2]-$peerResults[0].Trace.Record.PreTriggerPoints
    $expectTime=$asm.GetType('ArtCapture.AnalysisPlot').GetMethod('Time',$static).Invoke($null,@([double]($baseReportTime/$peerResults[0].Trace.Record.SampleRateHertz)))
    Check ($report15.Contains('可视时间 '+$expectTime+' 至 ')) '报告时频视野未跟随缩放'

    # Compare every CSV against its individual export, including all spectral and fitted values.
    $kinds=@('叠加频谱','多通道汇总','滤波波形','拟合曲线','时频数据')
    $csvNames=@('spectrum.csv','summary.csv',($safe+'_filtered.csv'),($safe+'_fit.csv'),($safe+'_stft.csv'))
    $singles=[IO.Directory]::CreateDirectory((Join-Path $temp '015 单项对照')).FullName
    for($i15=0;$i15 -lt $kinds.Count;$i15++){
        $file15=Join-Path $singles $csvNames[$i15];Call $view WriteExport @($kinds[$i15],[string]$file15)
        Check ((BundleFileHash $file15) -ceq (BundleFileHash (Join-Path $bundle $csvNames[$i15]))) "包内与单项 CSV 不一致 $($kinds[$i15])"
    }
    $sum15=[IO.File]::ReadAllLines((Join-Path $bundle 'summary.csv'))
    Check ($sum15.Length -eq $peerResults.Count+1 -and !@($sum15 | Where-Object {$_.Split(',').Count -ne 20}).Count) '拟合汇总20列'
    Check ((Get-Content -LiteralPath (Join-Path $bundle $csvNames[2]) -Encoding UTF8 -TotalCount 1) -ceq 'Sample,Time_s,Filtered_mV,Residual_mV') '滤波波形表头'
    $specHeader=Get-Content -LiteralPath (Join-Path $bundle 'spectrum.csv') -Encoding UTF8 -TotalCount 1
    Check ($specHeader.StartsWith('Frequency_Hz,') -and $specHeader.EndsWith(',Floor_dBmV,Class')) '完整频谱表头'
    $bundleFit=Join-Path $bundle $csvNames[3]
    Check ((BundleFileHash $bundleFit) -eq (BundleFileHash $fitFile) -and $maxError -lt 1e-9) '包内拟合记录与逐点残差真值'
    $stft15=[IO.File]::ReadAllLines((Join-Path $bundle $csvNames[4]))
    Check ($stft15[0].StartsWith('Frequency_Hz,') -and $stft15.Count -eq $heat15.Bins+1 -and !@($stft15|Where-Object {$_.Split(',').Count -ne $heat15.Frames+1}).Count) '全时频矩阵尺寸'
    Check (!(Compare-Object $bundleHashes @($peerResults|ForEach-Object {[AnalysisFixture]::Hash($_.Trace.Data)}) -SyncWindow 0)) '完整包改写原始数据'
    "PASS 015 full=$(Split-Path $bundle -Leaf) files=7 summaryCols=20 fitResidualError=$maxError stft=$($heat15.Bins)x$($heat15.Frames) sampleSha256=$($bundleHashes -join ',')"
    Click backFromAnalysis
    $switchPath=Join-Path $temp '双频脉冲.csv'
    Check ($writer.Invoke($null,[object[]]@($switchRecord,[string]$switchPath,$null))) '双频夹具导出'
    $otherWave=[double[]]::new(800)
    for($i=0;$i -lt 800;$i++){$otherWave[$i]=95+.55*$switchWave[[Math]::Max(0,$i-60)]}
    $other=Record 2 @(2) @(,$otherWave);$other.PreTriggerPoints=60;$other.SampleRateHertz=$fs
    $otherPath=Join-Path $temp '第二卡脉冲.csv';$otherHash=[AnalysisFixture]::Hash($otherWave)
    Check ($writer.Invoke($null,[object[]]@($other,[string]$otherPath,$null))) '不同预触发夹具导出'
    $import=Call $form LoadCsvFiles @(,[string[]]@($switchPath,$otherPath));PumpUntil {$import.IsCompleted};$import.GetAwaiter().GetResult()
    Click openAnalysis;$view=Field $form analysis;Ready
    $plot=Field $view SpectrumPlot;$time=Field $view TimePlot
    Check ((Field $plot ShowTimeAxis) -and (Field $time ShowTimeAxis) -and !(Field $plot SpectrogramMode)) '会话应记住时间轴，时频图默认关闭'
    Click analysisTab2;Click spectrogramMode;Ready
    $result=(Field $plot Main);$s=$result.Spectrogram
    Check ($s -and $plot.GetType().GetMethod('TickLabel',$flags).Invoke($plot,@([int]0)) -match 'µs') '时频图相对时间轴'
    (Field $view units).PerformClick()
    Check ((Call $plot TickLabel @(0)) -ceq ('#'+$s.FrameCenters[0])) '时频图采样序号轴'
    (Field $view units).PerformClick()
    foreach($name in 'noiseFloor','logFrequency','linearAmplitude','preNoiseCompare'){Check (!$view.Controls.Find($name,$true)[0].Enabled) "热图模式应禁用 $name"}
    $timeTable=Field $view stats
    $names=@($timeTable.Rows|ForEach-Object {$_.Cells[0].Value})
    foreach($title in '|峰值| mV','峰值时刻','去偏积分 mV·µs','绝对面积 mV·µs','脉冲能量 mV²·µs'){Check ($names -ccontains $title) "缺少 $title"}
    $timeTable.FirstDisplayedScrollingRowIndex=$timeTable.Rows.Count-1
    $area=$plot.GetType().GetProperty('Area',$flags).GetValue($plot,$null)
    $point=[Drawing.Point]::new($area.Left+[int]($area.Width*.22),$area.Top+[int]($area.Height*.60))
    Call $plot OnMouseWheel @([Windows.Forms.MouseEventArgs]::new('None',0,$point.X,$point.Y,120))
    $span=(Field $plot specLast)-(Field $plot specFirst)
    Check ($span -lt $s.Frames-1) '时频滚轮缩放'
    Call $plot OnMouseDown @([Windows.Forms.MouseEventArgs]::new('Left',1,$point.X,$point.Y,0))
    Call $plot OnMouseDown @([Windows.Forms.MouseEventArgs]::new('Right',1,$point.X,$point.Y,0))
    Check ((Field $plot CursorIndex) -eq -1 -and ((Field $plot specLast)-(Field $plot specFirst)) -eq $span) '热图右键解锁视野'
    Call $plot OnMouseDoubleClick @([Windows.Forms.MouseEventArgs]::new('Left',2,$point.X,$point.Y,0))
    Check ((Field $plot specFirst) -eq 0 -and (Field $plot specLast) -eq $s.Frames-1) '时频双击复位'
    foreach($theme in 'light','dark'){
        if($theme -eq 'dark'){(Field $form themeButton).PerformClick();[Windows.Forms.Application]::DoEvents()}
        Call $plot SetSpectrogramCursor @(3,[int][Math]::Round(1e7/$s.Df))
        $hud=Call $plot Readout
        Check ($hud.Count -eq 3 -and $hud[0] -match '#\d+ · ' -and $hud[1] -match '频率 .*dBmV' -and $hud[2] -match '帧主峰 .*dBmV') '时频光标读数'
        $bitmap=[Drawing.Bitmap]::new($plot.Width,$plot.Height)
        try{
            $plot.DrawToBitmap($bitmap,$plot.ClientRectangle)
            $pixels=[Collections.Generic.HashSet[int]]::new()
            for($y=$area.Top+5;$y -lt $area.Bottom-4;$y+=4){for($x=$area.Left+5;$x -lt $area.Right-4;$x+=9){[void]$pixels.Add($bitmap.GetPixel($x,$y).ToArgb())}}
            Check ($pixels.Count -gt 40) '时频图像素色彩不足'
            $cached=Field $plot heatBitmap
            Call $plot SetSpectrogramCursor @(3,[int][Math]::Round(1e7/$s.Df));$plot.DrawToBitmap($bitmap,$plot.ClientRectangle)
            Check ([object]::ReferenceEquals($cached,(Field $plot heatBitmap))) '移动光标重建热图'
        }finally{$bitmap.Dispose()}
        Shot ("stft-"+$theme+".png")
    }
    Call $view WriteExport @('分析图',[string](Join-Path $outDir 'stft-export.png'))
    $path=Join-Path $temp 'switch_stft.csv'
    foreach($file in @((Join-Path $temp 'wrong.csv'),$path,$path)){
        $ok=$file -eq $path -and !(Test-Path $path);$refused=$false
        try{Call $view WriteExport @('时频数据',[string]$file)}catch{if($_.Exception.GetBaseException() -isnot [IO.IOException]){throw};$refused=$true}
        Check ($ok -ne $refused) '时频 CSV 后缀与同名保护'
    }
    $lines=[IO.File]::ReadAllLines($path)
    $heading=$lines[0].Split(',')
    Check ($lines.Length -eq $s.Bins+1 -and $heading.Length -eq $s.Frames+1 -and $heading[0] -ceq 'Frequency_Hz') 'CSV 矩阵尺寸'
    for($f=0;$f -lt $s.Frames;$f++){Check ([double]$heading[$f+1] -eq ($s.FrameCenters[$f]-$result.Trace.Record.PreTriggerPoints)/[double]$result.Trace.Record.SampleRateHertz) 'CSV 帧中心时间'}
    for($b=0;$b -lt $s.Bins;$b++){
        $cells=$lines[$b+1].Split(',');Check ($cells.Count -eq $heading.Count -and [double]$cells[0] -eq $b*$s.Df) 'CSV 频率行'
        for($f=0;$f -lt $s.Frames;$f++){if([double]$cells[$f+1] -ne $s.Db[$f*$s.Bins+$b]){throw "时频矩阵数值 $b,$f"}}
    }
    Copy-Item $path (Join-Path $outDir 'switch_stft.csv') -Force
    Check ([AnalysisFixture]::Hash($result.Trace.Data) -eq $switchHash) '时频导出改写了原始样本'
    if($form.DeviceDpi -eq 144){
        $desk=[Drawing.Bitmap]::new($form.Width,$form.Height);$g=[Drawing.Graphics]::FromImage($desk)
        try{$dc=$g.GetHdc();try{Check ([AnalysisFixture]::PrintWindow($form.Handle,$dc,2)) '截取时频原生窗口'}finally{$g.ReleaseHdc($dc)}
            $desk.Save((Join-Path $outDir 'stft-native-144.png'),[Drawing.Imaging.ImageFormat]::Png)
        }finally{$g.Dispose();$desk.Dispose()}
    }
    # Round 014. Exercise the actual mouse handlers and the channel selection UI.
    $overlay=$view.Controls.Find('overlayTime',$true)[0]
    Check (!$overlay.Enabled -and !$overlay.Checked) '仅一路时域叠加应禁用'
    $av14=Field $view available;Call $view SelectChannels @(,$av14);Ready
    Check ($overlay.Enabled -and !$overlay.Checked) '选两路后默认保持关闭'
    Click overlayTime;$s=(Field $plot Main).Spectrogram
    $a=$plot.GetType().GetProperty('Area',$flags).GetValue($plot,$null)
    $x1=$a.Left+[int]($a.Width*.25);$x2=$a.Right-1
    $y1=$a.Bottom-1;$y2=[int](Call $plot YForBin @([int][Math]::Round(2e6/$s.Df)))
    $plot.Refresh();$oldImg=Field $plot heatBitmap
    Call $plot OnMouseDown @([Windows.Forms.MouseEventArgs]::new('Left',1,$x1,$y1,0))
    Call $plot OnMouseMove @([Windows.Forms.MouseEventArgs]::new('Left',0,$x2,$y2,0))
    Check (Field $plot heatSelecting) '拖拽未进入矩形选择'
    Call $plot OnMouseUp @([Windows.Forms.MouseEventArgs]::new('Left',1,$x2,$y2,0));$plot.Refresh()
    $lo=Field $plot specFirst;$hi=Field $plot specLast;$b=Field $plot specBinLast
    Check ($lo -gt 0 -and $hi -eq $s.Frames-1 -and (Field $plot specBinFirst) -eq 0 -and $b -lt $s.Bins/4 -and [Math]::Abs($b*$s.Df-2e6) -le 2*$s.Df -and !(Field $plot locked) -and ![object]::ReferenceEquals($oldImg,(Field $plot heatBitmap))) '框选频带/清锁/位图'
    $keys=[byte[]]::new(256);Check ([AnalysisFixture]::GetKeyboardState($keys)) '读取键盘状态'
    $shift=$keys.Clone();$shift[16]=128;$oldImg=Field $plot heatBitmap
    try{
        Check ([AnalysisFixture]::SetKeyboardState($shift)) '设置 Shift 状态'
        Call $plot OnMouseWheel @([Windows.Forms.MouseEventArgs]::new('None',0,$x2,($y1-3),120))
    }finally{[void][AnalysisFixture]::SetKeyboardState($keys)}
    $plot.Refresh();$wheelLo=Field $plot specBinFirst;$wheelHi=Field $plot specBinLast
    Check ($wheelHi-$wheelLo -lt $b -and $lo -eq (Field $plot specFirst) -and $hi -eq (Field $plot specLast) -and ![object]::ReferenceEquals($oldImg,(Field $plot heatBitmap))) 'Shift 滚轮仅缩频轴'
    Call $plot OnMouseDown @([Windows.Forms.MouseEventArgs]::new('Left',1,$x2,$y1,0))
    Call $plot OnMouseUp @([Windows.Forms.MouseEventArgs]::new('Left',1,$x2,$y1,0))
    Check (Field $plot locked) '点按热图锁点'
    Call $plot OnMouseDown @([Windows.Forms.MouseEventArgs]::new('Right',1,$x2,$y1,0))
    Check (!(Field $plot locked) -and $wheelLo -eq (Field $plot specBinFirst) -and $wheelHi -eq (Field $plot specBinLast)) '右键应保留频带'
    Call $plot OnMouseDoubleClick @([Windows.Forms.MouseEventArgs]::new('Left',2,$x2,$y1,0))
    Check ((Field $plot specFirst) -eq 0 -and (Field $plot specLast) -eq $s.Frames-1 -and (Field $plot specBinFirst) -eq 0 -and (Field $plot specBinLast) -eq $s.Bins-1) '双击恢复二维视野'
    Call $plot SetSpectrogramView @([int]$lo,[int]$hi,0,[int]$b)
    Call $plot SetSpectrogramCursor @([int](($hi+$lo)/2),[int][Math]::Round(257000/$s.Df))
    $j=320;$reads=Field $view Results
    Check (($reads.Count -eq 2) -and $reads[0].Trace.Record.PreTriggerPoints -eq 0 -and $reads[1].Trace.Record.PreTriggerPoints -eq 60) '跨卡预触发夹具'
    Call $time SetCursor @(799);Check ((Call $time Readout)[2] -match '—$') '对齐越界应留空'
    Call $time SetCursor @($j);[void](Call $time Step @(0));Call $time SetHover @([int]($j+10))
    $lines14=Call $time Readout
    $format=[Globalization.CultureInfo]::InvariantCulture
    $v0=$switchWave[$j].ToString('0.###',$format);$v1=$otherWave[$j+60].ToString('0.###',$format)
    Check ($lines14[1] -ceq ($reads[0].Trace.Name+'   '+$v0+' mV') -and $lines14[2] -ceq ($reads[1].Trace.Name+'   '+$v1+' mV') -and $lines14[-1] -match 'Δ #\+10 .*Δt .*ΔV') '主副卡数值/对齐/双游标'
    Check ((Field $view shortcuts).Text -match 'Shift\+滚轮缩频') '时频手势提示'
    foreach($theme in 'dark','light'){
        if($theme -eq 'light'){(Field $form themeButton).PerformClick();[Windows.Forms.Application]::DoEvents()}
        $palette14=$asm.GetType('ArtCapture.UiTheme').GetField('Current',$static).GetValue($null)
        Call $plot SetSpectrogramCursor @([int](($hi+$lo)/2),[int][Math]::Round(257000/$s.Df))
        foreach($i in 0,1){Check ((MeasureCurveInk $time $palette14.Channels[$i]) -gt 8) "时域通道色 $i"}
        Shot ("stft-zoom-"+$theme+".png")
    }
    if($form.DeviceDpi -eq 144){
        $bmp=[Drawing.Bitmap]::new($form.Width,$form.Height);$g=[Drawing.Graphics]::FromImage($bmp)
        try{$dc=$g.GetHdc();try{Check ([AnalysisFixture]::PrintWindow($form.Handle,$dc,2)) '原生放大热图'}finally{$g.ReleaseHdc($dc)}
            $bmp.Save((Join-Path $outDir 'stft-zoom-native-144.png'),[Drawing.Imaging.ImageFormat]::Png)
        }finally{$g.Dispose();$bmp.Dispose()}
    }
    Call $view WriteExport @('分析图',[string](Join-Path $outDir 'stft-zoom-export.png'))
    Check ([AnalysisFixture]::Hash($reads[0].Trace.Data) -ceq $switchHash -and [AnalysisFixture]::Hash($reads[1].Trace.Data) -ceq $otherHash) '交互与导出改写原始数据'
    "014 zoom_Hz=0..$($b*$s.Df) shift_Hz=$($wheelLo*$s.Df)..$($wheelHi*$s.Df) frames=$lo..$hi HUD=$($lines14 -join ' / ') SHA256=$switchHash,$otherHash"
    Click primary1;Ready
    Call $time SetCursor @(380);[void](Call $time Step @(0));Call $time SetHover @(390)
    $swap=Call $time Readout
    $dv=($otherWave[390]-$otherWave[380]).ToString('+0.###;-0.###;0',$format)
    Check ($swap[1] -ceq $lines14[1] -and $swap[2] -ceq $lines14[2] -and $swap[-1].EndsWith("ΔV $dv mV")) '主通道切换对齐与主卡差值'
    Click primary0;Ready
    $only=[Array]::CreateInstance($asm.GetType('ArtCapture.AnalysisTrace'),1);$only[0]=$reads[0].Trace
    Call $view SelectChannels @(,$only);Ready
    Check (!$overlay.Enabled -and !$overlay.Checked -and !(Field $time OverlayChannels)) '仅主通道应自动复位'
    Click spectrogramMode;Ready
    Check ((Field $view shortcuts).Text -match '逐点') '曲线手势提示恢复'
    foreach($name in 'noiseFloor','logFrequency','linearAmplitude'){Check ($view.Controls.Find($name,$true)[0].Enabled) "切回频谱应恢复 $name"}
    Check (!(Field $view preNoiseCompare).Enabled -and !(Field $plot Main).Spectrogram) 'P=0 底噪开关或释放时频矩阵'
    Click backFromAnalysis;$asm.GetType('ArtCapture.AnalysisView').GetMethod('ResetSessionPreferences',$static).Invoke($null,@())
    Click openAnalysis;$view=Field $form analysis;Ready
    Check (!(Field (Field $view TimePlot) ShowTimeAxis) -and !(Field (Field $view SpectrumPlot) ShowTimeAxis)) '会话复位应恢复采样点'
    "PASS 013 STFT DPI=$($form.DeviceDpi) dataRows=$($lines.Length-1) timeColumns=$($heading.Length-1) allCellsExact=True overwriteRefused=True"
    Click backFromAnalysis
    $rng=[Random]::new(160);$noise=[double[]]::new(2048)
    for($i=0;$i -lt $noise.Length;$i++){$noise[$i]=$rng.NextDouble()}
    $noiseHash=[AnalysisFixture]::Hash($noise)
    $weak=PulseRecord $noise 10000000;$weak.PreTriggerPoints=2024
    $path=Join-Path $temp 'noise016.csv'
    Check ($writer.Invoke($null,[object[]]@($weak,[string]$path,$null))) '016 噪声夹具'
    $job=Call $form LoadCsvFiles @(,[string[]]@($path));PumpUntil {$job.IsCompleted};$job.GetAwaiter().GetResult()
    Click openAnalysis;$view=Field $form analysis;Ready
    (Field $view range).SelectedIndex=2;Ready
    Click analysisTab2;Click enableDampedFit;Ready
    $r=(Field $view Results)[0];$f=$r.Fit
    $message=(Field $view fitSummary).Text
    Check ($f -and !$f.IsReliable -and $message -match '拟合不可用.*RMSE' -and $message -notmatch 'fd|τ|ζ' -and (Field $view showDampedFit).Enabled) '低可信时域结果'
    Click analysisTab1
    Check ((Field $view compareText).Text -match '拟合不可用 · R²' -and (Field $view compareText).Text -notmatch '拟合 fd') '低可信跨通道结果'
    $bundle=Call $view WriteAnalysisBundle @([string](Join-Path $outDir '016-low-quality'))
    $cols=([IO.File]::ReadAllLines((Join-Path $bundle 'summary.csv'))[1]).Split(',')
    Check ($cols.Length -eq 20 -and [math]::Abs([double]$cols[17]-$f.RSquared) -lt 1e-12) '低可信 R2 列'
    foreach($j in 13,14,15,16,18,19){Check ($cols[$j] -ceq '') "低可信参数列 $j"}
    $report=[IO.File]::ReadAllText((Join-Path $bundle 'report.txt'))
    Check ($report -match '通道名[^\n]*\n[^\n]*拟合不可用（R² [^\n]*RMSE' -and $noiseHash -eq [AnalysisFixture]::Hash($r.Trace.Data)) '低可信报告或样本完整性'
    Click analysisTab2
    $origin=Field $view burstOrigin;$limit=Field $view burstMaxWindow
    Check ($origin.SelectedIndex -eq 0 -and $limit.SelectedIndex -eq 0) '定位默认选项'
    $origin.SelectedIndex=1;Click locateBurst
    Check ((Field $view status).Text -match '不足 32 点') '触发点末端窄区间提示'
    "PASS 016 UI/CSV/report $message; summary fields=20; empty=13,14,15,16,18,19; SHA256=$noiseHash"
}finally{$form.Dispose()}

