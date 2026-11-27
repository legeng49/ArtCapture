# Single source of truth for the release directory and the full EXE file version.
$assemblyInfo = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\src\ArtCapture\Properties\AssemblyInfo.cs'))
function Read-VersionAttribute([string]$name) {
    $attribute = [regex]::Match($assemblyInfo, ('(?m)^\s*\[assembly:\s*' + $name + '\("([0-9]+(?:\.[0-9]+){3})"\)\]'))
    if (!$attribute.Success) { throw "AssemblyInfo.cs 缺少有效的 $name" }
    [version]$attribute.Groups[1].Value
}
$version = Read-VersionAttribute 'AssemblyVersion'
if ($version -ne (Read-VersionAttribute 'AssemblyFileVersion')) { throw '程序集与 EXE 文件版本不一致' }
$version
