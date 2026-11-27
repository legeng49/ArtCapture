param([string]$Exe=(Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),[switch]$Hidden)
$ErrorActionPreference='Stop'
$env:ARTCAPTURE_NO_PREFS='1'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$flags=[Reflection.BindingFlags]'Instance,NonPublic,Public'
function Field($obj,$name){ ,$obj.GetType().GetField($name,$flags).GetValue($obj) }
function Invoke($obj,$name,[object[]]$arg=@()){ $obj.GetType().GetMethod($name,$flags).Invoke($obj,$arg) }
function Check($ok,$msg){if(!$ok){throw $msg}}
$request=[Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'),$true)
$request.Simulate=$true; $request.Cards=5
$session=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($request))
$form=[Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session))
$dir=Join-Path ([IO.Path]::GetTempPath()) ('artcapture-preset-'+[Guid]::NewGuid().ToString('N'))
$path=Join-Path $dir 'presets.json'
try {
    if(!$Hidden){$form.Show();[Windows.Forms.Application]::DoEvents()}
    $button=$form.Controls.Find('presetMenu',$true)
    Check ($button.Count -eq 1) 'Missing named-preset menu in common settings'
    $rows=Field $form rows
    $menu=$rows[3].ContextMenuStrip
    $menu.Items['onlyThisCard'].PerformClick()
    Check ((@($rows | Where-Object Participating).Count -eq 1) -and $rows[3].Participating -and $rows[3].Index -eq 4) 'Only-this-card did not preserve card identity'
    $menu.Items['participateAll'].PerformClick()
    Check (@($rows | Where-Object Participating).Count -eq 5) 'All-card context command failed'
    (Field $rows[3] rangeBox).SelectedItem='±10 V'; (Field $rows[3] thresholdBox).Value=285
    $menu.Items['copyCardSettings'].PerformClick()
    Check (((Field $rows[1] thresholdBox).Value -eq 285) -and ((Field $rows[0] thresholdBox).Value -eq 0)) 'Copy command failed to skip incompatible ranges'
    (Field $form modeCombo).SelectedIndex=2
    (Field $form targetCombo).SelectedIndex=3
    (Field $rows[4] participation).Checked=$false
    (Field $form totalPoints).Value=6400
    $preset=Invoke $form CapturePreset
    $storeType=$asm.GetType('ArtCapture.PresetStore',$true)
    $store=$storeType.GetConstructor(@([string])).Invoke(@([string]$path))
    $store.Save('bench',$preset)
    $store.SaveLast($preset)
    # Separate reader, proving the JSON round trip.
    $store=$storeType.GetConstructor(@([string])).Invoke(@([string]$path))
    (Field $form totalPoints).Value=7000
    (Field $rows[3] thresholdBox).Value=140
    (Field $rows[4] participation).Checked=$true
    (Field $form targetCombo).SelectedIndex=0
    (Field $form linkCardEdits).Checked=$true
    [array]::Reverse($preset.Cards)
    Invoke $form ApplyPreset @($preset)
    Check (((Field $form totalPoints).Value -eq 6400) -and ((Field $rows[3] thresholdBox).Value -eq 285) -and ((Field $rows[0] thresholdBox).Value -eq 0) -and !$rows[4].Participating -and ((Field $form targetCombo).SelectedIndex -eq 3)) 'Preset restore changed identities, lost the master, or propagated linked fields'
    Check ($store.Load('bench').Points -eq 6400 -and $store.LoadLast().Points -eq 6400) 'Named/last preset JSON did not round trip'
    (Field $form linkCardEdits).Checked=$false
    (Field $rows[3] modelBox).SelectedIndex=0
    (Field $rows[3] thresholdBox).Value=85
    Invoke $form ApplyPreset @($store.Load('bench'))
    Check ((Field $rows[3] thresholdBox).Value -eq 85) 'Unconfirmed model was configured prematurely'
    (Field $rows[3] modelBox).SelectedIndex=2
    Check ((Field $rows[3] thresholdBox).Value -eq 285) 'Manual confirmation failed to restore waiting card settings'
    $partial=$store.Load('bench')
    $absent=$partial.Cards[4].DeviceId
    $unknown=$partial.Cards[1].DeviceId
    $partial.Cards=$partial.Cards[0..3]
    $partial.Cards[1].Model='unknown';$partial.Cards[1].Range=''
    $store.SaveLast($partial)
    $restored=$store.LoadLast()
    Check ($restored.Cards.Count -eq 5 -and ($restored.Cards | Where-Object DeviceId -eq $absent).Participating -eq $false -and ($restored.Cards | Where-Object DeviceId -eq $unknown).Model -eq 'PXIe8586-D0') 'Partial detection discarded prior settings for missing or unidentified cards'
    $store.Delete('bench')
    Check (@($store.Names()).Count -eq 0 -and $store.LoadLast().Points -eq 6400) 'Deleting named preset affected last settings'
    Check ($null -eq (Field (Field $form presetStore) path)) 'Automated/simulated form accessed real preset storage'
    foreach($w in 316,340){
        $rows[0].SetRunText('第1轮 读取完成')
        $rows[0].FitWidth($w)
        $slot=Field $rows[0] slotInfo; $status=Field $rows[0] status; $part=Field $rows[0] participation
        Check ($slot.Top -lt $part.Bottom -and $status.Top -ge $part.Bottom -and $status.Width -ge $status.PreferredSize.Width) "Sidebar slot/state clipped at $w"
    }
    $form.GetType().GetField('detectingCards',$flags).SetValue($form,$true)
    $menu.Items['onlyThisCard'].PerformClick()
    Check (@($rows | Where-Object Participating).Count -eq 4) 'Active hardware discovery allowed setting changes'
    $form.GetType().GetField('detectingCards',$flags).SetValue($form,$false)
    # Exercise the real-session restore/close hooks against our private file. Never start acquisition.
    $form.GetType().GetField('presetStore',$flags).SetValue($form,$store)
    (Field $form totalPoints).Value=8999
    Invoke $form RestoreLastPreset
    Check ((Field $form totalPoints).Value -eq 8999) 'Simulated form automatically restored a physical-session preset'
    $session.Simulated=$false
    Invoke $form RestoreLastPreset
    Check ((Field $form totalPoints).Value -eq 8999) 'NO_PREFS permitted automatic restore'
    $guardNames=@('ARTCAPTURE_NO_PREFS','ARTCAPTURE_SHELL_REPORT','ARTCAPTURE_EXPORT_DIR','ARTCAPTURE_PNG_EXPORT_PATH')
    $guards=@{}
    try {
        foreach($key in $guardNames){
            $guards[$key]=[Environment]::GetEnvironmentVariable($key)
            [Environment]::SetEnvironmentVariable($key,$null)
        }
        Invoke $form RestoreLastPreset
        Check ((Field $form totalPoints).Value -eq 6400) 'Physical-session restore did not apply the saved values'
        (Field $form totalPoints).Value=8600
        Invoke $form OnFormClosed @([Windows.Forms.FormClosedEventArgs]::new([Windows.Forms.CloseReason]::UserClosing))
        Check ($store.LoadLast().Points -eq 8600) 'Normal physical-session close did not save parameters'
    } finally {
        $session.Simulated=$true
        foreach($key in $guardNames){[Environment]::SetEnvironmentVariable($key,$guards[$key])}
    }
    'PRESET AND CARD MENU OK'
} finally {
    $form.Dispose()
    if(Test-Path -LiteralPath $path){Remove-Item -LiteralPath $path}
    if(Test-Path -LiteralPath $dir){[IO.Directory]::Delete($dir)}
}
