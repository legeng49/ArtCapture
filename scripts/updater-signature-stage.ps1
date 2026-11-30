param([string]$Exe=(Join-Path $PSScriptRoot '../build/x64/Release/ArtCapture.exe'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root=[IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('ArtCapture-signature-'+[guid]::NewGuid()))).FullName
function Folder($name){[IO.Directory]::CreateDirectory((Join-Path $root $name)).FullName}
function SignCopy($path,$label){
    $rsa=[Security.Cryptography.RSACng]::new(2048)
    try{
        $req=[Security.Cryptography.X509Certificates.CertificateRequest]::new("CN=ArtCapture 017 $label",$rsa,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $usage=[Security.Cryptography.OidCollection]::new()
        [void]$usage.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
        $req.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usage,$true))
        $cert=$req.CreateSelfSigned([DateTimeOffset]::Now.AddMinutes(-5),[DateTimeOffset]::Now.AddDays(1))
        try{
            $signed=Set-AuthenticodeSignature -Certificate $cert -LiteralPath $path -HashAlgorithm SHA256 -IncludeChain Signer
            if($signed.SignerCertificate.Thumbprint -ne $cert.Thumbprint){throw 'Signing failed'}
            $sha=[Security.Cryptography.SHA256]::Create()
            try{return @($cert.Thumbprint,[BitConverter]::ToString($sha.ComputeHash($cert.RawData)).Replace('-',''))}finally{$sha.Dispose()}
        }finally{$cert.Dispose()}
    }finally{$rsa.Dispose()}
}
function SetPolicy([string]$folder,[string]$require,[string]$pin){
    $xml='<configuration><appSettings>'
    if($require){$xml+='<add key="Station.UpdateRequireSigned" value="'+$require+'"/>'}
    if($pin){$xml+='<add key="Station.UpdateSignerThumbprints" value="'+$pin+'"/>'}
    [IO.File]::WriteAllText((Join-Path $folder 'ArtCapture.exe.config'),$xml+'</appSettings></configuration>')
}
function Package($source){
    Copy-Item -LiteralPath $source -Destination (Join-Path $candidate 'ArtCapture.exe') -Force
    if([IO.File]::Exists($zip)){[IO.File]::Delete($zip)}
    [IO.Compression.ZipFile]::CreateFromDirectory($candidate,$zip)
    [IO.File]::WriteAllText((Join-Path $stage 'SHA256SUMS.txt'),((Get-FileHash $zip).Hash+'  ArtCapture-Win10-x64.zip'))
}
function TestExtract($label,$source,$require,$pin,$expected){
    SetPolicy $installed $require $pin;Package $source
    $out=Join-Path $root ([guid]::NewGuid().ToString())
    try{[void]$extract.Invoke($null,@([string]$stage,$version,[string]$out,[string]$installed))}
    catch{
        $cause=$_.Exception.GetBaseException()
        if(!$expected -or $cause -isnot [IO.InvalidDataException] -or $cause.Message -notmatch $expected){throw}
        "PASS $label REJECT $($cause.Message)";return
    }
    if($expected){throw "incorrectly accepted $label"}
    "PASS $label ACCEPT"
}
try{
    $installed=Folder installed;$target=Folder target;$candidate=Folder candidate;$stage=Folder stage
    $zip=Join-Path $stage 'ArtCapture-Win10-x64.zip'
    $source=(Resolve-Path $Exe).Path
    $unsigned=Join-Path $root 'unsigned.exe'
    # Build a throwaway x64 candidate, independent of the release binary's signature.
    $cs=Join-Path $root 'stub.cs'
    [IO.File]::WriteAllText($cs,'[assembly:System.Reflection.AssemblyVersion("98.1.0.0")][assembly:System.Reflection.AssemblyFileVersion("98.1.0.0")] class Stub {static void Main(){}}')
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /target:winexe "/out:$unsigned" $cs
    if($LASTEXITCODE){throw 'fixture compilation failed'}
    $version=[version]'98.1.0.0'
    $signedA=Join-Path $root 'a.exe';$signedB=Join-Path $root 'b.exe'
    Copy-Item $unsigned $signedA;Copy-Item $unsigned $signedB
    $a=SignCopy $signedA A;$b=SignCopy $signedB B
    $tampered=Join-Path $root 'changed.exe';$bytes=[IO.File]::ReadAllBytes($signedA)
    $offset=[Text.Encoding]::ASCII.GetString($bytes).IndexOf('This program')
    if($offset -lt 0){throw 'DOS stub not found'}
    $bytes[$offset]=$bytes[$offset] -bxor 1;[IO.File]::WriteAllBytes($tampered,$bytes)
    $asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($source))
    $t=$asm.GetType('ArtCapture.GitHubUpdater')
    $flags=[Reflection.BindingFlags]'Static,NonPublic'
    SetPolicy $candidate 'false' '';[IO.File]::WriteAllText((Join-Path $candidate '试机说明.txt'),'fixture')
    $install=$t.GetMethod('Install',$flags)
    $extract=$t.GetMethod('ExtractForStation',$flags)
    TestExtract 'default unsigned' $unsigned '' '' ''
    TestExtract 'required unsigned' $unsigned 'true' '' '800B0100'
    TestExtract 'required untrusted signer' $signedA 'true' '' '800B0109'
    TestExtract 'pin SHA1' $signedA 'false' ($a[0].ToLower() -replace '(.{8})','$1 ') ''
    TestExtract 'pin SHA256' $signedA '' ($b[1]+','+$a[1]) ''
    TestExtract 'pin unsigned' $unsigned '' $a[0] '800B0100'
    TestExtract 'pin wrong signer' $signedB '' $a[0] '指纹名单'
    TestExtract 'pin damaged digest' $tampered '' $a[1] '80096010'
    SetPolicy $target 'true' $a[0]
    Copy-Item $source (Join-Path $target 'ArtCapture.exe');[IO.File]::WriteAllText((Join-Path $target '试机说明.txt'),'old')
    foreach($test in 'untrusted chain','tampered after preflight'){
        if($test -eq 'tampered after preflight'){
            SetPolicy $target 'false' $a[0]
            TestExtract 'preflight before tampering' $signedA 'false' $a[0] ''
            Package $tampered
            $expected='80096010'
        }else{
            Package $signedA;$expected='800B0109'
        }
        $before=@(Get-ChildItem $target -File|Sort-Object Name|Get-FileHash|ForEach-Object Hash)
        try{[void]$install.Invoke($null,@([string]$stage,[string]$target,$version));throw 'accepted invalid replacement'}
        catch{if($_.Exception.GetBaseException().Message -notmatch $expected){throw}}
        $after=@(Get-ChildItem $target -File|Sort-Object Name|Get-FileHash|ForEach-Object Hash)
        if(($before -join ',') -ne ($after -join ',') -or @(Get-ChildItem $target -Force).Count -ne 3){throw 'destination changed'}
        "PASS Install $test rejected (0x$expected); unchanged hashes=$($after -join ',')"
    }
    # Successful replacement preserves station XML and files alongside the installation.
    SetPolicy $target 'false' $a[0]
    $profile=Folder profile
    $slot=Join-Path $profile 'PanelSlots'
    [void][IO.Directory]::CreateDirectory($slot)
    $markers=@((Join-Path $profile 'presets.json'),(Join-Path $slot 'fixture.json'),(Join-Path $profile 'preferences.txt'))
    foreach($file in $markers){[IO.File]::WriteAllText($file,"fixture $([IO.Path]::GetFileName($file))")}
    $original=@($markers | ForEach-Object { (Get-FileHash -LiteralPath $_).Hash })
    Package $signedA
    [void]$install.Invoke($null,@([string]$stage,[string]$target,$version))
    $config=[xml][IO.File]::ReadAllText((Join-Path $target 'ArtCapture.exe.config'))
    $settings=$config.configuration.appSettings.add
    if(($settings | Where-Object key -eq 'Station.UpdateSignerThumbprints').value -ne $a[0] -or
       ($settings | Where-Object key -eq 'Station.UpdateRequireSigned').value -ne 'false' -or
       (Get-FileHash (Join-Path $target 'ArtCapture.exe')).Hash -ne (Get-FileHash $signedA).Hash){
        throw 'Successful update did not preserve Station settings and install the expected executable'
    }
    if(($original -join ',') -ne ((@($markers | ForEach-Object { (Get-FileHash -LiteralPath $_).Hash })) -join ',')){throw 'Profile files changed'}
    'PASS successful Install: Station settings and profile files retained'
}finally{
    if((Split-Path -Parent $root) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and (Split-Path -Leaf $root) -like 'ArtCapture-signature-*'){[IO.Directory]::Delete($root,$true)}
}
