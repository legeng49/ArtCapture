param([string]$Exe,[string]$Report,[string]$ResourcesFile,[string]$DllPath)
$ErrorActionPreference = 'Stop'
if (-not [Environment]::Is64BitProcess) { throw '运行库探测需要 x64 PowerShell。' }
$arch = 'x64'
$path = Join-Path ([Environment]::GetFolderPath('System')) 'ART_SCOPE.dll'
if ($DllPath) { $path=$DllPath }
$data = [ordered]@{ Architecture=$arch; DLL=$path; LoaderPath=$path; Resources=@(); FileVersion=$null; Ready=$false; Detail=$null }
try {
    if (-not [IO.File]::Exists($path)) { throw '对应系统目录中未找到 ART_SCOPE.dll' }
    $data.FileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($path).FileVersion
    $assembly = [Reflection.Assembly]::LoadFrom($Exe)
    $type = $assembly.GetType('ArtCapture.NativeArtScope',$true)
    $scope = $type.GetMethod('Load').Invoke($null,@([string]$path))
    if (-not $scope.LibraryLoaded) { throw '运行库或其依赖加载失败，或缺少读回、停止、释放等必需入口' }
    if (-not $scope.HasAcquisitionStatus) { throw '缺少采集状态查询入口' }
    foreach ($field in 'mode','vertical','horizontal','sync','edge','digital','clock') {
        if (-not $type.GetField($field,[Reflection.BindingFlags]'Instance,NonPublic').GetValue($scope)) { throw "缺少配置入口 $field" }
    }
    $data.Ready = $true
    $data.Detail = '已由匹配位数的 ' + $assembly.GetName().Version.ToString(3) + ' 适配层加载，并核对三种模式的入口。未打开板卡。'
    if ($ResourcesFile) {
        $data.Detail='按照操作者提供的 DMC 资源名逐张打开、关闭。'
        foreach ($name in ((Get-Content -LiteralPath $ResourcesFile -Raw -Encoding UTF8 | ConvertFrom-Json).Names)) {
            $row=[ordered]@{Name=$name; InitCode=$null; CloseCode=$null; Passed=$false; Error=$null}
            $handle=[IntPtr]::Zero
            try {
                $row.InitCode=$scope.Init($name,[ref]$handle)
                if ($row.InitCode -lt 0 -or $handle -eq [IntPtr]::Zero) { throw '打开失败' }
                $row.CloseCode=$scope.Close($handle)
                if ($row.CloseCode -lt 0) { throw '关闭失败' }
                $row.Passed=$true
            } catch { $row.Error=$_.Exception.Message }
            $data.Resources += [pscustomobject]$row
        }
    }
} catch { $data.Detail = $_.Exception.Message }
$data | ConvertTo-Json | Set-Content -LiteralPath $Report -Encoding UTF8
