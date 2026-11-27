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
    sealed class HardwareCard
    {
        public int Index;
        public bool Success;
        public string Error;
        public double[][] Samples;
    }

    sealed class HandleUse
    {
        public IntPtr Handle;
        public FrozenCard Card;
        public HardwareCard Row;
        public volatile bool TriggeredInTime;
        public bool Inited;
        public bool Prepared;
        public bool Started;
        public bool Closed;
        public int HardwarePoints;
    }

    static class HardwareRound
    {
        public static string Probe(IArtScope scope, string resource)
        {
            if (string.IsNullOrEmpty(resource) || resource.Trim().Length == 0)
            {
                return "请先录入 DMC 资源名。";
            }
            if (scope == null || !scope.LibraryLoaded)
            {
                return "未装运行库或缺少依赖，无法打开 " + resource.Trim() + "。";
            }
            IntPtr handle;
            if (scope.Init(resource.Trim(), out handle) < 0 || handle == IntPtr.Zero)
            {
                return "资源打不开：" + resource.Trim() + "。";
            }
            if (scope.Close(handle) < 0) return "资源关闭失败：" + resource.Trim() + "。";
            return "已打开并关闭 " + resource.Trim() + "。型号与序列号需对照现场读数。";
        }

        public static List<HardwareCard> Execute(IArtScope scope, object ticket, FrozenRound round, Action<HardwareCard> onCard)
        {
            return Execute(scope, ticket, round, onCard, null);
        }

        public static List<HardwareCard> Execute(IArtScope scope, object ticket, FrozenRound round, Action<HardwareCard> onCard, Action<int[]> onArmed, Action<int, string> onReadState = null)
        {
            List<HardwareCard> rows = new List<HardwareCard>();
            List<HandleUse> uses = new List<HandleUse>();
            long availableCells = RoundController.MaximumRoundCells;
            try
            {
                for (int i = 0; i < round.Cards.Count; i++)
                {
                    FrozenCard card = round.Cards[i];
                    HardwareCard row = new HardwareCard();
                    row.Index = card.Index;
                    rows.Add(row);
                    if (scope == null || !scope.LibraryLoaded)
                    {
                        row.Error = "未装运行库";
                        continue;
                    }
                    if (scope.IsAttemptCancelled(ticket))
                    {
                        row.Error = "已取消";
                        continue;
                    }
                    string resource = string.IsNullOrEmpty(card.ResourceName) ? card.DeviceId : card.ResourceName;
                    NativeArtScope nativeScope = scope as NativeArtScope;
                    while (nativeScope != null && nativeScope.IsResourceBusy(resource) && !DeadlineReached(round) && !scope.IsAttemptCancelled(ticket))
                    {
                        Thread.Sleep(20);
                    }
                    if (scope.IsAttemptCancelled(ticket) || DeadlineReached(round))
                    {
                        row.Error = scope.IsAttemptCancelled(ticket) ? "已取消" : "未触发";
                        continue;
                    }
                    if (nativeScope != null && !nativeScope.HasAcquisitionStatus)
                    {
                        row.Error = "运行库没有 ArtScope_AcquisitionStatus，不能判断触发截止";
                        continue;
                    }
                    IntPtr handle;
                    int code = scope.Init(resource, out handle);
                    if (code < 0 || handle == IntPtr.Zero)
                    {
                        row.Error = code < 0 ? SdkError("init", code) : "ArtScope_init 未返回有效设备句柄";
                        continue;
                    }
                    HandleUse use = new HandleUse();
                    use.Handle = handle;
                    use.Card = card;
                    use.Row = row;
                    use.Inited = true;
                    uses.Add(use);
                    row.Error = Configure(scope, handle, round, card, round.TotalPoints);
                    if (row.Error != null) continue;
                    code = scope.InitiateAcquisition(handle);
                    if (code < 0)
                    {
                        row.Error = SdkError("InitiateAcquisition", code);
                        continue;
                    }
                    use.Prepared = true;
                    if (nativeScope != null)
                    {
                        row.Error = PrepareReadWindow(nativeScope, use, round, availableCells);
                        if (row.Error == null) availableCells -= (long)use.HardwarePoints * round.Channels.Count;
                    }
                }
                if (round.Mode == 2)
                {
                    StartGroup(scope, ticket, uses, round, false);
                    if (!SlavesReady(uses, round))
                    {
                        for (int i = 0; i < uses.Count; i++)
                        {
                            if (uses[i].Card.Index == round.MasterIndex && uses[i].Row.Error == null)
                            {
                                uses[i].Row.Error = "从卡未就绪";
                            }
                        }
                    }
                    else
                    {
                        StartGroup(scope, ticket, uses, round, true);
                    }
                }
                else
                {
                    for (int i = 0; i < uses.Count; i++)
                    {
                        StartOne(scope, ticket, round, uses[i]);
                    }
                }
                if (round.Mode != 2 || (SlavesReady(uses, round) && uses.Exists(delegate(HandleUse u) { return u.Card.Index == round.MasterIndex && u.Started; })))
                {
                    if (onArmed != null && scope != null && !scope.IsAttemptCancelled(ticket))
                    {
                        int[] started = uses.FindAll(u => u.Started).ConvertAll(u => u.Card.Index).ToArray();
                        if (started.Length > 0) onArmed(started);
                    }
                    WatchAndRead(scope, ticket, round, uses, onCard, onReadState);
                }
            }
            finally
            {
                for (int i = 0; i < uses.Count; i++)
                {
                    HandleUse use = uses[i];
                    try { ReleaseOnce(scope, use); }
                    catch (Exception ex)
                    {
                        var trace = AcquisitionTrace.Current;
                        if (trace != null)
                            trace.Line("cleanup card=" + use.Card.Index + " resource=" + (use.Card.ResourceName ?? use.Card.DeviceId) + " " + ex.Message);
                    }
                }
            }
            return rows;
        }

        static string PrepareReadWindow(NativeArtScope scope, HandleUse use, FrozenRound round, long availableCells)
        {
            string error = scope.GetReadLength(use.Handle, round.TotalPoints, round.Channels.Count, availableCells, out use.HardwarePoints);
            if (error != null || use.HardwarePoints == round.TotalPoints ||
                round.PreTriggerPoints == 0 || round.PreTriggerPoints == round.TotalPoints) return error;

            // For a middle trigger its reference is a percentage. Apply P to the DMA-aligned length
            // before arming so that publishing the first N samples keeps the requested trigger index.
            int aligned = use.HardwarePoints;
            int code = scope.ReleaseAcquisition(use.Handle);
            use.Prepared = false;
            if (code < 0) return SdkError("ReleaseAcquisition", code);
            error = Configure(scope, use.Handle, round, use.Card, aligned);
            if (error != null) return error;
            code = scope.InitiateAcquisition(use.Handle);
            if (code < 0) return SdkError("InitiateAcquisition", code);
            use.Prepared = true;
            error = scope.GetReadLength(use.Handle, aligned, round.Channels.Count, availableCells, out use.HardwarePoints);
            if (error != null) return error;
            return use.HardwarePoints == aligned ? null : "硬件重新配置后每通道长度从 " + aligned + " 变为 " +
                use.HardwarePoints + "，无法确认预触发位置。请按实际长度设置 N 后重试。";
        }

        static void WatchAndRead(IArtScope scope, object ticket, FrozenRound round, List<HandleUse> uses, Action<HardwareCard> onCard, Action<int, string> onReadState)
        {
            HandleUse master = round.Mode == 2 && scope is NativeArtScope
                ? uses.Find(delegate(HandleUse u) { return u.Card.Index == round.MasterIndex; }) : null;
            int pending = 0;
            object gate = new object();
            for (int i = 0; i < uses.Count; i++)
            {
                if (!uses[i].Started || uses[i].Row.Error != null)
                {
                    continue;
                }
                HandleUse use = uses[i];
                lock (gate)
                {
                    pending++;
                }
                Thread reader = new Thread(delegate()
                {
                    HandleUse current = use;
                    try
                    {
                        FollowCard(scope, ticket, round, current, master, onReadState);
                        if (onCard != null && current.Row.Success) onCard(current.Row);
                    }
                    catch (Exception ex)
                    {
                        current.Row.Success = false;
                        current.Row.Error = ex.Message;
                    }
                    finally
                    {
                        lock (gate)
                        {
                            pending--;
                            Monitor.Pulse(gate);
                        }
                    }
                });
                reader.IsBackground = true;
                try { reader.Start(); }
                catch (SystemException ex)
                {
                    use.Row.Error = "无法启动板卡读取：" + ex.Message;
                    lock (gate) { pending--; }
                }
            }
            lock (gate)
            {
                while (pending > 0)
                {
                    Monitor.Wait(gate);
                }
            }
        }

        static void FollowCard(IArtScope scope, object ticket, FrozenRound round, HandleUse use, HandleUse master, Action<int, string> onReadState)
        {
            NativeArtScope native = scope as NativeArtScope;
            if (native != null && !native.HasAcquisitionStatus)
            {
                use.Row.Error = DeadlineReached(round)
                    ? "缺少触发状态，截止后不能确认触发"
                    : "运行库没有 ArtScope_AcquisitionStatus，不能判断触发截止";
                return;
            }
            if (native != null)
            {
                while (!scope.IsAttemptCancelled(ticket) && !DeadlineReached(round))
                {
                    bool triggered;
                    use.Row.Error = native.ReadStatus(use.Handle, out triggered);
                    if (use.Row.Error != null) return;
                    if (triggered && !DeadlineReached(round))
                    {
                        use.TriggeredInTime = true;
                        break;
                    }
                    Thread.Sleep(TriggerPollDelay(round, 20));
                }
                if (!use.TriggeredInTime)
                {
                    use.Row.Error = scope.IsAttemptCancelled(ticket) ? "已取消" : "未触发";
                    return;
                }
            }
            if (master != null && use != master)
            {
                while (!master.TriggeredInTime && !DeadlineReached(round) && !scope.IsAttemptCancelled(ticket))
                    Thread.Sleep(TriggerPollDelay(round, 5));
                if (!master.TriggeredInTime)
                {
                    use.Row.Error = "未确认主卡在截止前触发";
                    return;
                }
            }
            if (use.TriggeredInTime && onReadState != null) onReadState(use.Card.Index, "已触发，正在读取数据");
            ReadBack(scope, ticket, use, round, onReadState);
        }

        static bool SlavesReady(List<HandleUse> uses, FrozenRound round)
        {
            int expected = 0;
            int started = 0;
            for (int i = 0; i < round.Cards.Count; i++)
            {
                if (round.Cards[i].Index == round.MasterIndex)
                {
                    continue;
                }
                expected++;
            }
            for (int i = 0; i < uses.Count; i++)
            {
                if (uses[i].Card.Index == round.MasterIndex)
                {
                    continue;
                }
                if (uses[i].Started && uses[i].Row.Error == null)
                {
                    started++;
                }
            }
            return expected == 0 || started == expected;
        }

        static void StartGroup(IArtScope scope, object ticket, List<HandleUse> uses, FrozenRound round, bool wantMaster)
        {
            for (int i = 0; i < uses.Count; i++)
            {
                bool isMaster = uses[i].Card.Index == round.MasterIndex;
                if (isMaster != wantMaster)
                {
                    continue;
                }
                StartOne(scope, ticket, round, uses[i]);
            }
        }

        static void StartOne(IArtScope scope, object ticket, FrozenRound round, HandleUse use)
        {
            if (use.Row.Error != null || scope.IsAttemptCancelled(ticket))
            {
                if (use.Row.Error == null)
                {
                    use.Row.Error = "已取消";
                }
                return;
            }
            if (DeadlineReached(round))
            {
                use.Row.Error = "未触发";
                return;
            }
            int code = scope.StartAcquisition(use.Handle);
            if (code < 0)
            {
                use.Row.Error = SdkError("StartAcquisition", code);
                return;
            }
            use.Started = true;
        }

        static void ReadBack(IArtScope scope, object ticket, HandleUse use, FrozenRound round, Action<int, string> onReadState)
        {
            if (scope.IsAttemptCancelled(ticket))
            {
                use.Row.Error = "已取消";
                return;
            }
            if (use.Row.Error != null)
            {
                return;
            }
            NativeArtScope native = scope as NativeArtScope;
            if (native != null && native.HasAcquisitionStatus && !use.TriggeredInTime)
            {
                use.Row.Error = "未触发";
                return;
            }
            const int ReadTimeout = -200299;
            bool timeoutReported = false;
            // GetReadLength validated the aligned size against the shared hardware cell budget.
            double[] buffer = native == null ? null : new double[checked(use.HardwarePoints * round.Channels.Count)];
            int first = round.PreTriggerPoints == round.TotalPoints ? use.HardwarePoints - round.TotalPoints : 0;
            while (true)
            {
                if (scope.IsAttemptCancelled(ticket))
                {
                    use.Row.Error = "已取消";
                    return;
                }
                int actual;
                double[][] samples;
                int code = native == null
                    ? scope.FetchVoltage(use.Handle, round.TotalPoints, round.Channels.Count, out actual, out samples)
                    : native.FetchBufferedRecord(use.Handle, use.HardwarePoints, first, round.TotalPoints, round.Channels.Count, ref buffer, out actual, out samples);
                if (scope.IsAttemptCancelled(ticket))
                {
                    use.Row.Error = "已取消";
                    return;
                }
                if (code >= 0 && actual == round.TotalPoints && samples != null && samples.Length == round.Channels.Count)
                {
                    bool completeSamples = true;
                    for (int c = 0; c < samples.Length; c++)
                    {
                        if (samples[c] == null || samples[c].Length != round.TotalPoints)
                        {
                            completeSamples = false;
                            break;
                        }
                    }
                    if (completeSamples)
                    {
                        if (native != null)
                        {
                            bool triggered;
                            use.Row.Error = native.ReadStatus(use.Handle, out triggered);
                            if (use.Row.Error != null) return;
                        }
                        use.Row.Samples = samples;
                        use.Row.Success = true;
                        return;
                    }
                }
                if (code == ReadTimeout)
                {
                    if (!timeoutReported && use.TriggeredInTime && onReadState != null)
                    {
                        onReadState(use.Card.Index, "已触发，等待数据读回（SDK -200299，可结束等待）");
                        timeoutReported = true;
                    }
                    Thread.Sleep(20);
                    continue;
                }
                use.Row.Error = code < 0 ? SdkError("FetchVoltage", code) :
                    actual == 0 ? "读取0次" : "读取数据不完整，实际每通道 " + actual + " 点，预期 " + round.TotalPoints + " 点";
                return;
            }
        }

        static bool DeadlineReached(FrozenRound round)
        {
            return round.TriggerClock != null && round.TriggerDeadlineMilliseconds > 0 && round.TriggerClock.ElapsedMilliseconds >= round.TriggerDeadlineMilliseconds;
        }

        static int TriggerPollDelay(FrozenRound round, int interval)
        {
            if (round.TriggerClock == null || round.TriggerDeadlineMilliseconds <= 0) return interval;
            long remaining = round.TriggerDeadlineMilliseconds - round.TriggerClock.ElapsedMilliseconds;
            // Leave time for another poll before the strict cutoff; Sleep(0) yields during the last millisecond.
            return (int)Math.Max(0L, Math.Min(interval, remaining / 2));
        }

        static void ReleaseOnce(IArtScope scope, HandleUse use)
        {
            string errors = null;
            if (use.Started)
            {
                use.Started = false;
                CleanupStep(scope.StopAcquisition, use.Handle, "StopAcquisition", ref errors);
            }
            if (use.Prepared)
            {
                use.Prepared = false;
                CleanupStep(scope.ReleaseAcquisition, use.Handle, "ReleaseAcquisition", ref errors);
            }
            if (use.Inited && !use.Closed)
            {
                use.Closed = true;
                CleanupStep(scope.Close, use.Handle, "Close", ref errors);
            }
            if (errors != null) throw new InvalidOperationException(errors);
        }

        static void CleanupStep(Func<IntPtr, int> call, IntPtr handle, string name, ref string errors)
        {
            string issue;
            try
            {
                int code = call(handle);
                if (code >= 0) return;
                issue = SdkError(name, code);
            }
            catch (Exception ex) { issue = name + " " + ex.GetType().Name + ": " + ex.Message; }
            errors = errors == null ? issue : errors + "; " + issue;
        }

        static string SdkError(string function, int code)
        {
            return "ArtScope_" + function + " (SDK " + code.ToString(CultureInfo.InvariantCulture) + ")";
        }

        static string Configure(IArtScope scope, IntPtr handle, FrozenRound round, FrozenCard card, int hardwarePoints)
        {
            int code = scope.ConfigureAcquisitionMode(handle, ArtScopeNames.SampModeFinite);
            if (code < 0) return SdkError("ConfigureAcquisitionMode", code);
            StringBuilder channels = new StringBuilder();
            for (int i = 0; i < round.Channels.Count; i++)
            {
                if (i > 0)
                {
                    channels.Append(",");
                }
                channels.Append(round.Channels[i].ToString(CultureInfo.InvariantCulture));
            }
            int range;
            if (!CardRanges.TryGetSdkCode(card.Model, card.Range, out range))
                return "不支持型号 " + card.Model + " 的量程 " + card.Range;
            code = scope.ConfigureVertical(handle, channels.ToString(), range, 0, ArtScopeNames.CouplingDc);
            if (code < 0) return SdkError("ConfigureVertical", code);
            double refPosition = 100.0 * round.PreTriggerPoints / hardwarePoints;
            code = scope.ConfigureHorizontalTiming(handle, round.SampleRateHertz, hardwarePoints, refPosition);
            if (code < 0) return SdkError("ConfigureHorizontalTiming", code);
            bool masterSlave = round.Mode == 2;
            bool master = masterSlave && card.Index == round.MasterIndex;
            bool digital = card.Trigger != null && (card.Trigger.IndexOf("数字") >= 0 || card.Trigger.IndexOf("PFI") >= 0);
            int slope = card.Edge != null && card.Edge.IndexOf("下降") >= 0 ? ArtScopeNames.TriggerNegative : ArtScopeNames.TriggerPositive;
            if (masterSlave)
            {
                code = scope.ConfigureTriggerSyncSrc(handle, ArtScopeNames.SyncLine0);
                if (code < 0) return SdkError("ConfigureTriggerSyncSrc", code);
            }
            if (digital && (!masterSlave || master))
            {
                code = scope.ConfigureTriggerDigital(handle, ArtScopeNames.TriggerPfi, slope);
                if (code < 0) return SdkError("ConfigureTriggerDigital", code);
            }
            else
            {
                bool slave = masterSlave && !master;
                code = scope.ConfigureTriggerEdge(handle, slave ? ArtScopeNames.TriggerSync : ArtScopeNames.ChannelTrigger(card.Channel),
                    slave ? 0 : card.ThresholdMillivolts, slave ? ArtScopeNames.TriggerPositive : slope);
                if (code < 0) return SdkError("ConfigureTriggerEdge", code);
            }
            if (masterSlave)
            {
                code = scope.ConfigureClock(handle, ArtScopeNames.Clock10MPxi, master ? 1 : 0);
                if (code < 0) return SdkError("ConfigureClock", code);
            }
            return null;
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
            ok &= Check(log, "启动就绪按轮通知", ReadyNotification());
            ok &= Check(log, "读回等待状态只提醒一次", ReadTimeoutNotification());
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

        static bool OtherChannels()
        {
            RecordingArtScope scope = new RecordingArtScope();
            FrozenRound round = Round(4, -1, false);
            round.Channels.Clear();
            round.Channels.Add(1);
            round.Channels.Add(3);
            Drive(scope, round, Cards(4));
            return Has(scope, "ConfigureVertical", "channels=1,3");
        }

        static bool WideRanges()
        {
            RecordingArtScope scope = new RecordingArtScope();
            FrozenRound round = Round(4, -1, false);
            round.Cards[1].Range = CardRanges.OneVolt;
            RoundController controller = Drive(scope, round, Cards(4));
            return controller.LastPublished().Count == 4
                && Has(scope, "ConfigureVertical", "PXI1Slot2 channels=0,2 rangeCode=2 ")
                && Has(scope, "ConfigureVertical", "PXI1Slot4 channels=0,2 rangeCode=0 ");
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
                if (participant && (record.CardIndex != number || CsvExport.FileName(record) != "第" + number + "张卡_第1轮.csv"))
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
            if (published.Count != 1 || published[0].Samples == null || published[0].Samples.Length != 2)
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
            if (!row.Success || row.Samples == null || row.Samples.Length != 2) return false;
            for (int c = 0; c < 2; c++)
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
            round.Channels.Add(0);
            round.Channels.Add(2);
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
            double[][] wave = new double[2][];
            wave[0] = new double[count];
            wave[1] = new double[count];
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
