param(
    [ValidateSet('x64')]
    [string]$Platform = 'x64',
    [ValidateSet('Release', 'Debug', 'SelfTest')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$Sln = Join-Path $Root 'ArtCapture.sln'
$RefDll = Join-Path $Root 'refs\pkg\build\.NETFramework\v4.8\System.Windows.Forms.dll'
$Nupkg = Join-Path $Root 'refs\net48.nupkg'
$PackageUrl = 'https://api.nuget.org/v3-flatcontainer/microsoft.netframework.referenceassemblies.net48/1.0.3/microsoft.netframework.referenceassemblies.net48.1.0.3.nupkg'

function Test-OfficialReferenceAssemblies {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\System.Windows.Forms.dll'),
        (Join-Path $env:ProgramFiles 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\System.Windows.Forms.dll')
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }
    return $null
}

function Ensure-LocalReferenceAssemblies {
    if (Test-Path -LiteralPath $RefDll) {
        return
    }
    if (-not (Test-Path -LiteralPath $Nupkg)) {
        $refs = Split-Path -Parent $Nupkg
        New-Item -ItemType Directory -Force -Path $refs | Out-Null
        Write-Output "Downloading Microsoft.NETFramework.ReferenceAssemblies.net48 1.0.3"
        Invoke-WebRequest -Uri $PackageUrl -OutFile $Nupkg
    }
    $zip = $Nupkg + '.zip'
    Copy-Item -LiteralPath $Nupkg -Destination $zip -Force
    $dest = Join-Path $Root 'refs\pkg'
    if (Test-Path -LiteralPath $dest) {
        Remove-Item -LiteralPath $dest -Recurse -Force
    }
    Expand-Archive -LiteralPath $zip -DestinationPath $dest -Force
    Remove-Item -LiteralPath $zip -Force
    if (-not (Test-Path -LiteralPath $RefDll)) {
        throw "Reference assembly was not extracted: $RefDll"
    }
}

$official = Test-OfficialReferenceAssemblies
if ($official) {
    Write-Output "OfficialReferenceAssemblies: $official"
} else {
    Write-Output "OfficialReferenceAssemblies: missing"
}
Ensure-LocalReferenceAssemblies
Write-Output "LocalReferenceAssemblies: $RefDll"

$msbuild = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe'
if (-not (Test-Path -LiteralPath $msbuild)) {
    $msbuild = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\MSBuild.exe'
}
if (-not (Test-Path -LiteralPath $msbuild)) {
    throw 'Framework MSBuild was not found.'
}
Write-Output "MSBuild: $msbuild"

if ($Configuration -eq 'SelfTest') { $Sln = Join-Path $Root 'src/ArtCapture/ArtCapture.csproj' }
& $msbuild $Sln /nologo /v:m "/p:Configuration=$Configuration" "/p:Platform=$Platform"
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$exe = Join-Path $Root ("build\{0}\{1}\ArtCapture.exe" -f $Platform, $Configuration)
if (-not (Test-Path -LiteralPath $exe)) {
    Write-Error "Build finished without the expected executable: $exe"
    exit 1
}
Write-Output "OK $exe"
exit 0
