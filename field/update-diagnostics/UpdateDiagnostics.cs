using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Xml.Linq;

internal static class UpdateDiagnostics
{
    static readonly Regex App = new Regex(@"(?<![\w.\-])ArtCapture\.exe(?![\w.\-])", RegexOptions.IgnoreCase);
    static readonly Regex StagedApp = new Regex(@"[\\/]ArtCapture[\\/]Updates[\\/]\d+(?:\.\d+){2,3}[\\/][\da-f]{32}[\\/]ArtCapture\.exe\b", RegexOptions.IgnoreCase);
    const string Title = "ArtCapture 更新诊断";
    const int EventLimit = 5000;
    static string Stamp(DateTime utc) { return utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz"); }
    static string Failure(Exception e)
    {
        return (e is UnauthorizedAccessException || e is SecurityException || e.HResult == unchecked((int)0x80070005)
            ? "权限不足" : "读取失败") + " (" + e.GetType().Name + ", 0x" + e.HResult.ToString("X8") + ")";
    }

    static void ReadPolicies(StringBuilder report)
    {
        report.AppendLine("【用户模式代码完整性】");
        try
        {
            using (var search = new ManagementObjectSearcher(@"root\Microsoft\Windows\DeviceGuard",
                "SELECT UsermodeCodeIntegrityPolicyEnforcementStatus FROM Win32_DeviceGuard"))
            using (var rows = search.Get())
            {
                string mode = "未报告";
                foreach (ManagementObject row in rows)
                using (row)
                {
                    string v = Convert.ToString(row["UsermodeCodeIntegrityPolicyEnforcementStatus"]);
                    mode = v == "2" ? "2 强制" : v == "1" ? "1 仅审计" : v == "0" ? "0 关闭" : "未知";
                }
                report.AppendLine(mode);
            }
        }
        catch (Exception e) { report.AppendLine(Failure(e)); }

        report.AppendLine("【AppLocker 有效组策略 / EXE】");
        // Emit counts only. The complete policy can contain private paths, identities and publisher names.
        const string command = "$ErrorActionPreference='Stop';try{$p=[xml](Get-AppLockerPolicy -Effective -Xml);"
            + "$c=$p.SelectSingleNode('/AppLockerPolicy/RuleCollection[@Type=''Exe'']');"
            + "if(!$c){'NoExeCollection'}else{$c.EnforcementMode;"
            + "'Publisher='+@($c.SelectNodes('FilePublisherRule')).Count;"
            + "'Path='+@($c.SelectNodes('FilePathRule')).Count;'Hash='+@($c.SelectNodes('FileHashRule')).Count}}"
            + "catch{[Console]::WriteLine($_.Exception.GetType().Name);exit 1}";
        try
        {
            string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            using (var proc = Process.Start(new ProcessStartInfo(ps, "-NoLogo -NoProfile -NonInteractive -Command \"" + command + "\"") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
            {
                var output = proc.StandardOutput.ReadToEndAsync();
                proc.BeginErrorReadLine();
                if (!proc.WaitForExit(15000)) { proc.Kill(); report.AppendLine("查询超时"); }
                else if (proc.ExitCode == 0 && output.Result.Trim() == "NoExeCollection")
                    report.AppendLine("有效组策略中未报告 EXE 规则集。");
                else if (proc.ExitCode == 0 && Regex.IsMatch(output.Result.Trim(), @"\A(?:Enabled|AuditOnly|NotConfigured)\r?\nPublisher=\d+\r?\nPath=\d+\r?\nHash=\d+\z"))
                    report.AppendLine(output.Result.Trim().Replace("Enabled", "强制执行").Replace("AuditOnly", "仅审计")
                        .Replace("NotConfigured", "未显式配置执行模式").Replace("Publisher=", "发布者规则数=")
                        .Replace("Path=", "路径规则数=").Replace("Hash=", "文件哈希规则数="));
                else
                {
                    string reason = output.Result.Trim();
                    report.AppendLine("未能查询有效策略：" + (Regex.IsMatch(reason, @"\A[A-Za-z]+Exception\z") ? reason : "组件不可用或访问受限"));
                }
            }
        }
        catch (Exception e) { report.AppendLine(Failure(e)); }
        report.AppendLine("组策略查询不覆盖 MDM/CSP 全部规则。强制模式或存在 Publisher 规则均不能单独证明本次要求可信签名。");
    }

    sealed class Attempt
    {
        internal string Version, Id, ErrorFile;
        internal DateTime Latest, ErrorTime;
        internal bool Ready;
    }

    static List<Attempt> ReadAttempts(string root, StringBuilder report)
    {
        var attempts = new List<Attempt>();
        try
        {
            foreach (var version in new DirectoryInfo(root).GetDirectories())
            {
                Version number;
                if (!Version.TryParse(version.Name, out number) || (version.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                foreach (var d in version.GetDirectories())
                {
                    Guid id;
                    if (!Guid.TryParseExact(d.Name, "N", out id) || (d.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    var a = new Attempt { Version = version.Name, Id = d.Name, Latest = d.LastWriteTimeUtc };
                    foreach (var file in d.GetFiles())
                    {
                        if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (file.Name == "worker.ready") a.Ready = true;
                        else if (file.Name == "worker-error.txt") { a.ErrorFile = file.FullName; a.ErrorTime = file.LastWriteTimeUtc; }
                        else continue;
                        if (file.LastWriteTimeUtc > a.Latest) a.Latest = file.LastWriteTimeUtc;
                    }
                    attempts.Add(a);
                }
            }
        }
        catch (DirectoryNotFoundException) { report.AppendLine("当前 Windows 用户没有 Updates 目录。"); }
        catch (Exception e) { report.AppendLine("枚举更新目录：" + Failure(e)); }
        return attempts;
    }

    static string PrivateText(string text)
    {
        // System exception messages often quote a full path. Keep the diagnostic, remove the path.
        text = Regex.Replace(text, @"(?i)(?:[a-z]:[\\/]|\\\\|\\Device\\)[^\r\n'""“”‘’<>|]*", "[路径已省略]");
        text = Regex.Replace(text, @"(?i)https?://[^\s'""<>]+", "[网址已省略]");
        foreach (string name in new[] { Environment.UserDomainName + "\\" + Environment.UserName, Environment.MachineName, Environment.UserName })
            if (!string.IsNullOrWhiteSpace(name)) text = Regex.Replace(text, @"(?<!\w)" + Regex.Escape(name) + @"(?!\w)", "[已省略]", RegexOptions.IgnoreCase);
        return text;
    }

    static void Describe(Attempt a, StringBuilder report)
    {
        report.AppendLine(a.Version + " / " + a.Id + "，最后活动 " + Stamp(a.Latest)
            + "，worker.ready=" + (a.Ready ? "有" : "无") + "，worker-error.txt=" + (a.ErrorFile != null ? "有" : "无"));
    }

    static void ReadWorkerError(Attempt a, StringBuilder report)
    {
        try
        {
            using (var reader = new StreamReader(a.ErrorFile, Encoding.UTF8, true))
            {
                var buf = new char[16384];
                int n = reader.ReadBlock(buf, 0, buf.Length);
                report.AppendLine(PrivateText(new string(buf, 0, n)));
                if (reader.Peek() != -1) report.AppendLine("（已达 16K 字符上限）");
            }
        }
        catch (Exception e) { report.AppendLine(Failure(e)); }
    }

    static string Detail(XElement xml, int id, out bool related)
    {
        var fields = xml.Descendants().Where(x => !x.HasElements && x.Ancestors().Any(p => p.Name.LocalName == "EventData" || p.Name.LocalName == "UserData")).ToArray();
        string values = string.Join("\n", fields.Select(x => x.Value));
        related = App.IsMatch(values);
        string detail = StagedApp.IsMatch(values) ? "更新助手 ArtCapture.exe" :
            related ? "涉及 ArtCapture.exe（非标准更新助手路径或未提供完整路径）" : "同一 ActivityID 的签名信息";
        foreach (var f in fields)
        {
            string key = ((string)f.Attribute("Name") ?? f.Name.LocalName).Replace(" ", "");
            if (Regex.IsMatch(key, @"\A(FileName|FilePath|FullFilePath|ProcessName)\z", RegexOptions.IgnoreCase))
            {
                string role = key.Equals("ProcessName",StringComparison.OrdinalIgnoreCase) ? "调用进程" : "目标文件";
                detail += "  " + role + "=" + (StagedApp.IsMatch(f.Value) ? "ArtCapture更新助手" :
                    App.IsMatch(f.Value) ? "ArtCapture应用" : "其他文件（路径省略）");
            }
            if (Regex.IsMatch(key, @"\A(?:Status|ErrorCode|VerificationError|ExceptionCode|TotalSignatureCount|SignatureType|ValidatedSigningLevel|RequestedSigningLevel|SigningScenario|PolicyID|RuleId)\z", RegexOptions.IgnoreCase)
                && Regex.IsMatch(f.Value, @"\A[0-9a-fA-FxX{}-]{1,64}\z"))
                detail += "  " + key + "=" + f.Value;
        }
        if (id == 1026)
            foreach (var type in Regex.Matches(values, @"\bSystem\.[A-Za-z.]+Exception\b").Cast<Match>().Select(m => m.Value).Distinct().Take(4)) detail += "  " + type;
        return detail;
    }

    sealed class Hit
    {
        internal int Id;
        internal DateTime Utc;
        internal Guid? Activity;
        internal string Text;
        internal bool Related;
    }

    static void ReadEvents(string log, string filter, DateTime start, DateTime end, StringBuilder report, List<Hit> blocks)
    {
        report.AppendLine(log + "  " + Stamp(start) + " ～ " + Stamp(end));
        try
        {
            try {
                using (var config = new EventLogConfiguration(log))
                    if (!config.IsEnabled) report.AppendLine("该日志当前已禁用，以下仅检查历史留存。");
            } catch (UnauthorizedAccessException) { report.AppendLine("无权查询通道配置，继续读取事件。"); }
            string time = "TimeCreated[@SystemTime >= '" + start.ToString("o",CultureInfo.InvariantCulture)
                + "' and @SystemTime <= '" + end.ToString("o",CultureInfo.InvariantCulture) + "']";
            var query = new EventLogQuery(log, PathType.LogName, "*[System[(" + filter + ") and " + time + "]]") { ReverseDirection = true };
            var hits = new List<Hit>();
            using (var reader = new EventLogReader(query))
            {
                for (int i = 0; ; i++)
                using (var rec = reader.ReadEvent())
                {
                    if (rec == null) break;
                    if (i == EventLimit) { report.AppendLine("已达本窗口最近 5000 条候选事件上限，较早部分未读取。"); break; }
                    bool related;
                    string detail = Detail(XElement.Parse(rec.ToXml()), rec.Id, out related);
                    if (!related && !(rec.Id == 3089 && rec.ActivityId.HasValue && rec.ActivityId != Guid.Empty)) continue;
                    hits.Add(new Hit { Id = rec.Id, Activity = rec.ActivityId, Related = related, Utc = rec.TimeCreated.Value.ToUniversalTime(),
                        Text = rec.ProviderName + " #" + rec.RecordId + " " + detail });
                }
            }
            var correlations = new HashSet<Guid?>(hits.Where(h => h.Related && (h.Id == 3076 || h.Id == 3077 || h.Id == 3033)
                && h.Activity.HasValue && h.Activity != Guid.Empty).Select(h => h.Activity));
            var matches = hits.Where(h => h.Related || correlations.Contains(h.Activity)).ToList();
            blocks.AddRange(matches.Where(h => h.Id == 3077 || h.Id == 8004));
            if (matches.Count == 0) report.AppendLine("已读取，扫描范围内无 ArtCapture 相关事件。");
            foreach (var h in matches.Take(200)) report.AppendLine(Stamp(h.Utc) + "  ID=" + h.Id + "  " + h.Text + "  " + h.Activity);
            if (matches.Count > 200) report.AppendLine("报告仅列最近 200 条相关事件。");
        }
        catch (EventLogNotFoundException) { report.AppendLine("该日志在此机器上不存在。"); }
        catch (Exception e) { report.AppendLine(Failure(e)); }
        report.AppendLine();
    }

    static void Scan(DateTime start, DateTime end, StringBuilder events, List<Hit> blocks)
    {
        ReadEvents("Microsoft-Windows-CodeIntegrity/Operational", "EventID=3077 or EventID=3076 or EventID=3089 or EventID=3033", start, end, events, blocks);
        ReadEvents("Microsoft-Windows-AppLocker/EXE and DLL", "EventID=8004 or EventID=8003", start, end, events, blocks);
        ReadEvents("Application", "(Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='.NET Runtime'] and EventID=1026)", start, end, events, blocks);
    }

    static void Put(ZipArchive zip, string name, StringBuilder content)
    {
        using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(true))) writer.Write(content.ToString());
    }

    static string Collect(string root, string output)
    {
        var now = DateTime.UtcNow;
        var summary = new StringBuilder().AppendLine(Title + "  " + Stamp(now));
        var worker = new StringBuilder();
        var events = new StringBuilder();
        ReadPolicies(summary);
        var attempts = ReadAttempts(root, worker);
        var latest = attempts.OrderByDescending(a => a.Latest).FirstOrDefault();
        var failed = attempts.Where(a => a.ErrorFile != null).OrderByDescending(a => a.ErrorTime).FirstOrDefault();
        if (latest != null) { worker.AppendLine("最近留存的尝试"); Describe(latest, worker); }
        if (failed != null)
        {
            worker.AppendLine("最近留有 worker-error.txt 的失败：" + Stamp(failed.ErrorTime));
            Describe(failed, worker);
            ReadWorkerError(failed, worker);
            if (failed != latest) worker.AppendLine("另有更新的尝试；上面的错误只属于标出的目录。");
        }
        else worker.AppendLine("未取得 worker-error.txt。下载或校验阶段、助手启动前的失败可能只在弹窗中显示，请附报错截图与时间。");
        summary.AppendLine("更新助手错误：" + (failed == null ? "未取得" : failed.Version + "，" + Stamp(failed.ErrorTime)) + "。详见 更新助手.txt。");
        // Cover the latest attempt, the latest logged failure (even weeks ago), and failures with no stage folder.
        var anchors = new List<DateTime>();
        if (failed != null) anchors.Add(failed.ErrorTime);
        if (latest != null && !anchors.Any(t => (t - latest.Latest).Duration() < TimeSpan.FromMinutes(1))) anchors.Add(latest.Latest);
        var blocks = new List<Hit>();
        foreach (var anchor in anchors) Scan(anchor.AddMinutes(-10), anchor.AddMinutes(10) > now ? now : anchor.AddMinutes(10), events, blocks);
        Scan(now.AddDays(-7), now, events, blocks);
        var lastBlock = blocks.OrderByDescending(h => h.Utc).FirstOrDefault();
        summary.AppendLine(lastBlock == null ? "扫描范围内未取得涉及 ArtCapture 的强制拦截事件；请同时检查各日志读取状态。" :
            "最近涉及 ArtCapture 的强制拦截：" + Stamp(lastBlock.Utc) + "  ID=" + lastBlock.Id + "  " + lastBlock.Text);
        summary.AppendLine("Windows事件.txt 优先列出尝试前后 10 分钟，然后补查最近 7 天；同一事件可用日志名和记录号去重。");
        summary.AppendLine("3077、8004 表示实际拦截；3076、8003 仅审计；3089 是签名细节。请核对失败时间和涉及文件，应用崩溃事件本身不能证明签名拦截。");
        string file = Path.Combine(output, "ArtCapture-UpdateReport-" + now.ToLocalTime().ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0,8) + ".zip");
        using (var data = new MemoryStream())
        {
            using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true, Encoding.UTF8))
            { Put(zip, "检测摘要.txt", summary); Put(zip, "更新助手.txt", worker); Put(zip, "Windows事件.txt", events); }
            data.Position = 0;
            using (var dest = new FileStream(file, FileMode.CreateNew, FileAccess.Write)) data.CopyTo(dest);
        }
        return file;
    }

    [STAThread]
    static int Main(string[] args)
    {
        bool quiet = args.Length == 1 && args[0] == "--quiet";
        try
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArtCapture", "Updates");
            string file = Collect(root, AppDomain.CurrentDomain.BaseDirectory);
            if (!quiet) MessageBox.Show("检测已完成。请回传工具同目录中的文件：\n\n" + file, Title);
            return 0;
        }
        catch (Exception e)
        {
            if (!quiet) MessageBox.Show("无法生成报告。请将工具复制到可写目录后重试。\n" + e.Message, Title);
            return 1;
        }
    }
}
