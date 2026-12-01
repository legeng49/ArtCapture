using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace ArtCapture
{
    sealed class NativeArtScope : IArtScope
    {
        readonly List<ScopeCall> calls = new List<ScopeCall>();
        CancelTicket currentTicket;
        readonly object openGate = new object();
        readonly Dictionary<string, IntPtr> openResources = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
        IntPtr module;
        InitDelegate init;
        ModeDelegate mode;
        VerticalDelegate vertical;
        HorizontalDelegate horizontal;
        SyncDelegate sync;
        EdgeDelegate edge;
        DigitalDelegate digital;
        ModeDelegate software;
        SoftwareExDelegate softwareEx;
        HandleDelegate sendSoftware;
        ClockDelegate clock;
        ActualU32Delegate actualWfms;
        ActualU32Delegate actualLength;
        HandleDelegate initiate;
        HandleDelegate start;
        FetchDelegate fetch;
        HandleDelegate stop;
        HandleDelegate release;
        HandleDelegate close;
        EepDelegate eep;
        StatusDelegate status;
        ErrorStringDelegate errorString;

        public bool LibraryLoaded { get; private set; }
        public bool HasSoftwareTrigger { get { return sendSoftware != null && (softwareEx != null || software != null); } }
        public string LoadedPath { get; private set; }

        public IList<ScopeCall> Calls
        {
            get { lock (calls) return new List<ScopeCall>(calls); }
        }

        public static NativeArtScope TryLoad()
        {
            string path = Environment.GetEnvironmentVariable("ARTCAPTURE_SCOPE_DLL");
            if (string.IsNullOrEmpty(path))
            {
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ART_SCOPE.dll");
            }
            return Load(path);
        }

        public static NativeArtScope Load(string path)
        {
            NativeArtScope scope = new NativeArtScope();
            scope.LoadedPath = path ?? "";
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return scope;
            }
            const uint SearchDllDirectory = 0x100;
            const uint SearchSystem32 = 0x800;
            scope.LoadedPath = Path.GetFullPath(path);
            scope.module = LoadLibraryEx(scope.LoadedPath, IntPtr.Zero, SearchDllDirectory | SearchSystem32);
            if (scope.module == IntPtr.Zero)
            {
                return scope;
            }
            scope.init = scope.Bind<InitDelegate>("ArtScope_init");
            scope.mode = scope.Bind<ModeDelegate>("ArtScope_ConfigureAcquisitionMode");
            scope.vertical = scope.Bind<VerticalDelegate>("ArtScope_ConfigureVertical");
            scope.horizontal = scope.Bind<HorizontalDelegate>("ArtScope_ConfigureHorizontalTiming");
            scope.sync = scope.Bind<SyncDelegate>("ArtScope_ConfigureTriggerSyncSrc");
            scope.edge = scope.Bind<EdgeDelegate>("ArtScope_ConfigureTriggerEdge");
            scope.digital = scope.Bind<DigitalDelegate>("ArtScope_ConfigureTriggerDigital");
            scope.softwareEx = scope.Bind<SoftwareExDelegate>("ArtScope_ConfigureTriggerSoftWareEx");
            scope.software = scope.Bind<ModeDelegate>("ArtScope_ConfigureTriggerSoftWare");
            scope.sendSoftware = scope.Bind<HandleDelegate>("ArtScope_SendSoftwareTrigger");
            scope.clock = scope.Bind<ClockDelegate>("ArtScope_ConfigureClock");
            scope.actualWfms = scope.Bind<ActualU32Delegate>("ArtScope_ActualNumWfms");
            scope.actualLength = scope.Bind<ActualU32Delegate>("ArtScope_ActualRecordLength");
            scope.initiate = scope.Bind<HandleDelegate>("ArtScope_InitiateAcquisition");
            scope.start = scope.Bind<HandleDelegate>("ArtScope_StartAcquisition");
            scope.fetch = scope.Bind<FetchDelegate>("ArtScope_FetchVoltage");
            scope.stop = scope.Bind<HandleDelegate>("ArtScope_StopAcquisition");
            scope.release = scope.Bind<HandleDelegate>("ArtScope_ReleaseAcquisition");
            scope.close = scope.Bind<HandleDelegate>("ArtScope_Close");
            scope.eep = scope.Bind<EepDelegate>("ArtScope_GetDeviceEEPInfo");
            scope.status = scope.Bind<StatusDelegate>("ArtScope_AcquisitionStatus");
            scope.errorString = scope.Bind<ErrorStringDelegate>("ArtScope_GetErrorString");
            scope.LibraryLoaded = scope.init != null && scope.close != null &&
                scope.initiate != null && scope.start != null && scope.stop != null && scope.release != null &&
                scope.fetch != null && scope.actualWfms != null && scope.actualLength != null;
            return scope;
        }

        T Bind<T>(string name) where T : class
        {
            IntPtr proc = GetProcAddress(module, name);
            if (proc == IntPtr.Zero)
            {
                return null;
            }
            return Marshal.GetDelegateForFunctionPointer(proc, typeof(T)) as T;
        }

        public int Init(string resourceName, out IntPtr handle)
        {
            handle = IntPtr.Zero;
            if (init == null)
            {
                return -1;
            }
            lock (openGate)
            {
                if (openResources.ContainsKey(resourceName)) return -1;
                openResources.Add(resourceName, IntPtr.Zero);
            }
            int code = -1;
            try
            {
                code = init(resourceName, ref handle);
            }
            finally
            {
                lock (openGate)
                {
                    if (code < 0 || handle == IntPtr.Zero) openResources.Remove(resourceName);
                    else openResources[resourceName] = handle;
                }
            }
            Note("Init", resourceName + " code=" + code.ToString(CultureInfo.InvariantCulture) + " handle=" + handle.ToInt64().ToString(CultureInfo.InvariantCulture));
            ReportCall(handle, "init", code, "resource=" + resourceName);
            return code >= 0 && handle == IntPtr.Zero ? -1 : code;
        }

        public int ConfigureAcquisitionMode(IntPtr handle, int modeValue)
        {
            if (mode == null || handle == IntPtr.Zero) return -1;
            return ReportCall(handle, "ConfigureAcquisitionMode", mode(handle, modeValue), "mode=" + modeValue);
        }

        public int ConfigureVertical(IntPtr handle, string channelList, int rangeCode, int offset, int coupling)
        {
            if (vertical == null || handle == IntPtr.Zero) return -1;
            Note("ConfigureVertical", "rangeCode=" + rangeCode.ToString(CultureInfo.InvariantCulture) + " channels=" + channelList);
            return ReportCall(handle, "ConfigureVertical", vertical(handle, channelList, rangeCode, offset, coupling, 1, 1), "channels=" + channelList + " rangeCode=" + rangeCode + " coupling=" + coupling);
        }

        public int ConfigureHorizontalTiming(IntPtr handle, double sampleRate, int recordLength, double refPositionPercent)
        {
            if (horizontal == null || handle == IntPtr.Zero) return -1;
            return ReportCall(handle, "ConfigureHorizontalTiming", horizontal(handle, sampleRate, recordLength, refPositionPercent), "Hz=" + sampleRate + " N=" + recordLength + " referencePercent=" + refPositionPercent);
        }

        public int ConfigureTriggerSyncSrc(IntPtr handle, string syncSource)
        {
            if (sync == null || handle == IntPtr.Zero) return -1;
            return ReportCall(handle, "ConfigureTriggerSyncSrc", sync(handle, syncSource), "source=" + syncSource);
        }

        public int ConfigureTriggerEdge(IntPtr handle, string source, double levelMillivolts, int slope)
        {
            if (edge == null || handle == IntPtr.Zero) return -1;
            return ReportCall(handle, "ConfigureTriggerEdge", edge(handle, source, levelMillivolts, slope, 0, 1, 0), "source=" + source + " level_mV=" + levelMillivolts + " slope=" + slope);
        }

        public int ConfigureTriggerDigital(IntPtr handle, string source, int slope)
        {
            if (digital == null || handle == IntPtr.Zero) return -1;
            return ReportCall(handle, "ConfigureTriggerDigital", digital(handle, source, slope, 1, 0), "source=" + source + " slope=" + slope);
        }

        public int ConfigureTriggerSoftware(IntPtr handle, int autoTrigger)
        {
            return softwareEx != null
                ? ReportCall(handle, "ConfigureTriggerSoftWareEx", softwareEx(handle, 1, autoTrigger), "count=1 auto=" + autoTrigger)
                : ReportCall(handle, "ConfigureTriggerSoftWare", software == null ? -200215 : software(handle, autoTrigger), "auto=" + autoTrigger);
        }

        public int SendSoftwareTrigger(IntPtr handle)
        {
            return ReportCall(handle, "SendSoftwareTrigger", sendSoftware == null ? -200215 : sendSoftware(handle), "");
        }

        public int ConfigureClock(IntPtr handle, string clockSource, int masterExports)
        {
            if (clock == null || handle == IntPtr.Zero) return -1;
            return ReportCall(handle, "ConfigureClock", clock(handle, clockSource, 1, masterExports), "source=" + clockSource + " masterExports=" + masterExports);
        }

        public int InitiateAcquisition(IntPtr handle)
        {
            if (initiate == null || handle == IntPtr.Zero) return -1;
            return ReportCall(handle, "InitiateAcquisition", initiate(handle), "");
        }

        public int StartAcquisition(IntPtr handle)
        {
            if (start == null || handle == IntPtr.Zero) return -1;
            return ReportCall(handle, "StartAcquisition", start(handle), "");
        }

        public bool HasAcquisitionStatus
        {
            get { return status != null; }
        }

        public string ReadStatus(IntPtr handle, out bool triggered)
        {
            triggered = false;
            if (status == null || handle == IntPtr.Zero) return "缺少触发状态";
            StatusAd value = new StatusAd();
            int code = status(handle, ref value);
            ReportCall(handle, "AcquisitionStatus", code, "enable=" + value.AdEnabled + " trigger=" + value.Triggered
                + " complete=" + value.Complete + " ahead=" + value.Ahead + " overflow=" + value.Overflow
                + " triggerCount=" + value.TrigCount + " canRead=" + value.CanRead + " saved=" + value.Saved);
            if (code < 0) return "ArtScope_AcquisitionStatus (SDK " + code.ToString(CultureInfo.InvariantCulture) + ")";
            if (value.Overflow != 0) return "采集溢出，本卡数据不完整";
            // In finite mode bComplete also confirms a trigger, including records finished between polls.
            triggered = value.Triggered != 0 || value.Complete != 0;
            return null;
        }

        public string GetReadLength(IntPtr handle, int requested, int channelCount, long availableCells, out int readLength)
        {
            readLength = 0;
            uint wfms = 0;
            uint length = 0;
            if (handle == IntPtr.Zero || actualWfms == null || actualLength == null || requested <= 0 || channelCount <= 0)
                return "无法查询硬件采集长度或通道数。";
            int code = actualWfms(handle, ref wfms);
            ReportCall(handle, "ActualNumWfms", code, "expected=" + channelCount + " actual=" + wfms);
            if (code < 0) return "ArtScope_ActualNumWfms 失败 (SDK " + code + ")";
            if (wfms != channelCount) return "硬件启用 " + wfms + " 个通道，设置为 " + channelCount + " 个。";
            code = actualLength(handle, ref length);
            ReportCall(handle, "ActualRecordLength", code, "requested=" + requested + " actual=" + length);
            if (code < 0) return "ArtScope_ActualRecordLength 失败 (SDK " + code + ")";
            if (length < requested) return "硬件每通道仅返回 " + length + " 点，少于请求的 " + requested + " 点。";
            if ((long)length * channelCount > availableCells || length > int.MaxValue)
                return "硬件每通道需要 " + length + " 点，超过本轮剩余缓冲容量。";
            readLength = (int)length;
            return null;
        }

        public int FetchVoltage(IntPtr handle, int sampleCount, int channelCount, out int actualSamples, out double[][] millivolts)
        {
            int length;
            if (GetReadLength(handle, sampleCount, channelCount, RoundController.MaximumRoundCells, out length) != null || length != sampleCount)
            {
                actualSamples = 0;
                millivolts = null;
                return -1;
            }
            return FetchRecord(handle, length, 0, sampleCount, channelCount, out actualSamples, out millivolts);
        }

        public int FetchRecord(IntPtr handle, int readLength, int first, int sampleCount, int channelCount, out int actualSamples, out double[][] millivolts)
        {
            double[] buffer = null;
            return FetchBufferedRecord(handle, readLength, first, sampleCount, channelCount, ref buffer, out actualSamples, out millivolts);
        }

        internal int FetchBufferedRecord(IntPtr handle, int readLength, int first, int sampleCount, int channelCount,
            ref double[] buffer, out int actualSamples, out double[][] millivolts)
        {
            actualSamples = 0;
            millivolts = null;
            if (fetch == null || handle == IntPtr.Zero || first < 0 || channelCount <= 0 || sampleCount <= 0 ||
                (long)first + sampleCount > readLength || (long)readLength * channelCount > RoundController.MaximumRoundCells)
                return -1;
            int cells = readLength * channelCount;
            if (buffer == null) buffer = new double[cells];
            else if (buffer.Length != cells) return -1;
            WfmInfo info = new WfmInfo();
            int code = fetch(handle, 1.0, (uint)readLength, buffer, ref info);
            ReportCall(handle, "FetchVoltage", code, "readLength=" + readLength + " outputFirst=" + first +
                " outputN=" + sampleCount + " actualSamples=" + info.ActualSamples + " channels=" + info.ChannelCount);
            if (code < 0)
            {
                Note("FetchVoltage", "code=" + code.ToString(CultureInfo.InvariantCulture));
                return code;
            }
            var trace = AcquisitionTrace.Current;
            if (info.ChannelCount != channelCount || info.ActualSamples != readLength)
            {
                if (trace != null) trace.Line(string.Format(CultureInfo.InvariantCulture,
                    "reject fetch mismatch expectedSamples={0} actualSamples={1} expectedChannels={2} actualChannels={3}",
                    readLength, info.ActualSamples, channelCount, info.ChannelCount));
                Note("FetchVoltage", "reject actual=" + info.ActualSamples.ToString(CultureInfo.InvariantCulture) + " channels=" + info.ChannelCount.ToString(CultureInfo.InvariantCulture));
                return -1;
            }
            double[][] split = new double[channelCount][];
            var summary = trace == null ? null : new StringBuilder("fetch summary");
            for (int c = 0; c < channelCount; c++)
            {
                // A single enabled channel is already contiguous in the SDK buffer.
                double[] column = channelCount == 1 && readLength == sampleCount ? buffer : new double[sampleCount];
                double min = double.PositiveInfinity, max = double.NegativeInfinity;
                for (int i = 0; i < sampleCount; i++)
                {
                    // ART-SCOPE 软件说明 §5.1: each time sample contains all enabled channels.
                    double value = buffer[(first + i) * channelCount + c];
                    if (double.IsNaN(value) || double.IsInfinity(value))
                    {
                        if (trace != null) trace.Line(string.Format(CultureInfo.InvariantCulture,
                            "reject fetch non-finite voltage ch{0} sample={1} bufferSample={2}", c, i, first + i));
                        Note("FetchVoltage", "non-finite voltage");
                        return -1;
                    }
                    if (summary != null)
                    {
                        if (value < min) min = value;
                        if (value > max) max = value;
                    }
                    if (column != buffer) column[i] = value;
                }
                split[c] = column;
                if (summary != null) summary.AppendFormat(CultureInfo.InvariantCulture, " ch{0}=[{1:R}..{2:R}]", c, min, max);
            }
            if (summary != null) trace.Line(summary.Append(" mV").ToString());
            actualSamples = sampleCount;
            millivolts = split;
            if (split[0] == buffer) buffer = null; // Ownership passed to the published single-channel record.
            Note("FetchVoltage", "samples=" + sampleCount.ToString(CultureInfo.InvariantCulture) + " channels=" + channelCount.ToString(CultureInfo.InvariantCulture));
            return code;
        }

        public int StopAcquisition(IntPtr handle)
        {
            if (stop == null || handle == IntPtr.Zero) return -1;
            return ReportCall(handle, "StopAcquisition", stop(handle), "");
        }

        public int ReleaseAcquisition(IntPtr handle)
        {
            if (release == null || handle == IntPtr.Zero) return -1;
            return ReportCall(handle, "ReleaseAcquisition", release(handle), "");
        }

        public int Close(IntPtr handle)
        {
            if (close == null || handle == IntPtr.Zero) return -1;
            int code = close(handle);
            ReportCall(handle, "Close", code, "");
            lock (openGate)
            {
                string found = null;
                foreach (KeyValuePair<string, IntPtr> pair in openResources)
                {
                    if (pair.Value == handle)
                    {
                        found = pair.Key;
                        break;
                    }
                }
                if (found != null)
                {
                    openResources.Remove(found);
                }
            }
            return code;
        }

        public bool IsResourceBusy(string resourceName)
        {
            if (string.IsNullOrEmpty(resourceName))
            {
                return false;
            }
            lock (openGate)
            {
                return openResources.ContainsKey(resourceName);
            }
        }

        public bool TryReadEep(string resourceName, out uint dllVersion, out uint systemDriver, out uint firmware)
        {
            dllVersion = 0;
            systemDriver = 0;
            firmware = 0;
            if (eep == null)
            {
                return false;
            }
            EepInfo info = new EepInfo { Dll = uint.MaxValue, Sys = uint.MaxValue, Firmware = uint.MaxValue, Reserved = new byte[36] };
            int code = eep(resourceName, ref info);
            // The field driver returns zero with populated output. Older DLLs can
            // return a positive BOOL. An untouched buffer provides no version.
            if (code < 0 || (info.Sys == uint.MaxValue && info.Firmware == uint.MaxValue && info.Dll == uint.MaxValue))
            {
                return false;
            }
            dllVersion = info.Dll;
            systemDriver = info.Sys;
            firmware = info.Firmware;
            return true;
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
        }

        public bool IsCancelRequested
        {
            get { return IsAttemptCancelled(currentTicket); }
        }

        void Note(string name, string detail)
        {
            ScopeCall call = new ScopeCall();
            call.Name = name;
            call.Detail = detail;
            lock (calls)
            {
                if (calls.Count >= 8192) calls.RemoveRange(0, 4096);
                calls.Add(call);
            }
        }

        int ReportCall(IntPtr handle, string name, int code, string detail)
        {
            AcquisitionTrace trace = AcquisitionTrace.Current;
            if (trace != null)
            {
                if (code < 0 && code != -200299 && errorString != null)
                {
                    var message = new StringBuilder(1024);
                    if (errorString(code, message, (uint)message.Capacity) >= 0 && message.Length > 0)
                        detail += " " + message.ToString().Trim();
                }
                trace.Call(handle, name, code, detail);
            }
            return code;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        delegate int ErrorStringDelegate(int errorCode, [Out] StringBuilder message, uint capacity);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        delegate int InitDelegate(string resourceName, ref IntPtr handle);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int ModeDelegate(IntPtr handle, int mode);

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        delegate int VerticalDelegate(IntPtr handle, string channels, int rangeCode, int offset, int coupling, int probe, ushort enabled);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int SoftwareExDelegate(IntPtr handle, int triggerCount, int autoTrigger);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int HorizontalDelegate(IntPtr handle, double rate, int length, double refPosition);

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        delegate int SyncDelegate(IntPtr handle, string source);

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        delegate int EdgeDelegate(IntPtr handle, string source, double level, int slope, int coupling, int count, int sensitivity);

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        delegate int DigitalDelegate(IntPtr handle, string source, int slope, int count, int sensitivity);

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        delegate int ClockDelegate(IntPtr handle, string source, int division, int masterEnabled);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int ActualU32Delegate(IntPtr handle, ref uint value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int HandleDelegate(IntPtr handle);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int FetchDelegate(IntPtr handle, double timeout, uint samples, double[] buffer, ref WfmInfo info);

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        delegate int EepDelegate(string name, ref EepInfo info);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int StatusDelegate(IntPtr handle, ref StatusAd value);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct StatusAd
        {
            public int AdEnabled;
            public int Triggered;
            public int Complete;
            public int Ahead;
            public int Overflow;
            public int TrigCount;
            public ulong CanRead;
            public ulong Saved;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct WfmInfo
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
            public double[] Lsbs;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
            public double[] RangeValue;
            public uint MaxLsb;
            public int TriggerMode;
            public uint ActualSamples;
            public uint Avail;
            public int ChannelCount;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct EepInfo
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

    static class DriverVersions
    {
        public static string LibraryFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return "未识别";
            }
            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
                if (string.IsNullOrEmpty(info.FileVersion))
                {
                    return "未识别";
                }
                return info.FileVersion + "（" + path + " 文件版本）";
            }
            catch
            {
                return "未识别";
            }
        }

        public static string BoundDriver(string deviceName)
        {
            return BoundDriver(deviceName, QueryWindows);
        }

        public static string BoundDriver(string deviceName, Func<string, string> lookup)
        {
            if (lookup == null || string.IsNullOrEmpty(deviceName))
            {
                return "未识别";
            }
            try
            {
                string value = lookup(deviceName);
                return string.IsNullOrEmpty(value) ? "未识别" : value;
            }
            catch
            {
                return "未识别";
            }
        }

        public static string QueryWindows(string deviceName)
        {
            List<string> names = new List<string>();
            List<string> versions = new List<string>();
            List<string> instances = new List<string>();
            string query = "SELECT DeviceID, DeviceName, DriverVersion FROM Win32_PnPSignedDriver";
            using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(query))
            using (ManagementObjectCollection found = searcher.Get())
            {
                foreach (ManagementObject item in found)
                {
                    using (item)
                    {
                        names.Add(Convert.ToString(item["DeviceName"]));
                        versions.Add(Convert.ToString(item["DriverVersion"]));
                        instances.Add(Convert.ToString(item["DeviceID"]));
                    }
                }
            }
            return ChooseUnique(deviceName, names, versions, instances);
        }

        public static string ChooseUnique(string deviceName, IList<string> names, IList<string> versions, IList<string> instanceIds)
        {
            if (string.IsNullOrEmpty(deviceName) || names == null || versions == null || instanceIds == null)
            {
                return null;
            }
            int matches = 0;
            string version = null;
            string found = null;
            int count = names.Count;
            if (versions.Count < count)
            {
                count = versions.Count;
            }
            if (instanceIds.Count < count)
            {
                count = instanceIds.Count;
            }
            for (int i = 0; i < count; i++)
            {
                if (!string.Equals(instanceIds[i], deviceName, StringComparison.OrdinalIgnoreCase) || !LooksLikeCaptureCard(names[i]))
                {
                    continue;
                }
                matches++;
                version = versions[i];
                found = instanceIds[i];
            }
            if (matches != 1 || string.IsNullOrEmpty(version))
            {
                return null;
            }
            return version + "（Windows 设备实例 " + found + "）";
        }

        static bool LooksLikeCaptureCard(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }
            return name.IndexOf("8586", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("阿尔泰", StringComparison.Ordinal) >= 0
                || name.IndexOf("ART", StringComparison.Ordinal) >= 0
                || name.IndexOf("PXIe", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
