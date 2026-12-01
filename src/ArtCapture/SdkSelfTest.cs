using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed class RecordingArtScope : IArtScope
    {
        readonly List<ScopeCall> calls = new List<ScopeCall>();
        readonly Dictionary<string, IntPtr> handles = new Dictionary<string, IntPtr>();
        readonly Dictionary<IntPtr, string> names = new Dictionary<IntPtr, string>();
        readonly HashSet<IntPtr> closed = new HashSet<IntPtr>();
        int next = 1;
        CancelTicket currentTicket;
        public string FailResource = "";
        public string FailStart = "";
        public string FailFetch = "";
        public string ThrowRelease = "";
        public string ZeroRead = "";
        public bool BlockFetch;
        public string BlockResource = "";
        public readonly ManualResetEvent FetchGate = new ManualResetEvent(true);
        public readonly Dictionary<string, double[][]> Waves = new Dictionary<string, double[][]>();

        public bool LibraryLoaded
        {
            get { return true; }
        }

        public IList<ScopeCall> Calls
        {
            get { lock (calls) return new List<ScopeCall>(calls); }
        }

        public int Init(string resourceName, out IntPtr handle)
        {
            handle = IntPtr.Zero;
            if (resourceName == FailResource)
            {
                Add("Init", resourceName + " fail");
                return -1;
            }
            handle = new IntPtr(next);
            next++;
            handles[resourceName] = handle;
            names[handle] = resourceName;
            Add("Init", resourceName + " handle=" + handle.ToInt64().ToString(CultureInfo.InvariantCulture));
            return 0;
        }

        public int ConfigureAcquisitionMode(IntPtr handle, int mode)
        {
            Add("ConfigureAcquisitionMode", Who(handle) + " mode=" + mode.ToString(CultureInfo.InvariantCulture));
            return 0;
        }

        public int ConfigureVertical(IntPtr handle, string channelList, int rangeCode, int offset, int coupling)
        {
            Add("ConfigureVertical", Who(handle) + " channels=" + channelList + " rangeCode=" + rangeCode.ToString(CultureInfo.InvariantCulture) + " offset=" + offset.ToString(CultureInfo.InvariantCulture) + " coupling=" + coupling.ToString(CultureInfo.InvariantCulture));
            return 0;
        }

        public int ConfigureHorizontalTiming(IntPtr handle, double sampleRate, int recordLength, double refPositionPercent)
        {
            Add("ConfigureHorizontalTiming", Who(handle) + " rate=" + sampleRate.ToString("0.########", CultureInfo.InvariantCulture) + " N=" + recordLength.ToString(CultureInfo.InvariantCulture) + " ref=" + refPositionPercent.ToString("0.########", CultureInfo.InvariantCulture));
            return 0;
        }

        public int ConfigureTriggerSyncSrc(IntPtr handle, string syncSource)
        {
            Add("ConfigureTriggerSyncSrc", Who(handle) + " sync=" + syncSource);
            return 0;
        }

        public int ConfigureTriggerEdge(IntPtr handle, string source, double levelMillivolts, int slope)
        {
            Add("ConfigureTriggerEdge", Who(handle) + " source=" + source + " levelMv=" + levelMillivolts.ToString("0.########", CultureInfo.InvariantCulture) + " slope=" + slope.ToString(CultureInfo.InvariantCulture));
            return 0;
        }

        public int ConfigureTriggerDigital(IntPtr handle, string source, int slope)
        {
            Add("ConfigureTriggerDigital", Who(handle) + " source=" + source + " slope=" + slope.ToString(CultureInfo.InvariantCulture) + " note=J9/PFI待现场核对");
            return 0;
        }

        public int ConfigureTriggerSoftware(IntPtr handle, int autoTrigger)
        {
            Add("ConfigureTriggerSoftware", Who(handle) + " auto=" + autoTrigger);
            return 0;
        }

        public int SendSoftwareTrigger(IntPtr handle)
        {
            Add("SendSoftwareTrigger", Who(handle));
            return closed.Contains(handle) ? -200215 : 0;
        }

        public int ConfigureClock(IntPtr handle, string clockSource, int masterExports)
        {
            Add("ConfigureClock", Who(handle) + " clock=" + clockSource + " export=" + masterExports.ToString(CultureInfo.InvariantCulture));
            return 0;
        }

        public int InitiateAcquisition(IntPtr handle)
        {
            Add("InitiateAcquisition", Who(handle));
            return 0;
        }

        public int StartAcquisition(IntPtr handle)
        {
            if (FailStart == "*" || FailStart == Who(handle))
            {
                Add("StartAcquisition", Who(handle) + " fail");
                return -1;
            }
            Add("StartAcquisition", Who(handle));
            return 0;
        }

        public int FetchVoltage(IntPtr handle, int sampleCount, int channelCount, out int actualSamples, out double[][] millivolts)
        {
            actualSamples = 0;
            millivolts = null;
            if (BlockFetch || BlockResource == Who(handle))
            {
                FetchGate.WaitOne();
            }
            if (IsAttemptCancelled(currentTicket))
            {
                Add("FetchVoltage", Who(handle) + " cancelled");
                return -2;
            }
            if (FailFetch == "*" || FailFetch == Who(handle))
            {
                Add("FetchVoltage", Who(handle) + " fail");
                return -1;
            }
            if (ZeroRead == "*" || ZeroRead == Who(handle))
            {
                Add("FetchVoltage", Who(handle) + " actual=0");
                return 0;
            }
            double[][] wave;
            if (!Waves.TryGetValue(Who(handle), out wave) || wave == null || wave.Length != channelCount)
            {
                wave = new double[channelCount][];
                for (int c = 0; c < channelCount; c++)
                {
                    double[] column = new double[sampleCount];
                    for (int i = 0; i < sampleCount; i++)
                    {
                        column[i] = (c == 0 ? 250 : -125.5);
                    }
                    wave[c] = column;
                }
            }
            actualSamples = sampleCount;
            millivolts = wave;
            Add("FetchVoltage", Who(handle) + " samples=" + actualSamples.ToString(CultureInfo.InvariantCulture) + " channels=" + channelCount.ToString(CultureInfo.InvariantCulture) + " unit=mV");
            return 0;
        }

        public int StopAcquisition(IntPtr handle)
        {
            Add("StopAcquisition", Who(handle));
            return 0;
        }

        public int ReleaseAcquisition(IntPtr handle)
        {
            Add("ReleaseAcquisition", Who(handle));
            if (Who(handle) == ThrowRelease) throw new InvalidOperationException("Injected release failure.");
            return 0;
        }

        public int Close(IntPtr handle)
        {
            if (closed.Contains(handle))
            {
                Add("Close", Who(handle) + " duplicate");
                return -1;
            }
            closed.Add(handle);
            Add("Close", Who(handle));
            return 0;
        }

        public bool TryReadEep(string resourceName, out uint dllVersion, out uint systemDriver, out uint firmware)
        {
            dllVersion = 0;
            systemDriver = 0;
            firmware = 0;
            if (resourceName.EndsWith("1", StringComparison.Ordinal))
            {
                dllVersion = 0x01560072;
                systemDriver = 0;
                Add("GetDeviceEEPInfo", resourceName + " dll=0x01560072 sys=未识别");
                return true;
            }
            Add("GetDeviceEEPInfo", resourceName + " 未识别");
            return false;
        }

        public object BeginAttempt()
        {
            currentTicket = new CancelTicket();
            return currentTicket;
        }

        public bool IsAttemptCancelled(object ticket)
        {
            CancelTicket item = ticket as CancelTicket;
            return item != null && item.Cancelled;
        }

        public void ClearCancel()
        {
            BeginAttempt();
        }

        public void RequestCancel()
        {
            CancelTicket ticket = currentTicket;
            if (ticket != null)
            {
                ticket.Cancelled = true;
            }
            FetchGate.Set();
        }

        public bool IsCancelRequested
        {
            get { return IsAttemptCancelled(currentTicket); }
        }

        public int Count(string name, string resource)
        {
            int count = 0;
            lock (calls)
            {
                for (int i = 0; i < calls.Count; i++)
                {
                    if (calls[i].Name == name && calls[i].Detail.StartsWith(resource, StringComparison.Ordinal))
                    {
                        count++;
                    }
                }
            }
            return count;
        }

        string Who(IntPtr handle)
        {
            string name;
            if (!names.TryGetValue(handle, out name))
            {
                return "unknown";
            }
            return name;
        }

        void Add(string name, string detail)
        {
            ScopeCall call = new ScopeCall();
            call.Name = name;
            call.Detail = detail;
            lock (calls)
            {
                calls.Add(call);
            }
        }
    }

    static class SdkSelfTest
    {
        public static int Run(string path)
        {
            StringBuilder log = new StringBuilder();
            bool ok = true;
            try
            {
                ok &= Layout(log);
                ok &= Symbols(log);
                ok &= ProductPath.Run(log);
            }
            catch (Exception ex)
            {
                ok = false;
                log.AppendLine("异常 " + ex.GetType().Name + " " + ex.Message);
            }
            log.AppendLine(ok ? "SDK SELFTEST OK" : "SDK SELFTEST FAIL");
            Write(path, log.ToString());
            return ok ? 0 : 1;
        }

        static bool Layout(StringBuilder log)
        {
            int size = Marshal.SizeOf(typeof(EepProbe));
            log.AppendLine("IntPtr=" + IntPtr.Size.ToString(CultureInfo.InvariantCulture));
            log.AppendLine("DEVICE_EEP_INFO=" + size.ToString(CultureInfo.InvariantCulture));
            bool pass = IntPtr.Size == 8 && (size == 64 || size == 68 || size == 72);
            log.AppendLine(pass ? "位数 OK" : "位数 FAIL");
            return pass;
        }

        static bool Symbols(StringBuilder log)
        {
            string[] names = new string[]
            {
                "ArtScope_init",
                "ArtScope_ConfigureAcquisitionMode",
                "ArtScope_ConfigureVertical",
                "ArtScope_ConfigureHorizontalTiming",
                "ArtScope_ConfigureTriggerEdge",
                "ArtScope_ConfigureTriggerDigital",
                "ArtScope_ConfigureTriggerSoftWare",
                "ArtScope_ConfigureTriggerSoftWareEx",
                "ArtScope_SendSoftwareTrigger",
                "ArtScope_ConfigureTriggerSyncSrc",
                "ArtScope_ConfigureClock",
                "ArtScope_InitiateAcquisition",
                "ArtScope_StartAcquisition",
                "ArtScope_FetchVoltage",
                "ArtScope_StopAcquisition",
                "ArtScope_ReleaseAcquisition",
                "ArtScope_Close",
                "ArtScope_GetDeviceEEPInfo"
            };
            string header = HeaderPath();
            string text = File.Exists(header) ? File.ReadAllText(header) : "";
            bool pass = text.Length > 0;
            for (int i = 0; i < names.Length; i++)
            {
                bool found = text.IndexOf(names[i], StringComparison.Ordinal) >= 0;
                pass &= found;
                log.AppendLine((found ? "符号 " : "缺少 ") + names[i]);
            }
            string dll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ART_SCOPE.dll");
            log.AppendLine(File.Exists(dll) ? "本机DLL " + dll : "本机 ART_SCOPE.dll：未识别");
            return pass;
        }

        static string HeaderPath()
        {
            return FindFixture(Path.Combine("阿尔泰官方资料", "ART-SCOPE开发示例", "Include", "ART_SCOPE.h"));
        }

        internal static string FindFixture(string relativePath)
        {
            DirectoryInfo folder = new FileInfo(typeof(SdkSelfTest).Assembly.Location).Directory;
            while (folder != null)
            {
                string candidate = Path.Combine(folder.FullName, relativePath);
                if (File.Exists(candidate)) return candidate;
                folder = folder.Parent;
            }
            return null;
        }

        static void Write(string path, string text)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(path, text, new UTF8Encoding(true));
        }

        [StructLayout(LayoutKind.Sequential)]
        struct EepProbe
        {
            public uint Dll;
            public uint Sys;
            public uint Firmware;
            public uint Calibrated;
            public ulong CalDate;
            public uint Server;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 36)]
            public byte[] Reserved;
        }
    }
    static class ProductPath
    {
        public static bool Run(StringBuilder log)
        {
            bool ok = true;
            ok &= Check(log, "读取0次未完成", ZeroRead());
            ok &= Check(log, "读取失败未完成", FetchFail());
            ok &= Check(log, "启动失败未完成", StartFail());
            ok &= Check(log, "读回 mV", Happy());
            ok &= Check(log, "数字触发", DigitalMaster());
            ok &= Check(log, "原生PFI单卡与独立触发", NativePfi());
            ok &= Check(log, "软件触发 Recording 单卡、独立全软、混编、主从", RecordingSoftware());
            ok &= Check(log, "软件触发 ExecutionContext 流抑制", SuppressedSoftwareContext());
            ok &= Check(log, "SOFT_MANUAL 等待并读回（DMA 对齐）", NativeSoftware("SOFT_MANUAL_DMA_MIDDLE"));
            ok &= Check(log, "SOFT_MANUAL 取消与释放后安全派发", CancelSoftware());
            ok &= Check(log, "SOFT_ERROR_RETRY 主从重试成功", NativeSoftware("SOFT_ERROR_RETRY", 2, true, null, true));
            ok &= Check(log, "FAIL_SOFT_SEND_TIMEOUT 截止保留错误", NativeSoftware("FAIL_SOFT_SEND_TIMEOUT", 2, true, "未触发"));
            ok &= Check(log, "FAIL_SOFT_SEND_CANCEL 取消保留错误", NativeSoftware("FAIL_SOFT_SEND_CANCEL", 2, true, "已取消"));
            ok &= Check(log, "SOFT_RETRY 可再次发送", NativeSoftware("SOFT_RETRY", 2));
            ok &= Check(log, "启动就绪按轮通知", ReadyNotification());
            ok &= Check(log, "读回等待状态只提醒一次", ReadTimeoutNotification());
            ok &= Check(log, "READBACK_STALL", ReadbackStall(log));
            ok &= Check(log, "READBACK_RETRY_OK", ReadbackRetry());
            ok &= Check(log, "READBACK_CANCEL", CancelReadback(log));
            ok &= Check(log, "NAN_VOLTAGE", NonFiniteVoltage("NAN_VOLTAGE"));
            ok &= Check(log, "INF_VOLTAGE", NonFiniteVoltage("INF_VOLTAGE"));
            ok &= Check(log, "通道组合", OtherChannels());
            ok &= Check(log, "D0 双极性量程", WideRanges());
            ok &= Check(log, "单卡", SingleCard());
            ok &= Check(log, "参与卡子集保留卡号与硬件启动次序", SelectedPair(4, false) && SelectedPair(4, true) && SelectedPair(2, true));
            ok &= Check(log, "拒绝未参与的主卡", MissingMaster());
            ok &= Check(log, "版本", Versions());
            ok &= Check(log, "取消后重启", CancelRestart());
            ok &= Check(log, "四卡结束等待", PartialEndWait());
            ok &= Check(log, "首卡仍等待", FirstStillWaiting());
            ok &= Check(log, "从卡失败未启主卡", SlaveBlocksMaster());
            ok &= Check(log, "原生单卡", NativeCard());
            ok &= Check(log, "版本查询", VersionQuery());
            ok &= Check(log, "矛盾缓冲", NativeReject("ONEBUF"));
            ok &= Check(log, "短读未发布", NativeReject("SHORT"));
            ok &= Check(log, "查询出错未发布", NativeReject("FAILQUERY"));
            ok &= Check(log, "触发截止", TriggerAndZero());
            ok &= Check(log, "完成状态允许读回", NativeRound("COMPLETE_ONLY", 4, 1).LastPublished().Count == 1);
            ok &= Check(log, "非负返回允许完整读回", NativeRound("POSITIVE_FETCH", 4, 1).LastPublished().Count == 1);
            ok &= Check(log, "配置失败保留SDK调用与错误码", NativeRound("BAD_TIMING", 4, 1).StatusFor("PXI1Slot1").Contains("ArtScope_ConfigureHorizontalTiming (SDK -200210)"));
            ok &= Check(log, "多通道对照", NativePair());
            ok &= Check(log, "DMA 对齐三种触发位置", AlignedWindow("DMA_POST", 0, 0) && AlignedWindow("DMA_MIDDLE", 2, 0) && AlignedWindow("DMA_PRE", 5, 3));
            ok &= Check(log, "DMA 二次对齐变化未发布", AlignedWindow("DMA_UNSTABLE", 2, -1));
            ok &= Check(log, "采集溢出未发布", NativeReject("OVR_BEFORE") && NativeReject("OVR_AFTER"));
            ok &= Check(log, "型号核对", AliasCards());
            ok &= Check(log, "驱动唯一", DriverUnique());
            return ok;
        }

        static bool ZeroRead()
        {
            RecordingArtScope scope = new RecordingArtScope();
            scope.ZeroRead = "*";
            RoundController rc = Drive(scope, Round(4, 2, true), Cards(4));
            return rc.LastPublished().Count == 0 && scope.Count("FetchVoltage", "PXI") == 4 && scope.Count("ReleaseAcquisition", "PXI") == 4 && Has(scope, "ConfigureTriggerDigital", "VAL_TRIGGER_PFI");
        }

        static bool FetchFail()
        {
            RecordingArtScope scope = new RecordingArtScope();
            scope.FailFetch = "*";
            RoundController rc = Drive(scope, Round(4, -1, false), Cards(4));
            return rc.LastPublished().Count == 0 && scope.Count("ReleaseAcquisition", "PXI") == 4 && scope.Count("Close", "PXI") == 4;
        }

        static bool StartFail()
        {
            RecordingArtScope scope = new RecordingArtScope();
            scope.FailStart = "*";
            RoundController rc = Drive(scope, Round(4, -1, false), Cards(4));
            return rc.LastPublished().Count == 0 && scope.Count("FetchVoltage", "PXI") == 0 && scope.Count("Close", "PXI") == 4 && scope.Count("ReleaseAcquisition", "PXI") == 4;
        }

        static bool Happy()
        {
            RecordingArtScope scope = new RecordingArtScope();
            scope.Waves["PXI1Slot1"] = Wave(10, 250, -10);
            RoundController rc = Drive(scope, Round(4, -1, false), Cards(4));
            List<StoredRecord> published = rc.LastPublished();
            bool values = published.Count == 4 && published[0].Samples != null && published[0].Samples[0][0] == 250 && published[0].Samples[1][0] == -10;
            return values && scope.Count("ReleaseAcquisition", "PXI1Slot1") == 1 && Has(scope, "ConfigureHorizontalTiming", "ref=30") && Has(scope, "ConfigureTriggerEdge", "levelMv=250");
        }

        static bool DigitalMaster()
        {
            RecordingArtScope scope = new RecordingArtScope();
            RoundController rc = Drive(scope, Round(5, 2, true), Cards(5));
            int slaves = 0;
            bool masterLast = false;
            for (int i = 0; i < scope.Calls.Count; i++)
            {
                if (scope.Calls[i].Name != "StartAcquisition")
                {
                    continue;
                }
                if (scope.Calls[i].Detail.StartsWith("PXI1Slot3", StringComparison.Ordinal))
                {
                    masterLast = slaves == 4;
                    break;
                }
                slaves++;
            }
            return rc.LastPublished().Count == 5 && masterLast && Has(scope, "ConfigureTriggerDigital", "source=VAL_TRIGGER_PFI slope=0") && !Has(scope, "ConfigureTriggerEdge", "VAL_TRIGGER_CH7");
        }

        static bool NativePfi()
        {
            for (int mode = 0; mode <= 1; mode++)
            {
                FrozenRound round = Round(mode == 1 ? 1 : 4, -1, false);
                round.Mode = mode;
                round.TotalPoints = 6400;
                round.PreTriggerPoints = 0;
                round.SampleRateHertz = 100000000;
                round.Channels = mode == 1 ? new List<int> { 0, 1, 2, 3, 4, 5, 6, 7 } : new List<int> { 0 };
                if (mode == 1)
                {
                    round.Cards[0].ResourceName = "Dev5";
                    round.Cards[0].Model = "PXIe8586-D0";
                    round.Cards[0].Range = CardRanges.TenVolts;
                }
                foreach (FrozenCard card in round.Cards)
                    card.Trigger = "数字 PFI";
                NativeArtScope scope = NativeArtScope.Load(TestDll());
                List<HardwareCard> result = HardwareRound.Execute(scope, scope.BeginAttempt(), round, null);
                if (result.Count != round.Cards.Count || result.Exists(card => !card.Success
                    || card.Samples.Length != round.Channels.Count || Array.Exists(card.Samples, samples => samples.Length != 6400))) return false;
            }
            return true;
        }

        static bool ReadTimeoutNotification()
        {
            NativeArtScope scope = NativeArtScope.Load(TestDll());
            FrozenRound round = Round(1, -1, false);
            round.Cards[0].ResourceName = "RETRY_FETCH";
            var states = new List<string>();
            List<HardwareCard> result = HardwareRound.Execute(scope, scope.BeginAttempt(), round, null, null,
                delegate(int card, string state) { if (card == 1) states.Add(state); });
            return result.Count == 1 && result[0].Success && states.Count == 2
                && states[0].Contains("正在读取") && states[1].Contains("-200299");
        }

        static bool ReadbackStall(StringBuilder log)
        {
            const string key = "ARTCAPTURE_READBACK_TIMEOUT_MS";
            string previous = Environment.GetEnvironmentVariable(key);
            try
            {
                Environment.SetEnvironmentVariable(key, "160");
                var round = Round(2, -1, false);
                round.Cards[0].ResourceName = "READBACK_STALL";
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var controller = Drive(NativeArtScope.Load(TestDll()), round, Cards(2));
                var records = controller.LastPublished();
                string status = controller.StatusFor("PXI1Slot1");
                log.AppendLine("READBACK_STALL elapsedMs=" + clock.ElapsedMilliseconds + " " + status);
                return !controller.CanEndWait && records.Count == 1 && records[0].CardIndex == 2 &&
                    records[0].Samples[0][0] == 125 && status.Contains("已触发但读回超时") && status.Contains("-200299");
            }
            finally { Environment.SetEnvironmentVariable(key, previous); }
        }

        static bool ReadbackRetry()
        {
            var controller = NativeRound("READBACK_RETRY_OK", 4, 2);
            var records = controller.LastPublished();
            return !controller.CanEndWait && records.Count == 1 && records[0].Samples[1][2] == -38;
        }

        static bool CancelReadback(StringBuilder log)
        {
            var scope = NativeArtScope.Load(TestDll());
            var round = Round(1, -1, false);
            round.Cards[0].ResourceName = "READBACK_STALL";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var result = HardwareRound.Execute(scope, scope.BeginAttempt(), round, null, null,
                delegate(int index, string state) { if (state.Contains("-200299")) scope.RequestCancel(); });
            log.AppendLine("READBACK_CANCEL elapsedMs=" + clock.ElapsedMilliseconds);
            return result.Count == 1 && !result[0].Success && result[0].Error == "已取消" &&
                clock.ElapsedMilliseconds < 1000;
        }

        static bool NonFiniteVoltage(string resource)
        {
            var controller = NativeRound(resource, 4, 2);
            return !controller.CanEndWait && controller.LastPublished().Count == 0 &&
                controller.StatusFor("PXI1Slot1").Contains("ArtScope_FetchVoltage (SDK -1)");
        }

        static bool ReadyNotification()
        {
            for (int mode = 0; mode <= 2; mode++)
            {
                RecordingArtScope scope = new RecordingArtScope();
                FrozenRound round = Round(4, mode == 0 ? -1 : 2, false);
                if (mode != 2) scope.FailStart = "PXI1Slot1";
                int calls = 0;
                int[] ready = null;
                HardwareRound.Execute(scope, scope.BeginAttempt(), round, null, delegate(int[] started) {
                    calls++;
                    ready = started;
                });
                if (mode == 1) { if (calls != 0) return false; }
                else if (calls != 1 || ready.Length != (mode == 0 ? 3 : 4)
                    || (Array.IndexOf(ready, 1) >= 0) != (mode == 2)) return false;
            }
            return true;
        }

        static bool RecordingSoftware()
        {
            foreach (int scenario in new[] { 0, 1, 2, 3 })
            {
                int count = scenario == 1 ? 1 : 3;
                var scope = new RecordingArtScope();
                var round = Round(count, scenario == 2 ? 1 : -1, false);
                round.Mode = scenario == 3 ? 0 : scenario;
                foreach (FrozenCard card in round.Cards) card.Trigger = "软件触发";
                if (scenario == 3)
                {
                    round.Cards[1].Trigger = "模拟边沿";
                    round.Cards[2].Trigger = "数字 PFI";
                }
                SoftwareTriggerResult sent = null;
                var rows = HardwareRound.Execute(scope, scope.BeginAttempt(), round, null, null, null,
                    action => sent = action());
                int expected = scenario == 0 ? count : 1;
                if (sent == null || sent.Sent != expected || sent.ErrorCode != 0 || rows.Exists(row => !row.Success) ||
                    scope.Count("SendSoftwareTrigger", "PXI") != expected ||
                    scope.Count("ConfigureTriggerSoftware", "PXI") != expected)
                    return false;

                var calls = new List<ScopeCall>(scope.Calls);
                foreach (FrozenCard card in round.Cards)
                {
                    string name = card.ResourceName;
                    bool target = card.UsesSoftwareTrigger && (round.Mode != 2 || card.Index == round.MasterIndex);
                    int start = calls.FindIndex(call => call.Name == "StartAcquisition" && call.Detail == name);
                    int send = calls.FindIndex(call => call.Name == "SendSoftwareTrigger" && call.Detail == name);
                    int soft = calls.FindIndex(call => call.Name == "ConfigureTriggerSoftware" && call.Detail == name + " auto=0");
                    if (start < 0 || (target ? soft < 0 || soft >= start || send <= start : soft >= 0 || send >= 0))
                        return false;
                    if (target && (scope.Count("ConfigureTriggerEdge", name) != 0 ||
                        scope.Count("ConfigureTriggerDigital", name) != 0)) return false;
                    if (round.Mode != 2) continue;
                    int sync = calls.FindIndex(call => call.Name == "ConfigureTriggerSyncSrc" && call.Detail == name + " sync=" + ArtScopeNames.SyncLine0);
                    int config = target ? soft : calls.FindIndex(call => call.Name == "ConfigureTriggerEdge" &&
                        call.Detail == name + " source=" + ArtScopeNames.TriggerSync + " levelMv=0 slope=1");
                    int clock = calls.FindIndex(call => call.Name == "ConfigureClock" &&
                        call.Detail == name + " clock=" + ArtScopeNames.Clock10MPxi + " export=" + (target ? 1 : 0));
                    int masterStart = calls.FindIndex(call => call.Name == "StartAcquisition" && call.Detail == round.Cards[1].ResourceName);
                    if (!(sync >= 0 && sync < config && config < clock && clock < start) ||
                        (!target && start >= masterStart)) return false;
                }
            }
            return true;
        }

        static FrozenRound SoftwareRound(string resource)
        {
            var round = Round(1, -1, false);
            round.Mode = 1;
            round.TotalPoints = 5;
            round.PreTriggerPoints = 2;
            round.TriggerWaitSeconds = 5;
            round.Cards[0].ResourceName = resource;
            round.Cards[0].Trigger = "软件触发";
            return round;
        }

        static bool SuppressedSoftwareContext()
        {
            var scope = new RecordingArtScope();
            var round = SoftwareRound("RECORDING_SUPPRESSED");
            Func<SoftwareTriggerResult> dispatch = null;
            SoftwareTriggerResult sent = null;
            using (ExecutionContext.SuppressFlow())
            {
                var result = HardwareRound.Execute(scope, scope.BeginAttempt(), round, null, null, null, action =>
                {
                    dispatch = action;
                    sent = action();
                });
                if (result.Count != 1 || !result[0].Success) return false;
            }
            return sent != null && sent.Sent == 1 && dispatch().Sent == 0;
        }

        static bool NativeSoftware(string resource, int sends = 1, bool firstError = false, string unfinished = null, bool sync = false)
        {
            var scope = NativeArtScope.Load(TestDll());
            if (!scope.HasSoftwareTrigger) return false;
            using (Form form = Host())
            {
                FrozenRound round = SoftwareRound(resource);
                if (sync)
                {
                    round.Mode = 2;
                    round.MasterIndex = 1;
                    round.Cards.AddRange(Round(3, 0, false).Cards.GetRange(1, 2));
                }
                if (unfinished != null) round.TriggerWaitSeconds = 3;
                var rc = new RoundController(form, Session(scope, Cards(round.Cards.Count)));
                rc.Start(round, delegate { });
                if (!WaitSoftwareState(() => rc.CanSendSoftwareTrigger, 2300)) return false;
                Thread.Sleep(120);
                Application.DoEvents();
                if (!rc.CanSendSoftwareTrigger || rc.LastPublished().Count != 0 ||
                    !rc.StatusFor("PXI1Slot1").Contains("等待软件触发")) return false;
                for (int i = 0; i < sends; i++)
                {
                    rc.SendSoftwareTrigger();
                    if (rc.CanSendSoftwareTrigger) return false;
                    if (i + 1 < sends || unfinished != null)
                    {
                        if (!WaitSoftwareState(() => rc.CanSendSoftwareTrigger, 1500) || rc.LastPublished().Count != 0)
                            return false;
                        if ((firstError || unfinished != null) && (!rc.Note.Contains("SDK -200215") ||
                            !rc.Note.Contains("F6 重试") || !rc.Note.Contains("结束等待"))) return false;
                    }
                }
                if (unfinished == "已取消") rc.EndWait();
                if (!WaitSoftwareState(() => !rc.CanEndWait && !rc.HardwareBusy, 5500) || rc.CanSendSoftwareTrigger)
                    return false;
                var published = rc.LastPublished();
                if (unfinished != null)
                    return published.Count == 0 && rc.Note.Contains("SDK -200215") && rc.OrderLog.Contains("SDK -200215") &&
                        (unfinished == "已取消" ? rc.Note.Contains("已结束等待") : rc.StatusFor("PXI1Slot1").Contains("未触发"));
                return published.Count == round.Cards.Count && published[0].TriggerSource == "软件触发" &&
                    !rc.Note.Contains("SDK -200215") && (!firstError || rc.OrderLog.Contains("SDK -200215")) &&
                    (!sync || published.GetRange(1, 2).TrueForAll(record => record.TriggerSource == "从卡同步")) &&
                    published[0].SampleCount == 5 && published[0].PreTriggerPoints == 2;
            }
        }

        static bool WaitSoftwareState(Func<bool> ready, int milliseconds)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Application.DoEvents();
                if (ready()) return true;
                Thread.Sleep(10);
            }
            while (clock.ElapsedMilliseconds < milliseconds);
            return false;
        }

        static bool CancelSoftware()
        {
            var scope = NativeArtScope.Load(TestDll());
            var round = SoftwareRound("SOFT_MANUAL_CANCEL");
            object ticket = scope.BeginAttempt();
            Func<SoftwareTriggerResult> dispatch = null;
            List<HardwareCard> rows = null;
            using (var armed = new ManualResetEventSlim())
            using (var trace = AcquisitionTrace.Start(scope, round))
            {
                round.TriggerClock = System.Diagnostics.Stopwatch.StartNew();
                round.TriggerDeadlineMilliseconds = 5000;
                var worker = new Thread(delegate()
                {
                    rows = HardwareRound.Execute(scope, ticket, round, null, null, null, action =>
                    {
                        dispatch = action;
                        armed.Set();
                    });
                });
                worker.IsBackground = true;
                worker.Start();
                bool ready = armed.Wait(3000);
                if (ready) Thread.Sleep(120);
                scope.RequestCancel();
                if (!worker.Join(6000) || !ready) return false;
                var stale = dispatch();
                trace.Line("stale dispatch sent=" + stale.Sent + " code=" + stale.ErrorCode);
                return rows.Count == 1 && rows[0].Error == "已取消" && stale.Sent == 0 && stale.ErrorCode == 0;
            }
        }

        static bool OtherChannels()
        {
            foreach (var channels in new[] { new[] { 0, 2 }, new[] { 1 } })
            {
                var scope = new RecordingArtScope();
                var round = Round(1, -1, false);
                round.Channels.Clear();
                round.Channels.AddRange(channels);
                var result = HardwareRound.Execute(scope, scope.BeginAttempt(), round, null)[0];
                if (result.Success || result.Error != AcquisitionChannels.Requirement ||
                    scope.Count("ConfigureVertical", "PXI") != 0) return false;
            }
            foreach (int count in new[] { 1, 4, 8 })
            {
                var scope = new RecordingArtScope();
                var round = Round(1, -1, false);
                round.Channels.Clear();
                for (int i = 0; i < count; i++) round.Channels.Add(i);
                var result = HardwareRound.Execute(scope, scope.BeginAttempt(), round, null)[0];
                string expected = count == 1 ? "0" : count == 4 ? "0,1,2,3" : "0,1,2,3,4,5,6,7";
                if (!result.Success || result.Samples.Length != count ||
                    !Has(scope, "ConfigureVertical", "channels=" + expected + " ")) return false;
            }
            return true;
        }

        static bool WideRanges()
        {
            RecordingArtScope scope = new RecordingArtScope();
            FrozenRound round = Round(4, -1, false);
            round.Cards[1].Range = CardRanges.OneVolt;
            RoundController controller = Drive(scope, round, Cards(4));
            return controller.LastPublished().Count == 4
                && Has(scope, "ConfigureVertical", "PXI1Slot2 channels=0,1,2,3 rangeCode=2 ")
                && Has(scope, "ConfigureVertical", "PXI1Slot4 channels=0,1,2,3 rangeCode=0 ");
        }

        static bool SingleCard()
        {
            RecordingArtScope scope = new RecordingArtScope();
            FrozenRound round = Round(1, -1, false);
            round.Mode = 1;
            round.Cards.RemoveRange(1, round.Cards.Count - 1);
            RoundController rc = Drive(scope, round, Cards(1));
            return rc.LastPublished().Count == 1 && scope.Count("StartAcquisition", "PXI") == 1;
        }

        static bool SelectedPair(int first, bool sync)
        {
            var scope = new RecordingArtScope();
            FrozenRound round = Round(5, sync ? 4 : -1, true);
            round.Cards.RemoveAll(c => c.Index != first && c.Index != 5);
            // A master first in the configuration must still be the last task armed.
            if (sync) round.Cards.Reverse();
            RoundController controller = Drive(scope, round, Cards(5));
            if (controller.LastPublished().Count != 2 || scope.Count("Init", "PXI") != 2) return false;
            for (int number = 1; number <= 5; number++)
            {
                string resource = "PXI1Slot" + number;
                bool participant = number == first || number == 5;
                int expected = participant ? 1 : 0;
                foreach (string call in new[] { "Init", "ConfigureVertical", "InitiateAcquisition", "StartAcquisition", "FetchVoltage", "Close" })
                    if (scope.Count(call, resource) != expected) return false;
                StoredRecord record = controller.HistoryFor(resource);
                if ((record != null) != participant) return false;
                if (participant && (record.CardIndex != number || CsvExport.FileName(record) != "第" + number + "槽_第1轮.csv"))
                    return false;
            }
            if (!sync) return true;
            var starts = new List<string>();
            foreach (ScopeCall call in scope.Calls)
                if (call.Name == "StartAcquisition") starts.Add(call.Detail);
            return starts.Count == 2 && starts[0] == "PXI1Slot" + first && starts[1] == "PXI1Slot5"
                && Has(scope, "ConfigureTriggerEdge", "PXI1Slot" + first + " source=" + ArtScopeNames.TriggerSync)
                && Has(scope, "ConfigureTriggerDigital", "PXI1Slot5 source=" + ArtScopeNames.TriggerPfi);
        }

        static bool MissingMaster()
        {
            var scope = new RecordingArtScope();
            FrozenRound round = Round(5, 2, false);
            round.Cards.RemoveRange(0, 3);
            using (Form form = Host())
            {
                var controller = new RoundController(form, Session(scope, Cards(5)));
                string rejection = null;
                controller.Start(round, message => rejection = message);
                return rejection != null && rejection.Contains("主卡") && !controller.CanEndWait &&
                    controller.TotalAcquisitions == 0 && scope.Calls.Count == 0;
            }
        }

        static bool Versions()
        {
            Dictionary<string, string> boards = new Dictionary<string, string>();
            boards["PXI1Slot1"] = "1.56.72";
            boards["PXI1Slot2"] = "2.0.1";
            bool different = boards["PXI1Slot1"] != boards["PXI1Slot2"];
            string missing;
            bool unread = !boards.TryGetValue("PXI1Slot3", out missing) || missing == null;
            string library = "1.56.0072（文件版本）";
            bool libraryKnown = library.IndexOf("文件版本", StringComparison.Ordinal) >= 0 && (missing == null);
            return different && unread && libraryKnown;
        }

        static bool CancelRestart()
        {
            RecordingArtScope scope = new RecordingArtScope();
            scope.BlockFetch = true;
            scope.FetchGate.Reset();
            Form form = Host();
            AppSession session = Session(scope, Cards(4));
            RoundController rc = new RoundController(form, session);
            rc.Start(Round(4, -1, false), delegate(string message) { });
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (scope.Count("StartAcquisition", "PXI") < 4 && DateTime.UtcNow < deadline)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
            rc.EndWait();
            Pump(rc, 3);
            scope.BlockFetch = false;
            scope.FetchGate.Set();
            if (rc.LastPublished().Count != 0)
            {
                return false;
            }
            rc.Start(Round(4, -1, false), delegate(string message) { });
            Pump(rc, 5);
            return rc.LastPublished().Count == 4 && scope.Count("ReleaseAcquisition", "PXI1Slot1") >= 1;
        }

        static bool PartialEndWait()
        {
            RecordingArtScope scope = new RecordingArtScope();
            scope.BlockResource = "PXI1Slot5";
            scope.FetchGate.Reset();
            Form form = Host();
            RoundController rc = new RoundController(form, Session(scope, Cards(5)));
            rc.Start(Round(5, -1, false), delegate(string message) { });
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline
                && (scope.Count("FetchVoltage", "PXI1Slot1") < 1
                    || scope.Count("FetchVoltage", "PXI1Slot2") < 1
                    || scope.Count("FetchVoltage", "PXI1Slot3") < 1
                    || scope.Count("FetchVoltage", "PXI1Slot4") < 1))
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
            for (int settle = 0; settle < 20; settle++)
            {
                Application.DoEvents();
                Thread.Sleep(15);
            }
            rc.EndWait();
            scope.FetchGate.Set();
            for (int after = 0; after < 15; after++)
            {
                Application.DoEvents();
                Thread.Sleep(15);
            }
            return rc.LastPublished().Count == 4 && rc.CanSave && scope.Count("StartAcquisition", "PXI1Slot5") == 1;
        }

        static bool FirstStillWaiting()
        {
            RecordingArtScope scope = new RecordingArtScope();
            scope.BlockResource = "PXI1Slot1";
            scope.FetchGate.Reset();
            Form form = Host();
            RoundController rc = new RoundController(form, Session(scope, Cards(5)));
            rc.Start(Round(5, -1, false), delegate(string message) { });
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline
                && (scope.Count("FetchVoltage", "PXI1Slot2") < 1
                    || scope.Count("FetchVoltage", "PXI1Slot3") < 1
                    || scope.Count("FetchVoltage", "PXI1Slot4") < 1
                    || scope.Count("FetchVoltage", "PXI1Slot5") < 1))
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
            for (int settle = 0; settle < 20; settle++)
            {
                Application.DoEvents();
                Thread.Sleep(15);
            }
            rc.EndWait();
            scope.FetchGate.Set();
            DateTime late = DateTime.UtcNow.AddSeconds(3);
            while (scope.Count("FetchVoltage", "PXI1Slot1") < 1 && DateTime.UtcNow < late)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
            bool first = false;
            List<StoredRecord> published = rc.LastPublished();
            for (int i = 0; i < published.Count; i++)
            {
                if (published[i].CardIndex == 1)
                {
                    first = true;
                }
            }
            return scope.Count("FetchVoltage", "PXI1Slot5") >= 1
                && published.Count == 4
                && !first
                && rc.CanSave;
        }

        static bool SlaveBlocksMaster()
        {
            RecordingArtScope scope = new RecordingArtScope();
            scope.FailStart = "PXI1Slot1";
            RoundController rc = Drive(scope, Round(4, 2, false), Cards(4));
            return rc.LastPublished().Count == 0 && scope.Count("StartAcquisition", "PXI1Slot3") == 0 && scope.Count("Close", "PXI1Slot1") == 1;
        }

        static bool NativeCard()
        {
            NativeArtScope scope = NativeArtScope.Load(TestDll());
            if (!scope.LibraryLoaded)
            {
                return false;
            }
            IntPtr failed;
            if (scope.Init("FAILINIT", out failed) == 0)
            {
                return false;
            }
            FrozenRound round = Round(1, -1, false);
            round.Cards[0].ResourceName = "Dev8586";
            round.Cards[0].DeviceId = "Dev8586";
            round.Cards[0].Model = "PXIe8586";
            round.Cards[0].Range = "±1 V";
            round.TotalPoints = 4;
            round.PreTriggerPoints = 0;
            round.Channels.Clear();
            round.Channels.Add(0);
            List<CardInfo> cards = Cards(1);
            cards[0].ResourceName = "Dev8586";
            cards[0].DeviceId = "Dev8586";
            cards[0].Model = "PXIe8586";
            RoundController rc = Drive(scope, round, cards);
            List<StoredRecord> published = rc.LastPublished();
            if (published.Count != 1 || published[0].Samples == null || published[0].Samples[0].Length != 4)
            {
                return false;
            }
            return published[0].Samples[0][0] == 125 && published[0].Samples[0][3] == 128;
        }

        static bool VersionQuery()
        {
            Dictionary<string, string> boards = new Dictionary<string, string>();
            boards["卡A"] = "1.56.72";
            boards["卡B"] = "2.0.1";
            string first = DriverVersions.BoundDriver("卡A", delegate(string name) { string value; return boards.TryGetValue(name, out value) ? value : null; });
            string second = DriverVersions.BoundDriver("卡B", delegate(string name) { string value; return boards.TryGetValue(name, out value) ? value : null; });
            string missing = DriverVersions.BoundDriver("卡C", delegate(string name) { string value; return boards.TryGetValue(name, out value) ? value : null; });
            string library = DriverVersions.LibraryFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dll"));
            string windows = DriverVersions.BoundDriver("没有这张采集卡XYZ");
            return first == "1.56.72" && second == "2.0.1" && first != second && missing == "未识别" && library == "未识别" && windows == "未识别";
        }

        static bool DriverUnique()
        {
            List<string> names = new List<string>();
            List<string> versions = new List<string>();
            names.Add("USB Root Hub (USB 3.0)");
            names.Add("USB Composite Device");
            versions.Add("10.0.1");
            versions.Add("10.0.2");
            List<string> instances = new List<string>();
            instances.Add("USB\\ROOT_HUB\\1");
            instances.Add("USB\\COMPOSITE\\2");
            if (DriverVersions.ChooseUnique("USB", names, versions, instances) != null)
            {
                return false;
            }
            if (DriverVersions.ChooseUnique("USB Root Hub (USB 3.0)", names, versions, instances) != null)
            {
                return false;
            }
            names.Clear();
            versions.Clear();
            instances.Clear();
            names.Add("采集卡A");
            names.Add("采集卡A");
            versions.Add("1.0.0");
            versions.Add("2.0.0");
            instances.Add("PCI\\ART\\A");
            instances.Add("PCI\\ART\\A");
            if (DriverVersions.ChooseUnique("PCI\\ART\\A", names, versions, instances) != null)
            {
                return false;
            }
            names.Clear();
            versions.Clear();
            instances.Clear();
            names.Add("PXIe8586");
            versions.Add("1.56.72");
            instances.Add("PCI\\VEN_ART&DEV_8586\\SLOT1");
            string matched = DriverVersions.ChooseUnique("PCI\\VEN_ART&DEV_8586\\SLOT1", names, versions, instances);
            string byName = DriverVersions.ChooseUnique("PXIe8586", names, versions, instances);
            string live = DriverVersions.QueryWindows("USB");
            return byName == null && matched != null && matched.IndexOf("1.56.72", StringComparison.Ordinal) >= 0 && matched.IndexOf("Windows 设备实例", StringComparison.Ordinal) >= 0 && live == null;
        }

        static bool AliasCards()
        {
            NativeArtScope scope = NativeArtScope.Load(TestDll());
            if (!scope.LibraryLoaded)
            {
                return false;
            }
            AppSession session = AppSession.Create(new LaunchRequest());
            session.Scope = scope;
            MainForm form = new MainForm(session);
            try
            {
                MethodInfo register = typeof(MainForm).GetMethod("RegisterDevice", BindingFlags.Instance | BindingFlags.NonPublic);
                foreach (string alias in new[] { "Dev1", "Dev1", "MyD0Test", "Dev8586" })
                {
                    var pending = (System.Threading.Tasks.Task)register.Invoke(form, new object[] { alias });
                    while (!pending.IsCompleted) { Application.DoEvents(); Thread.Sleep(10); }
                    pending.GetAwaiter().GetResult();
                }
                if (session.Cards.Count != 3)
                {
                    return false;
                }
                if (session.Cards[0].Model != "待现场核对" || session.Cards[0].Ranges.Length != 0)
                {
                    return false;
                }
                if (session.Cards[1].ResourceName != "MyD0Test" || session.Cards[1].Model != "待现场核对")
                {
                    return false;
                }
                if (session.Cards[2].Model != "待现场核对" || session.Cards[2].Ranges.Length != 0)
                {
                    return false;
                }
                Control[] boxes = form.Controls.Find("model1", true);
                if (boxes.Length != 1)
                {
                    return false;
                }
                ComboBox box = (ComboBox)boxes[0];
                box.SelectedItem = "PXIe8586-D0";
                return session.Cards[0].Model == "PXIe8586-D0" && session.Cards[0].Ranges.Length == 2 && session.Cards[0].Ranges[1] == CardRanges.TenVolts;
            }
            finally
            {
                form.Dispose();
            }
        }

        static bool NativePair()
        {
            RoundController rc = NativeRound("Dev8586", 4, 2);
            List<StoredRecord> published = rc.LastPublished();
            if (published.Count != 1 || published[0].Samples == null || published[0].Samples.Length != 4)
            {
                return false;
            }
            double[] first = published[0].Samples[0];
            double[] second = published[0].Samples[1];
            return first.Length == 4 && first[0] == 125 && first[3] == 128 && second[0] == -40 && second[3] == -37;
        }

        static bool AlignedWindow(string resource, int preTrigger, int firstSample)
        {
            NativeArtScope scope = NativeArtScope.Load(TestDll());
            FrozenRound round = Round(1, -1, false);
            round.Cards[0].ResourceName = resource;
            round.TotalPoints = 5;
            round.PreTriggerPoints = preTrigger;
            HardwareCard row = HardwareRound.Execute(scope, scope.BeginAttempt(), round, null)[0];
            if (firstSample < 0)
                return !row.Success && row.Samples == null && row.Error != null && row.Error.Contains("16");
            if (!row.Success || row.Samples == null || row.Samples.Length != 4) return false;
            for (int c = 0; c < 4; c++)
            {
                if (row.Samples[c].Length != 5) return false;
                for (int i = 0; i < 5; i++)
                    if (row.Samples[c][i] != (c == 0 ? 125 : -40) + firstSample + i) return false;
            }
            return true;
        }

        static bool TriggerAndZero()
        {
            NativeArtScope scope = NativeArtScope.Load(TestDll());
            Form form = Host();
            RoundController rc = new RoundController(form, Session(scope, Cards(1)));
            FrozenRound waiting = Round(1, -1, false);
            waiting.Cards[0].ResourceName = "NOTRIG";
            waiting.TriggerWaitSeconds = 1;
            rc.Start(waiting, delegate(string message) { });
            Pump(rc, 4);
            if (rc.CanEndWait || rc.TotalAcquisitions != 1 || rc.LastPublished().Count != 0)
            {
                return false;
            }
            FrozenRound slow = Round(1, -1, false);
            slow.Cards[0].ResourceName = "SLOW";
            slow.TotalPoints = 4;
            slow.TriggerWaitSeconds = 1;
            slow.Channels.Clear();
            slow.Channels.Add(0);
            rc.Start(slow, delegate(string message) { });
            Pump(rc, 5);
            List<StoredRecord> first = rc.LastPublished();
            if (first.Count != 1 || first[0].RoundNumber != 1 ||
                rc.TotalAcquisitions != 2 || first[0].Samples[0][0] != 125)
            {
                return false;
            }
            FrozenRound zero = Round(1, -1, false);
            zero.Cards[0].ResourceName = "ZERO";
            zero.TotalPoints = 4;
            zero.TriggerWaitSeconds = 1;
            zero.Channels.Clear();
            zero.Channels.Add(0);
            rc.Start(zero, delegate(string message) { });
            Pump(rc, 4);
            List<StoredRecord> published = rc.LastPublished();
            if (published.Count != 1 || published[0].RoundNumber != 2 || rc.TotalAcquisitions != 3 ||
                first[0].RoundNumber != 1 || first[0].Samples[0][0] != 125 || published[0].Samples[0].Length != 4)
            {
                return false;
            }
            for (int i = 0; i < 4; i++)
            {
                if (published[0].Samples[0][i] != 0)
                {
                    return false;
                }
            }
            return true;
        }

        static bool NativeReject(string resource)
        {
            RoundController rc = NativeRound(resource, 4, 3);
            return !rc.CanEndWait && rc.TotalAcquisitions == 1 && rc.LastPublished().Count == 0;
        }

        static RoundController NativeRound(string resource, int points, int seconds)
        {
            NativeArtScope scope = NativeArtScope.Load(TestDll());
            Form form = Host();
            RoundController rc = new RoundController(form, Session(scope, Cards(1)));
            FrozenRound round = Round(1, -1, false);
            round.Cards[0].ResourceName = resource;
            round.TotalPoints = points;
            round.PreTriggerPoints = 0;
            round.TriggerWaitSeconds = seconds;
            rc.Start(round, delegate(string message) { });
            Pump(rc, seconds + 3);
            return rc;
        }

        static string TestDll()
        {
            return SdkSelfTest.FindFixture(Path.Combine("sdk-test", "ART_SCOPE.dll"));
        }

        static bool Check(StringBuilder log, string name, bool pass)
        {
            log.AppendLine(name + (pass ? " OK" : " FAIL"));
            return pass;
        }

        static RoundController Drive(IArtScope scope, FrozenRound round, List<CardInfo> cards)
        {
            Form form = Host();
            RoundController rc = new RoundController(form, Session(scope, cards));
            rc.Start(round, delegate(string message) { });
            Pump(rc, 5);
            return rc;
        }

        static void Pump(RoundController rc, int seconds)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (rc.CanEndWait && DateTime.UtcNow < deadline)
            {
                Application.DoEvents();
                Thread.Sleep(15);
            }
        }

        static Form Host()
        {
            Form form = new Form();
            IntPtr created = form.Handle;
            if (created == IntPtr.Zero)
            {
                form.CreateControl();
            }
            return form;
        }

        static AppSession Session(IArtScope scope, List<CardInfo> cards)
        {
            AppSession session = new AppSession();
            session.Simulated = false;
            session.Request = new LaunchRequest();
            session.Scope = scope;
            session.Cards = cards;
            return session;
        }

        static FrozenRound Round(int count, int master, bool digitalMaster)
        {
            FrozenRound round = new FrozenRound();
            round.Mode = master >= 0 ? 2 : 0;
            round.MasterIndex = master + 1;
            round.SampleRateHertz = 1000000;
            round.TotalPoints = 10;
            round.PreTriggerPoints = 3;
            round.Channels.AddRange(new[] { 0, 1, 2, 3 });
            for (int i = 0; i < count; i++)
            {
                FrozenCard card = new FrozenCard();
                card.Index = i + 1;
                card.DeviceId = "PXI1Slot" + card.Index.ToString(CultureInfo.InvariantCulture);
                card.ResourceName = card.DeviceId;
                card.Model = (i % 2) == 0 ? "PXIe8586" : "PXIe8586-D0";
                card.Range = (i % 2) == 0 ? CardRanges.OneVolt : CardRanges.TenVolts;
                card.Channel = 0;
                card.ThresholdMillivolts = card.Index == 1 ? 250 : 0;
                card.Edge = digitalMaster && i == master ? "下降沿" : "上升沿";
                card.Trigger = digitalMaster && i == master ? "数字 PFI" : "模拟边沿";
                round.Cards.Add(card);
            }
            return round;
        }

        static List<CardInfo> Cards(int count)
        {
            List<CardInfo> cards = new List<CardInfo>();
            for (int i = 0; i < count; i++)
            {
                CardInfo card = new CardInfo();
                card.Index = i + 1;
                card.DeviceId = "PXI1Slot" + card.Index.ToString(CultureInfo.InvariantCulture);
                card.ResourceName = card.DeviceId;
                card.Model = (i % 2) == 0 ? "PXIe8586" : "PXIe8586-D0";
                cards.Add(card);
            }
            return cards;
        }

        static double[][] Wave(int count, double first, double second)
        {
            double[][] wave = { new double[count], new double[count], new double[count], new double[count] };
            for (int i = 0; i < count; i++)
            {
                wave[0][i] = first;
                wave[1][i] = second;
            }
            return wave;
        }

        static bool Has(RecordingArtScope scope, string name, string part)
        {
            for (int i = 0; i < scope.Calls.Count; i++)
            {
                if (scope.Calls[i].Name == name && scope.Calls[i].Detail.IndexOf(part, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
