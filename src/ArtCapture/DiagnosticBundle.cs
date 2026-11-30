using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;

namespace ArtCapture
{
    static class DiagnosticBundle
    {
        internal static void Write(string path, string summary, IEnumerable<string> logDirectories,
            string applicationConfig, string profileDirectory)
        {
            if (!string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("请选择 .zip 诊断包文件。");
            path = Path.GetFullPath(path);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    AddText(archive, "summary.txt", summary);
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int copied = 0;
                    foreach (var log in logDirectories.Where(d => !string.IsNullOrEmpty(d))
                        .Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(d => Files(d, "*.txt"))
                        .Where(file => file.Name.StartsWith("capture-", StringComparison.OrdinalIgnoreCase) ||
                                       file.Name.StartsWith("discovery-", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        if (seen.Add(log.Name) && AddFile(archive, "logs/" + log.Name, log.FullName) && ++copied == 10)
                            break;
                    }

                    AddFile(archive, "config/ArtCapture.exe.config", applicationConfig);
                    if (profileDirectory == null || !AddFile(archive, "config/presets.json", Path.Combine(profileDirectory, "presets.json")))
                        AddText(archive, "config/presets-status.txt", profileDirectory == null ? "隔离模式，未读取本机预设。" : "未找到可读取的预设。");
                    AddText(archive, "config/panel-slots.txt", ReadSlots(profileDirectory));
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        static FileInfo[] Files(string directory, string pattern)
        {
            try { return new DirectoryInfo(directory).GetFiles(pattern); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            return new FileInfo[0];
        }

        static FileStream OpenRead(string path)
        {
            try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            return null;
        }

        static bool AddFile(ZipArchive archive, string entry, string path)
        {
            using (var source = OpenRead(path))
            {
                if (source == null) return false;
                using (var target = archive.CreateEntry(entry).Open()) source.CopyTo(target);
                return true;
            }
        }

        static void AddText(ZipArchive archive, string entry, string text)
        {
            using (var stream = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false)))
                stream.WriteLine(text);
        }

        static string ReadSlots(string profile)
        {
            if (profile == null) return "隔离模式，未读取本机槽位登记。";
            var files = Files(Path.Combine(profile, "PanelSlots"), "*.txt");
            if (files.Length == 0) return "未找到槽位登记。";
            var result = new StringBuilder();
            foreach (var file in files.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
            {
                result.AppendLine(file.Name);
                try
                {
                    using (var source = OpenRead(file.FullName))
                    {
                        if (source == null || source.Length > 16384)
                            result.AppendLine("登记文件不可读或超出摘要尺寸。");
                        else
                            using (var reader = new StreamReader(source)) result.AppendLine(reader.ReadToEnd().Trim());
                    }
                }
                catch (IOException) { result.AppendLine("登记文件读取失败。"); }
            }
            return result.ToString();
        }
    }
}
