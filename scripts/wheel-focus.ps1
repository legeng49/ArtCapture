# Wheel routing intentionally rejects messages while another application has the foreground.
function Assert-WheelTestWindowActive([Windows.Forms.Form]$window) {
    if ([Windows.Forms.Form]::ActiveForm -eq $window) { return }
    if ([Windows.Forms.Form]::ActiveForm) { throw '另一个测试窗体处于活动状态，不能向主窗转发滚轮。' }
    if (!('WheelTestFocus' -as [type])) {
        Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class WheelTestFocus {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    public static void Activate(IntPtr window) {
        uint own = GetCurrentThreadId();
        if (GetWindowThreadProcessId(window, IntPtr.Zero) != own)
            throw new InvalidOperationException("Expected the test thread's own window.");
        uint active = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero);
        bool attached = active != 0 && active != own && AttachThreadInput(own, active, true);
        try { SetForegroundWindow(window); }
        finally { if (attached) AttachThreadInput(own, active, false); }
    }
}
'@
    }
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do {
        $window.Activate()
        [WheelTestFocus]::Activate($window.Handle)
        [Windows.Forms.Application]::DoEvents()
        if ([Windows.Forms.Form]::ActiveForm -eq $window) { return }
        Start-Sleep -Milliseconds 250
    } while ($timer.Elapsed.TotalSeconds -lt 8)
    throw "滚轮测试窗体无法获得前台：测试 HWND=$($window.Handle)，前台 HWND=$([WheelTestFocus]::GetForegroundWindow())"
}
