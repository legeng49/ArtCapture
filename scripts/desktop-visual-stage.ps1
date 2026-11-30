param([string]$Exe=(Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),
      [string]$Output=(Join-Path $PSScriptRoot '..\build\desktop-visual'), [switch]$Analysis)
$ErrorActionPreference='Stop'
if (![Environment]::Is64BitProcess) { throw '请用 x64 Windows PowerShell 运行。' }
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type -Path (Join-Path $PSScriptRoot 'fixtures\VisualWindows.cs') -ReferencedAssemblies System.Drawing
Add-Type -AssemblyName Accessibility
Add-Type -ReferencedAssemblies Accessibility -TypeDefinition @'
using Accessibility;
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class VisualLegend {
    delegate bool ChildCallback(IntPtr child, IntPtr param);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr root, ChildCallback callback, IntPtr param);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr child, StringBuilder label, int length);
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr child, uint objectId, ref Guid id, out IAccessible item);
    public static bool Hide(IntPtr root, string expected) {
        bool found = false;
        EnumChildWindows(root, delegate(IntPtr child, IntPtr unused) {
            var label = new StringBuilder(32);
            GetWindowText(child, label, label.Capacity);
            if (label.ToString() != "CH3") return true;
            IAccessible item;
            Guid id = typeof(IAccessible).GUID;
            if (AccessibleObjectFromWindow(child, unchecked((uint)-4), ref id, out item) != 0 ||
                item == null || item.get_accName(0) != expected || (int)item.get_accRole(0) != 44)
                return true;
            const int Checked = 0x10;
            if (((int)item.get_accState(0) & Checked) != 0) item.accDoDefaultAction(0);
            found = ((int)item.get_accState(0) & Checked) == 0;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}
'@
$previous=[VisualWindows]::SetThreadDpiAwarenessContext([IntPtr](-4))
function Wait-For($predicate,[string]$label) {
    $sw=[Diagnostics.Stopwatch]::StartNew()
    do {
        $app.Refresh()
        if($app.HasExited){throw "采集程序已退出 $label"}
        if(& $predicate){return}
        Start-Sleep -Milliseconds 90
    }while($sw.Elapsed.TotalSeconds -lt 25)
    throw "等待界面超时 $label"
}
function Click-On($window,[string]$caption) { if(![VisualWindows]::Click($window,$caption)){throw "按钮不可用 $caption"} }
function Save-Shot($window,$name) {
    if(!$app.WaitForInputIdle(5000)){throw "等待绘图超时 $name"}
    Start-Sleep -Milliseconds 700
    $path=Join-Path $outputDir "$name.png"
    $waves=$name -in @('wave-sidebar','dark')
    Wait-For { [VisualWindows]::Capture($window,$path,$waves) } "实际桌面完成绘制 $name"
    $img=[Drawing.Image]::FromFile($path)
    try{Write-Output "$name  $($img.Width) × $($img.Height) px  DPI=$([VisualWindows]::GetDpiForWindow($window))"}finally{$img.Dispose()}
}
$app=$null
try{
    $outputDir=[IO.Directory]::CreateDirectory($Output).FullName
    $psi=New-Object Diagnostics.ProcessStartInfo
    $psi.FileName=(Resolve-Path -LiteralPath $Exe).Path
    $psi.WorkingDirectory=Split-Path $psi.FileName
    $psi.Arguments='--simulate --cards 5 --sim-step-ms 40 --sim-last-ms 200 --initial-n 6400 --initial-p 1000'
    $psi.UseShellExecute=$false
    $psi.EnvironmentVariables['ARTCAPTURE_NO_PREFS']='1'
    foreach($key in 'ARTCAPTURE_EXPORT_DIR','ARTCAPTURE_SHELL_REPORT','ARTCAPTURE_PNG_EXPORT_PATH'){$psi.EnvironmentVariables.Remove($key)}
    $app=[Diagnostics.Process]::Start($psi)
    Wait-For {$app.MainWindowHandle -ne [IntPtr]::Zero} '主窗口'
    $main=$app.MainWindowHandle;$scale=[VisualWindows]::GetDpiForWindow($main)/96.0
    $work=[Windows.Forms.Screen]::FromHandle($main).WorkingArea
    $w=[Math]::Min($work.Width,[int](1440*$scale));$h=[Math]::Min($work.Height,[int](900*$scale))
    [VisualWindows]::Position($main,$work.Left+[int](($work.Width-$w)/2),$work.Top+[int](($work.Height-$h)/2),$w,$h)
    Wait-For {[VisualWindows]::Child($main,'开始采集') -ne [IntPtr]::Zero} '设置页'
    Save-Shot $main 'settings-default-one'
    Click-On $main '4通道'
    Save-Shot $main 'settings-five'
    Click-On $main '深色主题'
    Wait-For {[VisualWindows]::Child($main,'浅色主题') -ne [IntPtr]::Zero} '深色设置'
    Save-Shot $main 'settings-dark'
    Click-On $main '浅色主题'
    Wait-For {[VisualWindows]::Child($main,'深色主题') -ne [IntPtr]::Zero} '浅色设置'
    Click-On $main '开始采集'
    Wait-For {([VisualWindows]::Child($main,'展开设置') -ne [IntPtr]::Zero) -or ([VisualWindows]::Child($main,'收起设置') -ne [IntPtr]::Zero)} '五卡波形'
    if([VisualWindows]::Child($main,'展开设置') -ne [IntPtr]::Zero){Click-On $main '展开设置'}
    Wait-For {[VisualWindows]::Child($main,'收起设置') -ne [IntPtr]::Zero} '波形与设置侧栏'
    # The simulator generates identical columns at this N. Hide CH3 on the waveform only
    # so the green CH2 pixels remain independently detectable in all five plots.
    foreach($card in 1..5){
        Wait-For { [VisualLegend]::Hide($main,"legend${card}CH3") } "CH3 legend for card $card"
    }
    Save-Shot $main 'wave-sidebar'
    Click-On $main '返回修改设置'
    Wait-For {[VisualWindows]::Child($main,'查看波形') -ne [IntPtr]::Zero} '全宽修改设置'
    Click-On $main '8通道'
    Save-Shot $main 'edit-settings-full'
    Click-On $main '← 返回波形'
    Wait-For {[VisualWindows]::Child($main,'展开设置') -ne [IntPtr]::Zero} '返回历史波形'
    Click-On $main '展开设置'
    Click-On $main '深色主题'
    Wait-For {[VisualWindows]::Child($main,'浅色主题') -ne [IntPtr]::Zero} '切换深色主题'
    Save-Shot $main 'dark'
    Click-On $main '浅色主题'
    Click-On $main '保存全部'
    Wait-For {[VisualWindows]::Dialog($app.Id,'选择本轮CSV目录') -ne [IntPtr]::Zero} '导出目录'
    $dialog=[VisualWindows]::Dialog($app.Id,'选择本轮CSV目录')
    Save-Shot $dialog 'export-directory'
    Click-On $dialog '取消'
    Wait-For {[VisualWindows]::Dialog($app.Id,'选择本轮CSV目录') -eq [IntPtr]::Zero} '关闭导出对话框'
    if($Analysis){
        Click-On $main '数据分析'
        Wait-For {[VisualWindows]::Child($main,'← 返回波形') -ne [IntPtr]::Zero} '分析页'
        Save-Shot $main 'analysis-native-light'
        Click-On $main '深色主题'
        Click-On $main '时域与脉冲'
        Save-Shot $main 'analysis-native-dark'
        Click-On $main '← 返回波形'
    }
}finally{
    if($app){if(!$app.HasExited){[void]$app.CloseMainWindow();if(!$app.WaitForExit(5000)){$app.Kill()}};$app.Dispose()}
    if($previous -ne [IntPtr]::Zero){[void][VisualWindows]::SetThreadDpiAwarenessContext($previous)}
}
