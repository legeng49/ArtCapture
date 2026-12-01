Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class ExportUi {
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr param);
  public delegate bool EnumProc(IntPtr hwnd, IntPtr param);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, System.UIntPtr extra);
  public static System.Collections.Generic.List<IntPtr> matches = new System.Collections.Generic.List<IntPtr>();
  public static string wanted;
  public static bool Find(IntPtr hwnd, IntPtr param) {
    StringBuilder sb = new StringBuilder(256);
    GetWindowText(hwnd, sb, 256);
    if (sb.ToString() == wanted) matches.Add(hwnd);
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
  public static bool ClickText(IntPtr root, string text) {
    matches.Clear(); wanted = text;
    EnumChildWindows(root, Find, IntPtr.Zero);
    if (matches.Count == 0) return false;
    SendMessage(matches[0], 0x00F5, IntPtr.Zero, IntPtr.Zero);
    return true;
  }
  public static void RightClick(int x, int y) {
    SetCursorPos(x, y);
    mouse_event(0x0008, 0, 0, 0, System.UIntPtr.Zero);
    mouse_event(0x0010, 0, 0, 0, System.UIntPtr.Zero);
  }
  public static void LeftClick(int x, int y) {
    SetCursorPos(x, y);
    mouse_event(0x0002, 0, 0, 0, System.UIntPtr.Zero);
    mouse_event(0x0004, 0, 0, 0, System.UIntPtr.Zero);
  }
}
"@

$ExportRoot = Join-Path $Root 'build\verify-export'
if (Test-Path -LiteralPath $ExportRoot) { Remove-Item -LiteralPath $ExportRoot -Recurse -Force }
New-Item -ItemType Directory -Force -Path $ExportRoot | Out-Null

function Get-ExportWindow($proc) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cond = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $proc.Id)
    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 150
        $proc.Refresh()
        $win = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
        if ($win -ne $null -and $proc.MainWindowHandle -ne [IntPtr]::Zero) { return $win }
    }
    Fail 'export window did not appear'
}

function Get-ExportLine($win, [string]$prefix) {
    return [ExportUi]::FindCaption([IntPtr]$win.Current.NativeWindowHandle,$prefix,$true)
}

function Wait-ExportText($win, [string]$part, [int]$seconds, [string]$what) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        if ([ExportUi]::FindCaption([IntPtr]$win.Current.NativeWindowHandle,$part,$false)) { return }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    Fail "timeout waiting for [$part] during $what"
}

function Wait-ExportLine($win, [string]$prefix, [string]$part, [int]$seconds, [string]$what) {
    $deadline = (Get-Date).AddSeconds($seconds)
    $last = ''
    do {
        $last = Get-ExportLine $win $prefix
        if ($last.IndexOf($part, [StringComparison]::Ordinal) -ge 0) { return $last }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    Fail "$what last=[$last]"
}

function Click-Export($proc, [string]$name) {
    if (-not [ExportUi]::ClickText($proc.MainWindowHandle, $name)) { Fail "button not found: $name" }
    Start-Sleep -Milliseconds 200
}

function Select-ExportCombo($proc, [int]$ordinal, [int]$index) {
    # reuse RoundUi if present; otherwise local combo messages are in rounds. Define a tiny local.
}

function Set-ExportChannel($win) {
    $handle = [IntPtr]$win.Current.NativeWindowHandle
    if (-not [ExportUi]::ClickText($handle, '4通道')) { Fail 'missing four-channel mode button' }
}

function Set-Legend($win, [string]$name, [System.Windows.Automation.ToggleState]$state) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $lastClick = -1000
    do {
        $element = Get-Named $win $name
        if ($element -and $element.Current.IsEnabled) {
            $toggle = $element.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
            if ($toggle.Current.ToggleState -eq $state) { return }
            $handle = [IntPtr]$element.Current.NativeWindowHandle
            if ($handle -ne [IntPtr]::Zero -and $clock.ElapsedMilliseconds - $lastClick -ge 1000) {
                # Drive the checkbox's native click and re-read the live accessibility state.
                [void][ExportUi]::SendMessage($handle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
                $lastClick = $clock.ElapsedMilliseconds
            }
        }
        Start-Sleep -Milliseconds 100
    } while ($clock.Elapsed.TotalSeconds -lt 8)
    Fail "checkbox $name did not reach $state"
}

function Show-Legend($win, [string]$name) { Set-Legend $win $name On }
function Hide-Legend($win, [string]$name) { Set-Legend $win $name Off }

function Assert-Csv([string]$path, [string]$header, [string]$columns) {
    if (-not (Test-Path -LiteralPath $path)) { Fail "missing csv $path" }
    $lines = [System.IO.File]::ReadAllLines($path, [System.Text.Encoding]::UTF8)
    if ($lines.Count -ne 12) { Fail "$path line count $($lines.Count)" }
    if ($lines[0] -ne $header) { Fail "$path header [$($lines[0])]" }
    if ($lines[1] -ne $columns) { Fail "$path columns [$($lines[1])]" }
    $identity = [regex]::Match($header, '^第(\d+)槽,第(\d+)轮')
    $stamp = 1000 * [int]$identity.Groups[2].Value + [int]$identity.Groups[1].Value
    $expected = @(0..9 | ForEach-Object {
        $value = $stamp + $_
        if ($_ -lt 3) { $value = -$value }
        ($_ , $value, $value, $value, $value) -join ','
    })
    for ($i = 0; $i -lt 10; $i++) {
        if ($lines[$i + 2] -ne $expected[$i]) { Fail "$path row $i [$($lines[$i + 2])] expected [$($expected[$i])]" }
    }
}

function Assert-Exact([string]$path, [string[]]$expected) {
    if (-not (Test-Path -LiteralPath $path)) { Fail "missing csv $path" }
    $lines = [System.IO.File]::ReadAllLines($path, [System.Text.Encoding]::UTF8)
    if ($lines.Count -ne $expected.Count) { Fail "$path line count $($lines.Count)" }
    for ($i = 0; $i -lt $expected.Count; $i++) {
        if ($lines[$i] -ne $expected[$i]) { Fail "$path line $i [$($lines[$i])] expected [$($expected[$i])]" }
    }
}

function Start-Export([string]$name, [string[]]$arguments) {
    Remove-Item Env:\ARTCAPTURE_EXPORT_DIR -ErrorAction SilentlyContinue
    $env:ARTCAPTURE_SHOT_DIR = Join-Path $ExportRoot ($name + '-shots')
    New-Item -ItemType Directory -Force -Path $env:ARTCAPTURE_SHOT_DIR | Out-Null
    $proc = Start-Process -FilePath $Exe -ArgumentList $arguments -PassThru
    [DialogDrive]::Process = $proc.Id
    $win = Get-ExportWindow $proc
    return @{ Proc = $proc; Win = $win }
}

function Stop-Export($run) {
    if ($run.Proc -and -not $run.Proc.HasExited) { Stop-Process -Id $run.Proc.Id -Force }
}

Add-Type @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class DialogDrive {
  public delegate bool EnumProc(IntPtr hwnd, IntPtr param);
  static EnumProc enumWindowsProc = OnTop;
  static EnumProc enumChildProc = OnChild;
  public static string titlePart;
  public static IntPtr found;
  static List<IntPtr> children = new List<IntPtr>();
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc proc, IntPtr param);
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr param);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder text, int count);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern bool SetWindowText(IntPtr hWnd, string text);
  [DllImport("user32.dll", CharSet=CharSet.Unicode, EntryPoint="SendMessageW")] public static extern IntPtr SendText(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, int data, System.UIntPtr extra);
  [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr h, int id);
  public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
  public static int Process;
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
  public static IntPtr[] VisibleWindows() {
    List<IntPtr> visible = new List<IntPtr>();
    EnumWindows(delegate(IntPtr w, IntPtr arg) {
      int pid; GetWindowThreadProcessId(w, out pid);
      if (pid == Process && IsWindowVisible(w)) visible.Add(w);
      return true;
    }, IntPtr.Zero);
    return visible.ToArray();
  }
  [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
  [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr hwnd, ref Point pt);
  public static void PostMouseClick(IntPtr hwnd, int x, int y) {
    Point p = new Point(); p.X=x; p.Y=y; ScreenToClient(hwnd,ref p);
    IntPtr local = (IntPtr)((p.Y<<16)|(p.X&65535));
    PostMessage(hwnd,0x201,(IntPtr)1,local);
    PostMessage(hwnd,0x202,IntPtr.Zero,local);
  }
  static bool OnTop(IntPtr hwnd, IntPtr param) {
    int pid; GetWindowThreadProcessId(hwnd, out pid);
    if (pid != Process) return true;
    if (!IsWindowVisible(hwnd)) return true;
    StringBuilder sb = new StringBuilder(512);
    GetWindowText(hwnd, sb, 512);
    if (sb.ToString().IndexOf(titlePart, StringComparison.Ordinal) >= 0) { found = hwnd; return false; }
    return true;
  }
  public static IntPtr FindVisible(string part) {
    titlePart = part; found = IntPtr.Zero; EnumWindows(enumWindowsProc, IntPtr.Zero); return found;
  }
  static bool OnChild(IntPtr hwnd, IntPtr param) { children.Add(hwnd); return true; }
  public static IntPtr[] Descendants(IntPtr root) {
    children = new List<IntPtr>();
    EnumChildWindows(root, enumChildProc, IntPtr.Zero);
    return children.ToArray();
  }
  public static string TextOf(IntPtr hwnd) {
    StringBuilder sb = new StringBuilder(512); GetWindowText(hwnd, sb, 512); return sb.ToString();
  }
  public static string ClassOf(IntPtr hwnd) {
    StringBuilder sb = new StringBuilder(256); GetClassName(hwnd, sb, 256); return sb.ToString();
  }
  public static void PlaceClient(IntPtr hwnd, int x, int y, int clientW, int clientH) {
    RECT wr; RECT cr;
    GetWindowRect(hwnd, out wr); GetClientRect(hwnd, out cr);
    int extraW = (wr.Right - wr.Left) - cr.Right;
    int extraH = (wr.Bottom - wr.Top) - cr.Bottom;
    SetWindowPos(hwnd, IntPtr.Zero, x, y, clientW + extraW, clientH + extraH, 0);
  }
  public static void Wheel(int x, int y, int delta) {
    SetCursorPos(x, y);
    mouse_event(0x0800, 0, 0, delta, System.UIntPtr.Zero);
  }
  public static void Line(IntPtr panel, int code) { SendMessage(panel, 0x0115, (IntPtr)code, IntPtr.Zero); }
  [DllImport("user32.dll")] public static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref SCROLLINFO info);
  [DllImport("user32.dll")] public static extern int SetScrollInfo(IntPtr hwnd, int bar, ref SCROLLINFO info, bool redraw);
  [StructLayout(LayoutKind.Sequential)]
  public struct SCROLLINFO {
    public int cbSize; public uint fMask; public int nMin; public int nMax; public uint nPage; public int nPos; public int nTrackPos;
  }
  public static void Jump(IntPtr panel, int delta) {
    SCROLLINFO info = new SCROLLINFO();
    info.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(SCROLLINFO));
    info.fMask = 23;
    GetScrollInfo(panel, 1, ref info);
    int pos = info.nPos + delta;
    int max = info.nMax - (int)info.nPage + 1;
    if (max < info.nMin) max = info.nMin;
    if (pos < info.nMin) pos = info.nMin;
    if (pos > max) pos = max;
    info.nPos = pos;
    info.nTrackPos = pos;
    info.fMask = 20;
    SetScrollInfo(panel, 1, ref info, true);
    SendMessage(panel, 0x0115, (IntPtr)4, IntPtr.Zero);
  }
  public static IntPtr FirstCombo(IntPtr root) {
    IntPtr[] all = Descendants(root);
    for (int i = 0; i < all.Length; i++) {
      if (ClassOf(all[i]).IndexOf("COMBOBOX", StringComparison.OrdinalIgnoreCase) >= 0) return all[i];
    }
    return IntPtr.Zero;
  }
  public static int ComboIndex(IntPtr combo) { return (int)SendMessage(combo, 0x0147, IntPtr.Zero, IntPtr.Zero); }
  public static void SelectCombo(IntPtr combo, int index) { SendMessage(combo, 0x014E, (IntPtr)index, IntPtr.Zero); }
  public static bool PostClick(IntPtr button) { return PostMessage(button, 0x00F5, IntPtr.Zero, IntPtr.Zero); }
}
"@

Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class ExportCombo {
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr param);
  public delegate bool EnumProc(IntPtr hwnd, IntPtr param);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder text, int count);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
  [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr hWnd);
  public static System.Collections.Generic.List<IntPtr> combos = new System.Collections.Generic.List<IntPtr>();
  public static bool Collect(IntPtr hwnd, IntPtr param) {
    StringBuilder sb = new StringBuilder(256);
    GetClassName(hwnd, sb, 256);
    if (sb.ToString().IndexOf("COMBOBOX", StringComparison.OrdinalIgnoreCase) >= 0) combos.Add(hwnd);
    return true;
  }
  public static void Select(IntPtr root, int ordinal, int index) {
    combos.Clear();
    EnumChildWindows(root, Collect, IntPtr.Zero);
    IntPtr combo = combos[ordinal];
    SendMessage(combo, 0x014E, (IntPtr)index, IntPtr.Zero);
    int id = GetDlgCtrlID(combo);
    int wparam = (1 << 16) | (id & 0xFFFF);
    SendMessage(GetParent(combo), 0x0111, (IntPtr)wparam, combo);
  }
}
"@

function Get-Named($win, [string]$name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    return $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Get-ExportBounds($element) {
    $handle = [IntPtr]$element.Current.NativeWindowHandle
    $native = New-Object DialogDrive+RECT
    if ($handle -ne [IntPtr]::Zero -and [DialogDrive]::GetWindowRect($handle,[ref]$native)) {
        return [Drawing.Rectangle]::FromLTRB($native.Left,$native.Top,$native.Right,$native.Bottom)
    }
    return $element.Current.BoundingRectangle
}

function Assert-Inside([string]$what, $rect) {
    $area = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    if ($rect.Width -lt 8 -or $rect.Height -lt 8) { Fail "$what has no size" }
    if ($rect.Left -lt ($area.Left - 4) -or $rect.Top -lt ($area.Top - 4) -or $rect.Right -gt ($area.Right + 4) -or $rect.Bottom -gt ($area.Bottom + 4)) {
        Fail "$what outside work area target=[$rect] screen=[$area]"
    }
}

function Place-Client($proc, [int]$width, [int]$height) {
    $area = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    [DialogDrive]::ShowWindow($proc.MainWindowHandle, 1) | Out-Null
    Start-Sleep -Milliseconds 200
    [DialogDrive]::PlaceClient($proc.MainWindowHandle, ($area.X + 16), ($area.Y + 16), $width, $height)
    Start-Sleep -Milliseconds 250
    $cr = New-Object DialogDrive+RECT
    [void][DialogDrive]::GetClientRect($proc.MainWindowHandle, [ref]$cr)
    if ([Math]::Abs($cr.Right - $width) -gt 12 -or [Math]::Abs($cr.Bottom - $height) -gt 12) {
        Fail "client size $($cr.Right)x$($cr.Bottom)"
    }
}

function Save-Shot($proc, [string]$path) {
    $r = New-Object DialogDrive+RECT
    [void][DialogDrive]::GetWindowRect($proc.MainWindowHandle, [ref]$r)
    $w = $r.Right - $r.Left
    $h = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $dc = $g.GetHdc()
    try { if (-not [DialogDrive]::PrintWindow($proc.MainWindowHandle, $dc, 2)) { Fail 'PrintWindow failed' } }
    finally { $g.ReleaseHdc($dc) }
    $dir = Split-Path -Parent $path
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose()
    $bmp.Dispose()
}

function Scroll-IntoView($win, [string]$name) {
    $settings = $name.StartsWith('卡设置')
    $areaName = if ($settings) { '设置区' } else { '工作区' }
    $openAction = if ($settings) { '展开设置' } else { '查看波形' }
    $buttonId = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'settingsView')
    $button = $null
    $work = $null
    $target = $null
    $caption = ''
    $clicked = $false
    $timer = [Diagnostics.Stopwatch]::StartNew()
    # The record summary appears before the plots are built. Only the results layout
    # enables settingsView and assigns one of the three navigation captions below.
    do {
        if (-not $button) { $button = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $buttonId) }
        if ($button) {
            $caption = [DialogDrive]::TextOf([IntPtr]$button.Current.NativeWindowHandle)
            if ($caption -eq $openAction) {
                $clicked = [ExportUi]::ClickText([IntPtr]$win.Current.NativeWindowHandle, $openAction)
            } elseif ($caption -in @('收起设置','查看波形','展开设置')) {
                $work = Get-Named $win $areaName
                if ($work -and [DialogDrive]::IsWindowVisible([IntPtr]$work.Current.NativeWindowHandle)) {
                    $target = Get-Named $work $name
                    if ($target) { break }
                }
            }
        }
        Start-Sleep -Milliseconds 100
    } while ($timer.Elapsed.TotalSeconds -lt 15)
    if (-not $target) {
        Fail "view timeout: pane=[$areaName] target=[$name] settingsView=[$caption] clicked=$clicked paneFound=$([bool]$work) elapsedMs=$($timer.ElapsedMilliseconds)"
    }
    $panel = [IntPtr]$work.Current.NativeWindowHandle
    $first = Get-ExportBounds $target
    $firstView = Get-ExportBounds $work
    $previousTop = $first.Top
    for ($i = 0; $i -lt 16; $i++) {
        $rect = Get-ExportBounds $target
        $view = Get-ExportBounds $work
        if ($rect.Width -gt 8 -and $rect.Height -gt 8 -and $rect.Top -ge ($view.Top - 1) -and $rect.Bottom -le ($view.Bottom + 1)) {
            Assert-Inside $name $rect
            return $rect
        }
        $before = $rect.Top
        $overflow = $rect.Bottom - $view.Bottom
        $code = 1
        if ($rect.Top -lt $view.Top) { $overflow = $rect.Top - $view.Top; $code = 0 }
        $steps = [int][Math]::Ceiling([Math]::Abs($overflow) / 5.0) + 1
        if ($steps -gt 24) { $steps = 24 }
        for ($n = 0; $n -lt $steps; $n++) { [DialogDrive]::Line($panel, $code) }
        Start-Sleep -Milliseconds 30
        $moved = (Get-ExportBounds $target).Top
        if ([Math]::Abs($moved - $before) -lt 3 -and $i -gt 1) { break }
        $previousTop = $moved
    }
    $end = Get-ExportBounds $target
    $endView = Get-ExportBounds $work
    Fail ("could not scroll $name into the work area startTop=$($first.Top) startBottom=$($first.Bottom) viewTop=$($firstView.Top) viewBottom=$($firstView.Bottom) endTop=$($end.Top) endBottom=$($end.Bottom) viewTop2=$($endView.Top) viewBottom2=$($endView.Bottom) lastMoveTop=$previousTop")
}

function Use-CardRange($win, [string]$name) {
    $rect = Scroll-IntoView $win $name
    $card = Get-Named $win $name
    $combo = [DialogDrive]::FirstCombo([IntPtr]$card.Current.NativeWindowHandle)
    if ($combo -eq [IntPtr]::Zero) { Fail "range combo missing on $name" }
    $before = [DialogDrive]::ComboIndex($combo)
    $next = 0
    if ($before -eq 0) { $next = 1 }
    [DialogDrive]::SelectCombo($combo, $next)
    Start-Sleep -Milliseconds 100
    if ([DialogDrive]::ComboIndex($combo) -eq $before) { Fail "range did not change on $name" }
    [DialogDrive]::SelectCombo($combo, $before)
    return $rect
}

function Click-ExportAsync($proc, [string]$name) {
    foreach ($child in [DialogDrive]::Descendants($proc.MainWindowHandle)) {
        if ([DialogDrive]::TextOf($child) -eq $name) {
            if (-not [DialogDrive]::PostClick($child)) { Fail "post failed $name" }
            return
        }
    }
    Fail "button not found: $name"
}

function Wait-Dialog([string[]]$parts, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        foreach ($part in $parts) {
            $hwnd = [DialogDrive]::FindVisible($part)
            if ($hwnd -ne [IntPtr]::Zero) { return $hwnd }
        }
        Start-Sleep -Milliseconds 120
    } while ((Get-Date) -lt $deadline)
    Fail ("dialog missing " + ($parts -join '/'))
}

function Find-DialogButton($dialog, [string]$part) {
    foreach ($child in [DialogDrive]::Descendants($dialog)) {
        $cls = [DialogDrive]::ClassOf($child)
        $text = [DialogDrive]::TextOf($child)
        if ($cls.IndexOf('BUTTON', [StringComparison]::OrdinalIgnoreCase) -ge 0 -and $text.IndexOf($part, [StringComparison]::Ordinal) -ge 0) {
            return $child
        }
    }
    return [IntPtr]::Zero
}

function Set-DialogPath($dialog, [string]$value) {
    $named = [DialogDrive]::GetDlgItem($dialog, 0x047C)
    $best = $named
    if ($best -eq [IntPtr]::Zero) {
        $bestY = -1
        foreach ($child in [DialogDrive]::Descendants($dialog)) {
            $cls = [DialogDrive]::ClassOf($child)
            if ($cls.IndexOf('EDIT', [StringComparison]::OrdinalIgnoreCase) -lt 0 -and $cls.IndexOf('COMBOBOX', [StringComparison]::OrdinalIgnoreCase) -lt 0) { continue }
            $rect = New-Object DialogDrive+RECT
            [void][DialogDrive]::GetWindowRect($child, [ref]$rect)
            if ($rect.Top -ge $bestY) { $bestY = $rect.Top; $best = $child }
        }
    }
    if ($best -eq [IntPtr]::Zero) { Fail 'dialog path box missing' }
    [void][DialogDrive]::SendText($best, 0x000C, [IntPtr]::Zero, $value)
}

function Complete-Dialog($dialog, [string]$buttonPart) {
    $button = Find-DialogButton $dialog $buttonPart
    if ($button -eq [IntPtr]::Zero) { Fail "dialog button missing $buttonPart" }
    [void][DialogDrive]::SendMessage($button, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
    $deadline = (Get-Date).AddSeconds(5)
    do {
        if (-not [DialogDrive]::IsWindowVisible($dialog)) { return }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    Fail "dialog stayed open after $buttonPart"
}

function Set-DialogEdit($dialog, [string]$accessible, [string]$value) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($dialog)
    $cond = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty, $accessible)
    $edit = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($edit -eq $null) { Fail "edit missing $accessible" }
    [void][DialogDrive]::SendText([IntPtr]$edit.Current.NativeWindowHandle, 0x000C, [IntPtr]::Zero, $value)
}

function Press-DialogButton($dialog, [string]$part) {
    $button = Find-DialogButton $dialog $part
    if ($button -eq [IntPtr]::Zero) { Fail "dialog button missing $part" }
    [void][DialogDrive]::SendMessage($button, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
}

function Dialog-Contains($dialog, [string]$part) {
    foreach ($child in [DialogDrive]::Descendants($dialog)) {
        if ([DialogDrive]::TextOf($child).IndexOf($part, [StringComparison]::Ordinal) -ge 0) { return $true }
    }
    return $false
}

function Wait-DialogClosed($dialog, [string]$what) {
    $deadline = (Get-Date).AddSeconds(5)
    do {
        if (-not [DialogDrive]::IsWindowVisible($dialog)) { return }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    Fail "$what stayed open"
}

function Confirm-Folder([string]$directory) {
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
    $dialog = Wait-Dialog @('选择本轮CSV目录') 8
    Set-DialogEdit $dialog '导出目录输入' $directory
    Press-DialogButton $dialog '确定'
    Wait-DialogClosed $dialog 'folder dialog'
}

function Exercise-Folder([string]$directory) {
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
    $dialog = Wait-Dialog @('选择本轮CSV目录') 8
    $browse = Find-DialogButton $dialog '浏览'
    if ($browse -eq [IntPtr]::Zero) { Fail 'browse button missing' }
    [void][DialogDrive]::PostClick($browse)
    $browser = Wait-Dialog @('浏览文件夹') 8
    Press-DialogButton $browser '取消'
    Start-Sleep -Milliseconds 300
    if (-not [DialogDrive]::IsWindowVisible($dialog)) { Fail 'browse cancel closed the export dialog' }
    Set-DialogEdit $dialog '导出目录输入' $directory
    Set-DialogEdit $dialog '导出目录输入' ''
    Press-DialogButton $dialog '确定'
    Start-Sleep -Milliseconds 250
    if (-not [DialogDrive]::IsWindowVisible($dialog)) { Fail 'cleared directory closed the export dialog' }
    if (-not (Dialog-Contains $dialog '请选择目录')) { Fail 'cleared directory had no prompt' }
    $early = @(Get-ChildItem -LiteralPath $directory -Filter '*.csv' -ErrorAction SilentlyContinue)
    if ($early.Count -ne 0) { Fail 'cleared directory still wrote a csv' }
    Set-DialogEdit $dialog '导出目录输入' 'C:\bad|path'
    Press-DialogButton $dialog '确定'
    Start-Sleep -Milliseconds 250
    if (-not [DialogDrive]::IsWindowVisible($dialog)) { Fail 'invalid path closed the export dialog' }
    if (-not (Dialog-Contains $dialog '路径无效')) {
        $bits = New-Object System.Collections.Generic.List[string]
        foreach ($child in [DialogDrive]::Descendants($dialog)) {
            $text = [DialogDrive]::TextOf($child)
            if ($text.Length -gt 0) { $bits.Add($text) }
        }
        Fail ("invalid path had no feedback: " + ($bits -join ' | '))
    }
    Set-DialogEdit $dialog '导出目录输入' ('"' + $directory + '"')
    Press-DialogButton $dialog '确定'
    Wait-DialogClosed $dialog 'quoted folder'
}

function Reject-FrameName($dialog, [string]$name, [string]$forbidden) {
    Set-DialogEdit $dialog '导出文件名输入' $name
    Press-DialogButton $dialog '确定'
    Start-Sleep -Milliseconds 250
    if (-not [DialogDrive]::IsWindowVisible($dialog)) { Fail "$name closed the save dialog" }
    if (-not (Dialog-Contains $dialog '必须以')) { Fail "identity warning missing for $name" }
    if ((Test-Path -LiteralPath $forbidden)) { Fail "$name was written" }
}

function Cancel-Save {
    $dialog = Wait-Dialog @('保存第') 8
    Complete-Dialog $dialog '取消'
}

function Open-FrameMenu($win, [string]$frameName) {
    $rect = Scroll-IntoView $win $frameName
    $frame = Get-Named $win $frameName
    $handle = [IntPtr]$frame.Current.NativeWindowHandle
    [void][ExportUi]::SetForegroundWindow([IntPtr]$win.Current.NativeWindowHandle)
    if (-not [DialogDrive]::PostMessage($handle, 0x007B, $handle, [IntPtr](-1))) { Fail "context menu failed on $frameName" }
    $deadline = (Get-Date).AddSeconds(5)
    $menu = [IntPtr]::Zero
    do {
        foreach ($popup in [DialogDrive]::VisibleWindows()) {
            if ($popup -eq [IntPtr]$win.Current.NativeWindowHandle) { continue }
            $element = [System.Windows.Automation.AutomationElement]::FromHandle($popup)
            $cond = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty, '保存该框所示轮次')
            $item = $element.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$cond)
            if ($item) { $menu = $popup; break }
        }
        if ($menu -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 80
    } while ((Get-Date) -lt $deadline)
    if ($menu -eq [IntPtr]::Zero) { Fail "menu missing on $frameName frame=$handle windows=$([DialogDrive]::VisibleWindows() -join ',')" }
    $rect = $item.Current.BoundingRectangle
    [DialogDrive]::PostMouseClick($menu,[int]($rect.Left+$rect.Width/2),[int]($rect.Top+$rect.Height/2))

}

function Read-Axis($win, [string]$card, [switch]$AllowMissing) {
    $prefix = '纵轴mV 第' + $card + '张卡'
    $req = New-Object System.Windows.Automation.CacheRequest
    $req.Add([System.Windows.Automation.AutomationElement]::NameProperty)
    $ctx = $req.Activate()
    try {
        $all = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
        foreach ($el in $all) {
            $name = [string]$el.Cached.Name
            if ($name.StartsWith($prefix)) { return $name }
        }
    } finally { $ctx.Dispose() }
    if (!$AllowMissing) { Fail "axis missing for card $card" }
}

function Wait-Axis($win, [string]$card, [string]$expected) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $axis = Read-Axis $win $card -AllowMissing
        if ($axis -ceq $expected) { return }
        Start-Sleep -Milliseconds 100
    } while ($clock.Elapsed.TotalSeconds -lt 8)
    Fail "card $card axis [$axis], expected [$expected]"
}

function Save-Batch([string]$directory, $proc, [switch]$CheckInput) {
    Click-ExportAsync $proc '保存全部'
    if ($CheckInput) { Exercise-Folder $directory } else { Confirm-Folder $directory }
    Start-Sleep -Milliseconds 400
}

$shotRoot = Join-Path $ExportRoot 'layout'
New-Item -ItemType Directory -Force -Path $shotRoot | Out-Null

Write-Output 'EXPORT five then only card 3'
$batch = Join-Path $ExportRoot 'batch-round2'
$history = Join-Path $ExportRoot 'history-save'
New-Item -ItemType Directory -Force -Path $batch | Out-Null
New-Item -ItemType Directory -Force -Path $history | Out-Null
$run = Start-Export 'round2' @('--simulate','--cards','5','--sim-step-ms','80','--sim-last-ms','250','--initial-n','10','--initial-p','3')
try {
    Place-Client $run.Proc 1200 700
    Set-ExportChannel $run.Win
    Click-Export $run.Proc '开始采集'
    Wait-ExportLine $run.Win '记录摘要：' '标记1005' 15 'five fixture'
    $start = Get-Named $run.Win '开始采集'
    Assert-Inside '开始采集' (Get-ExportBounds $start)
    Use-CardRange $run.Win '卡设置第1张卡' | Out-Null
    Use-CardRange $run.Win '卡设置第5张卡' | Out-Null
    $first = Scroll-IntoView $run.Win '图框第1张卡'
    $last = Scroll-IntoView $run.Win '图框第5张卡'
    Save-Shot $run.Proc (Join-Path $shotRoot '五卡-1200x700-末框.png')
    Scroll-IntoView $run.Win '图框第1张卡' | Out-Null
    Save-Shot $run.Proc (Join-Path $shotRoot '五卡-1200x700-首框.png')
    if ($first.Height -lt 8 -or $last.Height -lt 8) { Fail 'frame rect empty' }
    Place-Client $run.Proc 1100 760
    Scroll-IntoView $run.Win '图框第5张卡' | Out-Null
    Save-Shot $run.Proc (Join-Path $shotRoot '五卡-缩放后-末框.png')
    [DialogDrive]::ShowWindow($run.Proc.MainWindowHandle, 3) | Out-Null
    Start-Sleep -Milliseconds 400
    Scroll-IntoView $run.Win '图框第1张卡' | Out-Null
    Scroll-IntoView $run.Win '图框第5张卡' | Out-Null
    Save-Shot $run.Proc (Join-Path $shotRoot '五卡-最大化-末框.png')
    Place-Client $run.Proc 1200 700
    [ExportCombo]::Select($run.Proc.MainWindowHandle, 0, 1)
    Start-Sleep -Milliseconds 150
    [ExportCombo]::Select($run.Proc.MainWindowHandle, 1, 2)
    Start-Sleep -Milliseconds 150
    Click-Export $run.Proc '开始采集'
    Wait-ExportLine $run.Win '记录摘要：' '第3张卡 第2轮 标记2003' 12 'card 3 round 2'
    $title = Get-Named $run.Win '图框第3张卡'
    if ($title -eq $null) { Fail 'card 3 frame missing' }
    $kept = Get-Named $run.Win '图框第1张卡'
    if ($kept -eq $null) { Fail 'card 1 frame missing after round 2' }
    $axisBoth = Read-Axis $run.Win '3'
    if ($axisBoth -ne '纵轴mV 第3张卡 -2005 2012') { Fail "axis before hide [$axisBoth]" }
    Hide-Legend $run.Win 'legend3CH2'
    Wait-Axis $run.Win '3' $axisBoth
    Save-Batch $batch $run.Proc -CheckInput
    $files = @(Get-ChildItem -LiteralPath $batch -Filter '*.csv' | Select-Object -ExpandProperty Name)
    if ($files.Count -ne 1 -or $files[0] -ne '第3槽_第2轮.csv') {
        $notes = New-Object System.Collections.Generic.List[string]
        $allNotes = $run.Win.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($el in $allNotes) {
            $name = [string]$el.Current.Name
            if ($name.IndexOf('保存', [StringComparison]::Ordinal) -ge 0 -or $name.IndexOf('导出', [StringComparison]::Ordinal) -ge 0 -or $name.IndexOf('取消', [StringComparison]::Ordinal) -ge 0) {
                $notes.Add($name)
            }
        }
        Fail ("batch files: [" + ($files -join ',') + "] notes: " + ($notes -join ' | '))
    }
    Assert-Csv (Join-Path $batch '第3槽_第2轮.csv') '第3槽,第2轮,总采集轮次,2' '采样点序号,CH0(mV),CH1(mV),CH2(mV),CH3(mV)'
    $before = [System.IO.File]::ReadAllText((Join-Path $batch '第3槽_第2轮.csv'), [System.Text.Encoding]::UTF8)
    Save-Batch $batch $run.Proc
    $after = [System.IO.File]::ReadAllText((Join-Path $batch '第3槽_第2轮.csv'), [System.Text.Encoding]::UTF8)
    if ($before -ne $after) { Fail 'existing csv content changed' }
    Assert-Csv (Join-Path $batch '第3槽_第2轮.csv') '第3槽,第2轮,总采集轮次,2' '采样点序号,CH0(mV),CH1(mV),CH2(mV),CH3(mV)'
    $partial = @(Get-ChildItem -LiteralPath $batch -Filter '*.partial')
    if ($partial.Count -ne 0) { Fail 'partial csv left behind' }
    Show-Legend $run.Win 'legend3CH2'
    Wait-Axis $run.Win '3' $axisBoth
    Open-FrameMenu $run.Win '图框第5张卡'
    Cancel-Save
    Start-Sleep -Milliseconds 200
    Open-FrameMenu $run.Win '图框第1张卡'
    $saveDialog = Wait-Dialog @('保存第1槽第1轮') 8
    Reject-FrameName $saveDialog '复测.csv' (Join-Path $history '复测.csv')
    Reject-FrameName $saveDialog '第5槽_第9轮.csv' (Join-Path $history '第5槽_第9轮.csv')
    Set-DialogEdit $saveDialog '导出目录输入' $history
    Set-DialogEdit $saveDialog '导出文件名输入' '第1槽_第1轮_复测.csv'
    Set-DialogEdit $saveDialog '导出目录输入' ''
    Press-DialogButton $saveDialog '确定'
    Start-Sleep -Milliseconds 250
    if (-not [DialogDrive]::IsWindowVisible($saveDialog)) { Fail 'cleared frame directory closed the dialog' }
    if (-not (Dialog-Contains $saveDialog '请选择目录')) { Fail 'cleared frame directory had no prompt' }
    if (Test-Path -LiteralPath (Join-Path $history '第1槽_第1轮_复测.csv')) { Fail 'cleared frame directory still wrote a csv' }
    Set-DialogEdit $saveDialog '导出目录输入' $history
    Set-DialogEdit $saveDialog '导出文件名输入' '第1槽_第1轮_复测.csv'
    Press-DialogButton $saveDialog '确定'
    Wait-DialogClosed $saveDialog 'legal note'
    $custom = Join-Path $history '第1槽_第1轮_复测.csv'
    Assert-Csv $custom '第1槽,第1轮,总采集轮次,2' '采样点序号,CH0(mV),CH1(mV),CH2(mV),CH3(mV)'
    $keptBytes = [System.IO.File]::ReadAllBytes($custom)
    Open-FrameMenu $run.Win '图框第1张卡'
    $saveDialog = Wait-Dialog @('保存第1槽第1轮') 8
    Set-DialogEdit $saveDialog '导出目录输入' $history
    Set-DialogEdit $saveDialog '导出文件名输入' '第1槽_第1轮_复测.csv'
    Press-DialogButton $saveDialog '确定'
    Start-Sleep -Milliseconds 300
    if (-not (Dialog-Contains $saveDialog '已保留原文件')) { Fail 'existing note file was not kept' }
    Press-DialogButton $saveDialog '取消'
    $again = [System.IO.File]::ReadAllBytes($custom)
    if ($keptBytes.Length -ne $again.Length) { Fail 'renamed csv was overwritten' }
    Assert-Csv $custom '第1槽,第1轮,总采集轮次,2' '采样点序号,CH0(mV),CH1(mV),CH2(mV),CH3(mV)'
    $canonical = Join-Path $history '第1槽_第1轮.csv'
    [System.IO.File]::WriteAllText($canonical, "原样保留`r`n", (New-Object System.Text.UTF8Encoding $true))
    Open-FrameMenu $run.Win '图框第1张卡'
    $saveDialog = Wait-Dialog @('保存第1槽第1轮') 8
    Set-DialogEdit $saveDialog '导出目录输入' $history
    Set-DialogEdit $saveDialog '导出文件名输入' '第1槽_第1轮.csv'
    Press-DialogButton $saveDialog '确定'
    Start-Sleep -Milliseconds 300
    if (-not (Dialog-Contains $saveDialog '已保留原文件')) { Fail 'different csv was not kept' }
    $sentinel = [System.IO.File]::ReadAllText($canonical, [System.Text.Encoding]::UTF8)
    if ($sentinel.IndexOf('原样保留', [StringComparison]::Ordinal) -lt 0) { Fail 'sentinel csv changed' }
    Press-DialogButton $saveDialog '取消'
    Start-Sleep -Milliseconds 200
    $names = @(Get-ChildItem -LiteralPath $history -Filter '*.csv' | Select-Object -ExpandProperty Name)
    if ($names -contains '复测.csv' -or $names -contains '第5槽_第9轮.csv') { Fail ("bad names written " + ($names -join ',')) }
    if ($names.Count -ne 2) { Fail ("history files " + ($names -join ',')) }
    Write-Output 'round2 csv ok'
} finally { Stop-Export $run }

Write-Output 'EXPORT four of five'
$fourDir = Join-Path $ExportRoot 'four-of-five'
New-Item -ItemType Directory -Force -Path $fourDir | Out-Null
$run = Start-Export 'partial' @('--simulate','--cards','5','--sim-step-ms','80','--initial-n','10','--initial-p','3')
try {
    Place-Client $run.Proc 1200 700
    Set-ExportChannel $run.Win
    Click-Export $run.Proc '开始采集'
    Wait-ExportText $run.Win '本轮已读完 4' 20 'four read'
    Click-Export $run.Proc '结束等待'
    Wait-ExportLine $run.Win '记录摘要：' '标记1004' 8 'four published'
    Save-Batch $fourDir $run.Proc
    $files = @(Get-ChildItem -LiteralPath $fourDir -Filter '*.csv' | Select-Object -ExpandProperty Name)
    if ($files.Count -ne 4) { Fail ("four-of-five count " + $files.Count + " " + ($files -join ',')) }
    if ($files -contains '第5槽_第1轮.csv') { Fail 'fifth card was exported' }
    Assert-Csv (Join-Path $fourDir '第1槽_第1轮.csv') '第1槽,第1轮,总采集轮次,1' '采样点序号,CH0(mV),CH1(mV),CH2(mV),CH3(mV)'
    Write-Output 'four-of-five ok'
} finally { Stop-Export $run }

Write-Output 'EXPORT four card config'
$all4 = Join-Path $ExportRoot 'four-cards'
New-Item -ItemType Directory -Force -Path $all4 | Out-Null
$run = Start-Export 'four' @('--simulate','--cards','4','--sim-step-ms','80','--initial-n','10','--initial-p','3')
try {
    Place-Client $run.Proc 1200 700
    Set-ExportChannel $run.Win
    Click-Export $run.Proc '开始采集'
    Wait-ExportLine $run.Win '记录摘要：' '标记1004' 12 'four config'
    Use-CardRange $run.Win '卡设置第1张卡' | Out-Null
    Use-CardRange $run.Win '卡设置第4张卡' | Out-Null
    Scroll-IntoView $run.Win '图框第1张卡' | Out-Null
    Scroll-IntoView $run.Win '图框第4张卡' | Out-Null
    Save-Shot $run.Proc (Join-Path $shotRoot '四卡-1200x700-末框.png')
    Save-Batch $all4 $run.Proc
    $files = @(Get-ChildItem -LiteralPath $all4 -Filter '*.csv' | Select-Object -ExpandProperty Name)
    if ($files.Count -ne 4) { Fail ("four-card count " + $files.Count) }
    Assert-Csv (Join-Path $all4 '第1槽_第1轮.csv') '第1槽,第1轮,总采集轮次,1' '采样点序号,CH0(mV),CH1(mV),CH2(mV),CH3(mV)'
    Write-Output 'four-card csv ok'
} finally { Stop-Export $run }

Write-Output 'EXPORT single point and constant'
$shapes = Join-Path $ExportRoot 'shapes'
New-Item -ItemType Directory -Force -Path $shapes | Out-Null
$run = Start-Export 'point' @('--simulate','--cards','4','--sim-step-ms','40','--initial-n','1','--initial-p','0')
try {
    Place-Client $run.Proc 1200 700
    Set-ExportChannel $run.Win
    [ExportCombo]::Select($run.Proc.MainWindowHandle, 0, 1)
    Click-Export $run.Proc '开始采集'
    Wait-ExportLine $run.Win '记录摘要：' '标记1001' 10 'single point'
    Scroll-IntoView $run.Win '图框第1张卡' | Out-Null
    $axis = Read-Axis $run.Win '1'
    if ($axis.IndexOf('250', [StringComparison]::Ordinal) -lt 0 -or $axis.IndexOf('-125.5', [StringComparison]::Ordinal) -lt 0) { Fail "point axis [$axis]" }
    Hide-Legend $run.Win 'legend1CH2'
    Wait-Axis $run.Win '1' '纵轴mV 第1张卡 0 250'
    Show-Legend $run.Win 'legend1CH2'
    Wait-Axis $run.Win '1' $axis
    Scroll-IntoView $run.Win '图框第1张卡' | Out-Null
    Save-Shot $run.Proc (Join-Path $shotRoot '单点-第1卡.png')
    $pointDir = Join-Path $shapes 'point'
    Save-Batch $pointDir $run.Proc
    Assert-Exact (Join-Path $pointDir '第1槽_第1轮.csv') @('第1槽,第1轮,总采集轮次,1','采样点序号,CH0(mV),CH1(mV),CH2(mV),CH3(mV)','0,250,0,-125.5,0')
    Write-Output 'point csv ok'
} finally { Stop-Export $run }

$run = Start-Export 'flat' @('--simulate','--cards','4','--sim-step-ms','40','--sim-shape','flat','--initial-n','4','--initial-p','0')
try {
    Place-Client $run.Proc 1200 700
    [ExportCombo]::Select($run.Proc.MainWindowHandle, 0, 1)
    Click-Export $run.Proc '开始采集'
    Wait-ExportLine $run.Win '记录摘要：' '标记1001' 10 'flat'
    $axis = Read-Axis $run.Win '1'
    if ($axis -ne '纵轴mV 第1张卡 250 250') { Fail "flat axis [$axis]" }
    Scroll-IntoView $run.Win '图框第1张卡' | Out-Null
    Save-Shot $run.Proc (Join-Path $shotRoot '恒值-第1卡.png')
    $flatDir = Join-Path $shapes 'flat'
    Save-Batch $flatDir $run.Proc
    Assert-Exact (Join-Path $flatDir '第1槽_第1轮.csv') @('第1槽,第1轮,总采集轮次,1','采样点序号,CH0(mV)','0,250','1,250','2,250','3,250')
    Write-Output 'flat csv ok'
} finally { Stop-Export $run }

$run = Start-Export 'zero' @('--simulate','--cards','4','--sim-step-ms','40','--sim-shape','zero','--initial-n','4','--initial-p','0')
try {
    Place-Client $run.Proc 1200 700
    [ExportCombo]::Select($run.Proc.MainWindowHandle, 0, 1)
    Click-Export $run.Proc '开始采集'
    Wait-ExportLine $run.Win '记录摘要：' '标记1001' 10 'zero'
    $axis = Read-Axis $run.Win '1'
    if ($axis -ne '纵轴mV 第1张卡 0 0') { Fail "zero axis [$axis]" }
    Scroll-IntoView $run.Win '图框第1张卡' | Out-Null
    Save-Shot $run.Proc (Join-Path $shotRoot '零值-第1卡.png')
    $zeroDir = Join-Path $shapes 'zero'
    Save-Batch $zeroDir $run.Proc
    Assert-Exact (Join-Path $zeroDir '第1槽_第1轮.csv') @('第1槽,第1轮,总采集轮次,1','采样点序号,CH0(mV)','0,0','1,0','2,0','3,0')
    Write-Output 'zero csv ok'
} finally { Stop-Export $run }

Write-Output 'EXPORT CHECKS PASSED'
