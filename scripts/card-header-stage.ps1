# Use the visible settings page, or the acquired fixture with its sidebar open.
function Assert-CardHeader($window) {
    $panel = Field $window cardsPanel
    $link = $panel.Controls['linkCardEdits']
    $sync = $panel.Controls['syncCards']
    if (!$link -or !$sync) {throw '采集卡顶栏缺少联动同改或整卡同步按钮'}
    $scale = $window.DeviceDpi / 96
    $wantText = if ($panel.Width -lt [Math]::Round(420 * $scale)) {'同步到全部'} else {'同步第1卡参数到全部'}
    $enabled = ((Field $window rows).Count -ge 2) -and !(Field $window rounds).CanEndWait
    if ($link.Text -ne '联动同改' -or $link.Role.ToString() -ne 'Toggle' -or $sync.Text -ne $wantText) {throw '卡设置顶栏开关或同步按钮标题错误'}
    if ($link.Enabled -ne $enabled -or $sync.Enabled -ne $enabled) {throw '卡设置顶栏启用态错误'}
    $heading = $window.GetType().Assembly.GetType('ArtCapture.UiTheme').GetField('Heading').GetValue($null)
    $titleRight = 10 + [Windows.Forms.TextRenderer]::MeasureText($panel.Text, $heading).Width
    if ($link.Left -le $titleRight -or $link.Right -ge $sync.Left -or $sync.Right -gt $panel.ClientSize.Width -or
        $link.Top -ne $sync.Top -or $link.Height -ne $sync.Height -or $sync.Bottom -gt (Field $window cardFlow).Top) {
        throw "采集卡标题、按钮或卡设置行重叠/越界，面板宽 $($panel.Width)"
    }
    foreach ($b in $link,$sync) {
        if ($b.Width -lt [Windows.Forms.TextRenderer]::MeasureText($b.Text,$b.Font).Width) {throw "卡设置按钮文字裁切 $($b.Text)"}
    }
}

function Test-CardHeaderSizes($window) {
    $oldSize = $window.ClientSize
    $field = $window.GetType().GetField('showSidebar',[Reflection.BindingFlags]'Instance,NonPublic')
    $oldValue = $field.GetValue($window)
    try {
        $field.SetValue($window,$true)
        foreach ($w in 550,1440,1680) {
            $h = if ($w -eq 550) {490} elseif ($w -eq 1440) {860} else {900}
            $window.ClientSize = [Drawing.Size]::new($w,$h)
            Call $window LayoutWorkBody @()
            Pump
            Assert-CardHeader $window
        }
    } finally {
        $field.SetValue($window,$oldValue)
        $window.ClientSize = $oldSize
        Call $window LayoutWorkBody @()
        Pump
    }
}
