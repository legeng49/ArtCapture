param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),
    [string]$Evidence = $env:ARTCAPTURE_ROUND022_EVIDENCE
)
$ErrorActionPreference = 'Stop'
$env:ARTCAPTURE_NO_PREFS = '1'
$env:ARTCAPTURE_NO_UPDATE = '1'
$exe = (Resolve-Path -LiteralPath $Exe).Path
$root = Split-Path -Parent $PSScriptRoot
$build = [IO.Directory]::CreateDirectory((Join-Path $root 'build\round022')).FullName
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

static class SoftwareTriggerProbe
{
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const string Soft = "软件触发";
    static readonly string[] Sources = { "模拟边沿", "数字 PFI", Soft };
    static Assembly product;

    static FieldInfo Member(object obj, string name) { return obj.GetType().GetField(name, Instance); }
    static T Field<T>(object obj, string name) { return (T)Member(obj, name).GetValue(obj); }
    static void Set(object obj, string name, object value) { Member(obj, name).SetValue(obj, value); }
    static object Call(object obj, string name, params object[] args) { return obj.GetType().GetMethod(name, Instance).Invoke(obj, args); }
    static object Create(string type, params object[] args) { return Activator.CreateInstance(product.GetType("ArtCapture." + type), args); }
    static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    static int Px(Form form, int value) { return (value * form.DeviceDpi + 48) / 96; }

    static void Wait(Func<bool> condition, string message, int timeout = 5500)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            Application.DoEvents();
            if (condition()) return;
            Thread.Sleep(12);
        } while (clock.ElapsedMilliseconds < timeout);
        throw new TimeoutException(message);
    }

    static void PumpFor(int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        do { Application.DoEvents(); Thread.Sleep(12); } while (clock.ElapsedMilliseconds < milliseconds);
    }

    static Button Button(Form form, string name) { return Field<Button>(form, name); }
    static ComboBox Source(object row) { return Field<ComboBox>(row, "sourceBox"); }
    static object[] Records(object rounds) { return ((IList)Call(rounds, "LastPublished")).Cast<object>().ToArray(); }
    static bool Key(Form form, Keys keys) { return (bool)Call(form, "ProcessCmdKey", new Message(), keys); }
    static bool Waiting(object rounds) { return (bool)rounds.GetType().GetProperty("CanEndWait").GetValue(rounds, null); }

    static void SetSources(object[] rows, params int[] indices)
    {
        for (int i = 0; i < rows.Length; i++) Source(rows[i]).SelectedIndex = indices[i];
    }

    static void CheckEditors(object row, string theme)
    {
        var ui = product.GetType("ArtCapture.UiTheme").GetField("Current").GetValue(null);
        Color disabled = Field<Color>(ui, "TextDisabled");
        Check(Source(row).Enabled && Source(row).SelectedIndex == 2, "software trigger selector " + theme);
        Check(Field<Label>(row, "status").Text.Contains(Soft), "software trigger card status " + theme);
        foreach (string name in new[] { "channelBox", "thresholdBox", "unitLabel", "edgeBox" })
        {
            var editor = Field<Control>(row, name);
            var label = editor.Parent.Controls[0];
            Check(!editor.Enabled && !label.Enabled && editor.ForeColor == disabled && label.ForeColor == disabled,
                theme + " disabled editor and label " + name);
        }
    }

    static void CheckPreset(Form form, object session, object[] rows, string directory)
    {
        string file = Path.Combine(directory, "presets.json");
        var store = Create("PresetStore", file);
        SetSources(rows, 2, 0, 1);
        object current = Call(form, "CapturePreset");
        Call(store, "Save", "mixed", current);
        SetSources(rows, 0, 1, 0);
        Call(store, "Save", "legacy", Call(form, "CapturePreset"));
        store = Create("PresetStore", file);
        Call(form, "ApplyPreset", Call(store, "Load", "mixed"));
        Check(rows.Select(r => Source(r).Text).SequenceEqual(new[] { Soft, Sources[0], Sources[1] }), "named preset restore");
        Call(form, "ApplyPreset", Call(store, "Load", "legacy"));
        Check(rows.Select(r => Source(r).SelectedIndex).SequenceEqual(new[] { 0, 1, 0 }), "legacy JSON restore");

        Set(form, "presetStore", store);
        SetSources(rows, 2, 0, 1);
        string guard = Environment.GetEnvironmentVariable("ARTCAPTURE_NO_PREFS");
        try
        {
            Set(session, "Simulated", false);
            Environment.SetEnvironmentVariable("ARTCAPTURE_NO_PREFS", null);
            Call(form, "SaveLastPresetNow");
            SetSources(rows, 1, 1, 1);
            Call(form, "RestoreLastPreset");
            Check(rows.Select(r => Source(r).SelectedIndex).SequenceEqual(new[] { 2, 0, 1 }), "automatic last preset restore");
        }
        finally
        {
            Set(session, "Simulated", true);
            Environment.SetEnvironmentVariable("ARTCAPTURE_NO_PREFS", guard);
            Call(form, "UpdateActionButtons");
        }
        Check(File.ReadAllText(file).Contains(Soft), "software trigger missing in JSON");
        Console.WriteLine("PASS named software trigger, legacy and automatically restored last preset");
    }

    static void RunSimulated(Form form, object[] rows, string evidence, int dpi)
    {
        var rounds = Field<object>(form, "rounds");
        var mode = Field<ComboBox>(form, "modeCombo");
        var target = Field<ComboBox>(form, "targetCombo");
        var soft = Button(form, "softTriggerButton");
        var end = Button(form, "endButton");
        var start = Button(form, "startButton");
        var note = Field<Label>(form, "actionNote");
        Check(!soft.Enabled && !Key(form, Keys.F6), "F6 must be disabled without an armed target");

        SetSources(rows, 2, 2, 2);
        Check(start.Enabled, "start disabled before first simulated round: " + note.Text);
        start.PerformClick();
        Check(Waiting(rounds), "could not start the independent round: " + note.Text);
        Wait(() => soft.Enabled, "independent cards did not arm");
        PumpFor(1150);
        Check(Waiting(rounds) && Records(rounds).Length == 0 && note.Text.Contains("等待软件触发"), "independent cards auto-triggered");
        Shot(form, Path.Combine(evidence, "waiting-" + dpi + "-wide.png"));
        Call(form, "SaveReport", Path.Combine(evidence, "waiting-report-" + dpi + ".txt"));
        Check(File.ReadAllText(Path.Combine(evidence, "waiting-report-" + dpi + ".txt")).Contains("softTriggerEnabled=true"), "shell report omitted armed button");
        soft.PerformClick();
        Wait(() => !Waiting(rounds), "all software cards did not finish");
        Check(Records(rounds).Length == 3 && Records(rounds).All(r => Field<string>(r, "TriggerSource") == Soft), "all-software independent results");

        SetSources(rows, 0, 2, 1);
        start.PerformClick();
        Wait(() => soft.Enabled, "mixed round did not arm");
        PumpFor(1150);
        Check(Waiting(rounds) && Records(rounds).Length == 0, "external triggers incorrectly completed the mixed round");
        Check(Key(form, Keys.F6), "F6 was not handled");
        Wait(() => !Waiting(rounds), "mixed independent round did not finish");
        Check(Records(rounds).Select(r => Field<string>(r, "TriggerSource")).SequenceEqual(new[] { "CH0", Soft, "PFI" }),
            "mixed round used the wrong trigger source");
        Check(((string)rounds.GetType().GetProperty("OrderLog").GetValue(rounds, null)).Contains("向 1 张卡"), "mixed F6 must send once");

        mode.SelectedIndex = 1;
        target.SelectedIndex = 1;
        start.PerformClick();
        Wait(() => soft.Enabled, "single card did not arm");
        PumpFor(450);
        Check(Waiting(rounds) && Key(form, Keys.F6), "single card must wait for F6");
        Wait(() => !Waiting(rounds), "single round did not finish");
        Check(Records(rounds).Length == 1 && Field<int>(Records(rounds)[0], "CardIndex") == 2 &&
            Field<string>(Records(rounds)[0], "TriggerSource") == Soft, "single-card software readback");

        mode.SelectedIndex = 2;
        target.SelectedIndex = 1;
        start.PerformClick();
        Wait(() => soft.Enabled, "master did not arm after slaves");
        PumpFor(450);
        Check(Waiting(rounds) && Records(rounds).Length == 0, "master or slaves triggered before F6");
        string order = (string)rounds.GetType().GetProperty("OrderLog").GetValue(rounds, null);
        Check(order.IndexOf("从卡第1张卡等待") >= 0 && order.IndexOf("从卡第3张卡等待") >= 0 &&
            order.IndexOf("从卡第1张卡等待") < order.IndexOf("主卡第2张卡启用") &&
            order.IndexOf("从卡第3张卡等待") < order.IndexOf("主卡第2张卡启用"), "slave-first arm order");
        soft.PerformClick();
        Wait(() => !Waiting(rounds), "software master did not release all slaves");
        order = (string)rounds.GetType().GetProperty("OrderLog").GetValue(rounds, null);
        Check(order.Contains("主触发1次") && order.Contains("向 1 张卡"), "software sync dispatch or forwarding count");
        object[] synced = Records(rounds);
        Check(synced.Select(r => Field<string>(r, "TriggerSource")).SequenceEqual(new[] { "从卡同步", Soft, "从卡同步" }),
            "synchronized trigger record labels");

        var png = product.GetType("ArtCapture.WavePngExport");
        var meta = png.GetMethod("Meta", BindingFlags.Static | BindingFlags.NonPublic);
        string caption = (string)meta.Invoke(null, new[] { synced[1] });
        Check(caption.EndsWith(Soft) && caption.IndexOf(Soft) == caption.LastIndexOf(Soft) &&
            !caption.Contains("沿") && !caption.Contains("mV"), "software PNG metadata " + caption);
        Check(((string)meta.Invoke(null, new[] { synced[0] })).EndsWith("从卡同步"), "slave PNG metadata");
        File.WriteAllText(Path.Combine(evidence, "png-meta-" + dpi + ".txt"), caption);
        if (dpi == 144)
        {
            string export = Path.Combine(evidence, "software-trigger-waveforms.png");
            var previous = File.GetLastWriteTimeUtc(export);
            Environment.SetEnvironmentVariable("ARTCAPTURE_PNG_EXPORT_PATH", export);
            try
            {
                Check(Key(form, Keys.Control | Keys.P), "PNG shortcut");
                Wait(() => Field<int>(form, "activeExports") == 0 && File.GetLastWriteTimeUtc(export) > previous,
                    "PNG export did not finish");
                using (var bitmap = new Bitmap(export))
                    Check(bitmap.Width > 0 && bitmap.Height > 0, "PNG export is unreadable");
            }
            finally { Environment.SetEnvironmentVariable("ARTCAPTURE_PNG_EXPORT_PATH", null); }
        }

        start.PerformClick();
        Wait(() => soft.Enabled && end.Enabled, "cancel case did not arm");
        end.PerformClick();
        Check(!Waiting(rounds) && !soft.Enabled && !Key(form, Keys.F6) && Records(rounds).Length == 0, "cancel before software trigger");
        Field<NumericUpDown>(form, "triggerWait").Value = 1;
        start.PerformClick();
        Wait(() => soft.Enabled, "deadline case did not arm");
        Wait(() => !Waiting(rounds), "software trigger did not respect deadline");
        Check(!soft.Enabled && !Key(form, Keys.F6) && Records(rounds).Length == 0, "software trigger after deadline");
        Console.WriteLine("PASS independent (all/mixed), single, master/slave, click/F6, cancel, deadline and PNG metadata");
    }

    static Rectangle InToolbar(Control toolbar, Control item)
    {
        return new Rectangle(toolbar.PointToClient(item.PointToScreen(Point.Empty)), item.Size);
    }

    static void CheckToolbar(Form form, string theme, int width, int height, bool expanded)
    {
        form.ClientSize = new Size(Px(form, width), Px(form, height));
        Application.DoEvents();
        var toolbar = form.Controls["toolbar"];
        var flow = Field<FlowLayoutPanel>(form, "toolbarActions");
        var soft = Button(form, "softTriggerButton");
        var edit = Button(form, "editSettingsButton");
        string context = theme + " " + width + "x" + height + " DPI " + form.DeviceDpi + " expanded=" + expanded;
        Check(edit.Visible == expanded, "Return-to-settings visibility: " + context);
        if (width == 1120)
            Check(flow.Top < Field<ComboBox>(form, "targetCombo").Bottom, "1120 toolbar wrapped early: " + context);
        Check(flow.Controls.IndexOf(soft) == flow.Controls.IndexOf(Button(form, "startButton")) + 1 &&
            flow.Controls.IndexOf(soft) + 1 == flow.Controls.IndexOf(Button(form, "endButton")), "software trigger placement");
        var controls = toolbar.Controls.Cast<Control>().Where(c => c.Visible && c != flow && c.Name != "actionNote")
            .Concat(flow.Controls.Cast<Control>().Where(c => c.Visible)).ToArray();
        for (int i = 0; i < controls.Length; i++)
        {
            var a = controls[i];
            Rectangle rect = InToolbar(toolbar, a);
            Check(toolbar.ClientRectangle.Contains(rect), "clipped " + a.Text + " " + rect + " " + context);
            for (int j = 0; j < i; j++)
                Check(!rect.IntersectsWith(InToolbar(toolbar, controls[j])), "overlap " + a.Text + " / " + controls[j].Text + " " + context);
        }
        Check(soft.AccessibleName == "发送软件触发" && soft.Name == Soft &&
            (soft.Text == Soft || soft.Text == "软触发"), "software trigger name");
        Check(TextRenderer.MeasureText(soft.Text, soft.Font).Width <= soft.Width, "software trigger text clipped " + context);
        Console.WriteLine("PASS toolbar " + context);
    }

    static void Theme(string name)
    {
        var type = product.GetType("ArtCapture.UiTheme");
        type.GetMethod("Select").Invoke(null, new[] { Enum.Parse(product.GetType("ArtCapture.ThemeMode"), name) });
        Application.DoEvents();
    }

    static void Shot(Form form, string path)
    {
        using (var bitmap = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            bitmap.Save(path, ImageFormat.Png);
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            product = Assembly.LoadFrom(args[0]);
            string output = args[1], evidence = args[2];
            int dpi = int.Parse(args[3]);
            object request = Create("LaunchRequest");
            Set(request, "Simulate", true);
            Set(request, "Cards", 3);
            Set(request, "SimStepMs", 350);
            Set(request, "InitialPoints", 1000);
            Set(request, "InitialPreTrigger", 200);
            object session = product.GetType("ArtCapture.AppSession").GetMethod("Create").Invoke(null, new[] { request });
            using (var form = (Form)Create("MainForm", session))
            {
                form.Show();
                Application.DoEvents();
                Check(form.DeviceDpi == dpi && GetDpiForWindow(form.Handle) == dpi,
                    "managed/native DPI " + form.DeviceDpi + "/" + GetDpiForWindow(form.Handle) + ", expected " + dpi);
                object[] rows = Field<IList>(form, "rows").Cast<object>().ToArray();
                Check(rows.All(row => Source(row).Items.Cast<string>().SequenceEqual(Sources)), "three source items or wrong indices");
                Source(rows[0]).SelectedIndex = 2;
                foreach (string theme in new[] { "Light", "Dark" })
                {
                    Theme(theme);
                    CheckEditors(rows[0], theme);
                    CheckToolbar(form, theme, 550, 490, false);
                    Shot(form, Path.Combine(evidence, "settings-" + dpi + "-" + theme + "-550x490.png"));
                    CheckToolbar(form, theme, 760, 600, false);
                    CheckToolbar(form, theme, 1120, 720, false);
                    CheckToolbar(form, theme, 1200, 700, false);
                    CheckToolbar(form, theme, 1680, 900, false);
                }

                Check(Key(form, Keys.Control | Keys.Shift | Keys.L), "link shortcut");
                Source(rows[1]).SelectedIndex = 2;
                Check(rows.All(r => Source(r).SelectedIndex == 2), "linked software trigger edit");
                Key(form, Keys.Control | Keys.Shift | Keys.L);
                SetSources(rows, 2, 0, 0);
                Button(form, "syncCards").PerformClick();
                Check(rows.All(r => Source(r).SelectedIndex == 2), "copy first-card software trigger");
                SetSources(rows, 0, 2, 0);
                ((Control)rows[1]).ContextMenuStrip.Items["copyCardSettings"].PerformClick();
                Check(rows.All(r => Source(r).SelectedIndex == 2), "context-menu software trigger copy");
                Console.WriteLine("PASS third source index, disabled editors/labels, linked and both copy commands");

                CheckPreset(form, session, rows, output);
                RunSimulated(form, rows, evidence, dpi);
                Set(form, "showSidebar", (bool?)false);
                Call(form, "LayoutWorkBody");
                foreach (string theme in new[] { "Light", "Dark" })
                {
                    Theme(theme);
                    CheckToolbar(form, theme, 550, 490, true);
                    Shot(form, Path.Combine(evidence, "waveform-" + dpi + "-" + theme + "-550x490.png"));
                    CheckToolbar(form, theme, 760, 600, true);
                    CheckToolbar(form, theme, 1120, 720, true);
                    CheckToolbar(form, theme, 1200, 700, true);
                    CheckToolbar(form, theme, 1680, 900, true);
                    Shot(form, Path.Combine(evidence, "waveform-" + dpi + "-" + theme + "-1680x900.png"));
                }
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
'@

foreach ($dpi in 96,144) {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $build "dpi-$dpi")).FullName
    $probe = Join-Path $dir 'SoftwareTriggerProbe'
    $xml = if ($dpi -eq 96) { $manifest.Replace('PerMonitorV2','Unaware').Replace('true/pm','false') } else { $manifest }
    $settings = if ($dpi -eq 96) { $config.Replace('PerMonitorV2','false') } else { $config }
    [IO.File]::WriteAllText("$probe.cs", $source)
    [IO.File]::WriteAllText("$probe.manifest", $xml)
    [IO.File]::WriteAllText("$probe.exe.config", $settings)
    & $csc /nologo /platform:x64 /codepage:65001 "/out:$probe.exe" "/win32manifest:$probe.manifest" /r:System.Drawing.dll /r:System.Windows.Forms.dll "$probe.cs"
    if ($LASTEXITCODE -ne 0) { throw "DPI $dpi probe compilation failed ($LASTEXITCODE)" }
    & "$probe.exe" $exe $dir $evidence $dpi
    if ($LASTEXITCODE -ne 0) { throw "DPI $dpi software trigger probe failed ($LASTEXITCODE)" }
}
'ROUND 022 OK'

