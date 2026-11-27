[CmdletBinding()]
param([ValidateSet('x64')][string[]]$Platform = @('x64'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$version = & (Join-Path $PSScriptRoot 'release-version.ps1')
$dest = Join-Path $root ('dist\' + $version.ToString(3))
New-Item $dest -ItemType Directory -Force | Out-Null
foreach ($arch in $Platform) {
    $release = Join-Path $root "build\$arch\Release"
    $files = @((Join-Path $release 'ArtCapture.exe'), (Join-Path $release 'ArtCapture.exe.config'), (Join-Path $root '试机说明.txt'))
    foreach ($file in $files) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "缺少发布文件 $file，请先构建 $arch Release" }
    }
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo($files[0]).FileVersion -ne $version.ToString()) {
        throw "$arch EXE 版本不符，请先编译 $version"
    }
    $zip = Join-Path $dest "ArtCapture-Win10-$arch.zip"
    $temp = Join-Path $dest ("build-" + [guid]::NewGuid() + ".zip")
    try {
        $archive = [IO.Compression.ZipFile]::Open($temp, 'Create')
        try {
            foreach ($file in $files) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file, [IO.Path]::GetFileName($file))
            }
        } finally { $archive.Dispose() }
        Move-Item -LiteralPath $temp -Destination $zip -Force
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
    }
    Get-FileHash -Algorithm SHA256 -LiteralPath $zip
}

@('ArtCapture-Win10-x64.zip', ('ArtCapture-' + $version.ToString(3) + '-FieldKit.zip')) | ForEach-Object {
    Get-Item -LiteralPath (Join-Path $dest $_) -ErrorAction SilentlyContinue
} | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash, $_.Name
} | Set-Content -Encoding ASCII -LiteralPath (Join-Path $dest 'SHA256SUMS.txt')
