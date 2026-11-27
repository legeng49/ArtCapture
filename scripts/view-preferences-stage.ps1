param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
# A private HKCU for this process keeps both test seeds and application writes away from operator settings.
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class PrivateHive {
    [DllImport("advapi32.dll")] public static extern int RegOverridePredefKey(IntPtr key, IntPtr replacement);
}
'@
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$keyName='Software\ArtCapture-Regression-'+[guid]::NewGuid().ToString('N')
$hive=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($keyName)
$hkcu=[IntPtr](-2147483647)
function New-View {
    $req=[Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'),$true)
    $req.Simulate=$true; $req.Cards=4; $req.SimStepMs=15; $req.SimLastMs=50
    $session=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($req))
    return ,([Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session)))
}
function Field($name){,$form.GetType().GetField($name,'Instance,NonPublic').GetValue($form)}
function Press($button){$button.GetType().GetMethod('OnClick',[Reflection.BindingFlags]'Instance,NonPublic').Invoke($button,@([EventArgs]::Empty))}
function Move-Sidebar([int]$width) {
    $form.StartPosition='Manual'; $form.Location=[Drawing.Point]::new(-4000,0); $form.ShowInTaskbar=$false
    $form.ClientSize=[Drawing.Size]::new(1680,900); $form.Show()
    (Field 'startButton').PerformClick()
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $divider=Field 'sidebarDivider'
    while(!$divider.Visible) {
        [Windows.Forms.Application]::DoEvents()
        if($clock.Elapsed.TotalSeconds -gt 10){throw '等待偏好测试的波形侧栏超时'}
        Start-Sleep -Milliseconds 10
    }
    $move=[int][Math]::Round($width*$form.DeviceDpi/96.0)-(Field 'workScroll').Width
    foreach($event in 'MouseDown','MouseMove','MouseUp'){
        $x=if($event -eq 'MouseMove'){2+$move}else{2}
        $mouse=[Windows.Forms.MouseEventArgs]::new('Left',1,$x,10,0)
        [Windows.Forms.Control].GetMethod("On$event",[Reflection.BindingFlags]'Instance,NonPublic').Invoke($divider,@($mouse))
    }
}
function Reset-Sidebar {
    $mouse=[Windows.Forms.MouseEventArgs]::new('Left',2,2,10,0)
    [Windows.Forms.Control].GetMethod('OnMouseDoubleClick',[Reflection.BindingFlags]'Instance,NonPublic').Invoke((Field 'sidebarDivider'),@($mouse))
}
function Switch-View {
    Press (Field 'themeButton')
    Press (Field 'linkCardEdits')
    foreach($id in 'verticalAxis','xAxis','triggerLines'){Press $form.Controls.Find($id,$true)[0]}
}
function State {
    $dark=$asm.GetType('ArtCapture.UiTheme').GetField('Current').GetValue($null).IsDark
    "$dark/$(Field 'axisMode')/$(Field 'timeAxis')/$(Field 'triggerLines')/$((Field 'linkCardEdits').Checked)"
}
function ButtonFill($button){
    $image=New-Object Drawing.Bitmap $button.Width,$button.Height
    try{$button.DrawToBitmap($image,$button.ClientRectangle);$image.GetPixel(7,6).ToArgb()}finally{$image.Dispose()}
}
function Assert-LinkedBorder([bool]$enabled){
    $section=Field 'cardsPanel'
    if($section.AccentBorder -ne $enabled){throw "采集卡边框状态应为 $enabled"}
    $palette=$asm.GetType('ArtCapture.UiTheme').GetField('Current').GetValue($null)
    $color=if($enabled){$palette.Primary}else{$palette.Border}
    $image=[Drawing.Bitmap]::new($section.Width,$section.Height)
    try {
        $section.DrawToBitmap($image,$section.ClientRectangle)
        $midX=[int]($image.Width/2)
        $midY=[int]($image.Height/2)
        $edges=@($image.GetPixel($midX,0),$image.GetPixel($image.Width-1,$midY),
                 $image.GetPixel($midX,$image.Height-1),$image.GetPixel(0,$midY))
        if(@($edges | Where-Object { $_.ToArgb() -ne $color.ToArgb() }).Count){
            $actual=($edges | ForEach-Object Name) -join '/'
            throw "采集卡四边颜色与主题不符，联动=$enabled，深色=$($palette.IsDark)，期望=$($color.Name)，上/右/下/左=$actual"
        }
    } finally {$image.Dispose()}
}
$guards='ARTCAPTURE_SHELL_REPORT','ARTCAPTURE_EXPORT_DIR','ARTCAPTURE_PNG_EXPORT_PATH','ARTCAPTURE_NO_PREFS'
try {
    if([PrivateHive]::RegOverridePredefKey($hkcu,$hive.Handle.DangerousGetHandle()) -ne 0){throw '无法隔离测试用 HKCU'}
    foreach($guard in $guards){[Environment]::SetEnvironmentVariable($guard,$null)}
    $form=New-View
    try {
        $links=@($form.Controls.Find('linkCardEdits',$true))
        if($links.Count -ne 1 -or $links[0].Checked){throw '新用户的「联动同改」按钮缺失或没有默认关闭'}
        $bar=Field 'compareBar'
        $groups=@($bar.Controls | Where-Object {$_.Name -like 'compareDivider*'})
        $hasGroups=($groups.Count -eq 3 -and @($groups | Where-Object Width -ne 1).Count -eq 0)
        if($hasGroups){
            foreach($index in 1,4,8){if($bar.Controls[$index].Name -notlike 'compareDivider*'){throw '对比工具条分组顺序错误'}}
            foreach($dark in $false,$true){
                if($dark){Press (Field 'themeButton')}
                Press $links[0]
                if((Field 'actionNote').Text -ne '已开启全部 4 张卡联动同改：修改任一卡的量程或触发设置将实时同步。'){throw '四卡开启提示错误'}
                Assert-LinkedBorder $true
                Press $links[0]
                if((Field 'actionNote').Text -ne '已关闭联动同改，各卡恢复独立设置。'){throw '四卡关闭提示错误'}
                Assert-LinkedBorder $false
                $t=$asm.GetType('ArtCapture.UiTheme').GetField('Current').GetValue($null)
                $toggle=$bar.Controls['linkZoom']
                if((ButtonFill $toggle) -ne $t.InfoSoft.ToArgb()){throw '选中按钮底色错误'}
                Press $toggle
                if((ButtonFill $toggle) -ne $bar.BackColor.ToArgb()){throw '未选中按钮未透出工具条底色'}
                Press $toggle
                Press $bar.Controls['compareView']
                if($toggle.Enabled -or (ButtonFill $toggle) -ne $t.SubHeaderBack.ToArgb()){throw '叠加模式禁用态底色错误'}
                Press $bar.Controls['compareView']
            }
            Press (Field 'themeButton')
        }
        Switch-View
        Move-Sidebar 432
    } finally {$form.Dispose()}
    $form=New-View
    try {
        $restored=(State) -eq 'True/1/True/False/True'; Assert-LinkedBorder $true
        if ((Field 'manualSidebarWidth') -ne 432) {throw '侧栏拖动宽度在重启后未恢复'}
    }finally{$form.Dispose()}
    if(-not $restored -or -not $hasGroups){throw "视图偏好恢复=$restored，四组分隔=$hasGroups"}
    foreach($guard in $guards){
        [Environment]::SetEnvironmentVariable($guard,'1')
        $form=New-View
        try {
            if((State) -ne 'False/0/False/True/False'){throw "$guard 仍读取偏好"}
            if($null -ne (Field 'manualSidebarWidth')){throw "$guard 仍读取侧栏宽度"}
            Assert-LinkedBorder $false
            Press (Field 'linkCardEdits')
            Press (Field 'linkCardEdits')
            Press $form.Controls.Find('verticalAxis',$true)[0]
            Press $form.Controls.Find('verticalAxis',$true)[0]
            Move-Sidebar 388
            Reset-Sidebar
        } finally {$form.Dispose()}
        [Environment]::SetEnvironmentVariable($guard,$null)
        $form=New-View
        try{
            if((State) -ne 'True/1/True/False/True' -or (Field 'manualSidebarWidth') -ne 432){throw "$guard 改写了偏好"}
        }finally{$form.Dispose()}
    }
    $form=New-View
    try { Reset-Sidebar } finally {$form.Dispose()}
    $prefKey=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\ArtCapture')
    try {if($prefKey.GetValueNames() -contains 'SidebarWidth'){throw '双击分隔条后 SidebarWidth 仍存在'}}finally{$prefKey.Dispose()}
    $form=New-View
    try {if($null -ne (Field 'manualSidebarWidth')){throw '清除侧栏宽度后重启没有恢复默认'}}finally{$form.Dispose()}
    'PREFERENCES AND COMPARE GROUPS OK'
} finally {
    [void][PrivateHive]::RegOverridePredefKey($hkcu,[IntPtr]::Zero)
    $hive.Dispose()
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($keyName)
}
