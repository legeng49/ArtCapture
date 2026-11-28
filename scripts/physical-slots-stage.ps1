param([Parameter(Mandatory=$true)][string]$Exe,[string]$Output='')
if ([string]::IsNullOrWhiteSpace($Output)) { $Output = Join-Path $PSScriptRoot '..\build\slot-dialogs' }
$ErrorActionPreference = 'Stop'
$env:ARTCAPTURE_NO_PREFS = '1'
Add-Type -AssemblyName System.Windows.Forms
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$type = $assembly.GetType('ArtCapture.SlotEvidence')
$inventory = [Activator]::CreateInstance($assembly.GetType('ArtCapture.ProbeResult'),$true)
$devices = $inventory.SlotDevices
$resolve = $type.GetMethod('Resolve',[Reflection.BindingFlags]'NonPublic,Static')
function Add-Slot($name,[int]$slot) {
    $item = [Activator]::CreateInstance($type,$true)
    $type.GetField('Resource','NonPublic,Instance').SetValue($item,$name)
    $type.GetField('Number','NonPublic,Instance').SetValue($item,$slot)
    $devices.Add($item)
}
function Check($name,[int]$expected) {
    $value = $resolve.Invoke($null,[object[]]@($devices,$name))
    if ($value -ne $expected) { throw "$name slot $value; expected $expected" }
}
Add-Slot 'Dev5' 2
Add-Slot 'Dev4' 6
Check 'DEV4' 6
Check 'Dev5' 2
Check 'Dev2' 0
Add-Slot 'alias' 2
Check 'Dev5' 0
Add-Slot 'dEv4' 3
Check 'Dev4' 0
$flags = [Reflection.BindingFlags]'NonPublic,Instance'
$request = [Activator]::CreateInstance($assembly.GetType('ArtCapture.LaunchRequest'),$true)
$request.Simulate=$true
$request.Cards=5
$session=$assembly.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($request))
foreach ($card in $session.Cards) { $card.ResourceName="Dev"+$card.Index }
$session.Simulated=$false
$form=[Activator]::CreateInstance($assembly.GetType('ArtCapture.MainForm'),@($session))
try {
    $rows=$form.GetType().GetField('rows',$flags).GetValue($form)
    # Exercise real hardware-mode controls with synthetic rows and no device opens.
    $outDir=[IO.Directory]::CreateDirectory($Output).FullName
    function DialogAction([scriptblock]$open,[string]$name,[scriptblock]$action){
        $timer=New-Object Windows.Forms.Timer
        $timer.Interval=200
        $state=@{seen=$false;error=$null}
        $timer.Add_Tick({
            $dlg=@([Windows.Forms.Application]::OpenForms|Where-Object Modal|Select-Object -Last 1)[0]
            if(!$dlg -or !$dlg.Modal){return}
            $timer.Stop()
            try{
                $state.seen=$true
                $bmp=[Drawing.Bitmap]::new($dlg.Width,$dlg.Height)
                try{$dlg.DrawToBitmap($bmp,[Drawing.Rectangle]::new(0,0,$bmp.Width,$bmp.Height));$bmp.Save((Join-Path $outDir "$name.png"))}finally{$bmp.Dispose()}
                & $action $dlg
            }catch{$state.error=$_.Exception.Message}
            finally{if($dlg.Visible){$dlg.Close()}}
        })
        try{$timer.Start();& $open}finally{$timer.Dispose()}
        if(!$state.seen -or $state.error){throw "弹窗操作失败 $name $($state.error)"}
    }
    $pill=$rows[0].GetType().GetField('slotInfo',$flags).GetValue($rows[0])
    $click=[Windows.Forms.Control].GetMethod('OnClick',$flags)
    DialogAction {$click.Invoke($pill,@([EventArgs]::Empty))} slot-confirm {param($d)
        $num=$d.Controls[0].Controls|Where-Object {$_ -is [Windows.Forms.NumericUpDown]}
        $num.Value=9;$d.AcceptButton.PerformClick()
    }
    if($rows[0].Source.PhysicalSlot -ne 9){throw '点击确认未登记'}
    DialogAction {$click.Invoke($pill,@([EventArgs]::Empty))} slot-cancel {param($d)
        $num=$d.Controls[0].Controls|Where-Object {$_ -is [Windows.Forms.NumericUpDown]}
        $num.Value=8;$d.CancelButton.PerformClick()
    }
    if($rows[0].Source.PhysicalSlot -ne 9){throw '取消后登记被更改'}
    $rows[0].ShowPhysicalSlot(0,$false)
    $before=@($rows | ForEach-Object {$_.DeviceId})
    $rows[3].ShowPhysicalSlot(6,$false)
    $rows[4].ShowPhysicalSlot(2,$true)
    $session.Simulated=$false
    $form.GetType().GetMethod('RefreshDeviceSummary',$flags).Invoke($form,@())
    $details=$form.GetType().GetField('controlBoardLabel',$flags).GetValue($form).Text
    if ($details -notmatch '(?s)第2槽（人工核对）  ·  第5张卡.*第6槽（总线上报）  ·  第4张卡.*槽位待核对') {throw $details}
    if (($before -join ',') -ne (($rows|ForEach-Object {$_.DeviceId}) -join ',') -or $rows[4].Source.Index -ne 5) {throw '采集顺序改变'}
    DialogAction {$form.GetType().GetMethod('ShowDeviceTable',$flags).Invoke($form,@())} device-table {param($d)
        $grid=$d.Controls|Where-Object {$_ -is [Windows.Forms.DataGridView]}
        if($grid.Rows[0].Cells[0].Value -ne '第2槽'){throw '接线表顺序错误'}
    }
    $release=[Activator]::CreateInstance($assembly.GetType('ArtCapture.ReleaseInfo'),$true)
    $release.Version=[version]'0.3.8.0';$release.body="演示发布说明（本地测试数据）";$release.Page=[uri]'https://github.com/legeng49/ArtCapture/releases'
    $form.GetType().GetField('availableRelease',$flags).SetValue($form,$release)
    DialogAction {$form.GetType().GetMethod('ShowUpdateDialog',$flags).Invoke($form,@())} update-dialog {param($d) $d.CancelButton.PerformClick()}
    $rows[4].ShowPhysicalSlot(0,$false)
    if ($rows[4].SlotDescription() -notmatch '槽位待核对') {throw '过期槽位仍在显示'}
    # Exercise the UI restoration path against a fresh store, never the user's settings.
    $testDir=Join-Path ([IO.Path]::GetTempPath()) ('ArtCapture-slots-'+[Guid]::NewGuid().ToString('N'))
    $storeType=$assembly.GetType('ArtCapture.PanelSlotStore')
    function New-Store { $storeType.GetConstructors($flags)[0].Invoke([object[]]@([string]$testDir)) }
    $store=New-Store
    $storeField=$form.GetType().GetField('panelSlots',$flags)
    $storeField.SetValue($form,$store)
    $save=$storeType.GetMethod('Save',$flags)
    $bind=$type.GetMethod('Binding',[Reflection.BindingFlags]'Static,NonPublic')
    $board=$type.GetField('BoardId',$flags)
    $location=$type.GetField('Location',$flags)
    $devices.Clear()
    Add-Slot 'Dev5' 0
    $item=$devices[0]
    $type.GetField('InstanceId',$flags).SetValue($item,'PCI\FIXTURE_A')
    $versions=$form.GetType().GetField('driverVersions',$flags).GetValue($form)
    $versions['Dev5']='Driver 12 / Firmware 34'
    $board.SetValue($item,'test-board-A')
    $location.SetValue($item,'PCIROOT(0)#PCI(1234)')
    $binding=$bind.Invoke($null,[object[]]@($devices,'Dev5'))
    if ($binding.Length -ne 44) {throw '缺少身份与位置摘要'}
    $save.Invoke($store,@('Dev5',7,$binding))
    $storeField.SetValue($form,(New-Store))
    $row=$rows[4]
    $row.CheckSavedSlot($devices)
    if ($row.Source.PhysicalSlot) {throw '自动化隔离未生效'}
    $env:ARTCAPTURE_NO_PREFS=$null
    try {
        $row.CheckSavedSlot($devices)
        if ($row.Source.PhysicalSlot -ne 7 -or !$row.Source.ManualSlot) {throw '同卡同位置未恢复'}
        $board.SetValue($item,'test-board-B')
        $row.CheckSavedSlot($devices)
        if ($row.Source.PhysicalSlot -or $row.SlotDescription() -notmatch '变化.*第7槽') {throw '换卡仍使用旧槽'}
        $board.SetValue($item,'test-board-A')
        $location.SetValue($item,'PCIROOT(0)#PCI(4321)')
        $row.CheckSavedSlot($devices)
        if ($row.Source.PhysicalSlot -or $row.SlotDescription() -notmatch '变化') {throw '换槽仍使用旧槽'}
        $board.SetValue($item,'')
        $row.CheckSavedSlot($devices)
        if ($row.Source.PhysicalSlot) {throw 'UID 退化后仍恢复'}
        $type.GetField('Resource',$flags).SetValue($item,$null)
        $row.CheckSavedSlot($devices)
        $fp=$row.GetType().GetField('SlotBinding',$flags).GetValue($row)
        if($fp -notlike 'topo:*'){throw '无 UID/设备别名时缺少拓扑绑定'}
        $save.Invoke($store,@('Dev5',7,$fp))
        $storeField.SetValue($form,(New-Store))
        $row.CheckSavedSlot($devices)
        if ($row.Source.PhysicalSlot -ne 7 -or $row.SlotDescription() -notmatch '机箱拓扑与固件'){throw '拓扑登记未恢复'}
        foreach($field in 'InstanceId','Location','Address'){
            $prop=$type.GetField($field,$flags);$beforeValue=$prop.GetValue($item)
            if($field -eq 'Address'){$prop.SetValue($item,65536)}else{$prop.SetValue($item,'changed')}
            $row.CheckSavedSlot($devices)
            if($row.Source.PhysicalSlot -or $row.SlotDescription() -notmatch '第7槽'){throw "过期拓扑仍使用 $field"}
            $prop.SetValue($item,$beforeValue)
        }
        $versions['Dev5']='Driver 12 / Firmware 35';$row.CheckSavedSlot($devices)
        if($row.Source.PhysicalSlot){throw '固件变化仍恢复'}
        $notes=[Collections.Generic.List[string]]::new()
        [void]$type.GetMethod('Read',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@('PCI\NONEXISTENT-FIXTURE','', $notes))
        foreach($key in 'InstanceId','UI_NUMBER','ParentUI','Bus/Dev/Func','LocationPaths','UniqueIdBit','DeviceParameters'){
            if(($notes -join ' ') -notmatch $key){throw "缺少 $key"}
        }
        $save.Invoke($store,@('Dev5',0,''))
        $row.CheckSavedSlot($devices)
        if ($row.SlotDescription() -match '上次登记') {throw '清除失败'}

        $session.Probe=$inventory
        $model=$row.GetType().GetField('modelBox',$flags).GetValue($row)
        $token=$row.GetType().GetField('SlotBinding',$flags)
        $model.SelectedItem='待现场核对'
        $row.CheckSavedSlot($devices)
        if($token.GetValue($row) -or $row.Source.PhysicalSlot){throw '待核型号不应已有绑定或槽号'}
        $model.SelectedItem='PXIe8586'
        $first=$token.GetValue($row)
        if($first -notlike 'topo:*'){throw '在下拉框确认型号后未刷新拓扑绑定'}

        # Change the available evidence before the dialog opens. The saved fingerprint must use it.
        $versions['Dev5']='Driver 12 / Firmware 36'
        $pill5=$row.GetType().GetField('slotInfo',$flags).GetValue($row)
        DialogAction {$click.Invoke($pill5,@([EventArgs]::Empty))} manual-model-slot {param($d)
            $num=$d.Controls[0].Controls | Where-Object {$_ -is [Windows.Forms.NumericUpDown]}
            $num.Value=8; $d.AcceptButton.PerformClick()
        }
        $lines=[IO.File]::ReadAllLines((Get-ChildItem -LiteralPath $testDir -File).FullName)
        if($lines.Count -ne 2 -or $lines[0] -ne '8' -or $lines[1] -notlike 'topo:*' -or $lines[1] -ceq $first){throw '弹窗登记未写入最新拓扑指纹'}
        $model.SelectedItem='PXIe8586-D0'
        if($row.Source.PhysicalSlot -ne 8 -or $token.GetValue($row) -ceq $lines[1] -or $token.GetValue($row) -notlike 'topo:*'){throw '已有槽号切换型号时未保留槽号并刷新绑定'}
        $storeField.SetValue($form,(New-Store))
        $model.SelectedItem='待现场核对'
        $row.CheckSavedSlot($devices)
        if($row.Source.PhysicalSlot){throw '重载后待核型号仍显示已确认槽号'}
        $model.SelectedItem='PXIe8586'
        if($row.Source.PhysicalSlot -ne 8 -or !$row.Source.ManualSlot -or $token.GetValue($row) -cne $lines[1]){throw '重载后手动确认型号未自动恢复第8槽'}
        'MANUAL MODEL OK: persisted topo fingerprint and restored slot 8'
    } finally {
        $env:ARTCAPTURE_NO_PREFS='1'
        if ([IO.Directory]::Exists($testDir)) {
            if([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($testDir)).TrimEnd('\') -ne [IO.Path]::GetTempPath().TrimEnd('\')){throw '测试目录越界'}
            [IO.Directory]::Delete($testDir,$true)
        }
    }
} finally { $session.Simulated=$true; $form.Dispose() }
'SLOT CHECK PASSED'
