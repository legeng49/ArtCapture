param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),
    [string]$Evidence = $env:ARTCAPTURE_ROUND024_EVIDENCE
)
$ErrorActionPreference = 'Stop'
$env:ARTCAPTURE_NO_PREFS = '1'
$env:ARTCAPTURE_NO_UPDATE = '1'
$exe = (Resolve-Path -LiteralPath $Exe).Path
$root = Split-Path -Parent $PSScriptRoot
$build = [IO.Directory]::CreateDirectory((Join-Path $root 'build\round024')).FullName
if (!$Evidence) { $Evidence = $build }
$evidence = [IO.Directory]::CreateDirectory($Evidence).FullName
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$manifest = [IO.File]::ReadAllText((Join-Path $root 'src\ArtCapture\Properties\app.manifest'))
$config = [IO.File]::ReadAllText($exe + '.config')
$source = @'
using System;
using System.Collections;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

static class StatsDpiProbe
{
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr handle);
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    const TextFormatFlags SingleLine = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
    static bool sawCompact, sawFull, bad;
    static T Field<T>(object obj, string name) { return (T)obj.GetType().GetField(name, Private).GetValue(obj); }
    static void Set(object obj, string name, object value) { obj.GetType().GetField(name, Private).SetValue(obj, value); }
    static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    static int Px(Form form, int value) { return (value * form.DeviceDpi + 48) / 96; }

    static void Wait(Func<bool> ready)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            Application.DoEvents();
            if (ready()) return;
            Thread.Sleep(15);
        } while (clock.ElapsedMilliseconds < 8000);
        throw new TimeoutException("simulated waveform frames did not publish");
    }

    static Rectangle Ink(Bitmap bitmap, Color background)
    {
        int left = bitmap.Width, top = bitmap.Height, right = -1, bottom = -1;
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
        {
            Color p = bitmap.GetPixel(x, y);
            if (Math.Abs(p.R - background.R) + Math.Abs(p.G - background.G) + Math.Abs(p.B - background.B) < 55) continue;
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x);
            bottom = Math.Max(bottom, y);
        }
        return right < 0 ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
    }

    static void CheckBadge(Control frame, string context, bool focused)
    {
        var badge = Field<Label>(frame, "statLabel");
        var heading = Field<Panel>(frame, "heading");
        var title = Field<Label>(frame, "title");
        var focus = Field<Button>(frame, "focusButton");
        var tools = Field<FlowLayoutPanel>(frame, "tools");
        var legend = Field<FlowLayoutPanel>(frame, "legend");
        bool full = badge.Text.StartsWith("Min ") && badge.Text.Contains("   Max ") && badge.Text.Contains("   Vpp ");
        bool compact = badge.Text.StartsWith("Vpp ");
        sawCompact |= compact;
        sawFull |= full;
        bool expectsFull = focused || context.Contains("-wide-");
        Check(badge.Visible && badge.Name == "waveStats" && badge.Text.EndsWith(" mV") &&
            !badge.Text.Any(c => c == '\r' || c == '\n') && (expectsFull ? full : compact),
            "invalid badge " + context + " [" + badge.Text + "]");
        Check(heading.ClientRectangle.Contains(badge.Bounds) && !badge.Bounds.IntersectsWith(title.Bounds) &&
            !badge.Bounds.IntersectsWith(focus.Bounds), "badge/title/focus overlap " + context);
        foreach (var pane in new[] { tools, legend })
        foreach (Control button in pane.Controls)
        {
            var rect = button.Bounds;
            rect.Offset(pane.Location);
            Check(!rect.IntersectsWith(badge.Bounds), "badge overlaps " + button.Text + " " + context);
        }
        var size = Size.Empty;
        using (var dc = badge.CreateGraphics())
            size = TextRenderer.MeasureText(dc, badge.Text, badge.Font, Size.Empty, SingleLine);
        Check(badge.Width >= size.Width && badge.Height >= size.Height,
            "not enough room for measured badge " + context + ": " + badge.Size + " versus " + size);
        using (var actual = new Bitmap(badge.Width, badge.Height))
        using (var expected = new Bitmap(badge.Width, badge.Height))
        {
            badge.DrawToBitmap(actual, badge.ClientRectangle);
            Color background = actual.GetPixel(0, 0);
            using (var g = Graphics.FromImage(expected))
            {
                g.Clear(background);
                TextRenderer.DrawText(g, badge.Text, badge.Font, badge.ClientRectangle, badge.ForeColor,
                    SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            Rectangle ink = Ink(actual, background), target = Ink(expected, background);
            Check(!target.IsEmpty && !ink.IsEmpty && Math.Abs(ink.Left - target.Left) <= 1 &&
                Math.Abs(ink.Right - target.Right) <= 1 && Math.Abs(ink.Top - target.Top) <= 1 &&
                Math.Abs(ink.Bottom - target.Bottom) <= 1,
                "badge paint clipped, wrapped, or off-center " + context + ": " + ink + " versus " + target +
                " [" + badge.Text + "]");
            Console.WriteLine("PASS " + context + " label " + badge.Width + "x" + badge.Height +
                " text " + size.Width + "x" + size.Height + " ink " + ink.Width + "x" + ink.Height + " " + badge.Text);
        }
    }

    static void Snapshot(Form form, string file)
    {
        using (var bmp = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
            bmp.Save(file, ImageFormat.Png);
        }
    }

    static void Verify(Form form, Control[] frames, string context, bool focused, string output)
    {
        foreach (var frame in frames.Where(f => f.Visible))
        {
            try { CheckBadge(frame, context + " " + frame.Name, focused); }
            catch (InvalidOperationException ex) { Console.Error.WriteLine(ex.Message); bad = true; }
        }
        Snapshot(form, Path.Combine(output, context + ".png"));
    }

    [STAThread] static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            var assembly = Assembly.LoadFrom(args[0]);
            int dpi = int.Parse(args[1]);
            var reqType = assembly.GetType("ArtCapture.LaunchRequest");
            var req = Activator.CreateInstance(reqType, true);
            reqType.GetField("Simulate").SetValue(req, true);
            reqType.GetField("Cards").SetValue(req, 4);
            reqType.GetField("InitialPoints").SetValue(req, 1000);
            reqType.GetField("InitialPreTrigger").SetValue(req, 100);
            reqType.GetField("SimStepMs").SetValue(req, 25);
            var session = assembly.GetType("ArtCapture.AppSession").GetMethod("Create").Invoke(null, new[] { req });
            using (var form = (Form)Activator.CreateInstance(assembly.GetType("ArtCapture.MainForm"), session))
            {
                form.Show();
                Application.DoEvents();
                Check(form.DeviceDpi == dpi && GetDpiForWindow(form.Handle) == dpi, "managed and native DPI must equal " + dpi);
                Field<Button>(form, "startButton").PerformClick();
                var map = Field<IDictionary>(form, "waveFrames");
                Wait(() => map.Count == 4 && !Field<Button>(form, "endButton").Enabled);
                var frames = map.Values.Cast<Control>().OrderBy(f => f.Name).ToArray();
                var focus = Field<Button>(frames[0], "focusButton");
                var arrange = form.GetType().GetMethod("LayoutWorkBody", Private);
                foreach (string theme in new[] { "Light", "Dark" })
                {
                    assembly.GetType("ArtCapture.UiTheme").GetMethod("Select").Invoke(null,
                        new[] { Enum.Parse(assembly.GetType("ArtCapture.ThemeMode"), theme) });
                    foreach (string view in new[] { "wide-sidebar", "wide-full", "narrow-full" })
                    {
                        bool narrow = view == "narrow-full";
                        form.ClientSize = new Size(Px(form, narrow ? 550 : 1680), Px(form, narrow ? 490 : 900));
                        Set(form, "showSidebar", (bool?)(view == "wide-sidebar"));
                        arrange.Invoke(form, null);
                        Application.DoEvents();
                        string prefix = dpi + "-" + theme + "-" + view;
                        Check(Field<Control>(form, "workScroll").Visible == (view == "wide-sidebar"), "wrong sidebar state " + prefix);
                        Check(frames.Count(f => f.Visible) == 4, "overview frames missing " + prefix);
                        Verify(form, frames, prefix + "-overview", false, args[2]);
                        focus.PerformClick();
                        Application.DoEvents();
                        Check(frames.Count(f => f.Visible) == 1, "single frame not expanded " + prefix);
                        Verify(form, frames, prefix + "-focused", true, args[2]);
                        focus.PerformClick();
                        Application.DoEvents();
                    }
                }
            }
            Check(sawCompact && sawFull, "both full and compact badge formats must be exercised");
            return bad ? 1 : 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
'@

$failed = @()
foreach ($dpi in 96,144) {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $build "dpi-$dpi")).FullName
    $probe = Join-Path $dir 'StatsDpiProbe'
    $xml = if ($dpi -eq 96) { $manifest.Replace('PerMonitorV2','Unaware').Replace('true/pm','false') } else { $manifest }
    $settings = if ($dpi -eq 96) { $config.Replace('PerMonitorV2','false') } else { $config }
    [IO.File]::WriteAllText("$probe.cs", $source)
    [IO.File]::WriteAllText("$probe.manifest", $xml)
    [IO.File]::WriteAllText("$probe.exe.config", $settings)
    & $csc /nologo /platform:x64 /codepage:65001 "/out:$probe.exe" "/win32manifest:$probe.manifest" /r:System.Drawing.dll /r:System.Windows.Forms.dll "$probe.cs"
    if ($LASTEXITCODE -ne 0) { throw "DPI $dpi statistics probe compilation failed ($LASTEXITCODE)" }
    & "$probe.exe" $exe $dpi $evidence
    if ($LASTEXITCODE -ne 0) { $failed += $dpi }
}
if ($failed.Count) { throw "Statistics probe failed at DPI $($failed -join ', ')" }
'ROUND 024 OK'

