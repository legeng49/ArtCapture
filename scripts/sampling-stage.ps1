param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference = 'Stop'
$env:ARTCAPTURE_NO_PREFS='1'
Add-Type -AssemblyName System.Windows.Forms
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$type=$asm.GetType('ArtCapture.MainForm')
$flags=[Reflection.BindingFlags]'Instance,NonPublic,Public'
function Field($name) { ,$type.GetField($name,$flags).GetValue($form) }
function Call($name,[object[]]$arguments) { $type.GetMethod($name,$flags).Invoke($form,$arguments) }
function Check($condition,$message) { if (!$condition) { throw $message } }
$request=[Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'),$true)
$request.Simulate=$true
$request.Cards=5
$session=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($request))
$form=[Activator]::CreateInstance($type,@($session))
try {
    Check ($null -ne $type.GetField('sampleRateUnit',$flags)) '缺少采样频率单位'
    $unit=Field sampleRateUnit
    $rate=Field sampleRate
    $n=Field totalPoints
    $p=Field preTrigger
    $duration=Field totalDurationBox
    Check ($unit.SelectedItem -eq 'MHz' -and $rate.Value -eq 100 -and (Call CurrentSampleRateHertz @()) -eq 100000000) '默认不是 100 MHz'
    Check ($duration.ReadOnly -and !$duration.TabStop -and $duration.AccessibleName -eq '总采样时间') '总采样时间应只读'
    $format=$type.GetMethod('FormatTotalDuration',[Reflection.BindingFlags]'Static,NonPublic,Public')
    foreach($case in @(@(1,100000000,'10.000 ns'),@(100,100000000,'1000.000 ns'),@(1000,100000000,'10.000 µs'),@(6400,100000000,'64.000 µs'),@(10000,100000000,'100.000 µs'),@(100000,100000000,'1000.000 µs'),@(1000000,100000000,'10.000 ms'),@(1000000,1000000,'1000.000 ms'),@(1000000,100000,'10.000 s'),@(10000000,1000,'10.000 ks'))) {
        $value=$format.Invoke($null,@([long]$case[0],[int]$case[1]))
        Check ($value -ceq $case[2]) "时长 $($case[0]) / $($case[1]) 实际为 $value"
    }
    foreach($case in @(@('Hz',1000,100000000,0,1000),@('kHz',1,100000,3,10),@('MHz',0.001,100,3,1))) {
        $unit.SelectedItem=$case[0]
        Check ($rate.Minimum -eq $case[1] -and $rate.Maximum -eq $case[2] -and $rate.DecimalPlaces -eq $case[3] -and $rate.Increment -eq $case[4]) "单位范围错误 $($case[0])"
        $rate.Text=([decimal]($rate.Maximum*2)).ToString()
        $rate.GetType().GetMethod('ValidateEditText',$flags).Invoke($rate,@())
        Check ((Call CurrentSampleRateHertz @()) -eq 100000000) "超上限输入未被钳制 $($case[0])"
    }
    $unit.SelectedItem='Hz'
    $rate.Value=1234567
    foreach($name in 'MHz','kHz','Hz') {
        $unit.SelectedItem=$name
        if ($name -eq 'MHz') {
            Check ($rate.Text -eq (1.235).ToString('0.000')) 'MHz 未按三位小数显示'
            $rate.GetType().GetMethod('OnLostFocus',$flags).Invoke($rate,@([EventArgs]::Empty))
            [void]$form.ValidateChildren()
        }
        Check ((Call CurrentSampleRateHertz @()) -eq 1234567) "切换到 $name 丢失整数 Hz"
    }
    $freezeArgs=[object[]]@($null)
    $frozen=$type.GetMethod('TryFreeze',$flags).Invoke($form,$freezeArgs)
    Check ($frozen.SampleRateHertz -eq 1234567) '板卡采集快照使用了显示值而非有效 Hz'
    $unit.SelectedItem='MHz'
    $rate.Text=(1.110).ToString('0.000')
    $rate.GetType().GetMethod('ValidateEditText',$flags).Invoke($rate,@())
    Check ((Call CurrentSampleRateHertz @()) -eq 1110000) '实际编辑 MHz 后仍使用旧的隐含精度'
    Call SetSampleRateHertz @([int]1)
    Check ($rate.Value -eq 0.001 -and (Call SettingsAllowStart @())) '最低 1 kHz 在 MHz 显示下无法开始'
    $rate.ContextMenuStrip.Items[0].PerformClick()
    $n.ContextMenuStrip.Items[1].PerformClick()
    $p.ContextMenuStrip.Items[3].PerformClick()
    Check ($unit.SelectedItem -eq 'kHz' -and $rate.Value -eq 100 -and $n.Value -eq 6400 -and $p.Value -eq 1600 -and $duration.Text -eq '64.000 ms') '快捷档位或动态时长错误'
    Check ((Field toolbarTips).GetToolTip($duration) -match '16.000 ms') '预触发时间未按当前 P 更新'
    $unit.SelectedItem='MHz'
    Call SetSampleRateHertz @([int]200000000)
    Check ($rate.Value -eq 100 -and $duration.Text -eq '64.000 µs') '频率/显示未同步钳位'
    $unit.SelectedItem='Hz'
    $null=$form.Handle
    foreach ($width in 840,550) {
        $form.ClientSize=[Drawing.Size]::new($width,490)
        Call LayoutWorkBody @()
        $edit=@($rate.Controls | Where-Object {$_ -is [Windows.Forms.TextBox]})[0]
        $ink=[Windows.Forms.TextRenderer]::MeasureText($edit.Text,$edit.Font).Width
        Check ($edit.Text -eq '100000000' -and $ink -le $edit.Width) "$width 宽度下九位 Hz 文本被裁切"
        $pair=$rate.Parent
        $fieldRow=Field numbers
        Check ($pair.Bounds.Right -le $fieldRow.ClientSize.Width -and $unit.Right -le $pair.ClientSize.Width) "$width 宽度下采样单位溢出"
    }
    $p.Value=0
    $n.Value=1000000
    $channels=Field channelBoxes
    foreach($i in 0..3){$channels[$i].Checked=$true}
    $n.Value=800000
    $limit=Field limitLabel
    $theme=$asm.GetType('ArtCapture.UiTheme').GetField('Current').GetValue($null)
    Check ($limit.ForeColor.ToArgb() -eq $theme.Warning.ToArgb()) '16,000,000 点应琥珀预警'
    $n.Value=1000000
    Check ($limit.ForeColor.ToArgb() -eq $theme.Danger.ToArgb()) '20,000,000 点应红色预警'
    $channels[4].Checked=$true
    Check ($limit.Text -match '25000000' -and $limit.Text -match '量程用 V' -and $limit.Text -match '触发阈值用 mV') '超限提示或单位缺失'
    (Field modeCombo).SelectedIndex=1
    Check ($limit.ForeColor.ToArgb() -eq $theme.TextSecondary.ToArgb() -and (Field toolbarTips).GetToolTip($duration) -match '5000000') '单卡模式总点数错误'
    Write-Output 'PASS 频率单位、上限、无损换算、只读时长、右键档位及参与卡容量预警'
} finally { $form.Dispose() }
