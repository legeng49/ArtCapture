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
    Check ($preset.Cards[0].InvertedChannels -eq 0) 'Default polarity mask is not empty'
    $preset.Cards[0].InvertedChannels=2
    $store.Save('bench',$preset)
    $store.SaveLast($preset)
    # Separate reader, proving the JSON round trip.
    $store=$storeType.GetConstructor(@([string])).Invoke(@([string]$path))
    Check ($store.Load('bench').Cards[0].InvertedChannels -eq 2 -and $store.Load('bench').Cards[1].InvertedChannels -eq 0) 'Polarity persistence or missing optional field'
    (Field $form totalPoints).Value=7000
    (Field $rows[3] thresholdBox).Value=140
    (Field $rows[4] participation).Checked=$true
    (Field $form targetCombo).SelectedIndex=0
    (Field $form linkCardEdits).Checked=$true
    $originalOrder=@($rows | ForEach-Object DeviceId)
    $card4=$rows[3]
    $card5=$rows[4]
    [array]::Reverse($preset.Cards)
    $reverseOrder=@($preset.Cards | ForEach-Object DeviceId)
    $legacy=[IO.File]::ReadAllText($path) -replace '"Channels":1','"Channels":5'
    [IO.File]::WriteAllText($path,$legacy)
    Check ($store.Load('bench').Channels -eq 15 -and $store.LoadLast().Channels -eq 15) 'Old mask 0x05 did not migrate to 0x0F'
    Invoke $form ApplyPreset @($preset)
    Check ((($rows | ForEach-Object DeviceId) -join ',') -eq ($reverseOrder -join ',')) 'Restored card order was incorrect'
    Check (((Field $form totalPoints).Value -eq 6400) -and ((Field $card4 thresholdBox).Value -eq 285) -and !$card5.Participating -and ((Invoke $form SelectedDeviceId) -eq $card4.DeviceId)) 'Preset restore changed identities or lost the master'
    Invoke $form ApplyPreset @($store.Load('bench'))
    Check ((($rows | ForEach-Object DeviceId) -join ',') -eq ($originalOrder -join ',') -and (Invoke $form CheckedChannelMask) -eq 15) 'Legacy preset did not restore the card order and SDK channel mode'
    Check ($store.Load('bench').Points -eq 6400 -and $store.LoadLast().Points -eq 6400) 'Named/last preset JSON did not round trip'
    Check ((Invoke $form DeviceInversions @([string]$originalOrder[0])) -eq 2) 'Applying a preset did not restore channel polarity'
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
        (Field $form totalPoints).Value=8200
        Invoke $form SaveLastPresetNow
        Check ($store.LoadLast().Points -eq 8200 -and $store.LoadLast().Channels -eq 15 -and
            (($store.LoadLast().Cards | ForEach-Object DeviceId) -join ',') -eq ($originalOrder -join ',')) 'Update preparation did not flush fresh settings and card order'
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
