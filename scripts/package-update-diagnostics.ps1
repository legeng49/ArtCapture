$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'field\update-diagnostics'
$stage = Join-Path $root 'build\update-diagnostics'
$dist = Join-Path $root 'dist\update-diagnostics'
foreach ($dir in $stage,$dist) { [void][IO.Directory]::CreateDirectory($dir) }
$exe = Join-Path $stage 'ArtCapture-UpdateDiagnostics.exe'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /platform:x64 /target:winexe /optimize+ /debug- /warnaserror+ /codepage:65001 /r:System.Management.dll /r:System.Xml.Linq.dll /r:System.IO.Compression.dll /r:System.Windows.Forms.dll "/out:$exe" (Join-Path $source 'UpdateDiagnostics.cs')
if ($LASTEXITCODE) { throw 'Update diagnostics compilation failed' }
$zip = Join-Path $dist 'ArtCapture-UpdateDiagnostics-x64.zip'
Compress-Archive -LiteralPath @($exe, (Join-Path $source 'README.txt')) -DestinationPath $zip -Force
Get-FileHash -Algorithm SHA256 -LiteralPath $zip
