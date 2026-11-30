param([string]$Exe = (Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'))
$ErrorActionPreference='Stop'
$env:ARTCAPTURE_NO_PREFS='1'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
. (Join-Path $PSScriptRoot 'wheel-focus.ps1')
[Windows.Forms.Application]::EnableVisualStyles()
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
function Field($control,$name){ ,$control.GetType().GetField($name,$flags).GetValue($control) }
function Event($control,$name){ $control.GetType().GetMethod($name,$flags).Invoke($control,@([EventArgs]::Empty)) }
function Check($condition,$message){ if (!$condition) { throw $message } }
function Wheel($destination,[int]$delta) {
    Assert-WheelTestWindowActive $form
    # WM_MOUSEWHEEL can be addressed to the focused HWND even when the cursor is over a sibling.
    $screen=$destination.PointToScreen([Drawing.Point]::new([int]($destination.Width/2),[int]($destination.Height/2)))
    $xy=([long]($screen.X -band 65535)) -bor ([long]($screen.Y -band 65535) -shl 16)
    $msg=[Windows.Forms.Message]::Create($focus.Handle,0x020A,[IntPtr]([long]$delta -shl 16),[IntPtr]$xy)
    $form.PreFilterMessage([ref]$msg)
}
function Hover($combo){
    Event $combo OnMouseLeave
    Event $combo OnMouseEnter
}
function Rest { Start-Sleep -Milliseconds 340 }
$request=[Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'),$true)
$request.Simulate=$true
$request.Cards=5
$request.SimStepMs=120
$request.SimLastMs=1200
$request.InitialPoints=1000
$request.InitialPreTrigger=100
$session=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($request))
$form=[Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session))
try {
    $form.ClientSize=[Drawing.Size]::new(1440,860)
    $form.Show(); $form.Activate()
    [Windows.Forms.Application]::DoEvents()
    Assert-WheelTestWindowActive $form
    $mode=Field $form modeCombo
    $target=Field $form targetCombo
    $focus=Field $form triggerWait
    [void]$focus.Focus()
    Check ($focus.ContainsFocus -and [Windows.Forms.Form]::ActiveForm -eq $form) '跨焦点窗口测试未获得焦点'
    Hover $mode
    Check ((Wheel $mode -120) -and $mode.SelectedIndex -eq 0) '短暂停留时滚轮穿透或更改了模式'
    Rest
    Check ((Wheel $mode -480) -and $mode.SelectedIndex -eq 1 -and $focus.ContainsFocus) '跨焦点快速滚轮单条消息应只切换一项且保留键盘焦点'
    [void](Wheel $mode -120)
    Check ($mode.SelectedIndex -eq 1) '连续快速滚动误切多项'
    Rest
    [void](Wheel $mode -120)
    Check ($mode.SelectedIndex -eq 2) '第二次向下滚动没有选择第 3 个模式'
    Rest
    [void](Wheel $mode -120)
    Check ($mode.SelectedIndex -eq 2) '底部滚轮发生绕回'
    Rest
    [void](Wheel $mode 40)
    [void](Wheel $mode 40)
    Check ($mode.SelectedIndex -eq 2) '触控板滚动不足一档即切换'
    [void](Wheel $mode 40)
    Check ($mode.SelectedIndex -eq 1) '高分辨率滚轮未累积到一档'
    Rest
    [void](Wheel $mode 120)
    Check ($mode.SelectedIndex -eq 0) '上滚方向错误'
    Rest
    [void](Wheel $mode 120)
    Check ($mode.SelectedIndex -eq 0) '顶部滚轮发生绕回'
    Event $mode OnMouseLeave
    Check (!$target.Enabled) '全部开始模式下目标卡应禁用'
    $index=$target.SelectedIndex
    Hover $target
    Rest
    [void](Wheel $target -120)
    Check ($index -eq $target.SelectedIndex) '滚轮更改了禁用目标卡'
    Event $target OnMouseLeave

    $unit=Field $form sampleRateUnit
    Hover $unit
    Rest
    $before=$unit.SelectedItem
    $handled=Wheel $unit 120
    Check ($handled -and $unit.SelectedItem -eq 'kHz' -and $focus.ContainsFocus) "公共设置单位框没有跨焦点切换：消息命中=$handled，单位=$before→$($unit.SelectedItem)，等待时长拥有焦点=$($focus.ContainsFocus)，窗体活动=$([Windows.Forms.Form]::ActiveForm -eq $form)"
    $unit.DroppedDown=$true
    try { Check ($unit.DroppedDown -and !(Wheel $unit 120)) '展开的下拉列表被自定义滚轮截获' }
    finally { $unit.DroppedDown=$false }
    Event $unit OnMouseLeave
    $row=(Field $form rows)[0]
    $edge=Field $row edgeBox
    Hover $edge
    Rest
    $index=$edge.SelectedIndex
    Check ((Wheel $edge -120) -and $edge.SelectedIndex -eq ($index+1)) '板卡行的下拉框未响应悬停滚轮'
    Event $edge OnMouseLeave

    $form.Controls.Find('channel2',$true)[0].Checked=$true
    if ((($form.Controls.Find('channel0',$true)[0].Checked) -and $form.Controls.Find('channel1',$true)[0].Checked -and
        $form.Controls.Find('channel3',$true)[0].Checked -and !$form.Controls.Find('channel4',$true)[0].Checked) -ne $true) {
        throw 'CH2 did not select the four-channel SDK mode'
    }
    (Field $form startButton).PerformClick()
    $rounds=Field $form rounds
    Check ($rounds.CanEndWait -and !$mode.Enabled -and !$unit.Enabled) '未进入采集设置锁定'
    Hover $mode
    Rest
    [void](Wheel $mode -120)
    Check ($mode.SelectedIndex -eq 0) '采集锁定被滚轮绕过'
    $clock=[Diagnostics.Stopwatch]::StartNew()
    while((Field $form waveFrames).Count -lt 5){
        if ($clock.Elapsed.TotalSeconds -gt 10){throw '模拟采集没有生成五张卡波形'}
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 10
    }
    $frames=@((Field $form plotHost).Controls)
    $frame=$frames[0]
    $plot=Field $frame canvas
    $focus=Field $form detailsButton
    [void]$focus.Focus()
    $last=$frame.Last
    Check ((Wheel $plot 120) -and $frame.Last -lt $last -and $frames[4].Last -eq $frame.Last) '波形区滚轮缩放或跨卡联动回归'
    $readBox=Field $frame readBox
    Hover $readBox
    Rest
    $last=$frame.Last
    Check ((Wheel $readBox -120) -and $readBox.SelectedIndex -eq 1 -and $frame.Last -eq $last) '波形标题的读取通道未切换或穿透到画布'
    Write-Output 'COMBO WHEEL OK'
} finally { $form.Dispose() }
