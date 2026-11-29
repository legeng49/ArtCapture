using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

public static class VisualWindows {
    delegate bool Visitor(IntPtr hwnd, IntPtr param);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool EnumWindows(Visitor visitor, IntPtr param);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr window, Visitor visitor, IntPtr param);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int size);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd,out Rect rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref Point location);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, int flag);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, int flags);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr hwnd,int msg,IntPtr w,IntPtr l,int flags,int timeout,out IntPtr result);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, int flags);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    static string Caption(IntPtr hwnd) { var text=new StringBuilder(512); GetWindowText(hwnd,text,text.Capacity); return text.ToString(); }
    public static IntPtr Dialog(int pid, string caption) {
        IntPtr found=IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr _) {
            uint id; GetWindowThreadProcessId(h,out id);
            if(id!=pid || !IsWindowVisible(h) || Caption(h)!=caption) return true;
            found=h; return false;
        },IntPtr.Zero); return found;
    }
    public static IntPtr Child(IntPtr form, string caption) {
        IntPtr found=IntPtr.Zero;
        EnumChildWindows(form,delegate(IntPtr h, IntPtr _) {
            if(!IsWindowVisible(h) || Caption(h)!=caption) return true;
            found=h; return false;
        },IntPtr.Zero); return found;
    }
    public static bool Click(IntPtr form, string caption) {
        IntPtr h=Child(form,caption);
        return h!=IntPtr.Zero && IsWindowEnabled(h) && PostMessage(h,0x00F5,IntPtr.Zero,IntPtr.Zero);
    }
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint dx,uint dy,uint data,UIntPtr extra);
    public static void RaiseTestWindow(IntPtr window) {
        SetWindowPos(window,new IntPtr(-1),0,0,0,0,3);
    }
    public static bool ClickPoint(int process,int x,int y) {
        uint owner;
        var point=new Point(x,y);
        GetWindowThreadProcessId(WindowFromPoint(point),out owner);
        if(owner!=process || !SetCursorPos(x,y)) return false;
        GetWindowThreadProcessId(WindowFromPoint(point),out owner);
        if(owner!=process) return false;
        mouse_event(2,0,0,0,UIntPtr.Zero);
        mouse_event(4,0,0,0,UIntPtr.Zero);
        return true;
    }
    public static void Position(IntPtr window, int x, int y, int w, int h) {
        if(!SetWindowPos(window,IntPtr.Zero,x,y,w,h,0x14)) throw new InvalidOperationException("SetWindowPos");
    }
    public static bool Capture(IntPtr window,string path,bool requireFiveTraces) {
        Rect client;
        var origin=Point.Empty;
        if(!GetClientRect(window,out client) || !ClientToScreen(window,ref origin))
            throw new InvalidOperationException("Cannot locate the client area.");
        // Capture the composited client, checking that it belongs to the test window.
        SetWindowPos(window,new IntPtr(-1),0,0,0,0,0x13);
        try {
            // Finish the form's queued layout and descendant paint operations before reading the compositor.
            IntPtr response;
            if(SendMessageTimeout(window,0,IntPtr.Zero,IntPtr.Zero,2,5000,out response)==IntPtr.Zero)
                throw new InvalidOperationException("Window is not responding.");
            RedrawWindow(window,IntPtr.Zero,IntPtr.Zero,0x0185);
            DwmFlush();
            if(client.Right<1 || client.Bottom<1) throw new InvalidOperationException("Empty window.");
            for(int y=0;y<client.Bottom;y+=24)
                for(int x=0;x<client.Right;x+=24) {
                    var screen=new Point(origin.X+x,origin.Y+y);
                    if(GetAncestor(WindowFromPoint(screen),2)!=window)
                        return false;
                }
            using(var bitmap=new Bitmap(client.Right,client.Bottom)) {
                using(var g=Graphics.FromImage(bitmap))
                    g.CopyFromScreen(origin,Point.Empty,bitmap.Size,CopyPixelOperation.SourceCopy);
                if(requireFiveTraces && !HasFiveTraces(bitmap)) return false;
                bitmap.Save(path,ImageFormat.Png);
                return true;
            }
        } finally { SetWindowPos(window,new IntPtr(-2),0,0,0,0,0x13); }
    }
    // The fixture displays the green CH2 trace in each of five vertical plots.
    static bool HasFiveTraces(Bitmap image) {
        for(int band=0;band<5;band++) {
            int pixels=0;
            for(int x=image.Width*45/100;x<image.Width*95/100;x+=4) {
                for(int y=image.Height*(8+18*band)/100;y<image.Height*(26+18*band)/100;y++) {
                    var c=image.GetPixel(x,y);
                    if(c.G>90 && c.G-c.R>=65 && c.G-c.B>10) {pixels++;break;}
                }
            }
            if(pixels<image.Width/24) return false;
        }
        return true;
    }
}
