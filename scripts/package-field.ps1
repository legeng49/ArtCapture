$ProgressPreference='SilentlyContinue'
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$version = & (Join-Path $PSScriptRoot 'release-version.ps1')
$dist = Join-Path $root ('dist\' + $version.ToString(3))
$stage=Join-Path ([IO.Path]::GetTempPath()) ('ArtCapture-FieldKit-'+[guid]::NewGuid())
New-Item -ItemType Directory -Path $stage | Out-Null
$files='FieldCheck.ps1','ProbeRuntime.ps1','FieldCsv.cs','PackageWindow.cs','现场验收.cmd','现场试机步骤.md'
foreach ($name in $files) { Copy-Item -LiteralPath (Join-Path "$root\field" $name) -Destination $stage }
& (Join-Path $PSScriptRoot 'package-identity.ps1') -BuildOnly
$identity=Join-Path $stage 'identity'
[void][IO.Directory]::CreateDirectory($identity)
foreach ($name in 'CheckIdentity.ps1','检测板卡.cmd','试机说明.txt') {
    Copy-Item -LiteralPath (Join-Path "$root\field\identity" $name) -Destination $identity
}
Copy-Item -LiteralPath (Join-Path $root 'build\identity-tool\IdentityProbe.dll') -Destination $identity
$appZip=Join-Path $dist 'ArtCapture-Win10-x64.zip'
Expand-Archive -LiteralPath $appZip -DestinationPath (Join-Path $stage 'app-x64')
$app=Get-Item -LiteralPath (Join-Path $stage 'app-x64\ArtCapture.exe')
$hash=(Get-FileHash -LiteralPath $app.FullName).Hash
$releaseHash=(Get-FileHash -LiteralPath (Join-Path $root 'build\x64\Release\ArtCapture.exe')).Hash
if ($hash -ne $releaseHash -or $app.VersionInfo.FileVersion -ne $version.ToString()) { throw "x64 与 $version Release 不一致" }
$hashes=@{x64=$hash}
$hashes | ConvertTo-Json | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $stage 'release-hashes.json')
$zip=Join-Path $dist ('ArtCapture-' + $version.ToString(3) + '-FieldKit.zip')
$tmp=Join-Path $dist ('field-'+[guid]::NewGuid()+'.zip')
Compress-Archive -Path "$stage\*" -DestinationPath $tmp
Move-Item -LiteralPath $tmp -Destination $zip -Force
Get-FileHash -LiteralPath $zip
$archives=@($appZip,$zip)
$archives | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash -Algorithm SHA256 -LiteralPath $_).Hash, [IO.Path]::GetFileName($_)
} | Set-Content -Encoding ASCII -LiteralPath (Join-Path $dist 'SHA256SUMS.txt')
