param([string]$Exe=(Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),[switch]$BenchmarkOnly)
$ErrorActionPreference='Stop'
$env:ARTCAPTURE_NO_PREFS='1'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$flags=[Reflection.BindingFlags]'Instance,Public,NonPublic'
function New-ItemOf($name) { ,([Activator]::CreateInstance($asm.GetType("ArtCapture.$name",$true),$true)) }
function PrivateCall($obj,$name,[object[]]$argsIn) { ,$obj.GetType().GetMethod($name,$flags).Invoke($obj,$argsIn) }
function Field($obj,$name) { ,$obj.GetType().GetField($name,$flags).GetValue($obj) }
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
public static class RenderFixture031 {
    public static double[] Samples(int n,int channel) {
        var x = new double[n];
        for(int i=0;i<n;i++) x[i]=(i*17%991)-495+channel*.125;
        // Repeated equal extrema deliberately straddle block and pixel bucket boundaries.
        foreach(int i in new[]{255,256,257,4095,4096,500001,500002,n-1}) x[i]=10000;
        foreach(int i in new[]{511,512,513,65535,65536,700000,700001}) x[i]=-10000;
        return x;
    }
    public static int[] Indices(double[] x,int first,int last) {
        int lo=first,hi=first;
        for(int i=first+1;i<=last;i++) { if(x[i]<x[lo]) lo=i; if(x[i]>x[hi]) hi=i; }
        return new[]{lo,hi};
    }
    public static void CheckPixels(Bitmap actual, double[] data,int first,int last,Rectangle area,Color color) {
        var pts = new List<PointF>();
        Action<int> add = i => pts.Add(new PointF(area.Left+(float)((i-(double)first)*area.Width/(last-first)),
            area.Bottom-(float)((data[i]+10000)/20000*area.Height)));
        int bucket = (int)Math.Ceiling((last-first+1.0)/area.Width);
        for(int i=first;i<=last;i+=bucket) {
            int end = Math.Min(i+bucket-1,last);
            var extrema=Indices(data,i,end);
            Array.Sort(extrema);
            add(i);
            if(extrema[0]>i && extrema[0]<end) add(extrema[0]);
            if(extrema[1]!=extrema[0] && extrema[1]>i && extrema[1]<end) add(extrema[1]);
            if(end>i) add(end);
        }
        using(var expected=new Bitmap(actual.Width,actual.Height))
        using(var g=Graphics.FromImage(expected))
        using(var pen=new Pen(color,1.6f)) {
            g.DrawLines(pen,pts.ToArray());
            for(int y=0;y<actual.Height;y++) for(int x=0;x<actual.Width;x++)
                if(actual.GetPixel(x,y).ToArgb()!=expected.GetPixel(x,y).ToArgb())
                    throw new InvalidOperationException("Pixel differs from direct scan at "+x+","+y);
        }
    }
}
'@
function MedianMs([scriptblock]$action) {
    &$action
    $times=@(foreach($rep in 1..5) { $watch=[Diagnostics.Stopwatch]::StartNew(); &$action; $watch.Stop(); $watch.Elapsed.TotalMilliseconds })
    [Math]::Round(($times|Sort-Object)[2],2)
}
$n=1000000
$frames=@()
try {
    foreach ($card in 1..5) {
        $r=New-ItemOf StoredRecord
        $r.CardIndex=$card; $r.DeviceId="benchmark-$card"; $r.RoundNumber=1; $r.TotalPoints=$n
        $r.SampleCount=$n; $r.SampleRateHertz=100000000; $r.PreTriggerPoints=100000
        $r.Samples=[double[][]]::new(4)
        foreach($ch in 0..3){$r.Channels.Add($ch);$r.Samples[$ch]=[RenderFixture031]::Samples($n,$ch)}
        $f=New-ItemOf WaveFrame; $frames+= $f; $f.EnhancedOverlay=$true; $f.ShowRecord($r)
    }
    $zoomMs=MedianMs {
        foreach($width in 1000000,740000,490000,810000) {
            $first=[int](($n-$width)/2)
            foreach($f in $frames){$f.ChangeRange($first,($first+$width-1),$false)}
        }
    }
    $views=@($frames | ForEach-Object {$_.Snapshot()})
    $limitsMs=MedianMs {
        foreach($v in $views) {
            $v.First=18999; $v.Last=951001
            $lo=0.0;$hi=0.0
            if(!$v.Extents([ref]$lo,[ref]$hi) -or $lo -ne -10000 -or $hi -ne 10000){throw 'Plot bounds lost an extremum'}
        }
    }
    $bounds=[Drawing.Rectangle]::new(0,0,864,120)
    $bitmap=[Drawing.Bitmap]::new(865,121)
    $g=[Drawing.Graphics]::FromImage($bitmap)
    try {
        $drawMs=MedianMs {
            foreach($v in $views){foreach($trace in $v.Traces){$null=PrivateCall $v DrawLine @($g,$bounds,$trace,-10000.0,10000.0,[single]1.6)}}
        }
    }finally{$g.Dispose();$bitmap.Dispose()}
    Write-Output ("RENDER {0} 5 cards x 4 channels x 1M points; zoom4_ms={1} extents_ms={2} draw20_ms={3}" -f $asm.GetName().Version,$zoomMs,$limitsMs,$drawMs)
    if(!$BenchmarkOnly) {
        $scanMs=MedianMs {
            foreach($width in 1000000,740000,490000,810000) {
                $a=[int](($n-$width)/2);$b=$a+$width-1
                foreach($f in $frames){foreach($ch in $f.ShownRecord.Samples){$null=[RenderFixture031]::Indices($ch,$a,$b)}}
            }
        }
        if($zoomMs -gt [Math]::Max(30,$scanMs)){throw "Indexed zoom slower than direct sample scans ($zoomMs / $scanMs ms)"}
        $record=$frames[0].ShownRecord; $samples=$record.Samples[0]
        $cache=$asm.GetType('ArtCapture.SampleExtrema',$true).GetMethod('For').Invoke($null,@(,$samples))
        $v=$views[0];$trace=$v.Traces[0]; $rng=[Random]::new(20261126)
        $ranges=@(@(0,0),@(255,256),@(254,512),@(256,511),@(0,511),@(256,1023),@(700001,700001),@(0,999999),@(999997,999999))
        foreach($i in 1..80){$a=$rng.Next($n);$ranges+=,@($a,$rng.Next($a,$n))}
        foreach($pair in $ranges){
            $a=[int]$pair[0];$b=[int]$pair[1];$want=[RenderFixture031]::Indices($samples,$a,$b)
            $low=0;$high=0;$cache.Find($a,$b,[ref]$low,[ref]$high)
            if($low -ne $want[0] -or $high -ne $want[1]){throw "Block extrema indices [$a,$b]: got $low/$high, expected $want"}
            $v.First=$a;$v.Last=$b;$ll=0;$rr=0;$min=0.0;$max=0.0
            if(!$v.Limits($trace,[ref]$ll,[ref]$rr,[ref]$min,[ref]$max) -or $ll -ne $a -or $rr -ne $b -or
                $min -ne $samples[$want[0]] -or $max -ne $samples[$want[1]]){throw "Plot limits mismatch [$a,$b]"}
        }
        $v.First=113; $v.Last=999997
        $bitmap=[Drawing.Bitmap]::new(865,121); $g=[Drawing.Graphics]::FromImage($bitmap)
        try {
            $null=PrivateCall $v DrawLine @($g,$bounds,$trace,-10000.0,10000.0,[single]1.6)
            [RenderFixture031]::CheckPixels($bitmap,$samples,$v.First,$v.Last,$bounds,$v.Theme.Channels[0])
        }finally{$g.Dispose();$bitmap.Dispose()}
        $special=[double[]]::new(1024)
        $special[256]=[double]::NaN; $special[301]=1245; $special[300]=-2816
        foreach($i in 512..767){$special[$i]=[double]::NaN}
        $idx=$asm.GetType('ArtCapture.SampleExtrema').GetMethod('For').Invoke($null,@(,$special))
        $lo=0;$hi=0;$idx.Find(0,1023,[ref]$lo,[ref]$hi)
        if($lo -ne 300 -or $hi -ne 301){throw 'Leading NaN inside a block hid finite extrema'}
        $idx.Find(256,1023,[ref]$lo,[ref]$hi)
        if($lo -ne 256 -or $hi -ne 256){throw 'DrawLine behavior with a NaN bucket seed changed'}
        $tempTrace=New-ItemOf WaveTrace; $tempTrace.Data=$special; $tempTrace.Record=$record
        $v.First=256;$v.Last=1023;$ll=0;$rr=0;$min=0.0;$max=0.0
        if(!$v.Limits($tempTrace,[ref]$ll,[ref]$rr,[ref]$min,[ref]$max) -or $min -ne -2816 -or $max -ne 1245){throw 'NaN obscured finite visible limits'}
        $v.First=512;$v.Last=767
        if(!$v.Limits($tempTrace,[ref]$ll,[ref]$rr,[ref]$min,[ref]$max) -or ![double]::IsPositiveInfinity($min) -or ![double]::IsNegativeInfinity($max)){throw 'All-NaN viewport changed limits'}
        $req=New-ItemOf LaunchRequest;$req.Simulate=$true;$req.Cards=4
        $session=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($req))
        $form=[Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session))
        try {
            $records=[Activator]::CreateInstance(([System.Collections.Generic.List[int]]).GetGenericTypeDefinition().MakeGenericType($record.GetType()))
            $records.Add($record)
            $null=PrivateCall $form ShowOfflineRecords @(,$records)
            $form.GetType().GetField('overlayMode',$flags).SetValue($form,$true)
            $null=PrivateCall $form UpdateComparison @()
            $panel=Field $form overlay; $panel.Size=[Drawing.Size]::new(820,340)
            $area=$panel.GetType().GetProperty('Area',$flags).GetValue($panel,$null)
            $x=$area.Left+120;$y=$area.Top+10
            $click=[Windows.Forms.MouseEventArgs]::new('Left',1,$x,$y,0)
            $null=PrivateCall $panel OnMouseDown @($click)
            # Emulate the modifier sampled by MouseDown without injecting system-wide keyboard input.
            $panel.GetType().GetField('shift',$flags).SetValue($panel,$true)
            $want=$panel.Snapshot().Index($area,$x)
            $null=PrivateCall $panel OnMouseUp @($click)
            if((Field $form referenceA) -ne $want -or $panel.Snapshot().ReferenceIndex -ne $want){throw 'Overlay Shift-click did not publish its reference'}
            $panel.ContextMenuStrip.Items['clearReference'].PerformClick()
            if($null -ne $panel.Snapshot().ReferenceIndex){throw 'Overlay context clear did not clear the reference'}
            $area=$panel.GetType().GetProperty('Area',$flags).GetValue($panel,$null)
            $x=$area.Left+[int]($area.Width/3); $y=$area.Top+5
            $want=$panel.Snapshot().Index($area,$x)
            $right=[Windows.Forms.MouseEventArgs]::new('Right',1,$x,$y,0)
            $null=PrivateCall $panel OnMouseDown @($right)
            $panel.ContextMenuStrip.Items['setReference'].PerformClick()
            if((Field $form referenceA) -ne $want){throw 'Context reference used a stale cursor coordinate'}
        }finally{$form.Dispose()}
        Write-Output 'RENDER OPTIMIZATION OK'
    }
}finally{foreach($f in $frames){$f.Dispose()}}
