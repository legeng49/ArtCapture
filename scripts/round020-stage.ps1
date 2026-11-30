param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),
    [string]$Output = (Join-Path $PSScriptRoot '..\build\round020')
)
$ErrorActionPreference = 'Stop'
$env:ARTCAPTURE_NO_PREFS = '1'
$env:ARTCAPTURE_NO_UPDATE = '1'
$exe = (Resolve-Path -LiteralPath $Exe).Path
$expectedVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion
$root = Split-Path -Parent $PSScriptRoot
$out = [IO.Directory]::CreateDirectory($Output).FullName
$manifest = [IO.File]::ReadAllText((Join-Path $root 'src\ArtCapture\Properties\app.manifest'))
$config = [IO.File]::ReadAllText($exe + '.config')
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Require($result,[string]$message) { if (!$result) { throw $message } }
function EntryText($zip,[string]$entry) {
    $reader = [IO.StreamReader]::new($zip.GetEntry($entry).Open())
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}
foreach ($dpi in 96,144) {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $out "dpi-$dpi")).FullName
    $probe = Join-Path $dir 'DiagnosticProbe'
    $xml = if ($dpi -eq 96) { $manifest.Replace('PerMonitorV2','Unaware').Replace('true/pm','false') } else { $manifest }
    $settings = if ($dpi -eq 96) { $config.Replace('PerMonitorV2','false') } else {
        $config.Replace('</appSettings>','<add key="Station.ReadbackTimeoutSeconds" value="7" /></appSettings>')
    }
    [IO.File]::WriteAllText($probe + '.manifest', $xml)
    [IO.File]::WriteAllText($probe + '.exe.config', $settings)
    & $csc /nologo /platform:x64 /codepage:65001 "/out:$probe.exe" "/win32manifest:$probe.manifest" /r:System.Drawing.dll /r:System.Windows.Forms.dll (Join-Path $PSScriptRoot 'fixtures\DiagnosticLayoutProbe.cs')
    Require ($LASTEXITCODE -eq 0) "DPI $dpi probe compilation"
    $margin = if ($dpi -eq 96) { 30000 } else { 7000 }
    & "$probe.exe" $exe $dir $dpi $margin
    Require ($LASTEXITCODE -eq 0) "DPI $dpi diagnostics probe"
    $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $dir 'diagnostics.zip'))
    try {
        $list = @($zip.Entries | ForEach-Object FullName)
        $list | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $dir 'zip-entries.txt')
        Require ($list.Count -eq 14) 'ZIP must contain 10 log entries, the summary and 3 config entries'
        foreach ($i in 2..11) {
            $prefix = if ($i % 2 -eq 0) {'capture'} else {'discovery'}
            Require ((EntryText $zip "logs/$prefix-$i.txt") -eq "sample log $i") "recent log $i missing"
        }
        $summary = EntryText $zip 'summary.txt'
        Require ($summary.Contains("$expectedVersion x64") -and $summary.Contains('会话：模拟') -and
            $summary.Contains('卡数=5') -and $summary.Contains('资源=') -and $summary.Contains('槽位=') -and
            $summary.Contains('反转掩码=0') -and $summary.Contains('历史明细：')) 'ZIP session summary'
        Require ((EntryText $zip 'config/ArtCapture.exe.config') -eq $config) 'ZIP executable config'
        Require ((EntryText $zip 'config/presets-status.txt') -match '隔离模式') 'isolated preset handling'
        Require ((EntryText $zip 'config/panel-slots.txt') -match '隔离模式') 'isolated slot handling'
    } finally { $zip.Dispose() }
    $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $dir 'profile.zip'))
    try {
        Require ((EntryText $zip 'config/presets.json') -eq '{ "fixture": true }') 'preset snapshot'
        Require ((EntryText $zip 'config/panel-slots.txt') -match 'fixture-slot.txt[\s\S]+PCI synthetic evidence') 'slot registration summary'
    } finally { $zip.Dispose() }
}

$identity = [IO.Directory]::CreateDirectory((Join-Path $out 'identity')).FullName
$source = Join-Path $root 'field\identity\CheckIdentity.ps1'
$lib = Join-Path $root 'build\identity-tool\IdentityProbe.dll'
Copy-Item -LiteralPath $source,$lib -Destination $identity -Force
$tokens = $null
$parseErrors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($source,[ref]$tokens,[ref]$parseErrors)
Require (!$parseErrors) "Identity parser: $parseErrors"
$scan = $ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-ConfigMatches'},$true)
. ([scriptblock]::Create($scan.Extent.Text))
$vendorMock = [IO.Directory]::CreateDirectory((Join-Path $identity 'vendor-fixture')).FullName
[IO.File]::WriteAllLines((Join-Path $vendorMock 'device.ini'), [string[]]@('unmatched','Dev3=8586;Slot=3;Bus=7;Serial=synthetic'))
[IO.File]::WriteAllText((Join-Path $vendorMock 'ignore.cfg'),'Dev9' + ('x' * 512KB))
[IO.File]::WriteAllText((Join-Path $vendorMock 'skip.txt'),'Dev9')
$matches = @(Get-ConfigMatches @($vendorMock,(Join-Path $identity 'absent')))
Require ($matches.Count -eq 1 -and $matches[0].Line -eq 2 -and $matches[0].Text.Contains('Slot=3')) 'Config evidence matching and input limits'
$script = Join-Path $identity 'CheckIdentity.ps1'
& powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File $script -InventoryOnly -ReportDirectory $identity
Require ($LASTEXITCODE -eq 0) 'Identity inventory execution'
$report = Get-ChildItem -LiteralPath $identity -Filter 'identity-*.json' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$json = Get-Content -LiteralPath $report.FullName -Encoding UTF8 -Raw | ConvertFrom-Json
Require ($json.ToolVersion -eq '1.3' -and $json.State -eq '只读证据采集结束' -and $null -eq $json.Exports -and
    $json.Cards.Count -eq 0 -and $null -ne $json.PciSlotEvidence -and $null -ne $json.VendorRegistryValues -and
    $null -ne $json.ArtDmcConfigMatches) 'Identity JSON fields or read-only state'
Add-Type -Path $lib
$probe = [ArtCapture.IdentityProbe]::new((Join-Path $root 'sdk-test\ART_SCOPE.dll'))
try {
    Require ($probe.Exports['ArtScope_init'] -and $probe.Exports.ContainsKey('ArtScope_GetDevInformation') -and
        !$probe.Exports['ArtScope_GetDevInformation']) 'Identity export availability field'
    "PASS ArtScope_GetDevInformation field=$($probe.Exports['ArtScope_GetDevInformation']) (test DLL)"
} finally { $probe.Dispose() }
'ROUND 020 OK'
