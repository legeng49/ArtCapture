Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationProvider,Accessibility
$roundReferences = @('Accessibility', [System.Windows.Automation.Provider.IToggleProvider].Assembly.Location,
    [System.Windows.Automation.Provider.IRawElementProviderSimple].Assembly.Location)
Add-Type -ReferencedAssemblies $roundReferences -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
using Accessibility;
using System.Windows.Automation;
using System.Windows.Automation.Provider;
public static class RoundUi {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, System.UIntPtr extra);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr param);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder text, int count);
  public delegate bool EnumProc(IntPtr hwnd, IntPtr param);
  public static System.Collections.Generic.List<IntPtr> combos = new System.Collections.Generic.List<IntPtr>();
  public static bool Collect(IntPtr hwnd, IntPtr param) {
    StringBuilder sb = new StringBuilder(256);
    GetClassName(hwnd, sb, 256);
    if (sb.ToString().IndexOf("COMBOBOX", StringComparison.OrdinalIgnoreCase) >= 0) combos.Add(hwnd);
    return true;
  }
  public static int Refresh(IntPtr root) { combos.Clear(); EnumChildWindows(root, Collect, IntPtr.Zero); return combos.Count; }
  public static void Select(int ordinal, int index) {
    IntPtr combo = combos[ordinal];
    SendMessage(combo, 0x014E, (IntPtr)index, IntPtr.Zero);
    IntPtr parent = GetParent(combo);
    int id = GetDlgCtrlID(combo);
    int wparam = (1 << 16) | (id & 0xFFFF);
    SendMessage(parent, 0x0111, (IntPtr)wparam, combo);
  }
  public static void ClickAt(int x, int y) {
    SetCursorPos(x, y);
    mouse_event(0x0002, 0, 0, 0, System.UIntPtr.Zero);
    mouse_event(0x0004, 0, 0, 0, System.UIntPtr.Zero);
  }
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
  [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr hWnd);
  public static System.Collections.Generic.List<IntPtr> matches = new System.Collections.Generic.List<IntPtr>();
  public static string wantedText = "";
  public static bool FindButton(IntPtr hwnd, IntPtr param) {
    StringBuilder sb = new StringBuilder(256);
    GetWindowText(hwnd, sb, 256);
    if (sb.ToString() == wantedText) matches.Add(hwnd);
    return true;
  }
  public static string FindCaption(IntPtr form, string query, bool prefix) {
    string match = "";
    EnumChildWindows(form, delegate(IntPtr w, IntPtr arg) {
      var text = new StringBuilder(4096);
      GetWindowText(w,text,text.Capacity);
      string value = text.ToString();
      if (prefix ? value.StartsWith(query,StringComparison.Ordinal) : value.Contains(query)) {
        match = value; return false;
      }
      return true;
    },IntPtr.Zero);
    return match;
  }
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
  public static IntPtr[] VisibleChildrenNamed(IntPtr root, string text) {
    matches.Clear();
    wantedText = text;
    EnumChildWindows(root, FindButton, IntPtr.Zero);
    return matches.FindAll(IsWindowVisible).ToArray();
  }
  [DllImport("oleacc.dll")]
  static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, out IAccessible accessible);
  [DllImport("uiautomationcore.dll")]
  static extern int UiaProviderFromIAccessible(IAccessible accessible, int child, uint flags, out IRawElementProviderSimple provider);
  // Some UIA clients see the generic HWND Pane. Bridge its actual MSAA client object to UIA.
  public static bool TrySetBridgedCheckBox(IntPtr hwnd, string name, bool enabled) {
    IAccessible accessible;
    Guid iid = typeof(IAccessible).GUID;
    const uint ObjIdClient = unchecked((uint)-4);
    if (AccessibleObjectFromWindow(hwnd, ObjIdClient, ref iid, out accessible) != 0 || accessible == null) return false;
    IRawElementProviderSimple raw;
    if (UiaProviderFromIAccessible(accessible, 0, 0, out raw) != 0 || raw == null) return false;
    if (!Object.Equals(raw.GetPropertyValue(AutomationElementIdentifiers.NameProperty.Id), name) ||
        !Object.Equals(raw.GetPropertyValue(AutomationElementIdentifiers.ControlTypeProperty.Id), ControlType.CheckBox.Id) ||
        !Object.Equals(raw.GetPropertyValue(AutomationElementIdentifiers.IsEnabledProperty.Id), true)) return false;
    var toggle = raw.GetPatternProvider(TogglePatternIdentifiers.Pattern.Id) as IToggleProvider;
    if (toggle == null) return false;
    var wanted = enabled ? ToggleState.On : ToggleState.Off;
    if (toggle.ToggleState != wanted) toggle.Toggle();
    if (toggle.ToggleState != wanted) throw new InvalidOperationException(name + " failed to reach " + wanted);
    return true;
  }
  public static bool ClickText(IntPtr root, string text) {
    matches.Clear();
    wantedText = text;
    EnumChildWindows(root, FindButton, IntPtr.Zero);
    IntPtr target = IntPtr.Zero;
    for (int i = 0; i < matches.Count; i++) {
      if (IsWindowEnabled(matches[i])) { target = matches[i]; break; }
    }
    if (target == IntPtr.Zero && matches.Count > 0) target = matches[0];
    if (target == IntPtr.Zero) return false;
    SendMessage(target, 0x00F5, IntPtr.Zero, IntPtr.Zero);
    return true;
  }
  public static bool ButtonDisabled(IntPtr root, string text) {
    matches.Clear();
    wantedText = text;
    EnumChildWindows(root, FindButton, IntPtr.Zero);
    bool saw = false;
    for (int i = 0; i < matches.Count; i++) {
      saw = true;
      if (IsWindowEnabled(matches[i])) return false;
    }
    return saw;
  }
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern bool SetWindowText(IntPtr hWnd, string text);
  public static System.Collections.Generic.List<IntPtr> edits = new System.Collections.Generic.List<IntPtr>();
  public static bool CollectEdit(IntPtr hwnd, IntPtr param) {
    StringBuilder sb = new StringBuilder(256);
    GetClassName(hwnd, sb, 256);
    string name = sb.ToString();
    if (name.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0) edits.Add(hwnd);
    return true;
  }
  public static int RefreshEdits(IntPtr root) {
    edits.Clear();
    EnumChildWindows(root, CollectEdit, IntPtr.Zero);
    return edits.Count;
  }
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
  [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
  [DllImport("user32.dll")] public static extern IntPtr SetFocus(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, System.UIntPtr extra);
  public static void SetEdit(int ordinal, string text) {
    IntPtr edit = edits[ordinal];
    uint unused;
    uint source = GetWindowThreadProcessId(GetForegroundWindow(), out unused);
    uint target = GetWindowThreadProcessId(edit, out unused);
    bool attached = source != target && AttachThreadInput(source, target, true);
    SetFocus(edit);
    keybd_event(0x11, 0, 0, System.UIntPtr.Zero);
    keybd_event(0x41, 0, 0, System.UIntPtr.Zero);
    keybd_event(0x41, 0, 2, System.UIntPtr.Zero);
    keybd_event(0x11, 0, 2, System.UIntPtr.Zero);
    for (int i = 0; i < text.Length; i++) {
      byte vk = (byte)text[i];
      keybd_event(vk, 0, 0, System.UIntPtr.Zero);
      keybd_event(vk, 0, 2, System.UIntPtr.Zero);
    }
    keybd_event(0x09, 0, 0, System.UIntPtr.Zero);
    keybd_event(0x09, 0, 2, System.UIntPtr.Zero);
    if (attached) AttachThreadInput(source, target, false);
  }
}
"@

$RoundsDir = Join-Path $Root 'build\verify-rounds'
New-Item -ItemType Directory -Force -Path $RoundsDir | Out-Null
function Get-ArtWindow($proc) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cond = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $proc.Id)
    for ($i = 0; $i -lt 40; $i++) {
        foreach ($candidate in $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)) {
            $window = $candidate.Current
            if ($window.ControlType -eq [System.Windows.Automation.ControlType]::Window -and
                $window.Name.StartsWith('四／五卡数据采集 — 模拟') -and $window.NativeWindowHandle -ne 0) { return $candidate }
        }
        if ($proc.HasExited) { break }
        Start-Sleep -Milliseconds 150
    }
    Fail 'window did not appear'
}

function Get-Line($win, [string]$prefix) {
    return [RoundUi]::FindCaption([IntPtr]$win.Current.NativeWindowHandle,$prefix,$true)
}

function Test-HasText($win, [string]$part) {
    return [RoundUi]::FindCaption([IntPtr]$win.Current.NativeWindowHandle,$part,$false).Length -gt 0
}

function Click-Exact($proc, $win, [string]$name) {
    if (-not [RoundUi]::ClickText([IntPtr]$win.Current.NativeWindowHandle, $name)) {
        Fail "button not found: $name"
    }
    Start-Sleep -Milliseconds 150
}

function Test-ButtonEnabled($win, [string]$name) {
    $handle = [IntPtr]$win.Current.NativeWindowHandle
    if (-not [RoundUi]::FindCaption($handle,$name,$true)) { Fail "button not found: $name" }
    return -not [RoundUi]::ButtonDisabled($handle,$name)
}

function Wait-Line($win, [string]$prefix, [string]$part, [int]$seconds, [string]$what) {
    $deadline = (Get-Date).AddSeconds($seconds)
    $last = ''
    do {
        $last = Get-Line $win $prefix
        if ($last.IndexOf($part, [StringComparison]::Ordinal) -ge 0) { return $last }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    Fail "$what last=[$last]"
}

function Wait-Text($win, [string]$part, [int]$seconds, [string]$what) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        if (Test-HasText $win $part) { return }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    Fail "timeout waiting for [$part] during $what"
}

function Select-Combo($win, [int]$ordinal, [int]$index) {
    [void][RoundUi]::Refresh([IntPtr]$win.Current.NativeWindowHandle)
    [RoundUi]::Select($ordinal, $index)
    Start-Sleep -Milliseconds 200
}

function Start-Art([string]$name, [string[]]$arguments) {
    $shot = Join-Path $RoundsDir $name
    New-Item -ItemType Directory -Force -Path $shot | Out-Null
    $env:ARTCAPTURE_SHOT_DIR = $shot
    $proc = Start-Process -FilePath $Exe -ArgumentList $arguments -PassThru
    $win = Get-ArtWindow $proc
    [void][RoundUi]::SetForegroundWindow([IntPtr]$win.Current.NativeWindowHandle)
    return @{ Proc = $proc; Win = $win; Shot = $shot }
}

function Stop-Art($run) {
    if ($run -and $run.Proc -and -not $run.Proc.HasExited) { Stop-Process -Id $run.Proc.Id -Force }
}

# The main HWND can be visible before UI Automation exposes its settings children.
function Set-RoundChannel($win, [int]$channel, [bool]$enabled) {
    $handle = [IntPtr]$win.Current.NativeWindowHandle
    $id = "channel$channel"
    $name = "CH$channel"
    $wanted = if ($enabled) { [System.Windows.Automation.ToggleState]::On } else { [System.Windows.Automation.ToggleState]::Off }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $toggled = $false
    $toggle = $null
    $last = 'settings checkbox missing'
    do {
        try {
            if ($null -eq $toggle) {
                $last = 'settings checkbox missing'
                foreach ($child in [RoundUi]::VisibleChildrenNamed($handle, $name)) {
                    $box = [System.Windows.Automation.AutomationElement]::FromHandle($child)
                    if ($box.Current.AutomationId -ne $id) {
                        if ($box.Current.Name -eq $name -and $box.Current.ControlType -eq [System.Windows.Automation.ControlType]::Pane) {
                            $last = 'generic HWND Pane'
                            if ([RoundUi]::TrySetBridgedCheckBox($child, $name, $enabled)) {
                                Write-Output "$id UIA bridge confirmed $wanted"
                                return
                            }
                        }
                        continue
                    }
                    if ($box.Current.Name -ne $name -or $box.Current.ControlType -ne [System.Windows.Automation.ControlType]::CheckBox) {
                        $last = "name=$($box.Current.Name) type=$($box.Current.ControlType.ProgrammaticName)"
                    } elseif (!$box.Current.IsEnabled) {
                        $last = 'settings checkbox disabled'
                    } elseif (!$box.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$toggle)) {
                        $last = 'TogglePattern unavailable'
                    }
                    break
                }
            }
            if ($null -ne $toggle) {
                $last = $toggle.Current.ToggleState
                if ($last -eq $wanted) { return }
                if (!$toggled) {
                    $toggle.Toggle()
                    $toggled = $true
                    # Allow the UI to acknowledge the one toggle even if discovery took most of the timeout.
                    $timer.Restart()
                }
            }
        } catch [System.Windows.Automation.ElementNotAvailableException] {
            $toggle = $null
            $last = 'UI Automation element no longer available'
        }
        Start-Sleep -Milliseconds 80
    } while ($timer.Elapsed.TotalSeconds -lt 10)
    Fail "Timed out waiting for $id ($name) on HWND $handle, expected=$wanted last=$last toggleSent=$toggled"
}

function Set-Points($proc, $win, [string]$fromN, [string]$fromP, [int]$n, [int]$p) {
    Add-Type -AssemblyName System.Windows.Forms -ErrorAction SilentlyContinue
    $proc.Refresh()
    [void][RoundUi]::SetForegroundWindow([IntPtr]$win.Current.NativeWindowHandle)
    $live = Get-ArtWindow $proc
    foreach ($pair in @(@($fromN, $n), @($fromP, $p))) {
        $nameCond = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty, [string]$pair[0])
        $el = $live.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCond)
        if ($el -eq $null) { Fail ("numeric field missing " + $pair[0]) }
        $rect = $el.Current.BoundingRectangle
        [RoundUi]::ClickAt([int]($rect.X + 20), [int]($rect.Y + $rect.Height / 2))
        Start-Sleep -Milliseconds 200
        [System.Windows.Forms.SendKeys]::SendWait('^a' + [string]$pair[1])
        Start-Sleep -Milliseconds 200
    }
    [System.Windows.Forms.SendKeys]::SendWait('{TAB}')
}

$preview = Start-Process -FilePath $Exe -ArgumentList @('--simulate','--cards','4') -PassThru
$previewWindow = Get-ArtWindow $preview
$previewHandle = [IntPtr]$previewWindow.Current.NativeWindowHandle
$previewTitle = $previewWindow.Current.Name
[void][RoundUi]::SetWindowPos($previewHandle, [IntPtr]::Zero, 2400, 80, 0, 0, 0x0001)

Write-Output 'ROUND five-card end wait, then card 3'
$run = Start-Art 'five-end' @('--simulate', '--cards', '5', '--sim-step-ms', '150')
try {
    Click-Exact $run.Proc $run.Win '开始采集'
    Wait-Text $run.Win '本轮已读完 4' 15 'four cards read'
    Wait-Text $run.Win '等待触发' 5 'fifth card waiting'
    $summary = Get-Line $run.Win '记录摘要：'
    if ($summary.IndexOf('标记1004', [StringComparison]::Ordinal) -ge 0) { Fail "published before end-wait: $summary" }
    if (-not (Test-ButtonEnabled $run.Win '结束等待')) { Fail 'end-wait button disabled while fifth card waits' }
    Click-Exact $run.Proc $run.Win '结束等待'
    Start-Sleep -Milliseconds 300
    $summary = Get-Line $run.Win '记录摘要：'
    foreach ($stamp in @('标记1001', '标记1002', '标记1003', '标记1004')) {
        if ($summary.IndexOf($stamp, [StringComparison]::Ordinal) -lt 0) { Fail "missing $stamp in $summary" }
    }
    if ($summary.IndexOf('第5张卡 无', [StringComparison]::Ordinal) -lt 0) { Fail "fifth card was stored: $summary" }
    if (-not (Test-HasText $run.Win '本轮未完成')) { Fail 'fifth card was not marked incomplete' }
    if (-not (Test-HasText $run.Win '本轮完成 4 张卡')) { Fail 'publish note missing' }
    if (-not (Test-ButtonEnabled $run.Win '保存全部')) { Fail 'save stayed disabled after four completions' }
    $stats = Get-Line $run.Win '资源 '
    if ($stats.IndexOf('SIM-8586-3 获取1 释放1', [StringComparison]::Ordinal) -lt 0) { Fail "card 5 not released: $stats" }

    Select-Combo $run.Win 0 1
    Select-Combo $run.Win 1 2
    Click-Exact $run.Proc $run.Win '开始采集'
    $summary = Wait-Line $run.Win '记录摘要：' '第3张卡 第2轮 标记2003' 15 'card 3 round 2'
    Start-Sleep -Milliseconds 1200
    $summary = Get-Line $run.Win '记录摘要：'
    if ($summary.IndexOf('第1张卡 第1轮 标记1001', [StringComparison]::Ordinal) -lt 0) { Fail "round 1 card 1 lost: $summary" }
    if ($summary.IndexOf('第3张卡 第2轮 标记2003', [StringComparison]::Ordinal) -lt 0) { Fail "round 2 overwritten: $summary" }
    if ($summary.IndexOf('第5张卡 无', [StringComparison]::Ordinal) -lt 0) { Fail "late card 5 data was stored: $summary" }
    if ($summary.IndexOf('标记9', [StringComparison]::Ordinal) -ge 0) { Fail "poison stamp stored: $summary" }
    $stats = Get-Line $run.Win '资源 '
    if ($stats.IndexOf('SIM-8586-2 获取2 释放2', [StringComparison]::Ordinal) -lt 0) { Fail "card 3 release count: $stats" }
    if ($stats.IndexOf('SIM-8586-3 获取1 释放1', [StringComparison]::Ordinal) -lt 0) { Fail "card 5 release count after late callback: $stats" }
    Write-Output "five-end summary=$summary"
} finally { Stop-Art $run }

Write-Output 'ROUND master then slaves'
$run = Start-Art 'master' @('--simulate', '--cards', '5', '--sim-step-ms', '120')
try {
    Select-Combo $run.Win 0 2
    Select-Combo $run.Win 1 1
    Click-Exact $run.Proc $run.Win '开始采集'
    $order = Wait-Line $run.Win '顺序：' '主触发1次' 10 'master trigger'
    $masterAt = $order.IndexOf('主卡第2张卡启用', [StringComparison]::Ordinal)
    $triggerAt = $order.IndexOf('主触发1次', [StringComparison]::Ordinal)
    if ($masterAt -lt 0 -or $triggerAt -lt $masterAt) { Fail "master trigger order: $order" }
    foreach ($slave in @('从卡第1张卡等待', '从卡第3张卡等待', '从卡第4张卡等待', '从卡第5张卡等待')) {
        $at = $order.IndexOf($slave, [StringComparison]::Ordinal)
        if ($at -lt 0 -or $at -gt $masterAt) { Fail "slave order broken: $order" }
    }
    $summary = Wait-Line $run.Win '记录摘要：' '标记1005' 10 'master round complete'
    if ($summary.IndexOf('标记1002', [StringComparison]::Ordinal) -lt 0) { Fail "master card missing: $summary" }
    Write-Output "master order=$order"
} finally { Stop-Art $run }

Write-Output 'ROUND four cards complete'
$run = Start-Art 'four' @('--simulate', '--cards', '4', '--sim-step-ms', '120')
try {
    Click-Exact $run.Proc $run.Win '开始采集'
    $summary = Wait-Line $run.Win '记录摘要：' '标记1004' 10 'four complete'
    if ($summary.IndexOf('无', [StringComparison]::Ordinal) -ge 0) { Fail "four-card summary incomplete: $summary" }
    if (-not (Test-ButtonEnabled $run.Win '保存全部')) { Fail 'save disabled after four-card completion' }
    Write-Output "four summary=$summary"
} finally { Stop-Art $run }

Write-Output 'ROUND five cards all complete'
$run = Start-Art 'five-all' @('--simulate', '--cards', '5', '--sim-step-ms', '100', '--sim-last-ms', '500')
try {
    Click-Exact $run.Proc $run.Win '开始采集'
    $summary = Wait-Line $run.Win '记录摘要：' '标记1005' 12 'five complete'
    foreach ($stamp in @('标记1001', '标记1002', '标记1003', '标记1004', '标记1005')) {
        if ($summary.IndexOf($stamp, [StringComparison]::Ordinal) -lt 0) { Fail "missing $stamp in $summary" }
    }
    Write-Output "five-all summary=$summary"
} finally { Stop-Art $run }

Write-Output 'ROUND single-card config failure'
$run = Start-Art 'config-fail' @('--simulate', '--cards', '5', '--sim-fault', '3=config')
try {
    Select-Combo $run.Win 0 1
    Select-Combo $run.Win 1 2
    Click-Exact $run.Proc $run.Win '开始采集'
    Wait-Text $run.Win '失败：模拟配置被拒绝' 8 'config failure'
    $summary = Get-Line $run.Win '记录摘要：'
    if ($summary.IndexOf('第3张卡 无', [StringComparison]::Ordinal) -lt 0) { Fail "failed card was stored: $summary" }
    if (Test-ButtonEnabled $run.Win '保存全部') { Fail 'save enabled after zero successes' }
    $stats = Wait-Line $run.Win '资源 ' 'SIM-8586-2 获取1 释放1' 5 'config release'
    Write-Output "config-fail stats=$stats"
} finally { Stop-Art $run }

Write-Output 'ROUND short read'
$run = Start-Art 'short' @('--simulate', '--cards', '4', '--sim-step-ms', '80', '--sim-fault', '2=short')
try {
    Select-Combo $run.Win 0 1
    Select-Combo $run.Win 1 1
    Click-Exact $run.Proc $run.Win '开始采集'
    Wait-Text $run.Win '失败：读取点数不足' 8 'short read'
    if (Test-ButtonEnabled $run.Win '保存全部') { Fail 'save enabled after short read' }
    $stats = Wait-Line $run.Win '资源 ' 'SIM-8586D0-1 获取1 释放1' 5 'short release'
    Write-Output "short stats=$stats"
} finally { Stop-Art $run }

Write-Output 'ROUND zero completions keep save disabled'
$run = Start-Art 'none' @('--simulate', '--cards', '4', '--sim-fault', 'all=never')
try {
    Click-Exact $run.Proc $run.Win '开始采集'
    Wait-Text $run.Win '等待触发' 8 'all waiting'
    Click-Exact $run.Proc $run.Win '结束等待'
    $stats = Wait-Line $run.Win '资源 ' 'SIM-8586D0-2 获取1 释放1' 8 'none release'
    $summary = Get-Line $run.Win '记录摘要：'
    if ($summary.IndexOf('第1轮', [StringComparison]::Ordinal) -ge 0) { Fail "zero-complete stored a round: $summary" }
    if (-not (Test-HasText $run.Win '本轮未完成')) { Fail 'missing incomplete mark' }
    if (-not (Test-HasText $run.Win '没有完成的卡')) { Fail 'missing zero-complete note' }
    if (Test-ButtonEnabled $run.Win '保存全部') { Fail 'save enabled with zero completions' }
    foreach ($id in @('SIM-8586-1', 'SIM-8586D0-1', 'SIM-8586-2', 'SIM-8586D0-2')) {
        if ($stats.IndexOf("$id 获取1 释放1", [StringComparison]::Ordinal) -lt 0) { Fail "release mismatch: $stats" }
    }
    Write-Output "none stats=$stats"
} finally { Stop-Art $run }

Write-Output 'ROUND twelve consecutive rounds in one process'
$run = Start-Art 'twelve' @('--simulate', '--cards', '4', '--sim-step-ms', '40')
try {
    Select-Combo $run.Win 0 1
    for ($n = 1; $n -le 12; $n++) {
        $ready = (Get-Date).AddSeconds(8)
        while (-not (Test-ButtonEnabled $run.Win '开始采集')) {
            if ((Get-Date) -gt $ready) { Fail "start stayed disabled before round $n" }
            Start-Sleep -Milliseconds 150
        }
        Click-Exact $run.Proc $run.Win '开始采集'
        $stamp = '标记' + (($n * 1000) + 1)
        $summary = Wait-Line $run.Win '记录摘要：' $stamp 12 ("round $n")
        $ready = (Get-Date).AddSeconds(3)
        while (-not (Test-ButtonEnabled $run.Win '保存全部')) {
            if ((Get-Date) -gt $ready) { Fail "save disabled after round $n" }
            Start-Sleep -Milliseconds 40
        }
        if ($n -eq 8 -or $n -eq 9 -or $n -eq 10 -or $n -eq 12) {
            if ($summary.IndexOf("第1张卡 第$n" + "轮 $stamp", [StringComparison]::Ordinal) -lt 0 -and $summary.IndexOf("第$n" + "轮 $stamp", [StringComparison]::Ordinal) -lt 0) {
                Fail "round $n summary missing: $summary"
            }
            Write-Output "round $n summary=$summary"
        }
    }
} finally { Stop-Art $run }

Write-Output 'ROUND save clears at start and history remains'
$run = Start-Art 'save-state' @('--simulate', '--cards', '4', '--sim-step-ms', '80', '--sim-hold-round', '2')
try {
    Select-Combo $run.Win 0 1
    Click-Exact $run.Proc $run.Win '开始采集'
    Wait-Line $run.Win '记录摘要：' '第1张卡 第1轮 标记1001' 15 'save round 1'
    if (-not (Test-ButtonEnabled $run.Win '保存全部')) { Fail 'save disabled after round 1' }
    Click-Exact $run.Proc $run.Win '开始采集'
    $deadline = (Get-Date).AddSeconds(20)
    $summary = ''
    $started = $false
    do {
        $summary = Get-Line $run.Win '记录摘要：'
        if ((Test-HasText $run.Win '第 2 轮已开始') -and $summary.IndexOf('第1张卡 第1轮 标记1001', [StringComparison]::Ordinal) -ge 0) {
            if (-not [RoundUi]::ButtonDisabled([IntPtr]$run.Win.Current.NativeWindowHandle, '保存全部')) { Fail 'save stayed enabled while round 2 waits' }
            $started = $true
            break
        }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    if (-not $started) { Fail "did not observe round 2 waiting with round 1 history: $summary" }
    Wait-Text $run.Win '等待触发' 20 'round 2 waiting'
    Click-Exact $run.Proc $run.Win '结束等待'
    Start-Sleep -Milliseconds 300
    if (Test-ButtonEnabled $run.Win '保存全部') { Fail 'save enabled after zero-card end' }
    $summary = Get-Line $run.Win '记录摘要：'
    if ($summary.IndexOf('第1张卡 第1轮 标记1001', [StringComparison]::Ordinal) -lt 0) { Fail "history lost after zero end: $summary" }
    if (-not (Test-HasText $run.Win '记录仍为第1轮')) { Fail 'missing historical status' }
    Write-Output "save-state summary=$summary"
} finally { Stop-Art $run }

Write-Output 'ROUND master never publishes nothing'
foreach ($pair in @(@(4, 'four-never'), @(5, 'five-never'))) {
    $count = $pair[0]
    $name = [string]$pair[1]
    $run = Start-Art $name @('--simulate', '--cards', "$count", '--sim-step-ms', '80', '--sim-fault', '1=never')
    try {
        Select-Combo $run.Win 0 2
        Select-Combo $run.Win 1 0
        Click-Exact $run.Proc $run.Win '开始采集'
        Wait-Text $run.Win '从卡第2张卡等待' 8 "$name slaves"
        Start-Sleep -Milliseconds 800
        if (Test-HasText $run.Win '读取完成') { Fail "$name slaves completed without master trigger" }
        if (Test-HasText $run.Win '主触发1次') { Fail "$name fired a master trigger" }
        Click-Exact $run.Proc $run.Win '结束等待'
        Start-Sleep -Milliseconds 400
        if (Test-HasText $run.Win '本轮完成') { Fail "$name published cards" }
        if (-not (Test-HasText $run.Win '没有完成的卡')) { Fail "$name missing zero note" }
        if (Test-ButtonEnabled $run.Win '保存全部') { Fail "$name save enabled" }
        $summary = Get-Line $run.Win '记录摘要：'
        if ($summary.IndexOf('第1轮', [StringComparison]::Ordinal) -ge 0) { Fail "$name stored a record: $summary" }
        Write-Output "$name ok"
    } finally { Stop-Art $run }
}

Write-Output 'ROUND slave config failure does not arm master'
$run = Start-Art 'slave-config' @('--simulate', '--cards', '4', '--sim-fault', '2=config')
try {
    Select-Combo $run.Win 0 2
    Select-Combo $run.Win 1 0
    Click-Exact $run.Proc $run.Win '开始采集'
    Wait-Text $run.Win '失败：模拟配置被拒绝' 8 'slave config'
    Start-Sleep -Milliseconds 500
    if (Test-HasText $run.Win '主卡第1张卡启用') { Fail 'master armed after slave config failure' }
    if (Test-HasText $run.Win '主触发1次') { Fail 'master trigger after slave config failure' }
    $summary = Get-Line $run.Win '记录摘要：'
    if ($summary.IndexOf('第1轮', [StringComparison]::Ordinal) -ge 0) { Fail "slave failure stored records: $summary" }
    $stats = Wait-Line $run.Win '资源 ' 'SIM-8586-1 获取0 释放0' 5 'master not acquired'
    if ($stats.IndexOf('SIM-8586D0-1 获取1 释放1', [StringComparison]::Ordinal) -lt 0) { Fail "failed slave not released: $stats" }
    Write-Output "slave-config stats=$stats"
} finally { Stop-Art $run }

Write-Output 'ROUND switched master on four cards'
$run = Start-Art 'master4' @('--simulate', '--cards', '4', '--sim-step-ms', '80')
try {
    Select-Combo $run.Win 0 2
    Select-Combo $run.Win 1 2
    Click-Exact $run.Proc $run.Win '开始采集'
    $order = Wait-Line $run.Win '顺序：' '主触发1次' 10 'four-card master trigger'
    $masterAt = $order.IndexOf('主卡第3张卡启用', [StringComparison]::Ordinal)
    $triggerAt = $order.IndexOf('主触发1次', [StringComparison]::Ordinal)
    foreach ($slave in @('从卡第1张卡等待', '从卡第2张卡等待', '从卡第4张卡等待')) {
        $at = $order.IndexOf($slave, [StringComparison]::Ordinal)
        if ($at -lt 0 -or $masterAt -lt 0 -or $at -gt $masterAt -or $triggerAt -lt $masterAt) { Fail "four-card master order: $order" }
    }
    Wait-Line $run.Win '记录摘要：' '标记1004' 8 'four-card master records'
    Write-Output "master4 order=$order"
} finally { Stop-Art $run }

Write-Output 'ROUND cancel sync then run again'
$run = Start-Art 'resync' @('--simulate', '--cards', '4', '--sim-step-ms', '8000')
try {
    Select-Combo $run.Win 0 2
    Select-Combo $run.Win 1 0
    Click-Exact $run.Proc $run.Win '开始采集'
    Wait-Text $run.Win '主卡第1张卡启用' 8 'resync armed'
    Click-Exact $run.Proc $run.Win '结束等待'
    Wait-Text $run.Win '没有完成的卡' 6 'resync cancelled'
    if (Test-HasText $run.Win '读取完成') { Fail 'cancel published a sync round' }
    $stats = Wait-Line $run.Win '资源 ' 'SIM-8586-1 获取1 释放1' 6 'resync first release'
    Click-Exact $run.Proc $run.Win '开始采集'
    $order = Wait-Line $run.Win '顺序：' '主触发1次' 15 'resync second trigger'
    Wait-Line $run.Win '记录摘要：' '标记1004' 12 'resync second records'
    $stats = Wait-Line $run.Win '资源 ' 'SIM-8586-1 获取2 释放2' 6 'resync second release'
    if ($order.IndexOf('主触发1次', [StringComparison]::Ordinal) -lt 0) { Fail "second sync missing trigger: $order" }
    Write-Output "resync stats=$stats"
} finally { Stop-Art $run }

Write-Output 'ROUND early restart while old sync round settles'
foreach ($count in @(4, 5)) {
    $run = Start-Art "early-$count" @('--simulate', '--cards', "$count", '--sim-step-ms', '1400', '--repro-early-restart')
    try {
        $deadline = (Get-Date).AddSeconds(2)
        $saw = $false
        do {
            $handle = [IntPtr]$run.Win.Current.NativeWindowHandle
            $reading = [RoundUi]::ButtonDisabled($handle, '开始采集') -and
                -not [RoundUi]::ButtonDisabled($handle, '结束等待') -and
                [RoundUi]::ButtonDisabled($handle, '保存全部')
            if ($reading) { $saw = $true; break }
            Start-Sleep -Milliseconds 15
        } while ((Get-Date) -lt $deadline)
        if (-not $saw) { Fail "$count round 2 was not kept running after the immediate restart" }
        $late = Wait-Line $run.Win '迟到：' '旧尝试1收尾于活动尝试2' 8 "early $count stale settle"
        if (Test-HasText $run.Win '从卡未能全部就绪') { Fail "$count stale round changed the new note" }
        $summary = Wait-Line $run.Win '记录摘要：' '第1张卡 第1轮 标记1001' 8 "early $count published"
        if (-not (Test-HasText $run.Win '本轮完成 1 张卡')) { Fail "$count did not publish exactly one card" }
        if (-not (Test-ButtonEnabled $run.Win '保存全部')) { Fail "$count save disabled after round 2" }
        for ($card = 2; $card -le $count; $card++) {
            $absent = '第' + $card + '张卡 无'
            if ($summary.IndexOf($absent, [StringComparison]::Ordinal) -lt 0) { Fail "$count card $card was published: $summary" }
        }
        if ($summary.IndexOf('第2轮 标记', [StringComparison]::Ordinal) -ge 0) { Fail "$count abandoned attempt took a round number: $summary" }
        Write-Output "early-$count summary=$summary"
    } finally { Stop-Art $run }
}

Write-Output 'ROUND history keeps channels N and P'
foreach ($count in 4, 5) {
    $run = Start-Art "history-$count" @('--simulate', '--cards', "$count", '--sim-step-ms', '60', '--initial-n', '10', '--initial-p', '3')
    try {
        Set-RoundChannel $run.Win 2 $true
        Select-Combo $run.Win 0 1
        Click-Exact $run.Proc $run.Win '开始采集'
        $history = Wait-Line $run.Win '历史明细：' 'N10' 10 "history captured ($count cards)"
        [void][RoundUi]::ClickText([IntPtr]$run.Win.Current.NativeWindowHandle, '展开设置')
        Click-Exact $run.Proc $run.Win '1通道'
        Set-RoundChannel $run.Win 2 $false
        $history = Get-Line $run.Win '历史明细：'
        foreach ($part in @('设备SIM-8586-1', '轮1', 'CH0+CH1+CH2+CH3', 'N10', 'P3', '单位mV', '每通道10点', '首点-1001', '触发后1004')) {
            if ($history.IndexOf($part, [StringComparison]::Ordinal) -lt 0) { Fail "history lost [$part] in $history" }
        }
        Write-Output "history-$count CH2=On->Off $history"
    } finally { Stop-Art $run }
}

$preview.Refresh()
if ($preview.HasExited) { Fail 'manual preview window was closed by the regression' }
$retained = (Get-ArtWindow $preview).Current
if ([IntPtr]$retained.NativeWindowHandle -ne $previewHandle -or $retained.Name -ne $previewTitle -or $retained.IsOffscreen) {
    Fail 'manual preview lost its original visible window'
}
Write-Output ("preview-kept pid=" + $preview.Id + " title=" + $retained.Name)
Stop-Process -Id $preview.Id -Force

& (Join-Path $PSScriptRoot 'participation-stage.ps1') -Exe $Exe
Write-Output 'ROUNDS CHECKS PASSED'
