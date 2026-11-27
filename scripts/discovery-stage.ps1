param([string]$Exe)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$exePath=(Resolve-Path $Exe).Path
$out=New-Item -ItemType Directory -Path (Join-Path "$root\build" ('discovery-'+[guid]::NewGuid().ToString('N')))
$fixtureTitle='PXIe8586 "Dev1" - 设备管理 & 配置工具 - 阿尔泰测试 '+[guid]::NewGuid()
$ui=Start-Job -ArgumentList $fixtureTitle { param($title)
    Add-Type -AssemblyName System.Windows.Forms
    $f=New-Object Windows.Forms.Form
    $f.Text=$title
    $tree=New-Object Windows.Forms.TreeView
    $tree.Dock='Fill'
    $group=$tree.Nodes.Add('设备和接口')
    foreach ($name in 'PXIe8586 "Dev1"','PXIe8586 "Dev2"','PXIe8586 "Dev3"','PXIe8586D0 "Dev4"','PXIe8586D0 "Dev5"') {[void]$group.Nodes.Add($name)}
    $f.Controls.Add($tree);$tree.ExpandAll()
    $f.Add_Shown({Write-Output 'ready' | Out-Host})
    [Windows.Forms.Application]::Run($f)
}
function Check([string]$label,[string]$names,[int]$count) {
    $report=Join-Path $out "$label.txt"
    $info=New-Object Diagnostics.ProcessStartInfo
    $info.UseShellExecute=$false
    $info.FileName=$exePath
    $info.Arguments='--shell-report "'+$report+'" --close-after-report'
    $info.EnvironmentVariables['ARTCAPTURE_SCOPE_DLL']=Join-Path $root 'sdk-test\ART_SCOPE.dll'
    $info.EnvironmentVariables.Remove('ARTCAPTURE_VERIFIED_RESOURCES')
    if ($names) {$info.EnvironmentVariables['ARTCAPTURE_VERIFIED_RESOURCES']=$names}
    $proc=[Diagnostics.Process]::Start($info)
    try {
        if (-not $proc.WaitForExit(60000)) {throw '设备发现测试超时'}
        if ($proc.ExitCode -ne 0) {throw "退出码 $($proc.ExitCode)"}
        $text=[IO.File]::ReadAllText($report)
        if ($text -notmatch "(?m)^cardCount=$count\s*$") {throw "卡数不符 $report"}
        return $text
    } finally {if (-not $proc.HasExited) {$proc.Kill()};$proc.Dispose()}
}
try {
    $stop=(Get-Date).AddSeconds(15)
    while (-not (Get-Process | Where-Object {$_.MainWindowTitle -eq $fixtureTitle})) {
        if ((Get-Date) -gt $stop) {throw '测试设备树未打开'}
        Start-Sleep -Milliseconds 150
    }
    $five=Check 'five' '' 5
    $four=Check 'partial' 'Dev5,FAILINIT,Dev2,Dev3,Dev4' 4
    if ($five -notmatch 'startEnabled=true' -or $five -notmatch 'PXIe8586-D0\|Dev4' -or $five -notmatch 'PXIe8586\|Dev2') {throw "型号未正确匹配 $out"}
    if ($four -notmatch 'FAILINIT' -or $four -notmatch '1\|PXIe8586-D0\|Dev5') {throw '部分失败或顺序未保留'}
    '已验证五卡自动发现、D0 型号，以及菜单名单顺序与单资源失败'
} finally {
    $fixture=Get-Process | Where-Object {$_.MainWindowTitle -eq $fixtureTitle}
    if ($fixture) {[void]$fixture.CloseMainWindow()}
    $null=Wait-Job $ui -Timeout 5
    Remove-Job $ui -Force
}
$unknown=Check 'unknown' 'CustomAlias' 1
if ($unknown -notmatch '待现场核对' -or $unknown -notmatch 'startEnabled=false') {throw '未知型号必须人工确认'}
$defaults=Check 'defaults' '' 5
if ($defaults -notmatch '待现场核对\|Dev5' -or $defaults -notmatch 'startEnabled=false') {throw '关闭 DMC 后仍应发现默认名称且保留待核对型号'}
'DISCOVERY OK'
