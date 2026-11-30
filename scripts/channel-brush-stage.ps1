# Verify the channel modes in both full-width and sidebar layouts.
function Test-ChannelBrush([bool]$sidebar) {
    $boxes = @(0..7 | ForEach-Object { $form.Controls.Find("channel$_",$true)[0] })
    $buttons = @(1,4,8 | ForEach-Object { $form.Controls.Find("channelMode$_",$true)[0] })
    function Assert-Mode([int]$count) {
        $actual = @($boxes | Where-Object Checked | ForEach-Object Name)
        $expected = (0..($count-1) | ForEach-Object { "channel$_" }) -join ','
        if (($actual -join ',') -ne $expected -or ($buttons | Where-Object Checked).Name -ne "channelMode$count") {
            throw "Invalid acquisition mode at sidebar=$sidebar : $($actual -join ',')"
        }
    }
    foreach ($i in 0..2) { $buttons[$i].PerformClick(); Assert-Mode (@(1,4,8)[$i]) }
    $boxes[0].Checked = $false; Assert-Mode 1
    $boxes[2].Checked = $true; Assert-Mode 4
    $boxes[7].Checked = $true; Assert-Mode 8
    $boxes[2].Checked = $false; Assert-Mode 4
    $buttons[0].PerformClick(); Assert-Mode 1
}
