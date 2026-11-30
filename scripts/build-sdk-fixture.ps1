$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path -Parent $PSScriptRoot) 'sdk-test'
$tcc = Join-Path $source 'tcc\tcc\tcc.exe'
$dll = Join-Path $source 'ART_SCOPE.dll'
& $tcc -m64 -shared -o $dll (Join-Path $source 'scope_test.c') -lkernel32
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if (!(Test-Path -LiteralPath $dll -PathType Leaf)) { throw 'SDK test DLL missing' }
Write-Output "OK $dll"
