param([string]$Exe = (Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'))
$ErrorActionPreference = 'Stop'
$env:ARTCAPTURE_NO_PREFS = '1'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Exe))
$flags = [Reflection.BindingFlags]'NonPublic,Instance'
function Field($obj,$name) { ,$obj.GetType().GetField($name,$flags).GetValue($obj) }
function Require($ok,$message) { if (!$ok) { throw $message } }
function PillDot($control) {
    $bmp = [Drawing.Bitmap]::new($control.Width,$control.Height)
    try {
        $control.DrawToBitmap($bmp,$control.ClientRectangle)
        $bmp.GetPixel(9,[int][Math]::Floor($bmp.Height/2)).ToArgb()
    } finally { $bmp.Dispose() }
}
function Ink($control,$color,[int]$left = 5) {
    $bmp = [Drawing.Bitmap]::new($control.Width,$control.Height)
    try {
        $control.DrawToBitmap($bmp,$control.ClientRectangle)
        for ($x=$left; $x -lt $bmp.Width-4; $x++) {
            for ($y=4; $y -lt $bmp.Height-4; $y++) {
                $pixel = $bmp.GetPixel($x,$y)
                if ([Math]::Abs([int]$pixel.R-$color.R) + [Math]::Abs([int]$pixel.G-$color.G) +
                    [Math]::Abs([int]$pixel.B-$color.B) -lt 12) { return $true }
            }
        }
        return $false
    } finally { $bmp.Dispose() }
}
function Luminance($color) {
    $channels = @($color.R,$color.G,$color.B) | ForEach-Object {
        $value = $_/255.0
        if ($value -le .04045) { $value/12.92 } else { [Math]::Pow(($value+.055)/1.055,2.4) }
    }
    .2126*$channels[0]+.7152*$channels[1]+.0722*$channels[2]
}
$req = [Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'),$true)
$req.Simulate=$true
$req.Cards=5
$session=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($req))
$form=[Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session))
try {
    $null=$form.Handle
    $row=(Field $form rows)[1]
    $box=$form.Controls.Find('participateCard2',$true)[0]
    $title=Field $row titleLabel
    $source=Field $row sourceBox
    $threshold=Field $row thresholdBox
    $mode=Field $form modeCombo
    $link=Field $form linkCardEdits
    $channel=$form.Controls.Find('channel2',$true)[0]
    foreach ($modeName in 'Light','Dark') {
        $asm.GetType('ArtCapture.UiTheme').GetMethod('Select').Invoke($null,@([Enum]::Parse($asm.GetType('ArtCapture.ThemeMode'),$modeName)))
        $t=$asm.GetType('ArtCapture.UiTheme').GetField('Current').GetValue($null)
        $mode.SelectedIndex=0
        $box.Checked=$false
        Require ((PillDot $box) -eq $t.TextMuted.ToArgb()) "$modeName 参与关闭时应显示与 CH 相同的灰色圆点"
        Require ($box.Enabled -and $box.ForeColor -ne $t.TextPrimary) "$modeName 排除的卡参与勾选仍为活动文字色"
        Require ($title.ForeColor -eq $t.TextInactive -and (Ink $box $t.TextInactive 20)) "$modeName 退出本轮的卡号或参与文字未置灰"
        foreach ($gray in $t.TextInactive,$t.TextDisabled) {
            $a=Luminance $gray
            $b=Luminance $t.SurfaceBack
            Require (([Math]::Max($a,$b)+.05)/([Math]::Min($a,$b)+.05) -ge 4.5) "$modeName 灰色文字对比度低"
        }
        Require ($t.TextInactive -ne $t.TextDisabled) "$modeName 关闭与不可编辑共用同一字色"
        Require ((Ink $link $t.TextInactive) -and (Ink $channel $t.TextInactive 18)) "$modeName 未开启的联动按钮或通道标签未置灰"
        $row.SetParticipationEditable($false)
        Require (!$box.Enabled -and (Ink $box $t.TextDisabled 20)) "$modeName 锁定的参与勾选未使用禁用字色"
        $row.SetParticipationEditable($true)
        $box.Checked=$true
        Require ((PillDot $box) -eq $t.Channels[0].ToArgb()) "$modeName 参与开启时应显示与 CH 相同的着色圆点"
        Require ($box.AccessibilityObject.Role -eq [Windows.Forms.AccessibleRole]::CheckButton -and $box.TabStop) "$modeName 参与按钮没有保留可访问的开关角色或键盘焦点"
        $space=[Windows.Forms.KeyEventArgs]::new([Windows.Forms.Keys]::Space)
        $null=$box.GetType().GetMethod('OnKeyDown',$flags).Invoke($box,@($space))
        $null=$box.GetType().GetMethod('OnKeyUp',$flags).Invoke($box,@($space))
        Require (!$box.Checked -and !$row.Participating) "$modeName 空格没有切换参与采集"
        $box.AccessibilityObject.DoDefaultAction()
        Require ($box.Checked -and $row.Participating) "$modeName 无障碍开关没有恢复参与采集"
        Require ($title.ForeColor -eq $t.TextPrimary -and $box.ForeColor -eq $t.TextPrimary) "$modeName 勾回卡后文字未恢复"
        $source.SelectedIndex=1
        Require (!$threshold.Enabled -and $threshold.Parent.Controls[0].ForeColor -eq $t.TextDisabled -and
            $threshold.ForeColor -eq $t.TextDisabled) "$modeName PFI 模式的阈值与其标题未置灰"
        $edit=$threshold.Controls | Where-Object { $_ -is [Windows.Forms.TextBox] } | Select-Object -First 1
        Require ($null -ne $edit -and (Ink $edit $t.TextDisabled 0)) "$modeName 禁用数值控件实际文字未使用主题灰色"
        $source.SelectedIndex=0
        Require ($threshold.Enabled -and $threshold.Parent.Controls[0].ForeColor -eq $t.TextPrimary) "$modeName 切回模拟边沿后阈值标题未恢复"
        $mode.SelectedIndex=2
        Require (!$source.Enabled -and $source.ForeColor -eq $t.TextDisabled -and $source.Parent.Controls[0].ForeColor -eq $t.TextDisabled) "$modeName 从卡的触发编辑器/标题未置灰"
        $mode.SelectedIndex=0
    }
    'DISABLED APPEARANCE OK light/dark, card participation, toggles, channel and mode-dependent editors'
} finally { $form.Dispose() }
