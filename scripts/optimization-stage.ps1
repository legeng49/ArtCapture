param([string]$Exe=(Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'), [switch]$UiOnly)
$ErrorActionPreference='Stop'
$env:ARTCAPTURE_NO_PREFS='1'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class OptimizationHandles {
    [DllImport("user32.dll")] public static extern int GetGuiResources(IntPtr process, int flags);
}
"@
$Exe=(Resolve-Path -LiteralPath $Exe).Path
$asm=[Reflection.Assembly]::LoadFrom($Exe)
$flags=[Reflection.BindingFlags]'Instance,NonPublic,Public'
function Field($o,$name){,$o.GetType().GetField($name,$flags).GetValue($o)}
function Call($o,$name,[object[]]$args_){,$o.GetType().GetMethod($name,$flags).Invoke($o,$args_)}
function Check($ok,$msg){if(!$ok){throw $msg}}
function Create($type){[Activator]::CreateInstance($asm.GetType("ArtCapture.$type",$true),$true)}
$embedded=[Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($Exe))
Check ($embedded -match '<supportedOS\s+Id="\{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a\}"') 'Release 缺少 Windows 10 高 DPI 兼容清单'
$request=Create LaunchRequest
$request.Simulate=$true; $request.Cards=5
$session=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($request))
$form=[Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session))
try {
    $null=$form.Handle
    $screen=[Windows.Forms.Screen]::FromControl($form)
    foreach ($dialogHeight in 280,320) {
        $dialogType=$asm.GetType('ArtCapture.MainForm+ExportDialog',$true)
        $dialog=[Activator]::CreateInstance($dialogType,@($form,'DPI 验证',$dialogHeight))
        try {
            Check $dialog.IsHandleCreated '导出弹窗在确定所在显示器前构建了布局'
            Check ([Windows.Forms.Screen]::FromHandle($dialog.Handle).DeviceName -eq $screen.DeviceName) '导出弹窗未定位到主窗口的显示器'
            $dpi=$dialog.DeviceDpi
            Check (($dialog.ClientSize.Width -eq [math]::Floor((640*$dpi+48)/96)) -and
                ($dialog.ClientSize.Height -eq [math]::Floor(($dialogHeight*$dpi+48)/96))) '导出弹窗首帧缩放不符'
            Check ($dialog.AutoScaleDimensions.Width -eq $dpi) '导出弹窗的设计基准与窗口 DPI 不一致'
        } finally { $dialog.Dispose() }
    }
    $firstRow=(Field $form rows)[0]
    $cardRow=[Activator]::CreateInstance($firstRow.GetType(),@($firstRow.Source,$form.Font,$form))
    $tips=Field $form toolbarTips
    try {
        (Field $cardRow status).Text='读取完成'
        $tipControls=@(foreach ($name in 'dragButton','participation','slotInfo','status') { Field $cardRow $name })
        foreach ($control in $tipControls) { Check (![string]::IsNullOrEmpty($tips.GetToolTip($control))) '卡行提示未安装' }
    } finally { $cardRow.Dispose() }
    foreach ($control in $tipControls) { Check ([string]::IsNullOrEmpty($tips.GetToolTip($control))) '共享提示仍引用已释放的卡行' }
    $n=Field $form totalPoints
    $n.Value=1000001
    Check (!(Field $form startButton).Enabled) '超过单通道上限后开始按钮仍然可用'
    $theme=$asm.GetType('ArtCapture.UiTheme').GetField('Current').GetValue($null)
    Check ((Field $form limitLabel).ForeColor -eq $theme.Danger -and (Field $form limitLabel).Text.Contains('1000000')) '单通道超限提示缺失'
    $n.Value=1000000
    $channels=Field $form channelBoxes
    foreach ($i in 0..3){$channels[$i].Checked=$true}
    Check (Field $form startButton).Enabled '恰好 2000 万点时无法开始'
    $channels[4].Checked=$true
    Check (!(Field $form startButton).Enabled) '超过总点数上限后开始按钮仍可用'
    $auto=Field $form autoSaveCsv
    Check ($auto.ContextMenuStrip.Items[0].Text -match '更改自动保存目录') '自动保存菜单缺少目录设置'
    $dir=[IO.Path]::GetTempPath()
    Check (Call $form SetAutoSaveDirectory @($dir)) '初次选择有效目录失败'
    Check (!$auto.Checked) '更换目录意外开启了自动保存'
    Call $form ToggleAutoSave @()
    Check ($auto.Checked -and (Field $form toolbarTips).GetToolTip($auto).Contains($dir)) '启用后的提示没有当前自动保存目录'
    Check (Call $form SetAutoSaveDirectory @($PSScriptRoot)) '更改有效目录失败'
    Check (!(Call $form SetAutoSaveDirectory @(''))) '取消选择目录意外生效'
    Check ((Field $form autoSaveDirectory) -eq $PSScriptRoot -and (Field $form toolbarTips).GetToolTip($auto).Contains($PSScriptRoot)) '启用中更改目录未生效'

    $record=Create StoredRecord
    $record.Channels.Add(0); $record.Samples=[double[][]]::new(1); $record.Samples[0]=[double[]](0,1,0,-1)
    $record.CardIndex=1; $record.RoundNumber=1; $record.SampleCount=4; $record.TotalPoints=4; $record.SampleRateHertz=1000
    $record.Model='PXIe8586'; $record.SlotLabel='测试槽'; $record.DeviceId='test'; $record.Range='±1 V'
    $nullFrame=Create WaveFrame
    $frames=Field $form waveFrames
    try { $frames.Add('empty',$nullFrame); Call $form ResetViews @() }
    finally { $frames.Remove('empty'); $nullFrame.Dispose() }

    $process=[Diagnostics.Process]::GetCurrentProcess()
    try{
        foreach ($i in 0..34){
            $frame=Create WaveFrame
            $menu=$frame.ContextMenuStrip
            try {
                $frame.ShowRecord($record)
                $titleFont=(Field $frame title).Font
                $null=$frame.Handle; $null=$menu.Handle
                $frame.ShowRecord($null); $frame.ShowRecord($record)
                Check ([Object]::ReferenceEquals((Field $frame title).Font,$titleFont)) '反复载入记录重建了标题字体'
            }finally{$frame.Dispose()}
            Check $menu.IsDisposed '波形菜单未释放'
            if($i -eq 4 -or $i -eq 34){
                [GC]::Collect();[GC]::WaitForPendingFinalizers();[Windows.Forms.Application]::DoEvents()
                $gdi=[OptimizationHandles]::GetGuiResources($process.Handle,0)
                $user=[OptimizationHandles]::GetGuiResources($process.Handle,1)
                if($i -eq 4){$g0=$gdi;$u0=$user}
            }
        }
        Check (($gdi-$g0) -le 3 -and ($user-$u0) -le 3) "图框释放后句柄持续增长 GDI=$g0→$gdi USER=$u0→$user"
        Write-Output "UI OPTIMIZATION OK 30 cycles GDI=$g0→$gdi USER=$u0→$user"
    }finally{$process.Dispose()}
}finally{$form.Dispose()}
if(!$UiOnly){
    foreach($file in 'optimization-sdk.ps1','optimization-render.ps1','optimization-csv.ps1'){
        & powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot $file) -Exe $Exe
        if($LASTEXITCODE){throw "$file 未通过"}
    }
}
Write-Output 'OPTIMIZATION OK'
