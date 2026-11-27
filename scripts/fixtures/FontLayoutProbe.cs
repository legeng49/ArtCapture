using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

// A net48 x64 host with a real Win32 manifest so PowerShell's own DPI mode cannot affect the measurements.
internal static class FontLayoutProbe
{
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int GetObject(IntPtr font, int length, [Out] byte[] logFont);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    delegate bool VisitWindow(IntPtr hwnd, IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, VisitWindow visit, IntPtr state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")] static extern IntPtr GetText(IntPtr hwnd, int msg, int length, StringBuilder text);
    [StructLayout(LayoutKind.Sequential)] struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Bounds rect);

    static readonly List<string> report = new List<string> { "context,group,control,type,dpi,points,lfHeight,width,height,fontSource" };
    static readonly BindingFlags members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    static string context;

    static object Field(object target, string name)
    {
        return target.GetType().GetField(name, members).GetValue(target);
    }

    static void Check(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException(message);
    }

    static void CheckCorners(Assembly app)
    {
        using (var root = new Panel { BackColor = Color.FromArgb(57, 79, 101) })
        using (var inner = new Panel { BackColor = Color.Transparent })
        {
            root.Controls.Add(inner);
            foreach (string name in new[] { "ModernButton", "ChannelPillCheckBox", "StatusPill" })
            using (var c = (Control)Activator.CreateInstance(app.GetType("ArtCapture." + name), true))
            using (var bitmap = new Bitmap(100, 32))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                inner.Controls.Add(c);
                c.Size = bitmap.Size;
                graphics.Clear(Color.Magenta);
                using (var paint = new PaintEventArgs(graphics, c.ClientRectangle))
                    c.GetType().GetMethod("OnPaint", members).Invoke(c, new object[] { paint });
                foreach (int x in new[] { 0, bitmap.Width - 1 })
                    foreach (int y in new[] { 0, bitmap.Height - 1 })
                        Check(bitmap.GetPixel(x,y).ToArgb() == root.BackColor.ToArgb(), name + ": parent color missing at rounded corner");
            }
        }
    }

    // Query the exported EXE itself. Only native EDIT and COMBOBOX windows expose WM_GETFONT.
    static void MeasureRelease(string exe, string output)
    {
        using (var process = Process.Start(new ProcessStartInfo(exe, "--simulate --cards 5") { UseShellExecute = false }))
        {
            try
            {
                process.WaitForInputIdle(15000);
                var clock = Stopwatch.StartNew();
                while (process.MainWindowHandle == IntPtr.Zero && !process.HasExited && clock.ElapsedMilliseconds < 15000)
                {
                    System.Threading.Thread.Sleep(50);
                    process.Refresh();
                }
                IntPtr top = process.MainWindowHandle;
                Check(top != IntPtr.Zero, "Release did not open its main window.");
                uint dpi = GetDpiForWindow(top);
                var lines = new List<string> { "type,text,dpi,lfHeight,width,height" };
                int combos = 0, numericEditors = 0;
                EnumChildWindows(top, delegate(IntPtr hwnd, IntPtr unused)
                {
                    var cls = new StringBuilder(128);
                    GetClassName(hwnd, cls, cls.Capacity);
                    bool combo = cls.ToString().Contains(".COMBOBOX.");
                    if (!combo && !cls.ToString().Contains(".EDIT.")) return true;
                    var text = new StringBuilder(256);
                    GetText(hwnd, 0x000D, text.Capacity, text);
                    var data = new byte[92];
                    int bytes = GetObject(SendMessage(hwnd, 0x31, IntPtr.Zero, IntPtr.Zero), data.Length, data);
                    int height = BitConverter.ToInt32(data, 0);
                    Bounds box;
                    bool sized = GetWindowRect(hwnd, out box);
                    string label = text.ToString();
                    if (combo) combos++;
                    if (label == "100.000" || label == "10000" || label == "1000" || label == "60") numericEditors++;
                    // Return an invalid row to the calling frame rather than throw across a Win32 callback.
                    lines.Add(string.Format(CultureInfo.InvariantCulture, "{0},\"{1}\",{2},{3},{4},{5}",
                        combo ? "COMBOBOX" : "EDIT", label.Replace("\"", "\"\""), dpi, bytes == data.Length && sized ? height : 0,
                        box.Right - box.Left, box.Bottom - box.Top));
                    return true;
                }, IntPtr.Zero);
                Check(combos >= 5 && numericEditors >= 4, "Missing settings in native release process.");
                File.WriteAllLines(output, lines, new UTF8Encoding(true));
            }
            finally
            {
                if (!process.HasExited && (!process.CloseMainWindow() || !process.WaitForExit(5000))) process.Kill();
            }
        }
    }

    static void Measure(string group, string name, Control control)
    {
        uint dpi = GetDpiForWindow(control.Handle);
        Check(dpi == control.DeviceDpi, "Native and managed DPI differ: " + name);
        if (control is Panel || control is NumericUpDown)
        {
            report.Add(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4},{5:0.#},,{6},{7},outer box",
                context, group, name, control.GetType().Name, dpi, control.Font.SizeInPoints, control.Width, control.Height));
            return;
        }
        IntPtr font = SendMessage(control.Handle, 0x31, IntPtr.Zero, IntPtr.Zero);
        bool own = font == IntPtr.Zero;
        Check(!own || (!(control is ComboBox) && !(control is TextBox)), "No native font: " + name);
        if (own) font = control.Font.ToHfont(); // Owner-painted labels/buttons report NULL to WM_GETFONT.
        int height;
        try
        {
            var data = new byte[92];
            Check(GetObject(font, data.Length, data) == data.Length, "Unreadable LOGFONT: " + name);
            height = BitConverter.ToInt32(data, 0);
        }
        finally { if (own) DeleteObject(font); }
        int expected = -(int)Math.Round(control.Font.SizeInPoints * dpi / 72d, MidpointRounding.AwayFromZero);
        Check(Math.Abs(height - expected) <= 1, name + ": lfHeight=" + height + ", expected " + expected);
        report.Add(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4},{5:0.#},{6},{7},{8},{9}",
            context, group, name, control.GetType().Name, dpi, control.Font.SizeInPoints, height,
            control.Width, control.Height, own ? "PaintFont.ToHfont" : "WM_GETFONT"));
    }

    static void CheckDialog(Form form, string method, object[] args, bool timing)
    {
        Exception error = null;
        bool inspected = false;
        using (var timer = new Timer { Interval = 30 })
        {
            timer.Tick += delegate
            {
                Form dialog = Application.OpenForms.Count > 0 ? Application.OpenForms[Application.OpenForms.Count - 1] : null;
                if (dialog == null || !dialog.Modal) return;
                timer.Stop();
                try
                {
                    int editors = 0, index = 0;
                    var boxes = new List<Rectangle>();
                    foreach (Control c in dialog.Controls)
                    {
                        Check(dialog.ClientRectangle.Contains(c.Bounds), method + ": clipped control " + c.Name);
                        foreach (var previous in boxes)
                            Check(!previous.IntersectsWith(c.Bounds), method + ": overlapping control " + c.Text);
                        boxes.Add(c.Bounds);
                        if ((c is Label || c is Button) && c.Text.Length > 0)
                        {
                            using (var g = c.CreateGraphics())
                            {
                                var flags = c is Button ? TextFormatFlags.SingleLine | TextFormatFlags.NoPadding : TextFormatFlags.WordBreak;
                                Size text = TextRenderer.MeasureText(g, c.Text, c.Font, new Size(c.ClientSize.Width, int.MaxValue),
                                    flags | TextFormatFlags.NoPrefix);
                                Check(text.Width <= c.ClientSize.Width && text.Height <= c.ClientSize.Height,
                                    method + ": clipped text " + c.Text + " needs " + text + " in " + c.ClientSize);
                            }
                        }
                        if (c is NumericUpDown)
                        {
                            Check(c.GetType().Name == "ThemedNumericUpDown", "Found unthemed time-axis input");
                            editors++;
                        }
                        Measure(method, "control" + index++, c);
                    }
                    Check(!timing || editors == 10, "Expected ten timing inputs for five offline files");
                    inspected = true;
                }
                catch (Exception ex) { error = ex; }
                finally { dialog.DialogResult = DialogResult.Cancel; }
            };
            timer.Start();
            form.GetType().GetMethod(method, members).Invoke(form, args);
            if (error != null) throw error;
            Check(inspected, "Did not inspect modal dialog: " + method);
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            context = args[1];
            if (context == "ReleaseNative") { MeasureRelease(args[0], args[2]); return 0; }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var app = Assembly.LoadFrom(args[0]);
            CheckCorners(app);
            var request = Activator.CreateInstance(app.GetType("ArtCapture.LaunchRequest"), true);
            request.GetType().GetField("Simulate").SetValue(request, true);
            request.GetType().GetField("Cards").SetValue(request, 5);
            var session = app.GetType("ArtCapture.AppSession").GetMethod("Create").Invoke(null, new[] { request });
            using (var form = (Form)Activator.CreateInstance(app.GetType("ArtCapture.MainForm"), new[] { session }))
            {
                IntPtr hwnd = form.Handle;
                form.ClientSize = new Size(form.LogicalToDeviceUnits(1200), form.LogicalToDeviceUnits(700));
                form.PerformLayout();
                foreach (var name in new[] { "startButton", "modeCombo", "actionNote", "bannerTitle", "modeHint",
                    "sampleRate", "sampleRateUnit", "totalPoints", "preTrigger", "triggerWait", "totalDurationBox" })
                {
                    var c = (Control)Field(form, name);
                    Measure("settings", name, c);
                    if (c is NumericUpDown)
                        foreach (Control child in c.Controls)
                            if (child is TextBox) Measure("settings", name + ".EDIT", child);
                }
                var rate = (Control)Field(form, "sampleRate");
                var duration = (Control)Field(form, "totalDurationBox");
                Measure("settings", "durationBorder", duration.Parent);
                Check(duration.Parent.Height == rate.Height, "Duration border and numeric heights differ");
                Check(((Control)Field(form, "sampleRateUnit")).Height == rate.Height, "Numeric and combo box heights differ");
                var row = ((IList)Field(form, "rows"))[0];
                foreach (var name in new[] { "modelBox", "rangeBox", "sourceBox", "channelBox", "edgeBox", "thresholdBox", "participation" })
                    Measure("card", name, (Control)Field(row, name));
                if (args.Length > 3)
                {
                    Type record = app.GetType("ArtCapture.StoredRecord");
                    var records = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(record));
                    for (int i = 1; i <= 5; i++)
                    {
                        object r = Activator.CreateInstance(record);
                        record.GetField("CardIndex").SetValue(r, i);
                        record.GetField("RoundNumber").SetValue(r, 2);
                        record.GetField("TotalPoints").SetValue(r, 10000);
                        records.Add(r);
                    }
                    CheckDialog(form, "AskExportDirectory", new object[] { records, 2 }, false);
                    CheckDialog(form, "SaveFrameRecord", new object[] { records[0] }, false);
                    CheckDialog(form, "SaveNamedPreset", new object[0], false);
                    CheckDialog(form, "ConfirmCsvTiming", new object[] { records }, true);
                }
            }
            File.WriteAllLines(args[2], report, new UTF8Encoding(true));
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
