param([string]$Exe=(Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing,UIAutomationClient,UIAutomationTypes
Add-Type -Path (Join-Path $PSScriptRoot 'fixtures\VisualWindows.cs') -ReferencedAssemblies System.Drawing
# The classic folder browser uses a native shell tree. Read its accessible names
# and select only the unique test folder directly under Desktop.
Add-Type -ReferencedAssemblies Accessibility -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using Accessibility;
public static class FolderTree {
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr h,uint id,ref Guid iid,out IAccessible client);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    public static bool SelectDesktopChild(IntPtr tree,string name) {
        var iid=typeof(IAccessible).GUID;
        IAccessible client;
        Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(tree,0xfffffffc,ref iid,out client));
        try {
            const int next=0x110a, mapToAccessibleId=0x112b;
            var desktop=SendMessage(tree,next,IntPtr.Zero,IntPtr.Zero);
            SendMessage(tree,0x1102,(IntPtr)2,desktop); // TVM_EXPAND / TVE_EXPAND
            for(var node=SendMessage(tree,next,(IntPtr)4,desktop);node!=IntPtr.Zero;node=SendMessage(tree,next,(IntPtr)1,node)){
                int child=SendMessage(tree,mapToAccessibleId,node,IntPtr.Zero).ToInt32();
                if(child>0 && client.get_accName(child)==name) {
                    SendMessage(tree,0x110b,(IntPtr)9,node); // TVM_SELECTITEM / TVGN_CARET
                    return SendMessage(tree,next,(IntPtr)9,IntPtr.Zero)==node;
                }
            }
            return false;
        } finally { Marshal.ReleaseComObject(client); }
    }
}
"@
function Wait-UI([string]$label,[scriptblock]$check) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do {
        if($app.HasExited){throw "程序提前退出：$label"}
        try {$result=& $check; if($result){return $result}}
        catch [Windows.Automation.ElementNotAvailableException] {}
        Start-Sleep -Milliseconds 100
    } while($timer.Elapsed.TotalSeconds -lt 25)
    throw "等待超时：$label"
}
function Find-Element([string]$name) {
    $ae=[Windows.Automation.AutomationElement]
    $owner=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,$app.Id)
    $named=[Windows.Automation.PropertyCondition]::new($ae::NameProperty,$name)
    foreach($root in $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$owner)){
        $element=$root.FindFirst([Windows.Automation.TreeScope]::Subtree,$named)
        if($element){return $element}
    }
}
function Click-Element([string]$name) {
    $element=Wait-UI $name {$el=Find-Element $name;if($el -and $el.Current.IsEnabled -and !$el.Current.IsOffscreen){$el}}
    $rect=$element.Current.BoundingRectangle
    if(![VisualWindows]::ClickPoint($app.Id,[int]($rect.Left+$rect.Width/2),[int]($rect.Top+$rect.Height/2))){
        throw "控件被遮挡：$name"
    }
}
function Click-MenuItem([string]$button,[string]$item) {
    Click-Element $button
    Click-Element $item
}
function Open-Picker {
    Click-MenuItem '导出 ▾' '导出分析包…'
    Wait-UI '分析包目录选择器' {
        $errorDialog=[VisualWindows]::Dialog($app.Id,'四／五卡数据采集')
        if($errorDialog -ne [IntPtr]::Zero){
            $errorUI=[Windows.Automation.AutomationElement]::FromHandle($errorDialog)
            $texts=$errorUI.FindAll([Windows.Automation.TreeScope]::Children,[Windows.Automation.Condition]::TrueCondition)
            throw ('点击菜单弹出错误：'+(($texts | ForEach-Object {$_.Current.Name}) -join ' '))
        }
        Find-Element '选择保存分析包的父目录（将自动新建时间戳子目录）'
    } | Out-Null
}

$desktop=[Environment]::GetFolderPath('DesktopDirectory')
$name='ArtCapture-menu-test-'+[guid]::NewGuid().ToString('N')
$trial=Join-Path $desktop $name
$app=$null
$dpi=[VisualWindows]::SetThreadDpiAwarenessContext([IntPtr](-4))
$cursor=[Windows.Forms.Cursor]::Position
try {
    $install=[IO.Directory]::CreateDirectory((Join-Path $trial 'app')).FullName
    Copy-Item -LiteralPath $Exe,($Exe+'.config') -Destination $install
    $psi=[Diagnostics.ProcessStartInfo]::new((Join-Path $install 'ArtCapture.exe'),
        '--simulate --cards 5 --sim-step-ms 40 --sim-last-ms 200 --initial-n 6400 --initial-p 800')
    $psi.WorkingDirectory=$install;$psi.UseShellExecute=$false
    $psi.EnvironmentVariables['ARTCAPTURE_NO_PREFS']='1'
    $psi.EnvironmentVariables['ARTCAPTURE_NO_UPDATE']='1'
    foreach($key in 'ARTCAPTURE_EXPORT_DIR','ARTCAPTURE_SHELL_REPORT','ARTCAPTURE_PNG_EXPORT_PATH'){
        $psi.EnvironmentVariables.Remove($key)
    }
    $app=[Diagnostics.Process]::Start($psi)
    $main=Wait-UI '主窗口' {$app.Refresh();if($app.MainWindowHandle -ne [IntPtr]::Zero){$app.MainWindowHandle}}
    [VisualWindows]::RaiseTestWindow($main)
    Wait-UI '开始采集' {[VisualWindows]::Click($main,'开始采集')} | Out-Null
    Wait-UI '五卡采集完成' {Find-Element '本轮参与卡已全部结束。 本轮完成 5 张卡。'} | Out-Null
    Wait-UI '数据分析' {[VisualWindows]::Click($main,'数据分析')} | Out-Null

    Open-Picker
    $cancel=Wait-UI '取消' {$button=Find-Element '取消';if(!$button){$button=Find-Element 'Cancel'};$button}
    Click-Element $cancel.Current.Name
    if(Get-ChildItem -LiteralPath $trial -Directory -Filter 'Analysis_*'){throw '取消后生成了分析包'}
    Click-MenuItem '选通道 / 叠加 (1) ▾' '全卡同CH叠加'
    Wait-UI '五卡分析' {Find-Element '多通道汇总 5'} | Out-Null
    Open-Picker
    $treeCondition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ClassNameProperty,'SysTreeView32')
    $root=[Windows.Automation.AutomationElement]::FromHandle($main)
    Wait-UI '选择测试目录' {
        $tree=$root.FindFirst([Windows.Automation.TreeScope]::Descendants,$treeCondition)
        if($tree){[FolderTree]::SelectDesktopChild([IntPtr]$tree.Current.NativeWindowHandle,$name)}
    } | Out-Null
    $ok=Wait-UI '确定' {$button=Find-Element '确定';if(!$button){$button=Find-Element 'OK'};if($button -and $button.Current.IsEnabled){$button}}
    Click-Element $ok.Current.Name

    $bundle=Wait-UI '导出目录' {Get-ChildItem -LiteralPath $trial -Directory -Filter 'Analysis_*'}
    Wait-UI '状态栏' {Find-Element ('已导出分析包（4 个文件）：'+$bundle.FullName)} | Out-Null
    $files=@(Get-ChildItem -LiteralPath $bundle.FullName -File)
    if((Compare-Object @('analysis.png','spectrum.csv','summary.csv','report.txt') $files.Name) -or ($files|Where-Object Length -eq 0)){
        throw '分析包清单错误'
    }
    $png=[Drawing.Image]::FromFile((Join-Path $bundle.FullName 'analysis.png'))
    try {if($png.RawFormat.Guid -ne [Drawing.Imaging.ImageFormat]::Png.Guid){throw 'PNG 编码错误'}}
    finally {$png.Dispose()}
    $summary=@(Import-Csv -Encoding UTF8 -LiteralPath (Join-Path $bundle.FullName 'summary.csv'))
    $spectrum=Get-Content -Encoding UTF8 -LiteralPath (Join-Path $bundle.FullName 'spectrum.csv') -TotalCount 2
    $report=[IO.File]::ReadAllText((Join-Path $bundle.FullName 'report.txt'))
    if($summary.Count -ne 5 -or $spectrum.Count -ne 2 -or !$report.Contains('已选通道（5 路）')){throw '五路导出内容不完整'}
    foreach($card in 1..5){
        $channel="卡$card·CH0"
        if($channel -notin $summary.通道 -or !$spectrum[0].Contains($channel+'_mVpk') -or !$report.Contains($channel)){throw "缺少 $channel"}
    }
    Write-Output 'PASS 五卡模拟、菜单取消与重开、目录确认、状态栏及四个文件的五路数据'
} finally {
    if($app){if(!$app.HasExited){[void]$app.CloseMainWindow();if(!$app.WaitForExit(1500)){$app.Kill();$app.WaitForExit()}};$app.Dispose()}
    [Windows.Forms.Cursor]::Position=$cursor
    if($dpi -ne [IntPtr]::Zero){[void][VisualWindows]::SetThreadDpiAwarenessContext($dpi)}
    if(Test-Path -LiteralPath $trial){
        $actual=(Resolve-Path -LiteralPath $trial).Path
        if((Split-Path -Parent $actual) -ne $desktop -or (Split-Path -Leaf $actual) -cne $name){throw '临时目录路径异常'}
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}