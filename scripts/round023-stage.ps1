param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\build\x64\Release\ArtCapture.exe'),
    [string]$FieldDirectory = (Join-Path $PSScriptRoot '..\field'),
    [string]$Evidence = $env:ARTCAPTURE_ROUND023_EVIDENCE,
    [switch]$CsvOnly
)
$ErrorActionPreference = 'Stop'
$env:ARTCAPTURE_NO_PREFS = '1'
$env:ARTCAPTURE_NO_UPDATE = '1'
$exe = (Resolve-Path -LiteralPath $Exe).Path
$fieldDirectory = (Resolve-Path -LiteralPath $FieldDirectory).Path
$root = Split-Path -Parent $PSScriptRoot
$build = [IO.Directory]::CreateDirectory((Join-Path $root 'build\round023')).FullName
if (!$Evidence) { $Evidence = $build }
$evidence = [IO.Directory]::CreateDirectory($Evidence).FullName

function Test-CsvCompatibility {
    $assembly = [Reflection.Assembly]::LoadFrom($exe)
    $read = $assembly.GetType('ArtCapture.CsvImport',$true).GetMethod('Read')
    $export = $assembly.GetType('ArtCapture.CsvExport',$true)
    if (-not ('FieldCsv' -as [type])) { Add-Type -Path (Join-Path $fieldDirectory 'FieldCsv.cs') }
    $fixture = [IO.Directory]::CreateDirectory((Join-Path $build ('csv-' + [guid]::NewGuid().ToString('N'))))
    $legacy = $fixture.CreateSubdirectory('legacy')
    $current = $fixture.CreateSubdirectory('current')
    $short = $fixture.CreateSubdirectory('without-count')
    $oldPath = Join-Path $legacy.FullName '第1张卡_第1轮.csv'
    [IO.File]::WriteAllLines($oldPath,[string[]]@('第1张卡,第1轮,采集序号,2,总采集轮次,3','采样点序号,CH0(mV)','0,-1.25','1,2.5'),[Text.UTF8Encoding]::new($true))
    $record = $read.Invoke($null,@(,[string[]]@($oldPath)))[0]
    if ($record.CardIndex -ne 1 -or $record.RoundNumber -ne 1 -or $record.Samples[0][0] -ne -1.25 -or $record.Samples[0][1] -ne 2.5) {
        throw '旧「第x张卡」CSV 离线读取失败'
    }
    $record.SampleRateHertz = 1000
    $record.PreTriggerPoints = 1
    $fullWrite = @($export.GetMethods() | Where-Object { $_.Name -eq 'TryWrite' -and $_.GetParameters().Count -eq 4 })[0]
    $shortWrite = @($export.GetMethods() | Where-Object { $_.Name -eq 'TryWrite' -and $_.GetParameters().Count -eq 3 })[0]
    $nativeRecord = $record.psobject.BaseObject
    $argsFull = @($nativeRecord,[string]$current.FullName,[int]3,$null)
    if (!$fullWrite.Invoke($null,$argsFull)) { throw "新版 CSV 导出失败 $($argsFull[3])" }
    $argsShort = @($nativeRecord,[string]$short.FullName,$null)
    if (!$shortWrite.Invoke($null,$argsShort)) { throw "无总次数 CSV 导出失败 $($argsShort[2])" }
    $newPath = Join-Path $current.FullName '第1槽_第1轮.csv'
    $shortPath = Join-Path $short.FullName '第1槽_第1轮.csv'
    if ([IO.File]::ReadAllLines($newPath)[0] -ne '第1槽,第1轮,总采集轮次,3' -or
        [IO.File]::ReadAllLines($shortPath)[0] -ne '第1槽,第1轮' -or
        !(Test-Path -LiteralPath ([IO.Path]::ChangeExtension($newPath,'.artcapture.json')))) {
        throw '新版槽名、首行或时间伴随文件不符合约定'
    }
    $imported = $read.Invoke($null,@(,[string[]]@($newPath)))[0]
    if ($imported.CardIndex -ne 1 -or $imported.SampleRateHertz -ne 1000 -or $imported.PreTriggerPoints -ne 1) {
        throw '新版 CSV 导入未恢复时间伴随参数'
    }
    foreach ($file in $oldPath,$newPath,$shortPath) {
        $field = [FieldCsv]::Read($file,1,1,2,[int[]]@(0),-1,'None',0)
        if ($field.Card -ne 1 -or $field.Rows -ne 2 -or $field.MinMv[0] -ne -1.25 -or $field.MaxMv[0] -ne 2.5) {
            throw "FieldCsv 核验失败 $file"
        }
        $checked = (& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $fieldDirectory 'FieldCheck.ps1') -Mode Analyze -CsvDir (Split-Path $file) -Cards 1 -Channels 0 -N 2) -join [Environment]::NewLine
        if ($LASTEXITCODE -ne 0 -or $checked -notmatch 'CSV 结构通过') { throw "现场 Analyze 失败 $file $checked" }
        Write-Output "PASS FieldCsv and Analyze $file"
    }
    Write-Output 'PASS 第x槽 CSV 文件名、两种首行、旧第x张卡离线读取与伴随时间恢复'
}
Test-CsvCompatibility
if ($CsvOnly) { return }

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

static class SoftwareExperienceProbe
{
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr handle);
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const TextFormatFlags InkFlags = TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
    static Assembly product;
    static FieldInfo Member(object obj, string name) { return obj.GetType().GetField(name, Instance); }
    static T Field<T>(object obj, string name) { return (T)Member(obj, name).GetValue(obj); }
    static void Set(object obj, string name, object value) { Member(obj, name).SetValue(obj, value); }
    static object Call(object obj, string name, params object[] args) { return obj.GetType().GetMethod(name, Instance).Invoke(obj, args); }
    static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    static int Px(Form form, int value) { return (value * form.DeviceDpi + 48) / 96; }
    static ComboBox Source(object row) { return Field<ComboBox>(row, "sourceBox"); }
    static object ThemePalette { get { return product.GetType("ArtCapture.UiTheme").GetField("Current").GetValue(null); } }

    static void Wait(Func<bool> condition, string message)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            Application.DoEvents();
            if (condition()) return;
            Thread.Sleep(15);
        } while (clock.ElapsedMilliseconds < 6500);
        throw new TimeoutException(message);
    }

    static void Theme(string name)
    {
        product.GetType("ArtCapture.UiTheme").GetMethod("Select")
            .Invoke(null, new[] { Enum.Parse(product.GetType("ArtCapture.ThemeMode"), name) });
        Application.DoEvents();
    }

    static Rectangle InkBounds(Bitmap bitmap, Color background)
    {
        int minX = bitmap.Width, minY = bitmap.Height, maxX = -1, maxY = -1;
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
        {
            Color p = bitmap.GetPixel(x, y);
            if (Math.Abs(p.R - background.R) + Math.Abs(p.G - background.G) + Math.Abs(p.B - background.B) < 45) continue;
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }
        return maxX < 0 ? Rectangle.Empty : Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
    }

    static void CheckLabel(Label label, bool requireSingleLine)
    {
        Check(label.Visible && label.GetType().Name == "FieldLabel", "field label unavailable " + label.Text);
        using (var actual = new Bitmap(label.Width, label.Height))
        using (var reference = new Bitmap(label.Width, label.Height))
        using (var g = Graphics.FromImage(reference))
        {
            label.DrawToBitmap(actual, label.ClientRectangle);
            Color background = actual.GetPixel(actual.Width - 1, 0);
            g.Clear(background);
            int width = TextRenderer.MeasureText(g, label.Text, label.Font, Size.Empty, InkFlags | TextFormatFlags.SingleLine).Width;
            bool fits = width <= label.Width;
            Check(fits || !requireSingleLine, "single line width insufficient " + label.Text + " " + width + "/" + label.Width);
            Color ink = label.Enabled ? label.ForeColor : Field<Color>(ThemePalette, "TextDisabled");
            if (fits)
                TextRenderer.DrawText(g, label.Text, label.Font, label.ClientRectangle, ink, InkFlags | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
            else
            {
                var flags = InkFlags | TextFormatFlags.WordBreak;
                int height = TextRenderer.MeasureText(g, label.Text, label.Font, new Size(label.Width, 0), flags).Height;
                Check(label.Height >= height, "wrapped text height insufficient " + label.Text);
                int top = (label.Height - height) / 2;
                TextRenderer.DrawText(g, label.Text, label.Font, new Rectangle(0, top, label.Width, label.Height - top), ink, flags);
            }
            g.Flush();
            Rectangle painted = InkBounds(actual, background);
            Rectangle expected = InkBounds(reference, background);
            Check(!expected.IsEmpty && !painted.IsEmpty && Math.Abs(painted.Right - expected.Right) <= 1 &&
                Math.Abs(painted.Height - expected.Height) <= 1,
                "rendered field lost text " + label.Text + " actual=" + painted + " expected=" + expected);
        }
    }

    static void CheckSettings(Form form, object row, bool wide)
    {
        var numbers = Field<FlowLayoutPanel>(form, "numbers");
        foreach (Control pair in numbers.Controls) CheckLabel((Label)pair.Controls[0], wide);
        foreach (string name in new[] { "modelBox", "rangeBox", "sourceBox", "channelBox", "edgeBox", "thresholdBox" })
            CheckLabel((Label)Field<Control>(row, name).Parent.Controls[0], true);
    }

    static void CheckWrap(Form form)
    {
        using (var label = (Label)Activator.CreateInstance(product.GetType("ArtCapture.FieldLabel"), true))
        {
            label.Text = "窄侧栏中的长字段必须自然换行";
            label.Font = form.Font;
            label.AutoSize = false;
            label.Enabled = false;
            form.Controls.Add(label);
            label.Width = Px(form, 93);
            label.Height = label.GetPreferredSize(new Size(label.Width, 0)).Height;
            Check(label.Height > label.GetPreferredSize(Size.Empty).Height, "long field did not wrap");
            CheckLabel(label, false);
        }
    }

    static void CheckButton(Button button, bool enabled)
    {
        Check(button.Enabled == enabled && Field<object>(button, "Role").ToString() == "Primary", "software action role/state");
        using (var shot = new Bitmap(button.Width, button.Height))
        {
            button.DrawToBitmap(shot, button.ClientRectangle);
            Color fill = shot.GetPixel(button.Width / 4, 4);
            Color expected = Field<Color>(ThemePalette, enabled ? "Primary" : "SubHeaderBack");
            bool hovered = enabled && fill == Field<Color>(ThemePalette, "Hover");
            Check(fill.ToArgb() == expected.ToArgb() || hovered, "software button paint " + fill + " expected " + expected);
            if (enabled)
            {
                bool white = false;
                for (int y = 4; y < shot.Height - 3 && !white; y++)
                    for (int x = 6; x < shot.Width - 5; x++)
                        if (shot.GetPixel(x, y).ToArgb() == Color.White.ToArgb()) { white = true; break; }
                Check(white, "enabled software button text did not paint white");
            }
        }
    }

    static string OtherSettings(object row)
    {
        object preset = Call(row, "GetPreset");
        return string.Join("|", new[] { "Range", "Channel", "Threshold", "Edge", "Participating" }
            .Select(name => Member(preset, name).GetValue(preset).ToString()));
    }

    static void Shot(Form form, string path)
    {
        using (var bitmap = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            bitmap.Save(path, ImageFormat.Png);
        }
    }

    static void Run(Form form, string output, int dpi)
    {
        var rows = Field<IList>(form, "rows");
        var soft = Field<Button>(form, "softTriggerButton");
        var start = Field<Button>(form, "startButton");
        var end = Field<Button>(form, "endButton");
        var note = Field<Label>(form, "actionNote");
        for (int i = 0; i < rows.Count; i++)
        {
            Field<ComboBox>(rows[i], "rangeBox").SelectedIndex = 1;
            Source(rows[i]).SelectedIndex = i % 2;
            Field<ComboBox>(rows[i], "channelBox").SelectedIndex = i;
            Field<NumericUpDown>(rows[i], "thresholdBox").Value = (i + 1) * 10;
            Field<ComboBox>(rows[i], "edgeBox").SelectedIndex = i % 2;
        }
        Call(rows[3], "SetParticipation", false);
        var saved = rows.Cast<object>().Select(OtherSettings).ToArray();
        Check(saved[0].Contains("5 V") && saved[1].Contains("10 V"), "mixed hardware ranges are missing");
        var menu = ((Control)rows[1]).ContextMenuStrip;
        var bulk = menu.Items["allSoftwareTrigger"];
        Check(bulk != null && bulk.Text == "全部卡设为软件触发", "mixed-card context menu entry");
        bulk.PerformClick();
        Check(rows.Cast<object>().All(row => Source(row).SelectedIndex == 2) &&
            rows.Cast<object>().Select(OtherSettings).SequenceEqual(saved), "bulk software trigger changed other settings");
        Check(note.Text.Contains("全部 4 张卡"), "bulk feedback");
        Set(form, "detectingCards", true);
        Source(rows[0]).SelectedIndex = 1;
        bulk.PerformClick();
        Check(Source(rows[0]).SelectedIndex == 1, "bulk action ran during device discovery");
        Set(form, "detectingCards", false);
        bulk.PerformClick();
        CheckButton(soft, false);
        Call(form, "SetSampleRateHertz", 1000);
        Field<NumericUpDown>(form, "preTrigger").Value = 500;
        foreach (string theme in new[] { "Light", "Dark" })
        {
            Theme(theme);
            CheckSettings(form, rows[0], true);
        }
        start.PerformClick();
        Wait(() => soft.Enabled && note.Text.Contains("0.5 s"), "low-rate software hint " + note.Text);
        Check(!start.Enabled && end.Enabled, "armed button states");
        menu.Show(form, new Point(Px(form, 20), Px(form, 55)));
        Application.DoEvents();
        Check(!bulk.Enabled, "bulk action is enabled while acquiring");
        menu.Close();
        foreach (string theme in new[] { "Light", "Dark" })
        {
            Theme(theme);
            CheckButton(soft, true);
            Check(!Field<ComboBox>(rows[0], "modelBox").Enabled, "capture did not lock fields");
            CheckSettings(form, rows[0], true);
            CheckWrap(form);
            Shot(form, Path.Combine(output, "waiting-" + dpi + "-" + theme + "-wide.png"));
        }
        end.PerformClick();
        Check(!note.Text.Contains("可改用") && note.Text.Contains("本轮没有完成的卡，保存全部保持禁用"), "only-software fallback");
        Field<NumericUpDown>(form, "preTrigger").Value = 99;
        start.PerformClick();
        Wait(() => soft.Enabled, "ordinary software round");
        Check(note.Text == "已启动，等待软件触发。可按 F6 发送。", "short pretrigger note " + note.Text);
        soft.PerformClick();
        Wait(() => !end.Enabled && Field<IDictionary>(form, "waveFrames").Count == 3, "round did not produce waves");
        Set(form, "showSidebar", (bool?)true);
        Call(form, "LayoutWorkBody");
        foreach (string theme in new[] { "Light", "Dark" })
        {
            Theme(theme);
            CheckSettings(form, rows[0], false);
            Shot(form, Path.Combine(output, "settings-" + dpi + "-" + theme + "-sidebar.png"));
        }
        foreach (object row in rows) Source(row).SelectedIndex = 1;
        start.PerformClick();
        Wait(() => end.Enabled, "external trigger did not wait");
        end.PerformClick();
        Check(note.Text.Contains("本轮没有完成的卡，保存全部保持禁用") && note.Text.Contains("可改用「软件触发」"), "manual stop fallback");
        Field<NumericUpDown>(form, "triggerWait").Value = 1;
        start.PerformClick();
        Wait(() => !end.Enabled, "external deadline did not finish");
        Check(note.Text.Contains("可改用「软件触发」"), "external deadline fallback");
        Console.WriteLine("PASS DPI=" + dpi + " complete rendered labels, genuine wrapping, primary button, mixed-card settings, preset-duration guidance and fallback");
    }

    [STAThread] static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            product = Assembly.LoadFrom(args[0]);
            var request = Activator.CreateInstance(product.GetType("ArtCapture.LaunchRequest"), true);
            Set(request, "Simulate", true);
            Set(request, "Cards", 4);
            Set(request, "InitialPoints", 1000);
            Set(request, "InitialPreTrigger", 500);
            Field<IList>(request, "SimFaults").Add("all=never");
            object session = product.GetType("ArtCapture.AppSession").GetMethod("Create").Invoke(null, new[] { request });
            using (var form = (Form)Activator.CreateInstance(product.GetType("ArtCapture.MainForm"), session))
            {
                form.Show();
                Application.DoEvents();
                int dpi = int.Parse(args[2]);
                Check(form.DeviceDpi == dpi && GetDpiForWindow(form.Handle) == dpi, "unexpected native and managed DPI");
                form.ClientSize = new Size(Px(form, 1480), Px(form, 900));
                Application.DoEvents();
                Run(form, args[1], dpi);
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
'@

foreach ($dpi in 96,144) {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $build "dpi-$dpi")).FullName
    $probe = Join-Path $dir 'SoftwareExperienceProbe'
    $xml = if ($dpi -eq 96) { $manifest.Replace('PerMonitorV2','Unaware').Replace('true/pm','false') } else { $manifest }
    $settings = if ($dpi -eq 96) { $config.Replace('PerMonitorV2','false') } else { $config }
    [IO.File]::WriteAllText("$probe.cs", $source)
    [IO.File]::WriteAllText("$probe.manifest", $xml)
    [IO.File]::WriteAllText("$probe.exe.config", $settings)
    & $csc /nologo /platform:x64 /codepage:65001 "/out:$probe.exe" "/win32manifest:$probe.manifest" /r:System.Drawing.dll /r:System.Windows.Forms.dll "$probe.cs"
    if ($LASTEXITCODE) { throw "DPI $dpi software experience probe compilation failed ($LASTEXITCODE)" }
    & "$probe.exe" $exe $evidence $dpi
    if ($LASTEXITCODE) { throw "DPI $dpi software experience probe failed ($LASTEXITCODE)" }
}
'ROUND 023 OK'

