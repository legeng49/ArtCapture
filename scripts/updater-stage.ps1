param([string]$Exe=(Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),
    [string]$Output=(Join-Path $PSScriptRoot '..\build\updater-test'))
$ErrorActionPreference='Stop'
$env:ARTCAPTURE_NO_PREFS='1'
$root=[IO.Directory]::CreateDirectory((Join-Path $Output ([guid]::NewGuid().ToString('N')))).FullName
$exe=(Resolve-Path -LiteralPath $Exe).Path
$assembly=[Reflection.Assembly]::LoadFrom($exe)
$up=$assembly.GetType('ArtCapture.GitHubUpdater')
$flags=[Reflection.BindingFlags]'Static,NonPublic'
Add-Type -AssemblyName System.IO.Compression.FileSystem,System.IO.Compression
function Call($name,[object[]]$arguments){$up.GetMethod($name,$flags).Invoke($null,$arguments)}
function ExpectFailure($action,$text){try{& $action}catch{if($_.Exception.GetBaseException().Message -match $text){return};throw};throw "未拒绝：$text"}
function Fixture($path,$version,$main){
    $src="$path.cs"
    [IO.File]::WriteAllText($src,('[assembly:System.Reflection.AssemblyVersion("'+$version+'")][assembly:System.Reflection.AssemblyFileVersion("'+$version+'")] class Program { static void Main(){'+$main+'} }'))
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /target:winexe "/out:$path" $src
    if($LASTEXITCODE){throw '无法编译 x64 更新测试附件'}
}
$server=[IO.Directory]::CreateDirectory((Join-Path $root server)).FullName
$files=[IO.Directory]::CreateDirectory((Join-Path $root source)).FullName
$pkg='ArtCapture-Win10-x64.zip'
$zip=Join-Path $server $pkg
Fixture "$files\ArtCapture.exe" '99.0.1.0' 'System.IO.File.WriteAllText(System.IO.Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory,"started"),"ok");'
Copy-Item "$exe.config" "$files\ArtCapture.exe.config"
[IO.File]::WriteAllText("$files\试机说明.txt",'fixture')
function Zip([bool]$slip){
    if(Test-Path $zip){[IO.File]::Delete($zip)}
    $archive=[IO.Compression.ZipFile]::Open($zip,'Create')
    try {
        foreach($f in 'ArtCapture.exe','ArtCapture.exe.config','试机说明.txt'){
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,"$files\$f",$f)
        }
        if($slip){[void]$archive.CreateEntry('../outside')}
    }finally{$archive.Dispose()}
    [IO.File]::WriteAllText("$server\SHA256SUMS.txt",((Get-FileHash $zip).Hash+"  "+$pkg))
}
Zip $false
$portPicker=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0);$portPicker.Start()
$base='http://127.0.0.1:'+$portPicker.LocalEndpoint.Port+'/';$portPicker.Stop()
$env:ARTCAPTURE_UPDATE_API_URL=$base+'latest'
$meta=@{tag_name='v99.0.1';draft=$false;prerelease=$false;html_url=$base+'release';body='本机回归示例';assets=@(
    @{name=$pkg;browser_download_url=$base+$pkg},@{name='SHA256SUMS.txt';browser_download_url=$base+'SHA256SUMS.txt'})}
[IO.File]::WriteAllText("$server\latest",($meta|ConvertTo-Json -Depth 4))
$job=Start-Job -ArgumentList $base,$server -ScriptBlock {param($base,$dir)
    $h=New-Object Net.HttpListener
    try{
        $h.Prefixes.Add($base);$h.Start();[IO.File]::WriteAllText("$dir\ready",'ok')
        while($h.IsListening){$ctx=$h.GetContext();$file=[IO.Path]::GetFileName($ctx.Request.Url.AbsolutePath)
            if($file -eq 'finish'){$ctx.Response.Close();break}
            try{$bytes=[IO.File]::ReadAllBytes((Join-Path $dir $file));$ctx.Response.ContentLength64=$bytes.Length;$ctx.Response.OutputStream.Write($bytes,0,$bytes.Length)}
            finally{$ctx.Response.Close()}
        }
    }finally{$h.Close()}
}
try{
    for($n=0;$n -lt 150 -and !(Test-Path "$server\ready");$n++){Start-Sleep -Milliseconds 80}
    if(!(Test-Path "$server\ready")){Receive-Job $job;throw '回环监听失败'}
    foreach($flag in 'draft','prerelease'){
        $meta[$flag]=$true
        [IO.File]::WriteAllText("$server\latest",($meta|ConvertTo-Json -Depth 4))
        if($null -ne (Call Check @())){throw "预发布或草稿进入更新 $flag"}
        $meta[$flag]=$false
    }
    $meta.tag_name='v'+$assembly.GetName().Version.ToString(3)
    [IO.File]::WriteAllText("$server\latest",($meta|ConvertTo-Json -Depth 4))
    if($null -ne (Call Check @())){throw '同版本触发更新'}
    $meta.tag_name='v99.0.1';$meta.assets[0].browser_download_url='http://invalid.invalid/not-used'
    [IO.File]::WriteAllText("$server\latest",($meta|ConvertTo-Json -Depth 4))
    ExpectFailure {Call Check @()} '不受信任'
    $meta.assets[0].browser_download_url=$base+$pkg
    [IO.File]::WriteAllText("$server\latest",($meta|ConvertTo-Json -Depth 4))
    $r=Call Check @()
    if(!$r -or $r.Version.ToString() -ne '99.0.1.0'){throw '未发现测试版本'}
    $stage=Call Stage @($r,$root)
    [IO.File]::WriteAllText("$server\SHA256SUMS.txt",('0'*64+"  "+$pkg))
    ExpectFailure {Call Stage @($r,$root)} 'SHA-256'
    Zip $true
    ExpectFailure {Call Stage @($r,$root)} '路径'
    foreach($rollback in $false,$true){
        $target=[IO.Directory]::CreateDirectory((Join-Path $root ("target"+$rollback))).FullName
        Fixture "$target\ArtCapture.exe" '0.0.1.0' 'System.Threading.Thread.Sleep(60000);'
        $original=(Get-FileHash "$target\ArtCapture.exe").Hash
        $cfg='<configuration><appSettings><add key="Station.Fixture" value="persist"/></appSettings></configuration>'
        [IO.File]::WriteAllText("$target\ArtCapture.exe.config",$cfg)
        if($rollback){[void][IO.Directory]::CreateDirectory("$target\试机说明.txt")}
        $ready=Join-Path $stage 'worker.ready'
        if(Test-Path $ready){[IO.File]::Delete($ready)}
        [IO.File]::Copy($exe,"$stage\ArtCapture.exe",$true)
        $old=Start-Process "$target\ArtCapture.exe" -WindowStyle Hidden -PassThru
        try{
            $worker=Start-Process "$stage\ArtCapture.exe" -WindowStyle Hidden -PassThru -ArgumentList ('--apply-update '+$old.Id+' '+$old.StartTime.ToUniversalTime().Ticks+' "'+$target+'" 99.0.1.0')
            for($n=0;$n -lt 100 -and !(Test-Path $ready) -and !$worker.HasExited;$n++){Start-Sleep -Milliseconds 60}
            if(!(Test-Path $ready)){throw "worker 握手失败 $(Get-Content "$stage\worker-error.txt" -ErrorAction SilentlyContinue)"}
            $old.Kill();$old.WaitForExit()
            if(!$worker.WaitForExit(12000)){throw 'worker 超时'}
            if($rollback){
                if($worker.ExitCode -eq 0 -or (Get-FileHash "$target\ArtCapture.exe").Hash -ne $original -or [IO.File]::ReadAllText("$target\ArtCapture.exe.config") -ne $cfg){throw '失败回滚异常'}
            }else{
                for($i=0;$i -lt 30 -and !(Test-Path "$target\started");$i++){Start-Sleep -Milliseconds 100}
                if($worker.ExitCode -or !(Test-Path "$target\started") -or (Get-Content "$target\ArtCapture.exe.config" -Raw) -notmatch 'Station.Fixture'){throw '替换、配置保留或重启异常'}
            }
        }finally{if(!$old.HasExited){$old.Kill();$old.WaitForExit()};$old.Dispose()}
    }
}finally{
    try{$wc=New-Object Net.WebClient;[void]$wc.DownloadString($base+'finish');$wc.Dispose()}catch{}
    if(!(Wait-Job $job -Timeout 5)){Stop-Job $job}
    Remove-Job $job
}
# A manual check reports connection failure; automatic startup must finish without a modal form.
Add-Type -AssemblyName System.Windows.Forms
$req=[Activator]::CreateInstance($assembly.GetType('ArtCapture.LaunchRequest'),$true);$req.Simulate=$true;$req.Cards=4
$session=$assembly.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($req))
$form=[Activator]::CreateInstance($assembly.GetType('ArtCapture.MainForm'),@($session))
try{
    $session.Simulated=$false
    $env:ARTCAPTURE_NO_PREFS=$null;$env:ARTCAPTURE_NO_UPDATE=$null
    $form.GetType().GetMethod('CheckReleaseOnStartup',[Reflection.BindingFlags]'Instance,NonPublic').Invoke($form,@())
    for($i=0;$i -lt 85;$i++){[Windows.Forms.Application]::DoEvents();Start-Sleep -Milliseconds 80}
    if([Windows.Forms.Application]::OpenForms.Count -ne 0){throw '离线启动弹窗'}
    $why=$form.GetType().GetField('updateDiagnostic',[Reflection.BindingFlags]'Instance,NonPublic').GetValue($form)
    if([string]::IsNullOrWhiteSpace($why)){throw '未观察到离线请求的诊断记录'}
}finally{$session.Simulated=$true;$form.Dispose()}
'UPDATER OK: loopback release, valid hash, mismatch, zip path, worker restart, Station settings, rollback, offline startup'
