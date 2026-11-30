param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference = 'Stop'
$env:ARTCAPTURE_NO_PREFS = '1'
Add-Type -AssemblyName System.Windows.Forms
$selfTest = (Resolve-Path (Join-Path (Split-Path -Parent $Exe) '../SelfTest/ArtCapture.exe')).Path
$asm = [Reflection.Assembly]::LoadFile($selfTest)
$private = [Reflection.BindingFlags]'NonPublic,Instance'
function Field($subject,$name) { ,$subject.GetType().GetField($name,$private).GetValue($subject) }
function Call($subject,$name,[object[]]$values) { $subject.GetType().GetMethod($name,$private).Invoke($subject,$values) }
function Wait-For($check) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (!(& $check)) {
        if ($clock.Elapsed.TotalSeconds -gt 10) { throw '等待采集状态超时' }
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 10
    }
}
function Editors($form) {
    foreach ($name in 'modeCombo','targetCombo','sampleRate','sampleRateUnit','totalPoints','preTrigger','triggerWait','syncCards','linkCardEdits') { Field $form $name }
    foreach ($item in (Field $form channelBoxes)) { $item }
    foreach ($item in (Field $form channelModes)) { $item }
    foreach ($button in (Field $form commonPanel).Controls) { if ($button -is [Windows.Forms.Button]) { $button } }
    foreach ($row in (Field $form rows)) {
        $row.Controls.Find(('participateCard'+$row.Index),$true)[0]
        foreach ($name in 'dragButton','modelBox','rangeBox','sourceBox','channelBox','thresholdBox','edgeBox') { Field $row $name }
    }
    foreach ($name in 'openButton','batchButton') { $control = Field $form $name; if ($control) { $control } }
    $form.Controls.Find('dmcResource',$true)
}
function Check-Locked($form,$editors,$canEnd) {
    foreach ($control in $editors) {
        if ($control.Enabled) { throw "采集期间仍可编辑 $($control.Name) $($control.Text)" }
    }
    if ((Field $form startButton).Enabled -or (Field $form endButton).Enabled -ne $canEnd) { throw '启动或结束等待按钮状态错误' }
    if (!(Field $form detailsButton).Enabled -or !(Field (Field $form rows)[0] status).Enabled) { throw '运行明细或卡状态无法查看' }
    $link = Field $form linkCardEdits
    $before = $link.Checked
    [void](Call $form ProcessCmdKey @([Windows.Forms.Message]::new(),([Windows.Forms.Keys]'Control,Shift,L')))
    if ($before -ne $link.Checked) { throw '快捷键绕过设置锁定' }
    foreach ($name in 'sampleRate','totalPoints','preTrigger') {
        $editor=Field $form $name
        $before=$editor.Value
        foreach($item in $editor.ContextMenuStrip.Items){$item.PerformClick()}
        if ($editor.Value -ne $before) { throw "$name 快捷档位绕过采集锁定" }
    }
}
function Run-Case([bool]$hardware,[int]$mode) {
    $request = [Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'),$true)
    $request.Simulate = $true
    $request.Cards = 4
    $request.SimStepMs = 15
    $request.SimLastMs = 50
    $request.InitialPoints = 50
    $request.InitialPreTrigger = 5
    $session = $asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($request))
    if ($hardware) {
        $session.Simulated = $false
        $session.Cards.Clear()
        $scope = [Activator]::CreateInstance($asm.GetType('ArtCapture.RecordingArtScope'),$true)
        $session.Scope = $scope
        $scope.BlockResource = 'Dev4'
        [void]$scope.FetchGate.Reset()
    }
    $form = [Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session))
    try {
        # The real UI thread handles SDK callbacks. Keep the window hidden to avoid taking desktop focus.
        $null = $form.Handle
        if ($hardware) {
            foreach ($index in 1..4) { Call $form AddVerifiedCard @("Dev$index",'PXIe8586') }
        }
        (Field $form modeCombo).SelectedIndex = $mode
        $editors = @(Editors $form)
        $before = @($editors | ForEach-Object { $_.Enabled })
        $controller = Field $form rounds
        Call $form OnStartClick @($form,[EventArgs]::Empty)
        if (!$controller.CanEndWait) { throw "未开始采集 mode=$mode" }
        Check-Locked $form $editors $true
        if ($hardware) {
            Wait-For { $controller.StatusFor('Dev3') -like '*读取完成*' }
            Check-Locked $form $editors $true
            Call $form OnEndWaitClick @($form,[EventArgs]::Empty)
            if (!$controller.HardwareBusy -or $controller.CanEndWait) { throw '未覆盖停止后 SDK 收尾阶段' }
            Check-Locked $form $editors $false
            if (!(Field $form saveButton).Enabled -or $controller.LastPublished().Count -ne 3) { throw '结束等待后应立即允许保存三张完成卡' }
            Call $form OnStartClick @($form,[EventArgs]::Empty)
            if ($controller.CanEndWait) { throw 'SDK 收尾期间开启了新一轮' }
        }
        Wait-For { !$controller.CanEndWait -and !$controller.HardwareBusy }
        for ($i = 0; $i -lt $editors.Count; $i++) {
            if ($editors[$i].Enabled -ne $before[$i]) { throw "采集后可编辑状态未恢复 $($editors[$i].Name)" }
        }
        if (!(Field $form startButton).Enabled -or (Field $form endButton).Enabled) { throw '新一轮未恢复就绪' }
    } finally {
        if ($hardware) { [void]$scope.FetchGate.Set() }
        $form.Dispose()
    }
}
foreach ($mode in 0,1,2) { Run-Case $false $mode }
Run-Case $true 0
Write-Output 'SETTINGS LOCK OK'
