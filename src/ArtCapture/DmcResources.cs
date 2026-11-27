using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace ArtCapture
{
    // A DMC tree item names both the model and its alias, unlike a Windows PnP list.
    static class DmcResources
    {
        static readonly Regex DeviceRow = new Regex(
            @"^\s*(PXIe8586(?:-?D0)?)\s+[""“](?<name>[^""”\r\n]+)[""”](?:\s*$|\s+-\s+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static void ReadRow(string text, Dictionary<string, string> models)
        {
            Match row = DeviceRow.Match(text ?? "");
            if (!row.Success) return;
            string name = row.Groups["name"].Value.Trim();
            if (name.Length == 0) return;
            string model = row.Groups[1].Value.Equals("PXIe8586", StringComparison.OrdinalIgnoreCase)
                ? "PXIe8586" : "PXIe8586-D0";
            string previous;
            models[name] = models.TryGetValue(name, out previous) && previous != model ? "待现场核对" : model;
        }

        static readonly object readerGate = new object();
        static Task<Dictionary<string,string>> inFlight;

        internal static Dictionary<string,string> ReadModels()
        {
            return ReadModelsWithTimeout(null);
        }

        internal static Dictionary<string,string> ReadModelsWithTimeout(Action<string> note)
        {
            Task<Dictionary<string,string>> reader;
            lock (readerGate)
            {
                if (inFlight == null || inFlight.IsCompleted) inFlight = Task.Run((Func<Dictionary<string,string>>)ReadTree);
                reader = inFlight;
            }
            try
            {
                if (reader.Wait(2500)) return reader.Result;
                if (note != null) note("读取 ArtDMC 设备树超过 2.5 秒，本次按 SDK 资源核对。");
            }
            catch (AggregateException ex)
            {
                if (note != null) note("读取 ArtDMC 设备树失败：" + ex.GetBaseException().Message);
            }
            return new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        }

        static Dictionary<string, string> ReadTree()
        {
            Dictionary<string, string> models = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Process process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        string title = process.MainWindowTitle;
                        bool dmc = process.ProcessName.Equals("ArtDMC", StringComparison.OrdinalIgnoreCase)
                            || ((title.Contains("阿尔泰") || title.IndexOf("ART Technology", StringComparison.OrdinalIgnoreCase) >= 0)
                                && (title.Contains("配置工具") || title.IndexOf("Configuration Tool", StringComparison.OrdinalIgnoreCase) >= 0));
                        if (!dmc || process.MainWindowHandle == IntPtr.Zero) continue;
                        ReadRow(title, models);
                        AutomationElement window = AutomationElement.FromHandle(process.MainWindowHandle);
                        var items = window.FindAll(TreeScope.Descendants, new PropertyCondition(
                            AutomationElement.ControlTypeProperty, ControlType.TreeItem));
                        foreach (AutomationElement item in items) ReadRow(item.Current.Name, models);
                    }
                    catch (NotSupportedException) { }
                    catch (TimeoutException) { }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                    catch (System.Runtime.InteropServices.COMException) { }
                    catch (ElementNotAvailableException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            return models;
        }

        internal static List<string> Candidates(string verified, Dictionary<string, string> models)
        {
            List<string> names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(verified))
            {
                foreach (string item in verified.Split(',')) {
                    string name = item.Trim();
                    if (name.Length > 0 && seen.Add(name)) names.Add(name);
                }
                return names;
            }
            // Keep the workstation's ordinary Dev1..Dev5 order, including gaps.
            // Every candidate still needs a successful SDK open and close.
            for (int i = 1; i <= 5; i++)
            {
                string name = "Dev" + i;
                if (models.ContainsKey(name)) { seen.Add(name); names.Add(name); }
            }
            var aliases = new List<string>(models.Keys);
            aliases.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (string name in aliases) if (seen.Add(name)) names.Add(name);
            for (int i = 1; i <= 5; i++)
            {
                string name = "Dev" + i;
                if (seen.Add(name)) names.Add(name);
            }
            return names;
        }
    }
}
