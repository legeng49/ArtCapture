param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),
    [string]$Output = (Join-Path $PSScriptRoot '..\build\dpi-font'),
    [switch]$Dialogs
)
$ErrorActionPreference = 'Stop'
$Exe = (Resolve-Path -LiteralPath $Exe).Path
$Output = (New-Item -ItemType Directory -Force -Path $Output).FullName
$env:ARTCAPTURE_NO_PREFS = '1'
$env:ARTCAPTURE_EXPORT_DIR = $null
$source = Join-Path $PSScriptRoot 'fixtures\FontLayoutProbe.cs'
$manifest = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\src\ArtCapture\Properties\app.manifest'))
$config = [IO.File]::ReadAllText($Exe + '.config')
$embedded = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($Exe))
if (!$embedded.Contains('PerMonitorV2') -or !$embedded.Contains('{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}')) {
    throw 'The release EXE does not embed the Win10 and PerMonitorV2 declarations.'
}
foreach ($mode in 'PerMonitorV2','Logical96') {
    # Use a separate net48 process for each awareness setting, before its first HWND or GDI font is created.
    $file = Join-Path $Output ("FontProbe-" + $mode)
    $xml = $manifest
    $settings = $config
    if ($mode -eq 'Logical96') {
        $xml = $xml.Replace('PerMonitorV2','Unaware').Replace('true/pm','false')
        $settings = $config.Replace('PerMonitorV2','false')
    }
    [IO.File]::WriteAllText($file + '.manifest', $xml)
    [IO.File]::WriteAllText($file + '.exe.config', $settings)
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $csc /nologo /platform:x64 "/out:$file.exe" "/win32manifest:$file.manifest" /r:System.Drawing.dll /r:System.Windows.Forms.dll $source
    if ($LASTEXITCODE) { throw "Failed to build $mode x64 probe." }
    $result = Join-Path $Output "$mode.csv"
    $options = @($Exe, $mode, $result)
    if ($Dialogs) { $options += 'dialogs' }
    & "$file.exe" @options
    if ($LASTEXITCODE) { throw "Failed $mode font/box checks." }
    $rows = Import-Csv -LiteralPath $result
    $native = $rows | Where-Object control -eq 'sampleRate.EDIT'
    if ($mode -eq 'Logical96' -and $native.dpi -ne '96') { throw 'Failed to obtain the 96 DPI logical control.' }
    if ($native.dpi -eq '144' -and [int]$native.lfHeight -notin -18,-19,-20) { throw 'The numeric editor font is undersized at 144 DPI.' }
    Write-Output "$mode DPI=$($native.dpi) Numeric EDIT=$($native.lfHeight) $result"
}
if ($Dialogs) {
    $probe = Join-Path $Output 'FontProbe-PerMonitorV2.exe'
    $result = Join-Path $Output 'ReleaseNative.csv'
    & $probe $Exe ReleaseNative $result
    if ($LASTEXITCODE) { throw 'Failed to inspect the actual release process.' }
    $rows = @(Import-Csv -LiteralPath $result)
    $first = @($rows | Where-Object type -eq 'COMBOBOX')[0]
    $unit = @($rows | Where-Object text -eq 'MHz')[0]
    if (!$unit -or !$first) { throw 'Expected native mode and unit selectors.' }
    foreach ($row in @($first, $unit) + @($rows | Where-Object { $_.text -in '100.000','10000','1000','60' })) {
        $points = if ($row -eq $first) { 10 } else { 9.5 }
        $height = [math]::Round($points * [int]$row.dpi / 72, [MidpointRounding]::AwayFromZero)
        if ([math]::Abs([int]$row.lfHeight + $height) -gt 1) { throw "Incorrect native font in actual release for $($row.text)" }
    }
    Write-Output "ReleaseNative DPI=$($unit.dpi) mode=$($first.lfHeight) unit=$($unit.lfHeight) $result"
}
Write-Output 'DPI FONT OK'
