param([Parameter(Mandatory)][string]$Exe,[double[]]$RealSamples)
$ErrorActionPreference='Stop'
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$type=$asm.GetType('ArtCapture.SignalAnalysis')
$flags=[Reflection.BindingFlags]'Static,NonPublic,Public'
$token=[Threading.CancellationToken]::None
Add-Type @'
using System;
using System.Security.Cryptography;
public static class Numeric016 {
    public static double[] Wave(int n,double fs,double f,double tau,double amplitude,bool quantize) {
        var x=new double[n];
        for(int i=0;i<n;i++){
            double t=i/fs;
            double v=amplitude*Math.Sin(2*Math.PI*f*t);
            if(tau>0)v=v*Math.Exp(-t/tau)+7+13*i/(double)n;
            x[i]=quantize?Math.Round(v*2.048)/2.048:v;
        }
        return x;
    }
    public static double[] CloseTones(int count){
        var wave=new double[count];
        for(int i=0;i<count;i++){
            double t=2*Math.PI*i/1e8;
            wave[i]=80*Math.Cos(2e6*t)+80*Math.Cos(2.03e6*t);
        }
        return wave;
    }
    public static string Digest(double[] x){
        var bytes=new byte[x.Length*8];Buffer.BlockCopy(x,0,bytes,0,bytes.Length);
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");
    }
}
'@
function Assert016($ok,$message){if(!$ok){throw $message}}
$failures=@()
$measure=$type.GetMethod('MeasurePulse',$flags)
function Clip($wave,$rail,$expected,$label){
    $args016=@($wave,0,$wave.Length,[double]1e7,$token,0)
    if($measure.GetParameters().Count -eq 7){$args016+=([double]$rail)}
    $s=$measure.Invoke($null,$args016)
    Write-Output "$label rail=$rail clipped=$($s.Clipped) run=$($s.ClippedRun) expected=$expected"
    if($expected -ne $s.Clipped){$script:failures+=$label}
}
foreach($amp in 500,900){foreach($q in $false,$true){
    $x=[Numeric016]::Wave(20000,1e7,1000,0,$amp,$q)
    Clip $x 1000 $false "sine amplitude=$amp quantized=$q"
    if(!$q){Clip $x 0 $false 'unknown range sine'}
}}
foreach($rail in 1000,5000,10000){foreach($sign in -1,1){
    $x=[double[]]::new(40);for($i=5;$i -lt 15;$i++){$x[$i]=$rail*$sign}
    Clip $x $rail $true "rail sign=$sign";Clip $x 0 $true 'unknown flat top'
}}
$fit=$type.GetMethod('FitDampedSine',$flags)
foreach($case in @(@(1e6,1e7,257000,20e-6),@(1e6,1e7,257000,.002),@(10000,50e6,6e6,20e-6))){
    $n,$fs,$hz,$tau=$case;$x=[Numeric016]::Wave($n,$fs,$hz,$tau,300,$false)
    $before=[Numeric016]::Digest($x)
    $watch=[Diagnostics.Stopwatch]::StartNew()
    $f=$fit.Invoke($null,@($x,$null,0,($x.Length-1),[double]$fs,$token));$watch.Stop()
    $fe=[Math]::Abs($f.FdHz/$hz-1);$te=[Math]::Abs($f.DecayTimeSec/$tau-1)
    "n=$n fd=$($f.FdHz) tau_us=$($f.DecayTimeSec*1e6) fd_error_pct=$($fe*100) tau_error_pct=$($te*100) R2=$($f.RSquared) ms=$($watch.ElapsedMilliseconds) sha256=$before"
    if(!($f -and $fe -lt .01 -and $te -lt .05 -and $f.RSquared -gt .99 -and ($n -lt 1000000 -or $watch.ElapsedMilliseconds -lt 500) -and $before -eq [Numeric016]::Digest($x))){$failures+="fit $n $tau"}
}
Assert016 (!$failures.Count) ($failures -join ', ')
$x=[double[]]::new(2048);$rng=[Random]::new(160);for($i=0;$i -lt $x.Length;$i++){$x[$i]=$rng.NextDouble()}
$f=$fit.Invoke($null,@($x,$null,0,2047,[double]1e7,$token))
Assert016 ($null -ne $f -and !$f.IsReliable -and $f.RSquared -lt .9 -and $f.RSquared -ge -1) 'low quality gate'
"noise R2=$($f.RSquared) RMSE=$($f.RmseMv) reliable=$($f.IsReliable)"
$x=[double[]]::new(90000);$rate=1e7;$start=12000
for($i=100;$i -lt 110;$i++){$x[$i]=900}
$pulse=[Numeric016]::Wave(70000,$rate,257000,.0012,300,$false)
[Array]::Copy($pulse,0,$x,$start,$pulse.Length)
$loc=$type.GetMethod('LocateBurst',$flags,$null,[type[]]@([double[]],[double],[int],[int],[double]),$null)
foreach($limit in .0002,.005,0){
    $b=$loc.Invoke($null,@($x,$rate,11000,89999,[double]$limit))
    $us=($b[1]-$b[0]+1)/10
    "burst start=$($b[0]) last=$($b[1]) duration_us=$us limit_s=$limit"
    Assert016 ($b[0] -ge $start -and $b[0] -lt $start+12 -and (($limit -eq .0002 -and $us -le 200) -or ($limit -ne .0002 -and $us -gt 2400 -and $us -lt 3500))) 'burst bounds'
}
if($RealSamples){
    $digest=[Numeric016]::Digest($RealSamples)
    Clip $RealSamples 0 $true 'RigolDS4 unknown range'
    Assert016 (!$failures.Count -and $digest -eq [Numeric016]::Digest($RealSamples)) 'Rigol unknown rail/hash'
    "RigolDS4 range=unknown SHA256=$digest"
}
$map=$asm.GetType('ArtCapture.CardRanges').GetMethod('FullScaleMillivolts',$flags)
foreach($key in '±1 V','±5 V','±10 V','未记录','',$null){
    $want=switch($key){'±1 V'{1000} '±5 V'{5000} '±10 V'{10000} default{0}}
    Assert016 ($map.Invoke($null,(,$key)) -eq $want) "range $key"
}
$root=Join-Path ([IO.Path]::GetTempPath()) ('ArtCapture-016-'+[guid]::NewGuid())
try{
    $dest=Join-Path $root 'Analysis_test'
    [void][IO.Directory]::CreateDirectory($dest)
    [void][IO.Directory]::CreateDirectory($dest+'_2')
    $publish=$asm.GetType('ArtCapture.AnalysisView').GetMethod('PublishBundle',$flags)
    $write=[Action[string]]{param($p) [IO.File]::WriteAllText((Join-Path $p 'complete'),'test')}
    $watch.Restart()
    try{[void]$publish.Invoke($null,@([string]$dest,2,$write));throw 'expected collision failure'}
    catch{ $ex=$_.Exception.GetBaseException();if($ex -isnot [IO.IOException] -or $ex.Message -notmatch '2 次重名'){throw} }
    $watch.Stop()
    Assert016 (@(Get-ChildItem -Force $root).Count -eq 2 -and $watch.ElapsedMilliseconds -lt 1000) 'collision cleanup/time'
    "collision limit=2 ms=$($watch.ElapsedMilliseconds) temporary directories=0"
}finally{if([IO.Directory]::Exists($root)){[IO.Directory]::Delete($root,$true)}}
'PASS 016 numerical checks'

$tones=[Numeric016]::CloseTones(65536)
$digest=[Numeric016]::Digest($tones)
$options=[Activator]::CreateInstance($asm.GetType('ArtCapture.AnalysisOptions'),$true)
$options.Window='Hann'
$compute=$type.GetMethod('ComputeSpectrogram',$flags)
foreach($size in 4096,8192,16384){
    $options.SpectrogramWindow=$size
    $heat=$compute.Invoke($null,@($tones,0,($tones.Length-1),[double]1e8,$options,$token))
    Assert016 ($heat.WindowLength -eq $size -and $heat.Df -eq 1e8/$size) "explicit STFT $size"
    "STFT window=$size df_Hz=$($heat.Df)"
}
$row=[int][math]::Floor($heat.Frames/2)*$heat.Bins
$k1=[int][math]::Round(2e6/$heat.Df);$k2=[int][math]::Round(2.03e6/$heat.Df)
foreach($k in $k1,$k2){
    Assert016 ($heat.Db[$row+$k] -gt $heat.Db[$row+$k-1] -and $heat.Db[$row+$k] -gt $heat.Db[$row+$k+1]) "missing local peak $k"
}
$valley=($heat.Db[($row+$k1+1)..($row+$k2-1)]|Measure-Object -Minimum).Minimum
$dip=[math]::Min($heat.Db[$row+$k1],$heat.Db[$row+$k2])-$valley
Assert016 ($dip -gt 6 -and $digest -ceq [Numeric016]::Digest($tones)) 'STFT separation or sample integrity'
"PASS 017 two peaks $($k1*$heat.Df) / $($k2*$heat.Df) Hz, dip=$dip dB, raw SHA256=$digest"
