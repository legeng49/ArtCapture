param([string]$Exe=(Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'))
$ErrorActionPreference='Stop'
$env:ARTCAPTURE_NO_PREFS='1'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$assembly=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Exe))
$theme=$assembly.GetType('ArtCapture.UiTheme')
foreach($entry in @{Heading=11.5;Toolbar=10.5;Body=10.5;CardTitle=10.5;WaveTitle=10.5;Mono=10;MonoLarge=10.5;MonoCompact=9.5;Sidebar=9.5;Hint=9;ToolSmall=9.5}.GetEnumerator()){
    if($theme.GetField($entry.Key).GetValue($null).SizeInPoints -ne $entry.Value){throw "字号不符 $($entry.Key)"}
}
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
function Field($object,$name){,$object.GetType().GetField($name,$flags).GetValue($object)}
function Px([int]$logical){[int][Math]::Floor(($logical*$form.DeviceDpi+48)/96)}
function Rect($c){[Drawing.Rectangle]::new($form.PointToClient($c.Parent.PointToScreen($c.Location)),$c.Size)}
function Check($ok,[string]$message){if(!$ok){throw $message}}
function Touch($c){$null=$c.Handle;foreach($child in $c.Controls){Touch $child}}
$request=[Activator]::CreateInstance($assembly.GetType('ArtCapture.LaunchRequest'),$true)
$request.Simulate=$true
$request.Cards=5
$session=$assembly.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($request))
$form=[Activator]::CreateInstance($assembly.GetType('ArtCapture.MainForm'),@($session))
try {
    # Native control metrics can be measured without making a test window foreground.
    Touch $form
    $form.ClientSize=[Drawing.Size]::new((Px 1200),(Px 700))
    $banner=Field $form banner
    $bitmap=[Drawing.Bitmap]::new($banner.Width,$banner.Height)
    try{
        $banner.DrawToBitmap($bitmap,[Drawing.Rectangle]::new(0,0,$bitmap.Width,$bitmap.Height))
        $current=$theme.GetField('Current').GetValue($null)
        Check ($bitmap.GetPixel((Px 2),[int]($bitmap.Height/2)).ToArgb() -eq $current.Primary.ToArgb()) '横幅主题强调条未显示'
    }finally{$bitmap.Dispose()}
    $mode=Rect (Field $form modeCombo)
    foreach($name in 'settingsButton','sourceBadge','targetCombo','startButton','endButton','saveButton','themeButton','fullscreenButton'){
        $rect=Rect (Field $form $name)
        Check ($rect.Top -eq $mode.Top -and $rect.Height -eq $mode.Height) "顶栏 $name 未对齐 $rect / $mode"
    }
    $save=Field $form saveButton
    $graphics=$save.CreateGraphics()
    try {
        $ink=[Windows.Forms.TextRenderer]::MeasureText($graphics,$save.Text,$save.Font,[Drawing.Size]::Empty,[Windows.Forms.TextFormatFlags]'NoPadding,SingleLine')
        Check ($ink.Width + (Px 24) -le $save.Width) '保存全部缺少数字徽章空间'
    }finally{$graphics.Dispose()}
    $rate=Field $form sampleRate
    $duration=(Field $form totalDurationBox).Parent
    $editors=@(foreach($name in 'sampleRateUnit','totalPoints','preTrigger','triggerWait'){Field $form $name})
    $editors+=$duration
    foreach($edit in $editors){
        $rect=Rect $edit
        Check ($rect.Height -eq $rate.Height -and $rect.Top -eq (Rect $rate).Top) "全宽参数框行高不一致 $($edit.Name)"
        Check ($edit.Bottom -le $edit.Parent.ClientSize.Height) "字段底边裁切 $($edit.Name)"
    }
    $buttons=@(Field $form presetButton; Field $form linkCardEdits; Field $form syncCards)
    $buttons+=@( (Field $form commonPanel).Controls | Where-Object {$_.Name -like 'channelMode*'})
    Check ($buttons.Count -eq 6) '找不到全部六个区块标题按钮'
    foreach($button in $buttons){Check ($button.Height -eq (Px 24)) "区块按钮未使用 24 逻辑像素 $($button.Text)"}
    $common=Field $form commonPanel
    $plan=Field $form presetButton
    $heading=$theme.GetField('Heading').GetValue($null)
    $titleWidth=[Windows.Forms.TextRenderer]::MeasureText($common.Text,$heading).Width
    Check ($plan.Left -ge (Px 10) + $titleWidth) '方案按钮遮挡公共设置标题'
    $rows=Field $form rows
    $row=$rows[1]
    function Luminance($color) {
        $linear = @(foreach ($component in $color.R,$color.G,$color.B) {
            $v = $component / 255.0
            if ($v -le 0.04045) { $v / 12.92 } else { [Math]::Pow(($v + 0.055) / 1.055, 2.4) }
        })
        0.2126 * $linear[0] + 0.7152 * $linear[1] + 0.0722 * $linear[2]
    }
    $modeType=$assembly.GetType('ArtCapture.ThemeMode')
    $participation=Field $row participation
    foreach($themeName in 'Dark','Light'){
        $theme.GetMethod('Select').Invoke($null,@([Enum]::Parse($modeType,$themeName)))
        $palette=$theme.GetField('Current').GetValue($null)
        foreach($active in $false,$true){
            $participation.Checked=$active
            $normal=$row.BackColor
            [Windows.Forms.Control].GetMethod('OnMouseEnter',$flags).Invoke($row,@([EventArgs]::Empty))
            $bg=$row.BackColor
            $fg=(Field $row titleLabel).ForeColor
            $l1=Luminance $bg; $l2=Luminance $fg
            $contrast=([Math]::Max($l1,$l2)+0.05)/([Math]::Min($l1,$l2)+0.05)
            Check ($bg.ToArgb() -ne $palette.Hover.ToArgb() -and $contrast -ge 4.5) "$themeName 参与=$active 悬停色或文字对比度异常 $bg $contrast"
            Check ($bg -eq (Field $row top).BackColor -and $bg -eq (Field $row bottom).BackColor) "$themeName 悬停子面板颜色割裂"
            foreach($band in (Field $row top),(Field $row bottom)){
                foreach($group in $band.Controls){
                    if($group -is [Windows.Forms.FlowLayoutPanel]){Check ($group.BackColor -eq $bg) "$themeName 字段分组悬停底色未跟随卡行"}
                }
            }
            if($active){Check ($bg -ne $normal) "$themeName 参与卡缺少悬停反馈"}
            else{Check ($bg -eq $normal) "$themeName 未参与卡悬停跳色"}
            [Windows.Forms.Control].GetMethod('OnMouseLeave',$flags).Invoke($row,@([EventArgs]::Empty))
            Check ($row.BackColor -eq $normal -and (Field $row top).BackColor -eq $normal -and (Field $row bottom).BackColor -eq $normal) "$themeName 移出未恢复"
            "HOVER $themeName active=$active contrast=$([Math]::Round($contrast,2))"
        }
    }
    $range=Field $row rangeBox
    $range.SelectedItem='±10 V'
    $model=Field $row modelBox
    foreach($name in 'modelBox','rangeBox','sourceBox','channelBox','edgeBox','thresholdBox'){
        $edit=Field $row $name
        $r=Rect $edit
        Check ($r.Top -eq (Rect $model).Top -and $r.Height -eq $rate.Height) "全宽卡行字段 $name 未对齐"
        if($edit -is [Windows.Forms.ComboBox]){
            $graphics=$edit.CreateGraphics()
            try{
                $ink=[Windows.Forms.TextRenderer]::MeasureText($graphics,$edit.Text,$edit.Font,[Drawing.Size]::Empty,[Windows.Forms.TextFormatFlags]'NoPadding,SingleLine')
                Check ($edit.Width -ge $ink.Width+[Windows.Forms.SystemInformation]::VerticalScrollBarWidth+(Px 4)+1) "下拉箭头遮住 $($edit.Text) 框宽=$($edit.Width) 文字=$($ink.Width) 箭头=$([Windows.Forms.SystemInformation]::VerticalScrollBarWidth)"
            }finally{$graphics.Dispose()}
        }
    }
    # 316 logical pixels includes sidebar scrollbar and the card-flow insets.
    $width=(Px 316)-[Windows.Forms.SystemInformation]::VerticalScrollBarWidth-2
    $null=$form.GetType().GetMethod('LayoutSettings',$flags).Invoke($form,@($width))
    Check ($plan.Left -ge (Px 10) + $titleWidth) '316 侧栏方案按钮遮挡公共设置标题'
    $unit=Field $form sampleRateUnit
    $unit.SelectedItem='Hz'
    $right=(Rect $unit).Right
    foreach($edit in $editors){Check ((Rect $edit).Right -eq $right) "316 侧栏参数右边缘错位 $($edit.Name)"}
    $lines=@(foreach($name in 'modelBox','rangeBox','sourceBox','channelBox','edgeBox','thresholdBox','participation'){
        (Rect (Field $row $name)).Top
    }) | Sort-Object -Unique
    $lineCount=0;$prev=-1000
    foreach($top in $lines){if($top-$prev -gt $row.Font.Height/2){$lineCount++;$prev=$top}}
    Check ($lineCount -le 4) "316 侧栏卡行占用 $lineCount 行"
    "SETTINGS PROPORTIONS OK DPI=$($form.DeviceDpi) toolbar=$($mode.Height) inputs=$($rate.Height) section=$((Field $form syncCards).Height) sidebarLines=$lineCount"
}finally{$form.Dispose()}
