param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exePath = (Resolve-Path $Exe).Path
$lib = [Reflection.Assembly]::LoadFrom($exePath)
$scope = $lib.GetType('ArtCapture.NativeArtScope').GetMethod('Load').Invoke($null,@([IO.Path]::Combine($root,'sdk-test\ART_SCOPE.dll')))
$scan = $lib.GetType('ArtCapture.DeviceDiscovery').GetMethod('Scan',[Reflection.BindingFlags]'Static,NonPublic')
$probeType = $lib.GetType('ArtCapture.ProbeResult')
$config = [xml][IO.File]::ReadAllText("$exePath.config")
$ids = (($config.configuration.appSettings.add | Where-Object key -eq 'Station.PciInstances').value).Split('|')
$providerType = [System.Func[int]].GetGenericTypeDefinition().MakeGenericType($probeType)
$getInventory = [Management.Automation.LanguagePrimitives]::ConvertTo({
    $state.Scans++
    $probe = [Activator]::CreateInstance($probeType,$true)
    $count = if ($state.Scans -eq 1) {$firstCount} else {$nextCount}
    for ($i=0; $i -lt $count; $i++) { $probe.Present8586Ids.Add($ids[$i]) }
    return $probe
},$providerType)
$getModels = [Management.Automation.LanguagePrimitives]::ConvertTo({
    $map = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
    if ($env:ARTCAPTURE_TEST_DISCOVERY_ALIAS_ONLY -eq '1' -and $state.Scans -ge 3) { $map['Rack_EEP_NEW_ALIAS']='PXIe8586' }
    return $map
},$scan.GetParameters()[4].ParameterType)
# All DMC actions, including authorization, are replaced by this callback.
$fakeDmc = [Management.Automation.LanguagePrimitives]::ConvertTo({
    param([string[]]$names) $state.Dmc += ($names -join ','); return '模拟 DMC 更新动作已结束'
},$scan.GetParameters()[5].ParameterType)
function Run([string]$names,[int]$firstCount=0,[int]$nextCount=$firstCount) {
    $state = @{Scans=0; Dmc=@()}
    $result = $scan.Invoke($null,[object[]]@($scope,$names,[string[]]@(),$getInventory,$getModels,$fakeDmc))
    [pscustomobject]@{Cards=$result.Cards; Scans=$state.Scans; Dmc=$state.Dmc; Log=[IO.File]::ReadAllText($result.Report)}
}
function Verify([bool]$ok,[string]$message) { if (!$ok) { throw $message } }
$normal=Run 'Dev1,Dev2,Dev3,Dev4,Dev5' 5
Verify ($normal.Scans -eq 1 -and $normal.Cards.Count -eq 5 -and $normal.Cards[2].Model -eq 'PXIe8586' -and $normal.Dmc.Count -eq 0) '正常五卡出现无关刷新'
$four=Run 'Dev1,Dev2,Dev3,Dev4' 4
Verify ($four.Scans -eq 1 -and $four.Cards.Count -eq 4 -and $four.Dmc.Count -eq 0) '正常四卡进行了额外 DMC 刷新'
$latePnp=Run '' 0 5
Verify ($latePnp.Scans -eq 2 -and $latePnp.Cards[2].Model -eq 'PXIe8586' -and $latePnp.Dmc.Count -eq 0) '冷启动 PnP 晚到时未重查型号'
$cold=Run 'EEP_COLD'
Verify ($cold.Scans -eq 2 -and $cold.Cards[0].Ready -and $cold.Dmc.Count -eq 0) '只读重查未恢复冷启动资源'
$afterDmc=Run 'EEP_AFTER_REFRESH'
Verify ($afterDmc.Scans -eq 3 -and $afterDmc.Cards[0].Ready -and $afterDmc.Dmc.Count -eq 1 -and
    $afterDmc.Dmc[0] -eq 'EEP_AFTER_REFRESH' -and $afterDmc.Log -match 'Driver=261104002 Firmware=3261118') 'DMC 后未用新的 EEP 结果验证'
$fail=Run 'Dev1,EEP_NOTREADY'
Verify ($fail.Scans -eq 4 -and $fail.Cards[0].Ready -and !$fail.Cards[1].Ready -and $fail.Dmc.Count -eq 1 -and
    $fail.Log -match 'result EEP_NOTREADY EEP 驱动或固件版本未就绪') '始终 N/A 的卡被当成已恢复'
$partialDll=Run 'EEP_PARTIAL_DLL'
Verify ($partialDll.Cards[0].Ready -and $partialDll.Dmc.Count -eq 0 -and $partialDll.Log -match 'Library=N/A Driver=261104002') '有效驱动及固件、未填写 Library 的现场兼容失效'
$badAlias=Run 'FAILINIT_ALIAS' 5
Verify (!$badAlias.Cards[0].Ready -and $badAlias.Dmc.Count -eq 0) '未证实的输入别名触发了 DMC'
$oldAliasFlag=$env:ARTCAPTURE_TEST_DISCOVERY_ALIAS_ONLY
try {
    $env:ARTCAPTURE_TEST_DISCOVERY_ALIAS_ONLY='1'
    $newAlias=Run '' 1
    Verify ($newAlias.Scans -eq 4 -and $newAlias.Dmc.Count -eq 2 -and $newAlias.Dmc[1] -eq 'Rack_EEP_NEW_ALIAS' -and
        @($newAlias.Cards | Where-Object { $_.Ready -and $_.Resource -eq 'Rack_EEP_NEW_ALIAS' }).Count -eq 1) '首次打开 DMC 才出现的别名未被定向更新和复核'
} finally { $env:ARTCAPTURE_TEST_DISCOVERY_ALIAS_ONLY=$oldAliasFlag }
$busy=Run 'DEVICE_BUSY,EEP_NOTREADY'
Verify (!$busy.Cards[0].Ready -and $busy.Dmc.Count -eq 0 -and $busy.Scans -eq 2 -and
    [regex]::Matches($busy.Log,'DEVICE_BUSY init=').Count -eq 1) '资源占用时发生重复打开或 DMC 刷新'
$tree=$lib.GetType('ArtCapture.DmcResources')
$reader=$tree.GetField('inFlight',[Reflection.BindingFlags]'NonPublic,Static')
$stall=[System.Threading.Tasks.TaskCompletionSource[Collections.Generic.Dictionary[string,string]]]::new()
$reader.SetValue($null,$stall.Task)
try {
    $notes=[Collections.Generic.List[string]]::new()
    $logNote=[Action[string]] { param($message) $notes.Add($message) }
    $clock=[Diagnostics.Stopwatch]::StartNew()
    foreach ($attempt in 1,2) {
        $empty=$tree.GetMethod('ReadModelsWithTimeout',[Reflection.BindingFlags]'NonPublic,Static').Invoke($null,@($logNote))
        Verify ($empty.Count -eq 0 -and [object]::ReferenceEquals($reader.GetValue($null),$stall.Task)) '阻塞的 DMC 读树产生了并行的第二个读树任务'
    }
    Verify ($clock.Elapsed.TotalSeconds -lt 12 -and $notes.Count -eq 2 -and $notes[0] -match '超过') 'DMC 读树未在有限时间回退并记录原因'
} finally {
    $stall.SetResult([Collections.Generic.Dictionary[string,string]]::new())
    $reader.SetValue($null,$null)
}
Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System;
public static class TestDiscoveryConsent {
    public static int Automatic, Authorized;
    public static Func<string[],bool,string> Callback = Refresh;
    static string Refresh(string[] names, bool consent) {
        if (!consent) { Automatic++; return "DMC 刷新需要管理员授权"; }
        if (names.Length != 1 || names[0] != "EEP_NEEDS_AUTH") throw new Exception("意外的授权范围");
        Authorized++;
        if (Authorized == 1) return "DMC 刷新需要管理员授权，本次授权已取消。";
        Environment.SetEnvironmentVariable("ARTCAPTURE_TEST_DISCOVERY_GRANTED","1");
        return "模拟授权操作已完成";
    }
}
"@
function Pump-Until($finished) {
    $clock=[Diagnostics.Stopwatch]::StartNew()
    while (!(& $finished)) {
        if ($clock.Elapsed.TotalSeconds -gt 45) { throw '等待设备核对超时' }
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 10
    }
}
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
$formType=$lib.GetType('ArtCapture.MainForm')
$session=[Activator]::CreateInstance($lib.GetType('ArtCapture.AppSession'),$true)
$session.Request=[Activator]::CreateInstance($lib.GetType('ArtCapture.LaunchRequest'),$true)
$session.Scope=$scope
$savedGrant=$env:ARTCAPTURE_TEST_DISCOVERY_GRANTED
$env:ARTCAPTURE_TEST_DISCOVERY_GRANTED=$null
$form=[Activator]::CreateInstance($formType,@($session))
try {
    $null=$form.Handle
    $formType.GetField('refreshHardware',$flags).SetValue($form,[TestDiscoveryConsent]::Callback)
    $task=$formType.GetMethod('RegisterDevice',$flags).Invoke($form,@('EEP_NEEDS_AUTH'))
    Pump-Until {$task.IsCompleted}
    $task.GetAwaiter().GetResult()
    $button=$formType.GetField('batchButton',$flags).GetValue($form)
    $detecting=$formType.GetField('detectingCards',$flags)
    Verify ($session.Cards.Count -eq 0 -and [TestDiscoveryConsent]::Authorized -eq 0 -and $button.Text -eq '授权刷新硬件') '普通启动请求了提权，或未提供授权入口'
    foreach ($click in 1,2) {
        [void]$button.GetType().GetMethod('OnClick',$flags).Invoke($button,@([EventArgs]::Empty))
        Pump-Until {!$detecting.GetValue($form)}
        if ($click -eq 1) { Verify ($session.Cards.Count -eq 0 -and $button.Text -eq '授权刷新硬件') '取消授权后误报就绪或未保留重试入口' }
    }
    Verify ($session.Cards.Count -eq 1 -and $session.Cards[0].ResourceName -eq 'EEP_NEEDS_AUTH' -and
        [TestDiscoveryConsent]::Authorized -eq 2 -and $button.Text -eq '核对 Dev1~Dev5') '显式授权后未按资源复核或按钮未复原'
} finally {
    $form.Dispose()
    $env:ARTCAPTURE_TEST_DISCOVERY_GRANTED=$savedGrant
}
'DISCOVERY RECOVERY OK'
