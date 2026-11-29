param([string]$Exe = (Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'))
$ErrorActionPreference = 'Stop'
$selfTest = (Resolve-Path (Join-Path (Split-Path -Parent $Exe) '../SelfTest/ArtCapture.exe')).Path
$assembly = [Reflection.Assembly]::LoadFile($selfTest)
$private = [Reflection.BindingFlags]'NonPublic,Static'
$hardware = $assembly.GetType('ArtCapture.HardwareRound')
$product = $assembly.GetType('ArtCapture.ProductPath')
$native = $assembly.GetType('ArtCapture.NativeArtScope')
$scope = $native.GetMethod('Load').Invoke($null, @((Resolve-Path "$PSScriptRoot\..\sdk-test\ART_SCOPE.dll").Path))
if (!$scope.LibraryLoaded) { throw 'Native test fixture requires 64-bit Windows PowerShell.' }
$round = $product.GetMethod('Round',$private).Invoke($null,@(1,-1,$false))
$round.TotalPoints = 1000000
$round.PreTriggerPoints = 0
$round.Channels.Clear()
$round.Channels.Add(0)
$card = $round.Cards[0]
$card.ResourceName = 'RETRY_FETCH'
$use = [Activator]::CreateInstance($assembly.GetType('ArtCapture.HandleUse'),$true)
$use.Card = $card
$use.Row = [Activator]::CreateInstance($assembly.GetType('ArtCapture.HardwareCard'),$true)
$use.HardwarePoints = $round.TotalPoints
$use.TriggeredInTime = $true
$handle = [IntPtr]::Zero
if ($scope.Init($card.ResourceName, [ref]$handle) -lt 0) { throw 'SDK fixture init failed' }
try {
    $use.Handle = $handle
    $errorText = $hardware.GetMethod('Configure',$private).Invoke($null,@($scope,$handle,$round,$card,$round.TotalPoints))
    if ($errorText -or $scope.InitiateAcquisition($handle) -lt 0 -or $scope.StartAcquisition($handle) -lt 0) { throw "SDK fixture arm failed $errorText" }
    $read = $hardware.GetMethod('ReadBack',$private)
    $arguments = @($scope,$scope.BeginAttempt(),$use,$round,$null)
    $before = [GC]::GetAllocatedBytesForCurrentThread()
    $read.Invoke($null,$arguments)
    $bytes = [GC]::GetAllocatedBytesForCurrentThread() - $before
    if (!$use.Row.Success -or $use.Row.Samples[0][-1] -ne 1000124.0) { throw "Incomplete SDK read after timeout: $($use.Row.Error)" }
    Write-Output "SDK single-channel N=1000000, two -200299 retries: $bytes bytes allocated on reader thread"
    if ($bytes -gt 9000000) { throw 'Timeout retries allocated more than one waveform buffer.' }
} finally {
    $null = $scope.StopAcquisition($handle)
    $null = $scope.ReleaseAcquisition($handle)
    $null = $scope.Close($handle)
}
$round = $product.GetMethod('Round',$private).Invoke($null,@(3,-1,$false))
$recording = [Activator]::CreateInstance($assembly.GetType('ArtCapture.RecordingArtScope'),$true)
$recording.ThrowRelease = $round.Cards[0].ResourceName
$trace = $assembly.GetType('ArtCapture.AcquisitionTrace').GetMethod('Start').Invoke($null,@($null,$round))
try {
    $execute = $hardware.GetMethods() | Where-Object { $_.Name -eq 'Execute' -and $_.GetParameters().Length -eq 4 }
    $rows = $execute.Invoke($null,@($recording,$recording.BeginAttempt(),$round,$null))
    foreach ($c in $round.Cards) {
        if ($recording.Count('Close',$c.ResourceName) -ne 1) { throw "Cleanup did not close $($c.ResourceName) exactly once." }
    }
    if ($rows.Count -ne 3 -or @($rows | Where-Object { !$_.Success }).Count -ne 0) { throw 'Cleanup exception discarded complete reads.' }
} finally {
    $trace.Dispose()
    if (!$trace.Location) { throw 'SDK cleanup trace could not be created.' }
    $diagnostics = [IO.File]::ReadAllText($trace.Location)
    [IO.File]::Delete($trace.Location)
}
if ($diagnostics -notmatch 'cleanup card=1.*PXI1Slot1.*ReleaseAcquisition') {
    throw 'Cleanup exception did not identify the card and failed operation in its trace.'
}
# A stopped clock makes the last polling interval deterministic even on a busy CI host.
$round.TriggerClock = [Diagnostics.Stopwatch]::new()
$delay = $hardware.GetMethod('TriggerPollDelay',$private)
foreach ($case in @(@(100,20,20),@(4,20,3),@(4,5,3),@(1,20,0),@(0,20,20))) {
    $round.TriggerDeadlineMilliseconds = $case[0]
    $wait = $delay.Invoke($null,@($round,$case[1]))
    if ($wait -lt 0 -or $wait -gt $case[2] -or ($case[0] -in 0,100 -and $wait -ne 20)) {
        throw "Unexpected wait $wait with deadline $($case[0]) and interval $($case[1])."
    }
}
Write-Output 'SDK OPTIMIZATION OK (retry buffer, isolated cleanup, final trigger polling interval)'
