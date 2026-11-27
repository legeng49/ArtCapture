using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Microsoft.Win32;

namespace ArtCapture
{
    // Only the isolated worker uses UIA against a vendor-owned process. Exit codes carry results
    // across the UAC boundary without writing elevated files or accepting caller-supplied paths.
    static class DmcHardwareRefresh
    {
        internal const string ElevationRequired = "DMC 刷新需要管理员授权";
        enum Failure { None, Missing, Identity, Elevation, Cancelled, Timeout, Busy, Tree, Button, Selection, Other }
        const int AutoBudget = 20000, UserBudget = 60000;
        const string VendorBuild = "3E190C37603641F6FDA8D831618ECAA38934311EC6CF3DBFB0F4F78533F22C9C";
        static int Result(Failure failure, int mask = 0) { return (int)failure * 32 + mask; }

        internal static string Refresh(string[] resources, bool allowElevation = false)
        {
            if (!ValidResources(resources)) return "没有可逐卡核对的 DMC 资源。";
            int budget = allowElevation ? UserBudget : AutoBudget;
            int expires = unchecked(Environment.TickCount + budget);
            var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                "--dmc-refresh-worker " + expires + " " + Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join("\n", resources))))
            {
                UseShellExecute = allowElevation,
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true
            };
            if (allowElevation && !IsAdministrator()) start.Verb = "runas";
            var job = Task.Run(delegate {
                try
                {
                    using (var child = Process.Start(start))
                        if (child != null && child.WaitForExit(Math.Max(0, unchecked(expires - Environment.TickCount)) + 500))
                            return child.ExitCode;
                }
                catch (Win32Exception e)
                {
                    if (e.NativeErrorCode == 1223) return Result(Failure.Cancelled);
                    if (e.NativeErrorCode == 5 || e.NativeErrorCode == 740) return Result(Failure.Elevation);
                }
                catch (InvalidOperationException) { }
                return Result(Failure.Timeout);
            });
            return Describe(job.Wait(budget + 1000) ? job.Result : Result(Failure.Timeout), resources);
        }

        static bool ValidResources(string[] names)
        {
            return names != null && names.Length > 0 && names.Length <= 5 &&
                names.All(n => !string.IsNullOrWhiteSpace(n) && n.Length <= 128 && n.Trim() == n && !n.Any(char.IsControl)) &&
                names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == names.Length;
        }

        static bool IsAdministrator()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        static string Describe(int code, string[] names)
        {
            int mask = code & 31;
            string sent = string.Join("、", names.Where((n, i) => (mask & (1 << i)) != 0));
            string pending = string.Join("、", names.Where((n, i) => (mask & (1 << i)) == 0));
            string why;
            switch ((Failure)(code >> 5))
            {
                case Failure.None: why = pending.Length == 0 ? "" : "DMC 设备树未找到唯一匹配项：" + pending; break;
                case Failure.Missing: why = "未找到已安装的阿尔泰 DMC。"; break;
                case Failure.Identity: why = "DMC 安装路径或程序身份未能核实。"; break;
                case Failure.Elevation: why = ElevationRequired + "，可点击“授权刷新硬件”后重试。"; break;
                case Failure.Cancelled: why = ElevationRequired + "，本次授权已取消。"; break;
                case Failure.Timeout: why = "DMC 刷新等候超时，请检查是否有对话框或授权提示。"; break;
                case Failure.Busy: why = "DMC 有其他窗口、测试面板或多个实例，请关闭测试面板后重试。"; break;
                case Failure.Tree: why = "DMC 设备树不可访问，请展开“设备和接口”后重试。"; break;
                case Failure.Button: why = "未能唯一识别可用的“更新硬件信息”按钮。"; break;
                case Failure.Selection: why = "DMC 选中的板卡与待刷新资源未能核对。"; break;
                default: why = "DMC 未能执行刷新，请检查官方工具当前状态。"; break;
            }
            return (why.Length > 0 ? why + " " : "") + (sent.Length > 0 ? "已向 DMC 请求更新 " + sent + "，以 SDK 复核为准。" : "");
        }

        internal static int Worker(string[] args)
        {
            int expires;
            if (args.Length != 3 || args[2].Length > 4096 || !int.TryParse(args[1], out expires)) return Result(Failure.Other);
            int left = unchecked(expires - Environment.TickCount);
            if (left <= 0 || left > UserBudget) return Result(Failure.Timeout);
            string[] names;
            try { names = Encoding.UTF8.GetString(Convert.FromBase64String(args[2])).Split('\n'); }
            catch (FormatException) { return Result(Failure.Other); }
            if (!ValidResources(names)) return Result(Failure.Other);
            // Unresponsive or higher-integrity UI providers can block a COM call. End only this
            // short-lived helper. Its deadline also prevents a late UAC response refreshing a card.
            using (var watchdog = new Timer(_ => Environment.Exit(Result(Failure.Timeout)), null, left, Timeout.Infinite))
            {
                int result = Result(Failure.Other);
                var thread = new Thread(delegate()
                {
                    try { result = Run(names, expires); }
                    catch (UnauthorizedAccessException) { result = Result(Failure.Elevation); }
                    catch (Win32Exception e) { result = Result(e.NativeErrorCode == 740 || e.NativeErrorCode == 5 ? Failure.Elevation : Failure.Other); }
                    catch (COMException e) { result = Result(e.ErrorCode == unchecked((int)0x80070005) ? Failure.Elevation : Failure.Other); }
                    catch (Exception) { result = Result(Failure.Other); }
                });
                thread.SetApartmentState(ApartmentState.MTA);
                thread.Start();
                thread.Join();
                return result;
            }
        }

        static string InstalledPath()
        {
            // DMC 1.8.83 MSI's Registry and Shortcut tables install this value and Bin\DMC.exe.
            foreach (RegistryView view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
                using (var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (var key = hive.OpenSubKey(@"SOFTWARE\ART Technology\DMC"))
                {
                    string root = key == null ? null : key.GetValue("Path") as string;
                    if (string.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root)) continue;
                    string path = Path.GetFullPath(Path.Combine(root, "Bin", "DMC.exe"));
                    if (File.Exists(path)) return path;
                }
            return null;
        }

        static bool OfficialBinary(string path)
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!string.Equals(info.CompanyName, "ART Technology", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(info.OriginalFilename, "DMC.exe", StringComparison.OrdinalIgnoreCase)) return false;
            // This fingerprint is from the official offline package supplied for these machines.
            using (var file = File.OpenRead(path))
            using (var hash = SHA256.Create())
                if (BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "") == VendorBuild) return true;
            return VendorSignature.Valid(path);
        }

        static int Run(string[] names, int expires)
        {
            string path = InstalledPath();
            if (path == null) return Result(Failure.Missing);
            if (!OfficialBinary(path)) return Result(Failure.Identity);
            Process[] all = Process.GetProcessesByName("DMC");
            using (Process self = Process.GetCurrentProcess())
            {
                try
                {
                    var same = all.Where(p => p.SessionId == self.SessionId).ToArray();
                    if (same.Length > 1) return Result(Failure.Busy);
                    if (same.Length == 1) return RefreshProcess(same[0], path, names, expires);
                    var info = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path), WindowStyle = ProcessWindowStyle.Minimized };
                    using (Process dmc = Process.Start(info))
                        return dmc == null ? Result(Failure.Other) : RefreshProcess(dmc, path, names, expires);
                }
                finally { foreach (Process p in all) p.Dispose(); }
            }
        }

        static int RefreshProcess(Process dmc, string path, string[] names, int expires)
        {
            // QueryFullProcessImageName also works for cross-bitness processes.
            var image = new StringBuilder(32768);
            int count = image.Capacity;
            IntPtr handle = OpenProcess(0x1000, false, dmc.Id);
            if (handle == IntPtr.Zero) return Result(Failure.Elevation);
            try
            {
                if (!QueryFullProcessImageName(handle, 0, image, ref count)) return Result(Failure.Elevation);
                if (!string.Equals(path, image.ToString(), StringComparison.OrdinalIgnoreCase)) return Result(Failure.Identity);
                if (!IsAdministrator() && IsElevatedProcess(handle)) return Result(Failure.Elevation);
            }
            finally { CloseHandle(handle); }
            while (unchecked(expires - Environment.TickCount) > 0 && !dmc.HasExited)
            {
                dmc.Refresh();
                if (dmc.MainWindowHandle != IntPtr.Zero)
                {
                    var window = AutomationElement.FromHandle(dmc.MainWindowHandle);
                    string title = window.Current.Name;
                    if ((title.Contains("阿尔泰") || title.IndexOf("ART Technology", StringComparison.OrdinalIgnoreCase) >= 0) &&
                        (title.Contains("配置工具") || title.IndexOf("Configuration Tool", StringComparison.OrdinalIgnoreCase) >= 0))
                        return RefreshWindow(window, dmc.Id, names, expires);
                }
                Thread.Sleep(120);
            }
            return Result(Failure.Timeout);
        }

        static bool IsElevatedProcess(IntPtr process)
        {
            IntPtr token;
            if (!OpenProcessToken(process, 8, out token)) return true;
            try
            {
                int value, size;
                return !GetTokenInformation(token, 20, out value, sizeof(int), out size) || value != 0;
            }
            finally { CloseHandle(token); }
        }

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
        [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int kind, out int value, int size, out int written);

        static bool NamesCard(string text, string resource)
        {
            var rows = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            DmcResources.ReadRow(text, rows);
            return rows.ContainsKey(resource);
        }

        static bool CanUse(AutomationElement window, int pid)
        {
            if (!window.Current.IsEnabled || PanelOpen()) return false;
            var peers = AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, pid));
            return !peers.Cast<AutomationElement>().Any(p => !Automation.Compare(p, window) && !p.Current.IsOffscreen && p.Current.ControlType == ControlType.Window);
        }

        static bool PanelOpen()
        {
            Process[] panels = Process.GetProcessesByName("ArtPanel");
            using (var self = Process.GetCurrentProcess())
                try { return panels.Any(p => p.SessionId == self.SessionId); }
                finally { foreach (Process p in panels) p.Dispose(); }
        }

        // DMC 1.8 targets .NET 4.0. Its WinForms TreeView and ToolStrip can appear as plain
        // panes under UIA, while Microsoft Active Accessibility exposes their native roles.
        sealed class Item
        {
            public Accessibility.IAccessible Owner;
            public object Id;
            public string Name { get { return Owner.get_accName(Id); } }
            public int Role { get { return Convert.ToInt32(Owner.get_accRole(Id)); } }
            public int State { get { return Convert.ToInt32(Owner.get_accState(Id)); } }
            public void Select() { Owner.accSelect(2, Id); } // SELFLAG_TAKESELECTION
            public void Invoke() { Owner.accDoDefaultAction(Id); }
        }

        const int Outline = 35, OutlineItem = 36, Toolbar = 22, PushButton = 43;
        const int Selected = 2, Expanded = 0x200, Collapsed = 0x400, Unavailable = 1;
        delegate bool EnumWindow(IntPtr handle, IntPtr unused);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumWindow callback, IntPtr unused);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint id, ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out Accessibility.IAccessible result);
        [DllImport("oleacc.dll")] static extern int AccessibleChildren(Accessibility.IAccessible owner, int start, int count,
            [Out,MarshalAs(UnmanagedType.LPArray,SizeParamIndex=2)] object[] children, out int actual);

        static List<Item> Children(Accessibility.IAccessible parent)
        {
            int count = parent.accChildCount;
            var result = new List<Item>();
            if (count <= 0 || count > 1024) return result;
            var children = new object[count];
            int actual;
            if (AccessibleChildren(parent, 0, count, children, out actual) < 0) return result;
            for (int i = 0; i < actual; i++)
            {
                var child = children[i] as Accessibility.IAccessible;
                if (child != null) result.Add(new Item { Owner = child, Id = 0 });
                else if (children[i] is int) result.Add(new Item { Owner = parent, Id = children[i] });
            }
            return result;
        }

        static List<Accessibility.IAccessible> FindControls(IntPtr window, int pid, int role)
        {
            var result = new List<Accessibility.IAccessible>();
            var handles = new List<IntPtr>();
            EnumChildWindows(window, delegate(IntPtr h, IntPtr unused) { handles.Add(h); return true; }, IntPtr.Zero);
            foreach (IntPtr h in handles)
            {
                int childPid;
                GetWindowThreadProcessId(h, out childPid);
                if (childPid != pid || !IsWindowVisible(h)) continue;
                Guid iid = typeof(Accessibility.IAccessible).GUID;
                Accessibility.IAccessible control;
                if (AccessibleObjectFromWindow(h, 0xfffffffc, ref iid, out control) == 0 && control != null &&
                    Convert.ToInt32(control.get_accRole(0)) == role) result.Add(control);
            }
            return result;
        }

        internal static int RefreshWindow(AutomationElement window, int pid, string[] names, int expires)
        {
            if (window.Current.ProcessId != pid || !CanUse(window, pid)) return Result(Failure.Busy);
            IntPtr hwnd = new IntPtr(window.Current.NativeWindowHandle);
            var trees = FindControls(hwnd, pid, Outline);
            if (trees.Count != 1) return Result(Failure.Tree);
            var tree = trees[0];
            var original = Children(tree).FirstOrDefault(a => a.Role == OutlineItem && (a.State & Selected) != 0);
            var expanded = new List<Item>();
            Item last = null;
            int sent = 0;
            try
            {
                foreach (string[] labels in new[] { new[] { "我的系统", "My System" }, new[] { "设备和接口", "设备与接口", "Devices and Interfaces" } })
                {
                    var branch = Children(tree).Where(a => a.Role == OutlineItem && labels.Contains(a.Name, StringComparer.OrdinalIgnoreCase)).ToArray();
                    if (branch.Length == 1 && (branch[0].State & Collapsed) != 0)
                    {
                        branch[0].Invoke();
                        expanded.Add(branch[0]);
                    }
                }
                for (int i = 0; i < names.Length; i++)
                {
                    if (unchecked(expires - Environment.TickCount) <= 0) return Result(Failure.Timeout, sent);
                    if (!CanUse(window, pid)) return Result(Failure.Busy, sent);
                    if (last != null && (last.State & Selected) == 0) return Result(Failure.Selection, sent);
                    var rows = Children(tree).Where(a => a.Role == OutlineItem && NamesCard(a.Name, names[i])).ToArray();
                    if (rows.Length != 1) continue;
                    last = rows[0];
                    last.Select();
                    var wait = Stopwatch.StartNew();
                    while ((last.State & Selected) == 0 || !NamesCard(window.Current.Name, names[i]))
                    {
                        if (wait.ElapsedMilliseconds >= 1700) return Result(Failure.Selection, sent);
                        Thread.Sleep(50);
                    }
                    var buttons = FindControls(hwnd, pid, Toolbar).SelectMany(Children).Where(a => a.Role == PushButton &&
                        (a.State & Unavailable) == 0 && IsRefreshButton(a.Name)).ToArray();
                    if (buttons.Length != 1) return Result(Failure.Button, sent);
                    if (!CanUse(window, pid) || (last.State & Selected) == 0 || !NamesCard(window.Current.Name, names[i]))
                        return Result(Failure.Selection, sent);
                    if (unchecked(expires - Environment.TickCount) <= 0) return Result(Failure.Timeout, sent);
                    buttons[0].Invoke();
                    sent |= 1 << i;
                }
                return Result(Failure.None, sent);
            }
            finally
            {
                // Leave a user's new selection alone if they interacted during the operation.
                try
                {
                    if ((last == null || (last.State & Selected) != 0) && CanUse(window, pid))
                    {
                        if (original != null && (original.State & Selected) == 0) original.Select();
                        expanded.Reverse();
                        foreach (var branch in expanded) if ((branch.State & Expanded) != 0) branch.Invoke();
                    }
                }
                catch (COMException) { } // DMC may already have closed or rebuilt its tree.
            }
        }

        static bool IsRefreshButton(string name)
        {
            return string.Equals(name, "更新硬件信息", StringComparison.Ordinal) ||
                   string.Equals(name, "Update Hardware Information", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "Update Hardware Info", StringComparison.OrdinalIgnoreCase);
        }
        static class VendorSignature
        {
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            struct TrustFile { public uint Size; public string Path; public IntPtr File, Subject; }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            struct TrustData
            {
                public uint Size;
                public IntPtr Policy, Sip;
                public uint Ui, Revocation, Choice;
                public IntPtr Info;
                public uint StateAction;
                public IntPtr State, Url;
                public uint Flags, Context;
            }

            [DllImport("wintrust.dll", ExactSpelling = true)]
            static extern int WinVerifyTrust(IntPtr owner, ref Guid action, ref TrustData data);

            public static bool Valid(string path)
            {
                var file = new TrustFile { Size = (uint)Marshal.SizeOf(typeof(TrustFile)), Path = path };
                IntPtr ptr = Marshal.AllocHGlobal((int)file.Size);
                try
                {
                    Marshal.StructureToPtr(file, ptr, false);
                    var data = new TrustData { Size = (uint)Marshal.SizeOf(typeof(TrustData)),
                        Ui = 2, Choice = 1, Info = ptr, Flags = 0x1000 }; // No UI or network requests.
                    var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
                    if (WinVerifyTrust(new IntPtr(-1), ref action, ref data) != 0) return false;
                    using (var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path)))
                        return string.Equals(signer.GetNameInfo(X509NameType.SimpleName, false),
                            "Art Beijing Science and Technology Development Co., Ltd.", StringComparison.OrdinalIgnoreCase);
                }
                catch (CryptographicException) { return false; }
                finally { Marshal.DestroyStructure(ptr, typeof(TrustFile)); Marshal.FreeHGlobal(ptr); }
            }
        }
    }
}
