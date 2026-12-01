param([string]$Exe=(Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'))
$ErrorActionPreference='Stop'
$env:ARTCAPTURE_NO_PREFS='1'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class WorkflowHive {
    [DllImport("advapi32.dll")] public static extern int RegOverridePredefKey(IntPtr key, IntPtr replacement);
}
'@
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$csv=$asm.GetType('ArtCapture.CsvImport',$true)
$flags=[Reflection.BindingFlags]'Instance,Public,NonPublic'
function Field($o,$n){,$o.GetType().GetField($n,$flags).GetValue($o)}
function Call($o,$n,[object[]]$a){,$o.GetType().GetMethod($n,$flags).Invoke($o,$a)}
function PumpUntil($f){$sw=[Diagnostics.Stopwatch]::StartNew();do{[Windows.Forms.Application]::DoEvents();Start-Sleep -Milliseconds 15;if($sw.Elapsed.TotalSeconds -gt 25){throw '操作超时'}}until (&$f)}
function ReadCsv([string[]]$names){$params=[object[]]::new(1);$params[0]=$names;,$csv.GetMethod('Read').Invoke($null,$params)}
$temp=[IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('ArtCapture-workflow-'+[guid]::NewGuid())))
$req=[Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'),$true)
$req.Simulate=$true;$req.Cards=5;$req.SimStepMs=5;$req.SimLastMs=10;$req.InitialPoints=85;$req.InitialPreTrigger=20
$session=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($req))
$form=[Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session))
try{
 $form.Show()
 [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Forms.WindowsFormsSynchronizationContext]::new())
 $resolve=$form.GetType().GetMethod('ResolveDatedDirectory',[Reflection.BindingFlags]'Static,NonPublic')
 $today=[DateTime]::new(2026,11,30)
 $expected=Join-Path $temp.FullName '2026-11-30'
 foreach($path in $temp.FullName,$expected,(Join-Path $temp.FullName '2026-11-29')){
   if($resolve.Invoke($null,@([string]$path,[DateTime]$today)) -ne $expected){throw "Incorrect date rollover $path"}
 }
 $normal=$form.GetType().GetMethod('NormalizeDirectory',[Reflection.BindingFlags]'Static,NonPublic')
 $valid=@([string]$expected,$null);$invalid=@([string](Join-Path $expected '2026-11-30'),$null)
 if($null -ne $normal.Invoke($null,$valid) -or $valid[1] -ne $expected -or !$normal.Invoke($null,$invalid)){throw 'Creating exactly one missing directory validation failed'}
 $auto=Field $form autoSaveCsv
 if($auto.Checked){throw '自动保存默认开启'}
 Call $form RememberDirectory @($temp.FullName)
 $auto.PerformClick()
 $dated = Join-Path $temp.FullName ([DateTime]::Now.ToString("yyyy-MM-dd",[Globalization.CultureInfo]::InvariantCulture))
 (Field $form channelBoxes)[2].Checked=$true
 (Field $form startButton).PerformClick()
 PumpUntil { (Get-ChildItem $dated -ErrorAction SilentlyContinue -Filter '*.csv').Count -eq 5 -and (Field $form activeExports) -eq 0 }
 $records=ReadCsv @((Get-ChildItem $dated -ErrorAction SilentlyContinue -Filter '*.csv').FullName)
 $published=(Field $form rounds).LastPublished()
 foreach($r in $records){
   $origin=$published|Where-Object CardIndex -eq $r.CardIndex
   if($r.RoundNumber -ne $origin.RoundNumber -or $r.TotalPoints -ne $origin.TotalPoints){throw '卡号、轮次或点数错误'}
   if(($r.Channels -join ',') -ne '0,1,2,3'){throw 'CSV 通道编号错误'}
   for($c=0;$c -lt $r.Channels.Count;$c++){
     for($i=0;$i -lt $r.TotalPoints;$i++){if([math]::Abs($r.Samples[$c][$i]-$origin.Samples[$c][$i])-ge 1e-6){throw 'CSV 回读精度不足'}}
   }
   if($r.SampleRateHertz -ne $origin.SampleRateHertz -or $r.PreTriggerPoints -ne $origin.PreTriggerPoints){throw '回读没有恢复原始频率/P'}
 }
 $file=(Get-ChildItem $dated -ErrorAction SilentlyContinue -Filter '*.csv')[0].FullName
 $changed=$temp.CreateSubdirectory('changed')
 $changedCsv=Join-Path $changed.FullName ([IO.Path]::GetFileName($file))
 $lines=[IO.File]::ReadAllLines($file)
 $cells=$lines[2].Split(',')
 $cells[1]='-123.456789'
 $lines[2]=$cells -join ','
 [IO.File]::WriteAllLines($changedCsv,$lines,[Text.UTF8Encoding]::new($true))
 Copy-Item -LiteralPath ([IO.Path]::ChangeExtension($file,'.artcapture.json')) -Destination ([IO.Path]::ChangeExtension($changedCsv,'.artcapture.json'))
 $mismatch=ReadCsv @($changedCsv)
 if ($mismatch[0].SampleRateHertz -ne 0 -or $mismatch[0].Samples[0][0] -ne -123.456789) {throw '时间参数被错误应用到了修改后的 CSV'}
 try{$invalid=ReadCsv @($file,$file);throw '接受重复卡'}catch{if($_.Exception.Message -eq '接受重复卡'){throw}}
 $bad=Join-Path $temp.FullName 'bad.csv'
 [IO.File]::WriteAllLines($bad,@('第3张卡,第1轮','采样点序号,CH7(mV)','1,NaN'))
 try{$invalid=ReadCsv @($bad);throw '接受损坏的 CSV'}catch{if($_.Exception.Message -eq '接受损坏的 CSV'){throw}}
 foreach($header in '第4张卡,第3轮','第4张卡,第3轮,采集序号,4,总采集轮次,5'){
   $legacyFile = Join-Path $temp.FullName '第4张卡_第3轮.csv'
   [IO.File]::WriteAllLines($legacyFile,@($header,'采样点序号,CH0(mV),CH2(mV)','0,1.234567891234,-99.25'))
   $legacy=ReadCsv @($legacyFile)
   if($legacy[0].CardIndex -ne 4 -or $legacy[0].RoundNumber -ne 3 -or $legacy[0].Samples[0][0] -ne 1.234567891234 -or $legacy[0].SampleRateHertz -ne 0 -or ($legacy[0].Channels -join ',') -ne '0,2' -or $legacy[0].Samples[1][0] -ne -99.25){throw '旧版文件回读错误'}
 }
 $paths=[string[]]@((Get-ChildItem $dated -ErrorAction SilentlyContinue -Filter '*轮.csv').FullName)
 $seen=@{Timing=0;Accept=$false}
 $timer=New-Object Windows.Forms.Timer
 $timer.Interval=50
 $timer.add_Tick({
   $timing=@([Windows.Forms.Application]::OpenForms | Where-Object Text -eq '确认离线波形时间轴')[0]
   if($timing){$seen.Timing++;$timing.DialogResult=if($seen.Accept){[Windows.Forms.DialogResult]::OK}else{[Windows.Forms.DialogResult]::Cancel}}
 })
 $timer.Start()
 try{
   $task=Call $form LoadCsvFiles @(,$paths)
   PumpUntil {$task.IsCompleted}
   $task.GetAwaiter().GetResult()
   if($seen.Timing -ne 0){throw '本版导出要求重新输入频率/P'}
   if((Field $form waveFrames).Count -ne 5 -or (Field $form actionNote).Text -notmatch '已载入离线 CSV'){
     throw "打开本版文件失败：$((Field $form actionNote).Text)，图框 $((Field $form waveFrames).Count)"
   }
   $originalOffline=Field $form offlineRecords
   $task=Call $form LoadCsvFiles @(,[string[]]@($legacyFile))
   PumpUntil {$task.IsCompleted}
   $task.GetAwaiter().GetResult()
   if($seen.Timing -ne 1 -or ![object]::ReferenceEquals($originalOffline,(Field $form offlineRecords))){throw '旧文件确认或取消保留原图失败'}
   $seen.Accept=$true
   $task=Call $form LoadCsvFiles @(,[string[]]@($legacyFile))
   PumpUntil {$task.IsCompleted}
   $task.GetAwaiter().GetResult()
   if($seen.Timing -ne 2 -or ((Field $form offlineRecords)[0].Channels -join ',') -ne '0,2'){throw '旧双通道记录未显示'}
   Call $form OpenAnalysis @($null)
   if((Field (Field $form analysis) available).Count -ne 2){throw '分析工作台未接收旧双通道记录'}
   Call $form CloseAnalysis @()
   $task=Call $form LoadCsvFiles @(,$paths)
   PumpUntil {$task.IsCompleted}
   $task.GetAwaiter().GetResult()
 }finally{$timer.Dispose()}
 if((Field $form sourceBadge).Text -ne '离线 CSV' -or (Field $form saveButton).Enabled -or (Field $form waveFrames).Count -ne 5){throw "离线预览状态错误：$((Field $form sourceBadge).Text)，保存=$((Field $form saveButton).Enabled)，图框=$((Field $form waveFrames).Count)，$((Field $form actionNote).Text)"}
 Call $form ReturnToCapture @()
 if((Field $form waveFrames).Count -ne 5 -or !(Field $form saveButton).Enabled){throw '采集历史未恢复'}
 foreach($r in $published){if(![object]::ReferenceEquals((Field $form waveFrames)[$r.DeviceId].ShownRecord,$r)){throw '返回后显示了错误的现场记录'}}
 $firstFrame=(Field $form waveFrames)[$published[0].DeviceId]
 (Field $form editSettingsButton).PerformClick()
 if(!(Field $form editingSettingsFull) -or !(Field $form returnToWavesButton).Visible -or (Field $form plotScroll).Visible){throw 'Full edit screen was not entered'}
 $form.Controls.Find('channelMode8',$true)[0].PerformClick()
 (Field $form returnToWavesButton).PerformClick()
 if((Field $form editingSettingsFull) -or ![object]::ReferenceEquals($firstFrame.ShownRecord,$published[0])){throw 'Returning from edits lost the old wave'}
 $direct=$temp.CreateSubdirectory('quick')
 Call $form RememberDirectory @($direct.FullName)
 $message=New-Object Windows.Forms.Message
 $null=Call $form ProcessCmdKey @($message,([Windows.Forms.Keys]'Control,Shift,S'))
 PumpUntil { (Get-ChildItem $direct.FullName -Filter '*.csv').Count -eq 5 -and (Field $form activeExports) -eq 0 }
 (Field $form editSettingsButton).PerformClick()
 (Field $form modeCombo).SelectedIndex=1
 (Field $form targetCombo).SelectedIndex=3
 (Field $form startButton).PerformClick()
 PumpUntil { (Test-Path -LiteralPath (Join-Path $dated '第4槽_第2轮.csv')) -and (Field $form activeExports) -eq 0 }
 if(@(Get-ChildItem $dated -ErrorAction SilentlyContinue -Filter '*第2轮.csv').Count -ne 1 -or (Field $form waveFrames).Count -ne 5){throw '自动导出了未参与本轮的历史卡'}
 if((Field $form editingSettingsFull) -or $form.GetType().GetProperty('AcquisitionSettingsLocked',$flags).GetValue($form)){throw 'Settings remained locked or full editing did not close'}
 $new=(Field $form rounds).LastPublished()
 if($new.Count -ne 1 -or $new[0].Channels.Count -ne 8){throw 'Next acquisition did not use the new SDK channel mode'}
 $hiveName='Software\ArtCapture-Workflow-'+[guid]::NewGuid().ToString('N')
 $hive=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($hiveName)
 $hkcu=[IntPtr](-2147483647)
 try{
   if([WorkflowHive]::RegOverridePredefKey($hkcu,$hive.Handle.DangerousGetHandle()) -ne 0){throw 'Private registry override failed'}
   $env:ARTCAPTURE_NO_PREFS=$null
   $session.Simulated=$false
   Call $form SaveAutoSavePreferences @()
   $auto.Checked=$false
   Call $form RestoreAutoSavePreferences @()
   if(!$auto.Checked -or (Field $form autoSaveDirectory) -ne $temp.FullName){throw 'Failed to restore saved auto-save settings'}
   Call $form OpenAnalysis @($null)
   $view=Field $form analysis
   if($null -eq $view){throw 'Analysis did not open'}
   $view.Controls.Find('stftSize',$true)[0].SelectedIndex=6
   $view.Controls.Find('burstOrigin',$true)[0].SelectedIndex=2
   $view.Controls.Find('burstMaxWindow',$true)[0].SelectedIndex=3
   $view.Controls.Find('analysisWindow',$true)[0].SelectedIndex=2
   $view.Controls.Find('analysisEstimator',$true)[0].PerformClick()
   Call $form CloseAnalysis @()
   $view.GetType().GetMethod('ResetSessionPreferences',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@())
   Call $form OpenAnalysis @($null)
   $view=Field $form analysis
   foreach($item in @(@('stftSize',6),@('burstOrigin',2),@('burstMaxWindow',3),@('analysisWindow',2))){
      if($view.Controls.Find($item[0],$true)[0].SelectedIndex -ne $item[1]){throw "Preference lost $($item[0])"}
   }
   if($view.Controls.Find('analysisEstimator',$true)[0].Text -ne '单窗 FFT'){throw 'Estimator preference lost'}
   Call $form CloseAnalysis @()
   'PASS private HKCU auto-save and analysis preferences restored after closing/reopening'
 }finally{
   [void][WorkflowHive]::RegOverridePredefKey($hkcu,[IntPtr]::Zero)
   $hive.Dispose()
   [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($hiveName)
   $session.Simulated=$true
   $env:ARTCAPTURE_NO_PREFS='1'
 }
 Write-Host 'PASS 自动保存、Ctrl+Shift+S、CSV 往返精度、异常文件与离线/采集切换'
}finally{$form.Dispose();$temp.Delete($true)}

& powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'round023-stage.ps1') -Exe (Resolve-Path -LiteralPath $Exe).Path -CsvOnly
if ($LASTEXITCODE -ne 0) { throw '现场 CSV 新旧格式核验失败' }
