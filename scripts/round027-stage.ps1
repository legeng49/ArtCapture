param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe')
)
$ErrorActionPreference = 'Stop'
if (![Environment]::Is64BitProcess) { throw '请用 x64 Windows PowerShell 运行。' }
$env:ARTCAPTURE_NO_PREFS = '1'
$env:ARTCAPTURE_NO_UPDATE = '1'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing

$exe = (Resolve-Path -LiteralPath $Exe).Path
$root = Split-Path -Parent $PSScriptRoot
$build = [IO.Directory]::CreateDirectory((Join-Path $root 'build\round027')).FullName
$asm = [Reflection.Assembly]::LoadFrom($exe)
$flags = [Reflection.BindingFlags]'Instance,NonPublic,Public'
$static = [Reflection.BindingFlags]'Static,NonPublic,Public'

function Field($object, [string]$name) { ,$object.GetType().GetField($name, $flags).GetValue($object) }
function Call($object, [string]$name, [object[]]$arguments) { ,$object.GetType().GetMethod($name, $flags).Invoke($object, $arguments) }
function Check([bool]$ok, [string]$message) { if (!$ok) { throw $message } }
function Pump([int]$milliseconds = 0) {
    [Windows.Forms.Application]::DoEvents()
    if ($milliseconds -gt 0) { Start-Sleep -Milliseconds $milliseconds }
}
function PumpUntil([scriptblock]$condition, [string]$label, [int]$seconds = 45) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        Pump 10
        if (& $condition) { return }
    } while ($clock.Elapsed.TotalSeconds -lt $seconds)
    throw "等待超时：$label"
}
function Csv([string]$slot, [int]$round) { return "第${slot}槽_第${round}轮.csv" }
function Png([string]$slot, [int]$round) { return "第${slot}槽_第${round}轮.png" }
function New-Card([int]$count, [int]$points = 1000, [string]$fault = '') {
    $request = [Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'), $true)
    $request.Simulate = $true
    $request.Cards = $count
    $request.SimStepMs = 5
    $request.SimLastMs = 20
    $request.InitialPoints = $points
    $request.InitialPreTrigger = [Math]::Min(200, [Math]::Max(4, [int]($points / 5)))
    if ($fault) { $request.SimFaults.Add($fault) }
    $session = $asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null, @($request))
    $form = [Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'), @($session))
    return @{ Form = $form; Session = $session; Request = $request }
}
function Enable-Channels($form) {
    $boxes = Field $form channelBoxes
    for ($i = 0; $i -lt $boxes.Count; $i++) { $boxes[$i].Checked = $i -lt 4 }
    Pump
}
function Set-Png($form, [bool]$enabled) {
    $auto = Field $form autoSaveCsv
    $menuItem = $auto.ContextMenuStrip.Items['autoSavePngMenuItem']
    if ($menuItem.Checked -ne $enabled) { $menuItem.Checked = $enabled; Pump }
}
function Enable-AutoSave($form, [string]$directory) {
    Check (Call $form SetAutoSaveDirectory @($directory)) '设置自动保存目录失败'
    $auto = Field $form autoSaveCsv
    if (!$auto.Checked) { $auto.PerformClick(); Pump }
    Check ($auto.Checked) '自动保存未能开启'
}
function Wait-Idle($form, [int]$attempt, [int]$seconds = 30) {
    PumpUntil {
        (Field $form lastAutoSavedAttempt) -ge $attempt -and
        (Field $form activeExports) -eq 0 -and
        !(Field $form writingAutomaticCsv)
    } "自动保存第 $attempt 轮结束" $seconds
}
function Wait-Files($directory, [int]$round, [int]$cards, [bool]$png, [int]$seconds = 30) {
    PumpUntil {
        $ok = $true
        foreach ($slot in 1..$cards) {
            if (!(Test-Path -LiteralPath (Join-Path $directory (Csv $slot $round)))) { $ok = $false; break }
            if ($png -and !(Test-Path -LiteralPath (Join-Path $directory (Png $slot $round)))) { $ok = $false; break }
        }
        $ok
    } "第 $round 轮 $cards 张文件写出" $seconds
}

$temp = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('ArtCapture-round027-' + [guid]::NewGuid().ToString('N'))))
$failed = $true
$form = $null
$script:threadException = $null
$threadHandler = [System.Threading.ThreadExceptionEventHandler] {
    param($sender, $args)
    $script:threadException = $args.Exception
}
[Windows.Forms.Application]::add_ThreadException($threadHandler)
try {
    # Verify the structured result is part of the shipped binary.
    $outcomeType = $asm.GetType('ArtCapture.MainForm+ExportOutcome', $false)
    Check ($null -ne $outcomeType) '缺少结构化 ExportOutcome'
    Check ($outcomeType.GetField('WrittenCount').FieldType -eq [int]) 'ExportOutcome.WrittenCount 不是 int'
    Check ($outcomeType.GetField('Status').FieldType -eq [string]) 'ExportOutcome.Status 不是 string'
    $writeRecords = $asm.GetType('ArtCapture.MainForm').GetMethod('WriteRecords', $static)
    Check ($null -ne $writeRecords -and $writeRecords.ReturnType -eq $outcomeType) 'WriteRecords 未返回 ExportOutcome'
    Write-Output 'PASS ExportOutcome 结构化返回类型可用'

    # ---- 1. Only CSV, target CSV path occupied by a directory => WrittenCount 0 ------
    $created = New-Card 1
    $form = $created.Form
    $script:form = $form
    $form.Show(); Pump
    Enable-Channels $form
    Set-Png $form $false
    $badRoot = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'bad')).FullName
    $badDate = Join-Path $badRoot ([DateTime]::Now.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture))
    $null = [IO.Directory]::CreateDirectory($badDate)
    $blockedCsv = Join-Path $badDate (Csv 1 1)
    $null = [IO.Directory]::CreateDirectory($blockedCsv)
    Enable-AutoSave $form $badRoot
    $beforeDirectory = [string](Field $form lastExportDirectory)
    $open = Field $form openDirectory
    Check (!$open.Visible) '失败测试前打开目录按钮已可见'
    (Field $form startButton).PerformClick()
    Pump
    Wait-Idle $form 1 30
    $note = (Field $form actionNote).Text
    Check ($note -match '自动保存导出 0 份 CSV（仅 CSV）') "仅 CSV 0 文件提示不对：$note"
    Check ($note -match '右键.*自动保存.*更改目录') "失败提示缺少更改目录引导：$note"
    Check (([string](Field $form lastExportDirectory)) -eq $beforeDirectory) '0 文件失败仍污染了 lastExportDirectory'
    Check (!(Field $form openDirectory).Visible) '0 文件失败仍打开了目录按钮'
    Check ((Field $form activeExports) -eq 0) '0 文件失败后 activeExports 未归零'
    Check (!(Field $form writingAutomaticCsv)) '0 文件失败后 writingAutomaticCsv 未清除'
    [IO.Directory]::Delete($blockedCsv)
    Write-Output 'PASS 仅 CSV 0 文件失败不污染导出目录，并提示右键更改目录'

    # A date path occupied by a regular file exercises the catch path as well.
    $fileRoot = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'badfile')).FullName
    $fileDate = Join-Path $fileRoot ([DateTime]::Now.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture))
    [IO.File]::WriteAllText($fileDate, 'occupied')
    Check (Call $form SetAutoSaveDirectory @($fileRoot)) '切换到被占用目录失败'
    (Field $form startButton).PerformClick()
    Pump
    Wait-Idle $form 2 30
    $note = (Field $form actionNote).Text
    Check ($note -match '自动保存导出失败') "目录占用没有明确失败提示：$note"
    Check ($note -match '右键.*自动保存.*更改目录') "目录占用提示缺少更改目录引导：$note"
    Check (([string](Field $form lastExportDirectory)) -eq $beforeDirectory) '目录占用失败仍污染了 lastExportDirectory'
    Check (!(Field $form openDirectory).Visible) '目录占用失败仍打开了目录按钮'
    Check ((Field $form activeExports) -eq 0) '目录占用失败后 activeExports 未归零'
    Check (!(Field $form writingAutomaticCsv)) '目录占用失败后 writingAutomaticCsv 未清除'
    Write-Output 'PASS 自动保存日期路径被普通文件占用时明确提示右键更改目录'

    # Switch to a good directory and finish immediately.
    $goodRoot = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'good')).FullName
    Check (Call $form SetAutoSaveDirectory @($goodRoot)) '切换到正常目录失败'
    $goodDate = Join-Path $goodRoot ([DateTime]::Now.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture))
    (Field $form startButton).PerformClick()
    Pump
    Wait-Idle $form 3 30
    Wait-Files $goodDate 3 1 $false 30
    Check (([string](Field $form lastExportDirectory)) -eq $goodDate) '恢复正常目录后 lastExportDirectory 未更新'
    Check ((Field $form openDirectory).Visible) '恢复正常目录后打开目录按钮未显示'
    Check ((Field $form actionNote).Text -match '自动保存导出 1 份 CSV（仅 CSV）') '恢复正常目录后没有 CSV 成功提示'
    Write-Output 'PASS 失败后切回正常目录可立即恢复自动保存'
    $form.Dispose(); $form = $null

    # ---- 2. Close while CSV + PNG export is active; close must wait ----------------
    $created = New-Card 5 200000
    $form = $created.Form
    $script:form = $form
    $form.Show(); Pump
    Enable-Channels $form
    $data = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'close')).FullName
    Enable-AutoSave $form $data
    $dated = Join-Path $data ([DateTime]::Now.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture))
    $rounds = Field $form rounds
    $script:closeRequested = $false
    $script:closeDelayObserved = $false
    $script:closeNote = $null
    $closeHandler = [System.EventHandler] {
        param($sender, $args)
        if (!$script:closeRequested -and (Field $script:form activeExports) -gt 0) {
            $script:closeRequested = $true
            $script:form.Close()
            $script:closeDelayObserved = [bool](Field $script:form closingAfterCleanup)
            $script:closeNote = (Field $script:form actionNote).Text
        }
    }
    $rounds.add_Changed($closeHandler)
    (Field $form startButton).PerformClick()
    PumpUntil { $script:closeRequested } '导出开始并触发 Form.Close()' 60
    Check ($script:closeDelayObserved) '关窗没有被延迟'
    Check ($script:closeNote -eq '正在完成数据保存或板卡释放，完成后将自动关闭。') '关窗等待提示被覆写'
    PumpUntil {
        $all = $true
        foreach ($slot in 1..5) {
            if (!(Test-Path -LiteralPath (Join-Path $dated (Csv $slot 1)))) { $all = $false; break }
            if (!(Test-Path -LiteralPath (Join-Path $dated (Png $slot 1)))) { $all = $false; break }
        }
        $all -and $form.IsDisposed
    } '关窗等待 CSV + PNG 落盘并自动关闭' 90
    Check ($form.IsDisposed) 'FinishDeferredClose 未自动关闭窗体'
    Check ($null -eq $script:threadException) "关窗路径出现未捕获异常：$($script:threadException)"
    Write-Output 'PASS 导出中关窗被延迟，CSV + PNG 完成后自动关闭且提示未被覆写'
    $form = $null

    # ---- 3. Dispose while export is active; no uncaught ODE ------------------------
    $created = New-Card 5 200000
    $form = $created.Form
    $script:form = $form
    $form.Show(); Pump
    Enable-Channels $form
    $data = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'dispose')).FullName
    Enable-AutoSave $form $data
    $dated = Join-Path $data ([DateTime]::Now.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture))
    $rounds = Field $form rounds
    $script:disposeScheduled = $false
    $disposeHandler = [System.EventHandler] {
        param($sender, $args)
        if (!$script:disposeScheduled -and (Field $script:form activeExports) -gt 0) {
            $script:disposeScheduled = $true
            $script:form.Dispose()
        }
    }
    $rounds.add_Changed($disposeHandler)
    (Field $form startButton).PerformClick()
    PumpUntil { $script:disposeScheduled } '后台导出期间直接 Dispose' 60
    PumpUntil {
        $all = $true
        foreach ($slot in 1..5) {
            if (!(Test-Path -LiteralPath (Join-Path $dated (Csv $slot 1)))) { $all = $false; break }
            if (!(Test-Path -LiteralPath (Join-Path $dated (Png $slot 1)))) { $all = $false; break }
        }
        $all
    } 'Dispose 后后台 CSV + PNG 安全写完' 90
    Check ($form.IsDisposed) 'Dispose 后窗体状态不是已销毁'
    Check ($null -eq $script:threadException) "Dispose 路径出现未捕获异常：$($script:threadException)"
    Pump 100
    Check ((Field $form activeExports) -eq 0) 'Dispose 路径 activeExports 未归零'
    Write-Output 'PASS 导出中直接 Dispose 无未捕获 ObjectDisposedException，后台落盘安全结束'
    $form = $null

    # ---- 4. Normal CSV-only and CSV + PNG success update directory state -----------
    $created = New-Card 1
    $form = $created.Form
    $script:form = $form
    $form.Show(); Pump
    Enable-Channels $form
    Set-Png $form $false
    $data = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'success')).FullName
    Enable-AutoSave $form $data
    $dated = Join-Path $data ([DateTime]::Now.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture))
    Check (!(Field $form openDirectory).Visible) '成功路径开始前打开目录按钮已可见'
    (Field $form startButton).PerformClick()
    Pump
    Wait-Idle $form 1 30
    Wait-Files $dated 1 1 $false 30
    Check (([string](Field $form lastExportDirectory)) -eq $dated) '仅 CSV 成功未更新 lastExportDirectory'
    Check ((Field $form openDirectory).Visible) '仅 CSV 成功未显示打开目录按钮'
    Check ((Field $form actionNote).Text -match '自动保存导出 1 份 CSV（仅 CSV）') '仅 CSV 成功提示不对'

    Set-Png $form $true
    (Field $form startButton).PerformClick()
    Pump
    Wait-Idle $form 2 30
    Wait-Files $dated 2 1 $true 30
    Check (([string](Field $form lastExportDirectory)) -eq $dated) 'CSV + PNG 成功未更新 lastExportDirectory'
    Check ((Field $form openDirectory).Visible) 'CSV + PNG 成功未显示打开目录按钮'
    Check ((Field $form actionNote).Text -match 'CSV 1 份、PNG 1 张') 'CSV + PNG 成功提示不对'
    Write-Output 'PASS 仅 CSV 与 CSV + PNG 成功路径均正常更新导出目录'
    $form.Dispose(); $form = $null

    $failed = $false
    Write-Output 'ROUND 027 OK'
} finally {
    if ($form) { try { $form.Dispose() } catch { } }
    [Windows.Forms.Application]::remove_ThreadException($threadHandler)
    if (!$failed) { try { $temp.Delete($true) } catch { } }
    else { Write-Output "ROUND 027 现场保留：$($temp.FullName)" }
}
