using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

static class DiagnosticLayoutProbe
{
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);

    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    static object Field(object host, string name)
    {
        return host.GetType().GetField(name, Private).GetValue(host);
    }

    static void Check(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException(message);
    }

    static int Px(Form form, int units) { return (units * form.DeviceDpi + 48) / 96; }

    static void Wait(Func<bool> test)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            Application.DoEvents();
            if (test()) return;
            Thread.Sleep(15);
        } while (clock.ElapsedMilliseconds < 10000);
        throw new TimeoutException("No diagnostics completion feedback");
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            var assembly = Assembly.LoadFrom(args[0]);
            var roundType = assembly.GetType("ArtCapture.FrozenRound");
            var round = Activator.CreateInstance(roundType, true);
            roundType.GetField("TotalPoints").SetValue(round, 1000000);
            roundType.GetField("PreTriggerPoints").SetValue(round, 0);
            roundType.GetField("SampleRateHertz").SetValue(round, 10000);
            var timeout = assembly.GetType("ArtCapture.HardwareRound")
                .GetMethod("ReadbackTimeoutMilliseconds", BindingFlags.NonPublic | BindingFlags.Static);
            Environment.SetEnvironmentVariable("ARTCAPTURE_READBACK_TIMEOUT_MS", "1");
            long longMs = (long)timeout.Invoke(null, new[] { round });
            Check(longMs == long.Parse(args[3]) + 100000, "long record timeout " + longMs);
            roundType.GetField("PreTriggerPoints").SetValue(round, 999999);
            Check((long)timeout.Invoke(null, new[] { round }) == long.Parse(args[3]) + 1, "post-trigger ceiling");
            roundType.GetField("SampleRateHertz").SetValue(round, 0);
            Check((long)timeout.Invoke(null, new[] { round }) == long.Parse(args[3]), "invalid frequency fallback");
            Console.WriteLine("PASS readback long record {0} ms, test environment ignored by Release", longMs);
            var request = Activator.CreateInstance(assembly.GetType("ArtCapture.LaunchRequest"), true);
            request.GetType().GetField("Simulate").SetValue(request, true);
            request.GetType().GetField("Cards").SetValue(request, 5);
            var session = assembly.GetType("ArtCapture.AppSession").GetMethod("Create").Invoke(null, new[] { request });
            using (var form = (Form)Activator.CreateInstance(assembly.GetType("ArtCapture.MainForm"), session))
            {
                form.Show();
                Application.DoEvents();
                var details = (Panel)Field(form, "detailsPanel");
                var diag = (Button)Field(form, "exportDiagnostics");
                var open = (Button)Field(form, "openLogs");
                var copy = (Button)Field(form, "copyDetails");
                var first = details.Controls.OfType<Label>().First();
                var note = (Label)Field(form, "actionNote");
                var output = args[1];
                var logDir = Path.Combine(output, "fixture-logs");
                Directory.CreateDirectory(logDir);
                DateTime stamp = DateTime.UtcNow;
                for (int i = 0; i < 12; i++)
                {
                    string log = Path.Combine(logDir, (i % 2 == 0 ? "capture-" : "discovery-") + i + ".txt");
                    File.WriteAllText(log, "sample log " + i);
                    File.SetLastWriteTimeUtc(log, stamp.AddMinutes(30 + i));
                }
                File.WriteAllText(Path.Combine(logDir, "untargeted.txt"), "must not be added");
                assembly.GetType("ArtCapture.AcquisitionTrace").GetField("LastDirectory", BindingFlags.NonPublic | BindingFlags.Static)
                    .SetValue(null, logDir);
                ((Button)Field(form, "detailsButton")).PerformClick();
                Application.DoEvents();
                int expectedDpi = int.Parse(args[2]);
                uint nativeDpi = GetDpiForWindow(form.Handle);
                Check(form.DeviceDpi == expectedDpi && nativeDpi == expectedDpi,
                    "unexpected DPI managed=" + form.DeviceDpi + " native=" + nativeDpi);
                foreach (string theme in new[] { "light", "dark" })
                {
                    foreach (int width in new[] { 550, 1060 })
                    {
                        form.ClientSize = new Size(Px(form, width), Px(form, 690));
                        Application.DoEvents();
                        Check(diag.Visible && diag.Name == "exportDiagnostics" && diag.Right < open.Left &&
                            open.Right < copy.Left && diag.Top == open.Top && open.Top == copy.Top,
                            "command row order: " + theme + " " + width);
                        foreach (var button in new[] { diag, open, copy })
                        {
                            Size ink = TextRenderer.MeasureText(button.Text, button.Font);
                            Check(details.ClientRectangle.Contains(button.Bounds) && ink.Width <= button.Width && ink.Height <= button.Height,
                                "button text or bounds clipped: " + button.Text);
                            Check(!first.Bounds.IntersectsWith(button.Bounds), "first detail overlaps " + button.Text);
                        }
                        Check(details.ClientRectangle.Contains(first.Bounds), "first detail clipped");
                        if (width == 1060)
                        {
                            using (var shot = new Bitmap(form.Width, form.Height))
                            {
                                form.DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size));
                                shot.Save(Path.Combine(output, "details-" + theme + ".png"));
                            }
                        }
                    }
                    ((Button)Field(form, "themeButton")).PerformClick();
                }

                string dest = Path.Combine(output, "diagnostics.zip");
                File.WriteAllText(dest, "prior output");
                Environment.SetEnvironmentVariable("ARTCAPTURE_DIAG_ZIP", dest);
                diag.PerformClick();
                Wait(() => note.Text.StartsWith("诊断包已导出：") && diag.Enabled);
                Check(note.Text.Contains(dest) && File.Exists(dest), "ZIP was not published");
                Environment.SetEnvironmentVariable("ARTCAPTURE_DIAG_ZIP", Path.Combine(output, "no-such-directory", "diagnostics.zip"));
                diag.PerformClick();
                Wait(() => note.Text.StartsWith("导出诊断包失败：") && diag.Enabled);
                Check(Directory.GetFiles(output, "*.tmp").Length == 0, "temporary ZIP left behind");

                var profile = Path.Combine(output, "fixture-profile");
                var slots = Directory.CreateDirectory(Path.Combine(profile, "PanelSlots"));
                File.WriteAllText(Path.Combine(profile, "presets.json"), "{ \"fixture\": true }");
                File.WriteAllText(Path.Combine(slots.FullName, "fixture-slot.txt"), "3\r\nPCI synthetic evidence");
                assembly.GetType("ArtCapture.DiagnosticBundle").GetMethod("Write", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { Path.Combine(output, "profile.zip"), "fixture", new[] { logDir }, args[0] + ".config", profile });
                Console.WriteLine("PASS DPI={0}, 550/1060 logical px, dual theme, async ZIP replace and failure path", form.DeviceDpi);
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
