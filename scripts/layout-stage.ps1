param([string]$Exe)
$ErrorActionPreference='Stop'
$env:ARTCAPTURE_NO_PREFS='1'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$req=[Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'),$true)
$req.Simulate=$true;$req.Cards=5;$req.SimStepMs=25;$req.SimLastMs=50;$req.InitialPoints=1000;$req.InitialPreTrigger=200
$session=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($req))
$form=[Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session))
function F($obj,$name){ ,$obj.GetType().GetField($name,[Reflection.BindingFlags]'NonPublic,Instance').GetValue($obj) }
function Pump { [Windows.Forms.Application]::DoEvents() }
function Shot($id) {
    $file=Join-Path (Split-Path $PSScriptRoot) "build\layout-$id.png"
    $bmp=New-Object Drawing.Bitmap $form.Width,$form.Height
    try {$form.DrawToBitmap($bmp,[Drawing.Rectangle]::new(0,0,$bmp.Width,$bmp.Height));$bmp.Save($file)} finally {$bmp.Dispose()}
}
try {
    $form.Show();Pump
    if ((F $form plotScroll).Visible) {throw '采集前出现图框'}
    $form.ClientSize=[Drawing.Size]::new(1200,700);Pump;Shot settings
    (F $form startButton).PerformClick()
    $limit=(Get-Date).AddSeconds(10)
    do {Pump;Start-Sleep -Milliseconds 20} while ((F $form waveFrames).Count -lt 5 -and (Get-Date) -lt $limit)
    $frames=(F $form plotHost).Controls
    if ($frames.Count -ne 5) {throw "波形数 $($frames.Count)"}
    $sidebar=F $form workScroll
    $toggle=F $form settingsButton
    $view=F $form plotScroll
    $frame=$frames[0];$zoom=($frame.Controls.Find('zoomIn1',$true))[0]
    $zoom.PerformClick();$end=F $frame viewLast
    $canvas=F $frame canvas
    $canvas.Refresh()
    $cached=F $frame waveImage
    $frame.SetResizing($true)
    $form.ClientSize=[Drawing.Size]::new(1300,780);Pump
    $canvas.Refresh()
    if ($null -eq $cached -or -not [object]::ReferenceEquals($cached,(F $frame waveImage))) {throw '拖动期间重复生成波形'}
    $frame.SetResizing($false)
    $canvas.Refresh()
    if ((F $frame waveImage).Size -ne $canvas.ClientSize) {throw '拖动后波形未以新尺寸重绘'}
    foreach ($shape in @(@(1680,900),@(1200,700),@(760,600),@(550,490))) {
        $form.ClientSize=[Drawing.Size]::new($shape[0],$shape[1]);Pump
        $form.Location=[Drawing.Point]::new(22,28);Pump
        if ($view.HorizontalScroll.Visible) {throw '波形区出现横向滚动'}
        $lastBottom=-1
        foreach ($f in $frames) {
            if ($f.Left -ne $frame.Left -or $f.Width -ne $frame.Width -or $f.Top -le $lastBottom) {throw '同轮卡未逐行等宽对齐'}
            $lastBottom=$f.Bottom
            if (-not $f.Visible -or $f.Width -gt $view.ClientSize.Width -or (F $f canvas).Height -lt 64) {throw "图框不可读 $($f.Bounds)"}
            if ($form.ClientSize.Width -lt 800*$form.DeviceDpi/96 -and (F $f canvas).Height -lt 96*$f.DeviceDpi/96) {throw "窄窗画布不足 96px $((F $f canvas).Size)"}
            foreach ($group in @((F $f tools),(F $f legend))) {
                foreach ($item in $group.Controls) {
                    if ($item.Right -gt $group.ClientSize.Width -or $item.Bottom -gt $group.ClientSize.Height) {throw "$($item.Text) 被裁切 $($group.Size) $($item.Bounds)"}
                }
            }
        }
        "窗口 $($shape -join 'x') 设置=$($sidebar.Visible)，图框 $($frames[0].Bounds)，画布 $((F $frame canvas).Size)"
        Shot ($shape -join 'x')
    }
    $form.ClientSize=[Drawing.Size]::new(1680,900);Pump
    if ($view.VerticalScroll.Visible) {throw '宽屏五行未同时显示'}
    ($frame.Controls.Find('zoomAll1',$true))[0].PerformClick()
    Shot '五卡纵向对照'
    $zoom.PerformClick()
    $form.ClientSize=[Drawing.Size]::new(550,490);Pump
    $toggle.PerformClick();Pump
    if (-not $sidebar.Visible -or $view.Visible) {throw '窄窗设置切换错误'}
    $toggle.PerformClick();Pump
    $form.WindowState='Maximized';Pump
    $full=F $form fullscreenButton
    $full.PerformClick();Pump
    if ($form.Bounds -ne [Windows.Forms.Screen]::FromControl($form).Bounds) {throw '全屏边界错误'}
    $full.PerformClick();Pump
    if ($form.WindowState -ne 'Maximized') {throw '退出全屏未还原最大化状态'}
    $focus=F $frame focusButton
    $focus.PerformClick();Pump
    if (@($frames | Where-Object Visible).Count -ne 1 -or $frame.Width -lt $view.ClientSize.Width-25) {throw '单图展开未填满'}
    $focus.PerformClick();$form.WindowState='Normal';Pump
    if (@($frames|Where-Object Visible).Count -ne 5 -or (F $frame viewLast) -ne $end) {throw '还原后波形或缩放状态丢失'}
    'LAYOUT OK'
} finally {$form.Dispose()}
