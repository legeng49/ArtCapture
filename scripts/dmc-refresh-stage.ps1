param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$directory = Join-Path ([IO.Path]::GetTempPath()) ("ArtCapture-DmcRefresh-" + [Guid]::NewGuid().ToString("N"))
$null = New-Item -ItemType Directory -Path $directory
$fixture = Join-Path $directory 'DmcRefreshFixture.exe'
$compiler = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
& $compiler /nologo /target:winexe ("/out:"+$fixture) (Join-Path $PSScriptRoot 'fixtures\DmcRefreshFixture.cs')
if ($LASTEXITCODE) { throw 'DMC 测试替身编译失败' }
$type = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Exe)).GetType('ArtCapture.DmcHardwareRefresh')
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$method = $type.GetMethod('RefreshWindow', $flags)
$describe = $type.GetMethod('Describe', $flags)
$names = [string[]]@('Dev1','Dev5','Dev4')
foreach ($case in 'normal','absent','duplicate-card','duplicate-button','stale-title') {
    $file = Join-Path $directory ($case+'.txt')
    [IO.File]::WriteAllText($file, '')
    $process = Start-Process -FilePath $fixture -WindowStyle Hidden -PassThru -ArgumentList @(('"'+$file+'"'),$case)
    try {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path -LiteralPath ($file+'.hwnd')) -and $clock.ElapsedMilliseconds -lt 6000) { Start-Sleep -Milliseconds 50 }
        $hwnd = [IntPtr]([long]([IO.File]::ReadAllText($file+'.hwnd')))
        $window = [Windows.Automation.AutomationElement]::FromHandle($hwnd)
        $status = $method.Invoke($null, @($window,$process.Id,$names,([Environment]::TickCount+10000)))
        $rows = @([IO.File]::ReadAllLines($file))
        $expected = @('更新硬件信息 PXIe8586 "Dev1"','更新硬件信息 PXIe8586D0 "Dev5"')
        if ($case -eq 'duplicate-card') { $expected = @($expected[0]) }
        if ($case -in 'absent','duplicate-button','stale-title') { $expected = @() }
        if (($rows -join ',') -cne ($expected -join ',')) { throw "$case 误发或遗漏更新 $rows" }
        if ($case -eq 'normal' -and $status -ne 3) { throw '未区分已请求的卡与缺失的 Dev4' }
        if (!$window.Current.Name.StartsWith('我的系统')) { throw 'DMC 原选中节点没有恢复' }
        if ($case -eq 'normal') {
            $message = $describe.Invoke($null, @($status,$names))
            if (!$message.Contains('Dev4') -or !$message.Contains('以 SDK 复核为准')) { throw '结果没有说明待复核的资源' }
        }
    } finally {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
}
$bad = $type.GetMethod('Worker',$flags).Invoke($null,(,[string[]]@('--dmc-refresh-worker', ([Environment]::TickCount-1000).ToString(), 'RGV2MQ==')))
if ($bad -eq 0) { throw '过期的辅助进程仍可执行操作' }
Write-Output 'DMC REFRESH OK'