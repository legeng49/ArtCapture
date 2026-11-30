# Run in the 64-bit Windows PowerShell STA host from verify.ps1.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$selfTest = (Resolve-Path (Join-Path (Split-Path -Parent $Exe) '../SelfTest/ArtCapture.exe')).Path
$assembly = [Reflection.Assembly]::LoadFile($selfTest)
$private = [Reflection.BindingFlags]'NonPublic,Instance'
$static = [Reflection.BindingFlags]'NonPublic,Static'
function Product($method,[object[]]$arguments) {
    ,$assembly.GetType('ArtCapture.ProductPath').GetMethod($method,$static).Invoke($null,$arguments)
}
function Member($object,$name) { ,$object.GetType().GetField($name,$private).GetValue($object) }
function Invoke-Private($object,$name,[object[]]$arguments) { $object.GetType().GetMethod($name,$private).Invoke($object,$arguments) }
function Wait-Audit($condition) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not (& $condition)) {
        if ($clock.Elapsed.TotalSeconds -gt 8) { throw '等待窗体或板卡状态超时' }
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 8
    }
}
$folder = Join-Path $env:TEMP ("ArtCapture 复验 " + [guid]::NewGuid())
New-Item -ItemType Directory $folder | Out-Null
$scope = $assembly.GetType('ArtCapture.NativeArtScope').GetMethod('Load').Invoke($null,@([string](Join-Path $Root 'sdk-test\ART_SCOPE.dll')))
$session = Product Session @($scope,(Product Cards @(2)))
$form = [Activator]::CreateInstance($assembly.GetType('ArtCapture.MainForm'),@($session))
try {
    $null = $form.Handle
    $mode = Member $form modeCombo
    $target = Member $form targetCombo
    $mode.SelectedIndex = 1
    $target.SelectedIndex = 0
    $form.Controls.Find('model2',$true)[0].SelectedIndex = 0
    if ($target.SelectedIndex -ne 0 -or -not (Member $form startButton).Enabled) { throw '修改非参与卡导致单卡目标改变或无法开始' }
    $mode.SelectedIndex = 0
    if ((Member $form startButton).Enabled) { throw '全部采集接受了未确认型号' }
    $rc = Member $form rounds
    $round = Product Round @(1,-1,$false)
    $round.TotalPoints = 4
    $round.PreTriggerPoints = 0
    $rc.Start($round,$null)
    Wait-Audit { -not $rc.CanEndWait }
    $record = $rc.LastPublished()[0]
    $targetFile = Join-Path $folder '第1张卡_第1轮.csv'
    [IO.File]::WriteAllText("$targetFile.partial",'保留')
    $writeArgs = @($record.psobject.BaseObject,[string]$targetFile,1,$null)
    $signature = [Type[]]@($record.GetType(),[string],[int],[string].MakeByRefType())
    $write = $assembly.GetType('ArtCapture.CsvExport').GetMethod('TryWriteFile',$signature)
    if (-not $write.Invoke($null,$writeArgs)) { throw $writeArgs[3] }
    $lines = [IO.File]::ReadAllLines($targetFile)
    $expected = @('第1张卡,第1轮,总采集轮次,1','采样点序号,CH0(mV),CH1(mV),CH2(mV),CH3(mV)','0,125,-40,-40,-40','1,126,-39,-39,-39','2,127,-38,-38,-38','3,128,-37,-37,-37')
    if (($lines -join '|') -ne ($expected -join '|')) { throw "交错缓冲至 CSV 错列 $lines" }
    if ([IO.File]::ReadAllText("$targetFile.partial") -ne '保留') { throw '覆盖了其他临时文件' }
    # Call the production exporter twice at the same destination using real worker threads.
    Add-Type @"
using System;
using System.Reflection;
using System.Threading;
public static class AuditConcurrentCsv {
    public static int Run(MethodInfo write, object record, string path, int totalAcquisitions) {
        using (var start = new ManualResetEvent(false)) {
            int success = 0;
            var writers = new Thread[2];
            for (int i = 0; i < writers.Length; i++) {
                writers[i] = new Thread(delegate() {
                    start.WaitOne();
                    if ((bool)write.Invoke(null, new object[] { record, path, totalAcquisitions, null }))
                        Interlocked.Increment(ref success);
                });
                writers[i].Start();
            }
            start.Set();
            foreach (var writer in writers) writer.Join();
            return success;
        }
    }
}
"@
    $shared = Join-Path $folder '并发.csv'
    if ([AuditConcurrentCsv]::Run($write,$record,$shared,1) -ne 1 -or
        (([IO.File]::ReadAllLines($shared)) -join '|') -ne ($expected -join '|') -or
        @(Get-ChildItem -LiteralPath $folder -Filter '*.partial').Count -ne 1) { throw '并发导出未完整提交一份 CSV' }
    $longName = 'a' * (237 - $folder.Length) + '.csv'
    $writeArgs = @($record.psobject.BaseObject,[string](Join-Path $folder $longName),1,$null)
    if (-not $write.Invoke($null,$writeArgs)) { throw "合法长文件名保存失败 $($writeArgs[3])" }
    $rc.Start($round,$null)
    Wait-Audit { -not $rc.CanEndWait }
    $historyPath = Join-Path $folder '历史快照.csv'
    $writeArgs = @($record.psobject.BaseObject,[string]$historyPath,2,$null)
    if (-not $write.Invoke($null,$writeArgs)) { throw '打开保存窗口期间旧记录失效' }
    if ([IO.File]::ReadAllLines($historyPath)[0] -ne '第1张卡,第1轮,总采集轮次,2') { throw '历史文件首行与保存快照不一致' }
    if ($rc.AllHistory().Count -ne 1) { throw '控制器仍持有多余历史波形' }
    # Keep the message pump alive during disk I/O and defer closing until both operations finish.
    $round.TotalPoints = 200000
    $rc.Start($round,$null)
    Wait-Audit { -not $rc.CanEndWait }
    $previousDirectory = $env:ARTCAPTURE_EXPORT_DIR
    try {
        $env:ARTCAPTURE_EXPORT_DIR = $folder
        Invoke-Private $form OnSaveClick @($form,[EventArgs]::Empty)
        if ((Member $form activeExports) -ne 1) { throw '批量保存仍阻塞窗体' }
        Wait-Audit { (Member $form activeExports) -eq 0 }
        if (-not (Test-Path -LiteralPath (Join-Path $folder '第1张卡_第3轮.csv'))) { throw '后台保存未完成' }
    } finally { $env:ARTCAPTURE_EXPORT_DIR = $previousDirectory }
    $round.TotalPoints = 4
    $round.Cards[0].ResourceName = 'SLOW'
    $rc.Start($round,$null)
    Wait-Audit { $scope.IsResourceBusy('SLOW') }
    $rc.EndWait()
    $form.Close()
    Wait-Audit { $form.IsDisposed }
    if ($scope.IsResourceBusy('SLOW') -or $rc.HardwareBusy) { throw '窗口抢在板卡释放前关闭' }
} finally { $form.Dispose() }

$frame = [Activator]::CreateInstance($assembly.GetType('ArtCapture.WaveFrame'),$true)
try {
    $record = [Activator]::CreateInstance($assembly.GetType('ArtCapture.StoredRecord'),$true)
    $record.CardIndex=1; $record.RoundNumber=1; $record.TotalPoints=10000; $record.SampleCount=10000
    $samples = New-Object 'double[]' 10000
    $samples[5001] = 100
    $samples[6001] = -100
    $samples[9999] = 50
    $record.Channels.Add(0)
    $record.Samples = [double[][]]@(,$samples)
    $null = $frame.Handle
    $frame.ShowRecord($record)
    $frame.PerformLayout()
    $canvas = Member $frame canvas
    $area = Invoke-Private $frame PlotArea @()
    $bmp = [Drawing.Bitmap]::new($canvas.Width,$canvas.Height)
    try {
        $canvas.DrawToBitmap($bmp,$canvas.ClientRectangle)
        foreach ($i in 5001,6001,9999) {
            $x = $area.Left + [int]($i*$area.Width/9999)
            $y = $area.Bottom - [int](($samples[$i]+100)*$area.Height/200)
            $found = $false
            foreach ($dx in -2..2) { foreach ($dy in -2..2) {
                $pixel=$bmp.GetPixel($x+$dx,$y+$dy)
                if ($pixel.B -gt $pixel.R+70) { $found=$true }
            }}
            if (-not $found) { throw "波形漏画点 $i" }
        }
        $event = [Windows.Forms.MouseEventArgs]::new('Left',1,$area.Right,$area.Top+2,0)
        Invoke-Private $frame OnCanvasDown @($canvas,$event)
        Invoke-Private $frame OnCanvasUp @($canvas,$event)
        if ((Member $frame readout).Text -notlike '*序号9999 50 mV') { throw '末采样点不可读取' }
    } finally { $bmp.Dispose() }
} finally { $frame.Dispose() }
Write-Output "AUDIT OK $folder"
