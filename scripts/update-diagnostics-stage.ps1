$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$trial = Join-Path $root ('build\诊断 验收 ' + [guid]::NewGuid().ToString('N'))
$package = Join-Path $root 'dist\update-diagnostics\ArtCapture-UpdateDiagnostics-x64.zip'
Expand-Archive -LiteralPath $package -DestinationPath $trial
$exe = Join-Path $trial 'ArtCapture-UpdateDiagnostics.exe'
$assembly = [Reflection.Assembly]::LoadFrom($exe)
if ($assembly.GetName().ProcessorArchitecture -ne 'Amd64') { throw 'Expected x64' }
$type = $assembly.GetType('UpdateDiagnostics')
$flags = [Reflection.BindingFlags]'NonPublic,Static'
function Invoke-Collector([string]$where) {
    $type.GetMethod('Collect',$flags).Invoke($null,@($where,[string]$trial))
}
function Read-Report([string]$zip) {
    $dir = Join-Path $trial ([guid]::NewGuid().ToString('N'))
    Expand-Archive -LiteralPath $zip -DestinationPath $dir
    if (@(Get-ChildItem $dir).Count -ne 3) { throw 'Unexpected report contents' }
    @{} + @{
        Worker = [IO.File]::ReadAllText((Join-Path $dir '更新助手.txt'))
        Summary = [IO.File]::ReadAllText((Join-Path $dir '检测摘要.txt'))
        Events = [IO.File]::ReadAllText((Join-Path $dir 'Windows事件.txt'))
    }
}
$updates = Join-Path $trial 'fixture\Updates'
$missing = Read-Report (Invoke-Collector $updates)
if ($missing.Worker -notmatch '没有 Updates 目录' -or $missing.Summary -notmatch '用户模式代码完整性' -or $missing.Events -notmatch 'EXE and DLL') {
    throw 'Missing history or policy/event probes'
}
$denied = $type.GetMethod('Failure',$flags).Invoke($null,@([UnauthorizedAccessException]::new()))
if ($denied -notmatch '权限不足') { throw 'Access denied misclassified' }
$fixture = Join-Path $updates '0.3.8.0'
$failed = [IO.Directory]::CreateDirectory((Join-Path $fixture ([guid]::NewGuid().ToString('N'))))
$current = [IO.Directory]::CreateDirectory((Join-Path $fixture ([guid]::NewGuid().ToString('N'))))
$errorFile = Join-Path $failed.FullName 'worker-error.txt'
[IO.File]::WriteAllText($errorFile,'Windows error 577 on "C:\Users\PRIVATE_TEST\lab\ArtCapture.exe"')
[IO.File]::WriteAllText((Join-Path $current.FullName 'worker.ready'),'ready')
$older = [DateTime]::UtcNow.AddDays(-12)
[IO.File]::SetLastWriteTimeUtc($errorFile,$older)
[IO.Directory]::SetLastWriteTimeUtc($failed.FullName,$older)
$sample = Read-Report (Invoke-Collector $updates)
if ($sample.Worker -notmatch '另有更新的尝试' -or !$sample.Worker.Contains($current.Name) -or !$sample.Worker.Contains($failed.Name) -or
    $sample.Worker -notmatch '577' -or $sample.Worker -match 'PRIVATE_TEST' -or !$sample.Events.Contains($older.ToLocalTime().ToString('yyyy-MM-dd'))) {
    throw 'Failure attribution, privacy or historical event window incorrect'
}
Add-Type -AssemblyName System.Xml.Linq
$eventXml = [Xml.Linq.XElement]::Parse('<Event><EventData><Data Name="File Name">C:\Users\PRIVATE_TEST\AppData\Local\ArtCapture\Updates\0.3.8.0\0123456789abcdef0123456789abcdef\ArtCapture.exe</Data><Data Name="Status">0xC0000428</Data></EventData></Event>')
$eventArgs = [object[]]@($eventXml,3077,$false)
$detail = $type.GetMethod('Detail',$flags).Invoke($null,$eventArgs)
if (!$eventArgs[2] -or $detail -notmatch '目标文件=ArtCapture更新助手' -or $detail -notmatch '0xC0000428' -or $detail -match 'PRIVATE_TEST') { throw 'Event projection' }
$eventArgs[0] = [Xml.Linq.XElement]::Parse('<Event><UserData><FilePath>C:\PRIVATE_TEST\OtherArtCapture.exe</FilePath></UserData></Event>')
[void]$type.GetMethod('Detail',$flags).Invoke($null,$eventArgs)
if ($eventArgs[2]) { throw 'Unrelated event leaked into report' }
$count = @(Get-ChildItem $trial -Filter 'ArtCapture-UpdateReport-*.zip').Count
$p = Start-Process -FilePath $exe -WorkingDirectory $root -ArgumentList '--quiet' -PassThru
try {
    if (!$p.WaitForExit(90000) -or $p.ExitCode -ne 0) { throw 'Packaged EXE failed' }
} finally { $p.Dispose() }
if (@(Get-ChildItem $trial -Filter 'ArtCapture-UpdateReport-*.zip').Count -ne $count + 1) { throw 'Wrong output location or collision' }
'PASS: x64 packaged EXE, sibling ZIP, policy and event probes, missing history, access-denied classification, latest failure, older event window, redaction and scoped events.'
