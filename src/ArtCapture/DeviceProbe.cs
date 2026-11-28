using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Text;
using Microsoft.Win32;

namespace ArtCapture
{
    sealed class ProbeResult
    {
        public bool DriverDetected;
        public bool DeviceDetected;
        public string Summary;
        public int StandardCandidates,WideCandidates;
        public readonly List<string> Present8586Ids = new List<string>();
        public readonly List<SlotEvidence> SlotDevices = new List<SlotEvidence>();
        public string Notes;
    }

    static class DeviceProbe
    {
        public static ProbeResult Probe()
        {
            ProbeResult result = new ProbeResult();
            List<string> notes = new List<string>();
            List<string> devices = new List<string>();
            try
            {
                result.DriverDetected = LookForDriver(notes);
                result.DeviceDetected = LookForDevices(notes, devices, result.Present8586Ids, result.SlotDevices);
            }
            catch (Exception ex)
            {
                notes.Add("检查中断：" + OneLine(ex.Message));
            }

            foreach(var entry in devices){
                var name=entry.Split('/')[0].Replace("-","").ToUpperInvariant();
                if(name.Contains("8586D"))result.WideCandidates++;else if(name.Contains("8586"))result.StandardCandidates++;
            }
            result.Notes = Join(notes, " | ");
            result.Summary = BuildSummary(result.DriverDetected, result.DeviceDetected, devices);
            return result;
        }

        static string BuildSummary(bool driver, bool device, List<string> devices)
        {
            if (!driver && !device)
            {
                return "未检测到采集卡，也未检测到采集驱动。已打开设置页，不编造板卡，也不生成模拟波形。";
            }
            if (driver && !device)
            {
                return "检测到采集驱动，但未检测到采集卡。请核对 ArtDMC 设备列表。";
            }
            string names = Join(devices, "；");
            if (!driver && device)
            {
                return "检测到可能的采集卡，但未检测到采集驱动。请核对 ArtDMC 设备列表。" + names;
            }
            return "Windows 已列出设备：" + names;
        }

        static bool LookForDriver(List<string> notes)
        {
            bool found = false;
            string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string sysWow = Path.Combine(windows, "SysWOW64");
            found |= NoteFile(notes, Path.Combine(system32, "ART_SCOPE.dll"));
            found |= NoteFile(notes, Path.Combine(sysWow, "ART_SCOPE.dll"));

            string drivers = Path.Combine(system32, "drivers");
            try
            {
                if (!Directory.Exists(drivers))
                {
                    notes.Add("驱动目录不存在");
                }
                else
                {
                    string[] files = Directory.GetFiles(drivers);
                    int hits = 0;
                    for (int i = 0; i < files.Length; i++)
                    {
                        if (DriverNameHit(Path.GetFileName(files[i])))
                        {
                            hits++;
                            found = true;
                            if (hits <= 5)
                            {
                                notes.Add("驱动文件 " + Path.GetFileName(files[i]));
                            }
                        }
                    }
                    if (hits == 0)
                    {
                        notes.Add("drivers 目录无 artscope 或 pxie8586 文件");
                    }
                }
            }
            catch (Exception ex)
            {
                notes.Add("读取驱动目录失败：" + OneLine(ex.Message));
            }

            try
            {
                using (RegistryKey services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                {
                    if (services == null)
                    {
                        notes.Add("无法打开驱动服务列表");
                    }
                    else
                    {
                        string[] names = services.GetSubKeyNames();
                        int hits = 0;
                        for (int i = 0; i < names.Length; i++)
                        {
                            if (DriverNameHit(names[i]))
                            {
                                hits++;
                                found = true;
                                if (hits <= 5)
                                {
                                    notes.Add("驱动服务 " + names[i]);
                                }
                            }
                        }
                        if (hits == 0)
                        {
                            notes.Add("服务项无 artscope 或 pxie8586");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                notes.Add("读取驱动服务失败：" + OneLine(ex.Message));
            }

            return found;
        }

        static bool NoteFile(List<string> notes, string path)
        {
            if (File.Exists(path))
            {
                notes.Add("存在 " + path);
                return true;
            }
            notes.Add("不存在 " + path);
            return false;
        }

        static bool DriverNameHit(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }
            string lower = name.ToLowerInvariant();
            return lower.IndexOf("artscope") >= 0
                || lower.IndexOf("art_scope") >= 0
                || lower.IndexOf("pxie8586") >= 0;
        }

        static bool LookForDevices(List<string> notes, List<string> devices, List<string> presentIds, List<SlotEvidence> slots)
        {
            try
            {
                string query = "SELECT Name, Manufacturer, DeviceID, Present FROM Win32_PnPEntity WHERE Name LIKE '%8586%' OR Manufacturer LIKE '%ART Technology%' OR Manufacturer LIKE '%阿尔泰%' OR DeviceID LIKE '%VEN_1E42&DEV_8586%'";
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(query))
                {
                    searcher.Options.Timeout = TimeSpan.FromSeconds(3);
                    using (ManagementObjectCollection found = searcher.Get())
                    foreach (ManagementObject item in found)
                    {
                        using (item)
                        {
                            if (object.Equals(item["Present"],false)) continue;
                            string name = Convert.ToString(item["Name"]);
                            string maker = Convert.ToString(item["Manufacturer"]);
                            string id = Convert.ToString(item["DeviceID"]);
                            if (id.StartsWith(@"PCI\VEN_1E42&DEV_8586&", StringComparison.OrdinalIgnoreCase)
                                && object.Equals(item["Present"], true))
                            {
                                presentIds.Add(id);
                                slots.Add(SlotEvidence.Read(id, name, notes));
                            }
                            if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(maker))
                            {
                                continue;
                            }
                            devices.Add((name ?? "") + " / " + (maker ?? ""));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                presentIds.Clear();
                slots.Clear();
                notes.Add("即插即用查询失败：" + OneLine(ex.Message));
                return false;
            }

            if (devices.Count == 0)
            {
                notes.Add("即插即用未返回 8586、ART Technology 或阿尔泰设备");
                return false;
            }
            notes.Add("即插即用命中 " + devices.Count.ToString() + " 项");
            return true;
        }

        static string Join(List<string> parts, string separator)
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(separator);
                }
                builder.Append(parts[i]);
            }
            return builder.ToString();
        }

        static string OneLine(string text)
        {
            if (text == null)
            {
                return "";
            }
            return text.Replace("\r", " ").Replace("\n", " ");
        }
    }
}
