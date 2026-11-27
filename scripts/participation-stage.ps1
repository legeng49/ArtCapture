param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Exe))
$flags = [Reflection.BindingFlags]'Instance,NonPublic'

function Member($object, $name) { ,$object.GetType().GetField($name,$flags).GetValue($object) }
function FormAction($form, $handler) {
    [void]$form.GetType().GetMethod($handler,$flags).Invoke($form,@($form,[EventArgs]::Empty))
}
function Wait-For([string]$description,[scriptblock]$condition) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        [Windows.Forms.Application]::DoEvents()
        if (& $condition) { return }
        Start-Sleep -Milliseconds 10
    } while ($timer.Elapsed.TotalSeconds -lt 12)
    throw "参与卡测试超时：$description"
}
function CardBox($form,[int]$number) {
    $matches = $form.Controls.Find("participateCard$number",$true)
    if ($matches.Count -ne 1 -or $matches[0] -isnot [Windows.Forms.CheckBox]) {
        throw "缺少原卡号 $number 对应的唯一参与开关 participateCard$number"
    }
    $matches[0]
}
function Check-Boxes($form,[int]$count,[int[]]$selected,[bool]$locked) {
    foreach ($i in 1..$count) {
        $box = CardBox $form $i
        if ($box.Checked -ne ($i -in $selected) -or $box.Enabled -eq $locked) {
            throw "卡 $i 参与状态错误 Checked=$($box.Checked) Enabled=$($box.Enabled)"
        }
    }
}
function New-TestForm([int]$count,[string]$fault = '') {
    $request = [Activator]::CreateInstance($assembly.GetType('ArtCapture.LaunchRequest'),$true)
    $request.Simulate = $true
    $request.Cards = $count
    $request.SimStepMs = 30
    $request.SimLastMs = 130
    $request.InitialPoints = 32
    $request.InitialPreTrigger = 4
    if ($fault) { $request.SimFaults.Add($fault) }
    $session = $assembly.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($request))
    $window = [Activator]::CreateInstance($assembly.GetType('ArtCapture.MainForm'),@($session))
    $null = $window.Handle
    $window
}
function Begin-Round($form) {
    if (!(Member $form startButton).Enabled) { throw '本轮开始按钮意外禁用' }
    FormAction $form OnStartClick
    if (!(Member $form rounds).CanEndWait) { throw "未开始：$((Member $form actionNote).Text)" }
}
function DeviceId($form,[int]$number) {
    $card = @( (Member $form session).Cards | Where-Object { $_.Index -eq $number } )
    if ($card.Count -ne 1) { throw "模拟会话无法唯一定位第 $number 张卡" }
    $card[0].DeviceId
}
function Check-Published($form,[int[]]$numbers,[int]$round) {
    $controller = Member $form rounds
    Wait-For "完成第 $round 轮" { !$controller.CanEndWait }
    $records = $controller.LastPublished()
    if (($records | ForEach-Object CardIndex | Sort-Object) -join ',' -ne ($numbers -join ',')) {
        throw "第 $round 轮发布了错误的卡：$($records.CardIndex -join ',')"
    }
    foreach ($rec in $records) {
        if ($rec.RoundNumber -ne $round -or $rec.DeviceId -ne (DeviceId $form $rec.CardIndex)) {
            throw "发布的记录与原设备/本轮不符：$($rec.DeviceId) 卡$($rec.CardIndex) 第$($rec.RoundNumber)轮"
        }
    }
}
function Choose-Target($form,[int]$number) {
    $combo = Member $form targetCombo
    if ($combo.Items.Count -ne 2 -or $combo.FindString('第4张卡') -lt 0 -or $combo.FindString('第5张卡') -lt 0) {
        throw "目标卡列表没有与已选的 4、5 两张卡一致：$($combo.Items -join ',')"
    }
    $index = $combo.FindString("第${number}张卡")
    if ($index -lt 0) { throw "目标卡列表中没有第 $number 张卡" }
    $combo.SelectedIndex = $index
}
function Save-HistoryAndCheck($form,$frame,[int]$expectedTotal,[string]$directory) {
    $null = New-Item -ItemType Directory -Path $directory
    $env:ARTCAPTURE_EXPORT_DIR = $directory
    $record = $frame.ShownRecord
    [void]$form.GetType().GetMethod('SaveFrameRecord',$flags).Invoke($form,@($record.psobject.BaseObject))
    Wait-For '历史第4卡导出' { (Member $form activeExports) -eq 0 }
    $lines = [IO.File]::ReadAllLines((Join-Path $directory '第4张卡_第1轮.csv'))
    if ($lines[0] -ne "第4张卡,第1轮,总采集轮次,$expectedTotal" -or
        $lines[1] -ne '采样点序号,CH0(mV)' -or $lines.Count -ne 34) { throw "历史记录首行或数据布局错误：$($lines[0])" }
    foreach ($i in 0..31) {
        $number = $record.Samples[0][$i].ToString('G17',[Globalization.CultureInfo]::InvariantCulture)
        if ($lines[$i+2] -ne "$i,$number") { throw "历史第4卡的第 $i 个样点改变：$($lines[$i+2])" }
    }
}

$oldPrefs = $env:ARTCAPTURE_NO_PREFS
$oldExport = $env:ARTCAPTURE_EXPORT_DIR
$env:ARTCAPTURE_NO_PREFS = '1'
$folder = Join-Path (Split-Path $PSScriptRoot) ('build\verify-rounds\participation-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Force -Path $folder
$env:ARTCAPTURE_EXPORT_DIR = $folder
try {
    foreach ($count in 4,5) {
        $form = New-TestForm $count
        try {
            Check-Boxes $form $count (1..$count) $false
            if ($count -eq 4 -and $form.Controls.Find('participateCard5',$true).Count) {
                throw '四卡配置出现了第五张卡的参与开关'
            }
            Begin-Round $form
            Check-Published $form (1..$count) 1
            if ($count -eq 4) {
                (CardBox $form 2).Checked = $false
                (CardBox $form 3).Checked = $false
                Begin-Round $form
                Check-Published $form @(1,4) 2
                continue
            }

            $waves = Member $form waveFrames
            $previous = @{}
            foreach ($i in 1..3) {
                $previous[$i] = $waves[(DeviceId $form $i)].ShownRecord
                if ($null -eq $previous[$i] -or $previous[$i].RoundNumber -ne 1) { throw "没有第 $i 张卡的首轮波形" }
                (CardBox $form $i).Checked = $false
            }
            Begin-Round $form
            Check-Boxes $form 5 @(4,5) $true
            (CardBox $form 1).Checked = $true
            (CardBox $form 5).Checked = $false
            Check-Boxes $form 5 @(4,5) $true
            Check-Published $form @(4,5) 2
            foreach ($i in 1..3) {
                if (![object]::ReferenceEquals($previous[$i],$waves[(DeviceId $form $i)].ShownRecord)) {
                    throw "第 $i 张卡的上一轮波形被替换"
                }
            }
            Check-Boxes $form 5 @(4,5) $false
            if (!(Member $form saveButton).Enabled) { throw '保存全部未启用' }
            FormAction $form OnSaveClick
            Wait-For '两张卡导出并结束写入' { (Member $form activeExports) -eq 0 }
            $files = @(Get-ChildItem -LiteralPath $folder -Filter '*.csv')
            if ($files.Count -ne 2) { throw "保存全部写出了 $($files.Count) 份 CSV" }
            foreach ($i in 4,5) {
                $lines = [IO.File]::ReadAllLines((Join-Path $folder "第${i}张卡_第2轮.csv"))
                if ($lines[0] -ne "第${i}张卡,第2轮,总采集轮次,2" -or $lines[1] -ne '采样点序号,CH0(mV)' -or $lines.Count -ne 34) {
                    throw "第 $i 张卡 CSV 原卡号、有效轮次、总采集轮次、单位或数据行数错误：$($lines[0])"
                }
            }
            (Member $form modeCombo).SelectedIndex = 1
            Choose-Target $form 5
            (CardBox $form 5).Checked = $false
            if ((Member $form targetCombo).Items.Count -ne 1 -or (Member $form targetCombo).Text -notlike '第4张卡*') {
                throw '取消选中目标卡后，目标没有回到唯一仍参与的第4张卡'
            }
            (CardBox $form 5).Checked = $true
            Choose-Target $form 5
            Begin-Round $form
            Check-Published $form @(5) 3
            (Member $form modeCombo).SelectedIndex = 2
            Choose-Target $form 5
            Begin-Round $form
            Check-Published $form @(4,5) 4
            $controller = Member $form rounds
            if ($controller.OrderLog -notmatch '从卡第4张卡等待.*主卡第5张卡启用.*主触发1次' -or
                $controller.HistoryFor((DeviceId $form 4)).TriggerSource -ne '从卡同步') {
                throw "主从角色或顺序错误：$($controller.OrderLog)"
            }
            (Member $form modeCombo).SelectedIndex = 0
            Begin-Round $form
            FormAction $form OnEndWaitClick
            Wait-For '结束等待后恢复编辑' { (CardBox $form 5).Enabled -and !$controller.CanEndWait }
            foreach ($i in 4,5) { (CardBox $form $i).Checked = $false }
            foreach ($mode in 0,1,2) {
                (Member $form modeCombo).SelectedIndex = $mode
                if ((Member $form startButton).Enabled) { throw "零选时模式 $mode 仍可采集" }
                FormAction $form OnStartClick
                if ($controller.CanEndWait) { throw "零选时模式 $mode 接受了开始命令" }
            }
            (Member $form modeCombo).SelectedIndex = 0
            (CardBox $form 4).Checked = $true
            if (!(Member $form startButton).Enabled) { throw '重新选择一张卡后未恢复开始按钮' }
        } finally { $form.Dispose() }
    }
    $form = New-TestForm 5
    try {
        foreach ($i in 1..3) { (CardBox $form $i).Checked = $false }
        Begin-Round $form
        Check-Published $form @(4,5) 1
        $frames = Member $form waveFrames
        if ($frames.Count -ne 2) { throw "新启动的五卡会话只勾四、五卡，却生成 $($frames.Count) 个图框" }
        foreach ($i in 4,5) {
            $frame = $frames[(DeviceId $form $i)]
            if ($null -eq $frame -or $frame.Name -ne "plotFrame$i" -or $frame.ShownRecord.CardIndex -ne $i) {
                throw "首次选择第 $i 张卡的图框未使用原卡号"
            }
        }
    } finally { $form.Dispose() }
    $form = New-TestForm 5 '1=never'
    try {
        $controller = Member $form rounds
        $frames = Member $form waveFrames
        foreach ($i in 1..5) { (CardBox $form $i).Checked = $false }
        FormAction $form OnStartClick
        if ($controller.CanEndWait) { throw '接受了零参与卡的开始命令' }

        (CardBox $form 1).Checked = $true
        Begin-Round $form
        FormAction $form OnStartClick
        FormAction $form OnEndWaitClick
        if ($controller.CanEndWait -or $controller.LastPublished().Count -ne 0 -or $frames.Count) { throw '未触发即手停却产生了数据' }
        (CardBox $form 1).Checked = $false
        foreach ($i in 4,5) { (CardBox $form $i).Checked = $true }
        Begin-Round $form
        Check-Published $form @(4,5) 1
        $id = DeviceId $form 4
        $frame = $frames[$id]
        $oldRecord = $frame.ShownRecord
        (CardBox $form 4).Checked = $false
        Begin-Round $form
        Check-Published $form @(5) 2
        if (![object]::ReferenceEquals($frame,$frames[$id]) -or ![object]::ReferenceEquals($oldRecord,$frame.ShownRecord) -or
            $frame.ShownRecord.RoundNumber -ne 1 -or (CardBox $form 4).Checked) { throw '禁用第4卡后其上一轮图框、记录或轮次丢失' }
        Save-HistoryAndCheck $form $frame 3 (Join-Path $folder 'history-after-third-start')

        (CardBox $form 5).Checked = $false
        (CardBox $form 1).Checked = $true
        (Member $form triggerWait).Value = 1
        Begin-Round $form
        Wait-For '无触发自动结束' { !$controller.CanEndWait }
        if ($controller.LastPublished().Count -ne 0 -or (Member $form saveButton).Enabled) { throw '无触发超时却发布了本轮数据' }
        Save-HistoryAndCheck $form $frame 4 (Join-Path $folder 'history-after-timeout')
    } finally { $form.Dispose() }
    "PARTICIPATION OK 4/5 cards, independent/single/master, retained waves, CSV: $folder"
} finally {
    $env:ARTCAPTURE_NO_PREFS = $oldPrefs
    $env:ARTCAPTURE_EXPORT_DIR = $oldExport
}
