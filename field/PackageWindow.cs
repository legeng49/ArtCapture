using System;
using System.Runtime.InteropServices;
using System.Text;
public static class PackageWindow {
    delegate bool Callback(IntPtr hwnd, IntPtr arg);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr hwnd, Callback callback, IntPtr arg);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder value, int length);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    public static int CountCaption(IntPtr form, string prefix) {
        int count = 0;
        EnumChildWindows(form, delegate(IntPtr child, IntPtr arg) {
            var text = new StringBuilder(512);
            GetWindowText(child, text, text.Capacity);
            if (text.ToString().StartsWith(prefix, StringComparison.Ordinal)) count++;
            return true;
        }, IntPtr.Zero);
        return count;
    }
    public static bool Click(IntPtr form, string caption) {
        IntPtr button = IntPtr.Zero;
        EnumChildWindows(form, delegate(IntPtr child, IntPtr arg) {
            var text = new StringBuilder(128);
            GetWindowText(child, text, text.Capacity);
            if (text.ToString() != caption || !IsWindowEnabled(child)) return true;
            button = child;
            return false;
        }, IntPtr.Zero);
        return button != IntPtr.Zero && PostMessage(button, 0xF5, IntPtr.Zero, IntPtr.Zero);
    }
}
