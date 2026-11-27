using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ArtCapture
{
    static class ArtScopeNames
    {
        public const int SampModeFinite = 0;
        public const int CouplingDc = 0;
        public const int TriggerPositive = 1;
        public const int TriggerNegative = 0;
        public const int ClockPxi10M = 1;
        public const string TriggerSync = "VAL_TRIGGER_SYNCTRIGGER";
        public const string SyncLine0 = "VAL_SYNC_TRIGGER0";
        public const string Clock10MPxi = "VAL_CLK10M_PXI";
        public const string TriggerPfi = "VAL_TRIGGER_PFI";

        public static string ChannelTrigger(int channel)
        {
            return "VAL_TRIGGER_CH" + channel.ToString(CultureInfo.InvariantCulture);
        }
    }

    sealed class ScopeCall
    {
        public string Name;
        public string Detail;
    }

    sealed class CancelTicket
    {
        public volatile bool Cancelled;
    }

    interface IArtScope
    {
        bool LibraryLoaded { get; }
        IList<ScopeCall> Calls { get; }
        int Init(string resourceName, out IntPtr handle);
        int ConfigureAcquisitionMode(IntPtr handle, int mode);
        int ConfigureVertical(IntPtr handle, string channelList, int rangeCode, int offset, int coupling);
        int ConfigureHorizontalTiming(IntPtr handle, double sampleRate, int recordLength, double refPositionPercent);
        int ConfigureTriggerSyncSrc(IntPtr handle, string syncSource);
        int ConfigureTriggerEdge(IntPtr handle, string source, double levelMillivolts, int slope);
        int ConfigureTriggerDigital(IntPtr handle, string source, int slope);
        int ConfigureClock(IntPtr handle, string clockSource, int masterExports);
        int InitiateAcquisition(IntPtr handle);
        int StartAcquisition(IntPtr handle);
        int FetchVoltage(IntPtr handle, int sampleCount, int channelCount, out int actualSamples, out double[][] millivolts);
        int StopAcquisition(IntPtr handle);
        int ReleaseAcquisition(IntPtr handle);
        int Close(IntPtr handle);
        bool TryReadEep(string resourceName, out uint dllVersion, out uint systemDriver, out uint firmware);
        void RequestCancel();
        object BeginAttempt();
        bool IsAttemptCancelled(object ticket);
        void ClearCancel();
        bool IsCancelRequested { get; }
    }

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

    static class ArtScopeVersion
    {
        public static string Line()
        {
            string sdk = "未识别";
            string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string dll = Path.Combine(system32, "ART_SCOPE.dll");
            if (File.Exists(dll))
            {
                try
                {
                    System.Diagnostics.FileVersionInfo info = System.Diagnostics.FileVersionInfo.GetVersionInfo(dll);
                    if (!string.IsNullOrEmpty(info.FileVersion))
                    {
                        sdk = info.FileVersion + "（文件版本，" + dll + "）";
                    }
                }
                catch
                {
                    sdk = "未识别";
                }
            }
            return " SDK运行库：" + sdk + "。";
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
}
