param([switch]$BuildOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'field\identity'
$stage = Join-Path $root 'build\identity-tool'
$dist = Join-Path $root ('dist\' + (& (Join-Path $PSScriptRoot 'release-version.ps1')).ToString(3))
[void][IO.Directory]::CreateDirectory($stage)
$refs = Join-Path $root 'refs\pkg\build\.NETFramework\v4.8'
$csc = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$lib = Join-Path $stage 'IdentityProbe.dll'
& $csc /nologo /target:library /platform:x64 /optimize+ /warnaserror+ /codepage:65001 "/out:$lib" "/reference:$refs\UIAutomationClient.dll" "/reference:$refs\UIAutomationTypes.dll" "/reference:$refs\WindowsBase.dll" "$source\IdentityProbe.cs" "$root\src\ArtCapture\DmcResources.cs"
if ($LASTEXITCODE) { throw 'IdentityProbe compilation failed' }
if ($BuildOnly) { Write-Output "OK $lib"; return }
[void][IO.Directory]::CreateDirectory($dist)
$files = @($lib)
foreach ($item in 'CheckIdentity.ps1','检测板卡.cmd','试机说明.txt') {
    $path = Join-Path $source $item
    $files += $path
}
$zip = Join-Path $dist 'ArtCapture-IdentityProbe-1.3.zip'
Compress-Archive -LiteralPath $files -DestinationPath $zip -Force
Get-FileHash -LiteralPath $zip
