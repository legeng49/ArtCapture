using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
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
        public volatile string Error;
        public double[][] Samples;
    }

    sealed class HandleUse
    {
        public readonly object HandleGate = new object();
        public IntPtr Handle;
        public FrozenCard Card;
        public HardwareCard Row;
        public volatile bool TriggeredInTime;
        public bool Inited;
        public bool Prepared;
        public bool Started;
        public bool Closed;
        public int HardwarePoints;
        public int LastSoftTriggerError;
    }

    static class AcquisitionChannels
    {
        internal const string Requirement = "采集卡 SDK 仅支持从 CH0 起开启 1、4 或 8 个通道。";

        internal static bool IsValidMask(int mask) { return mask == 1 || mask == 15 || mask == 255; }

        internal static int NormalizeChannelMask(int mask)
        {
            return (mask & 240) != 0 ? 255 : (mask & 14) != 0 ? 15 : 1;
        }

        internal static bool IsValidChannelList(IList<int> channels)
        {
            if (channels == null || (channels.Count != 1 && channels.Count != 4 && channels.Count != 8))
                return false;
            for (int i = 0; i < channels.Count; i++)
                if (channels[i] != i) return false;
            return true;
        }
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

        public static List<HardwareCard> Execute(IArtScope scope, object ticket, FrozenRound round, Action<HardwareCard> onCard, Action<int[]> onArmed, Action<int, string> onReadState = null,
            Action<Func<SoftwareTriggerResult>> onSoftwareTrigger = null)
        {
            List<HardwareCard> rows = new List<HardwareCard>();
            List<HandleUse> uses = new List<HandleUse>();
            long availableCells = RoundController.MaximumRoundCells;
            int acceptingSoftwareTrigger = 1;
            object contextGate = new object();
            ExecutionContext context = null;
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
                    if (onSoftwareTrigger != null && uses.Exists(u => u.Started && IsSoftwareTarget(round, u)))
                    {
                        // The caller dispatches from a different worker. Preserve the round's diagnostic context.
                        context = ExecutionContext.Capture();
                        onSoftwareTrigger(delegate
                        {
                            var result = new SoftwareTriggerResult();
                            ContextCallback send = delegate
                            {
                                foreach (HandleUse use in uses)
                                {
                                    if (!IsSoftwareTarget(round, use)) continue;
                                    lock (use.HandleGate)
                                    {
                                        if (Volatile.Read(ref acceptingSoftwareTrigger) == 0 || !use.Started || use.Closed ||
                                            use.TriggeredInTime || use.Row.Error != null || scope.IsAttemptCancelled(ticket) || DeadlineReached(round))
                                            continue;
                                        int code = scope.SendSoftwareTrigger(use.Handle);
                                        if (code >= 0)
                                            result.Sent++;
                                        else
                                        {
                                            use.LastSoftTriggerError = code;
                                            if (result.ErrorCode == 0)
                                            {
                                                result.ErrorCode = code;
                                                result.ErrorCardIndex = use.Card.Index;
                                            }
                                        }
                                    }
                                }
                            };
                            ExecutionContext copy;
                            lock (contextGate)
                            {
                                if (Volatile.Read(ref acceptingSoftwareTrigger) == 0) return result;
                                copy = context == null ? null : context.CreateCopy();
                            }
                            using (copy)
                            {
                                if (copy == null) send(null);
                                else ExecutionContext.Run(copy, send, null);
                            }
                            return result;
                        });
                    }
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
                Interlocked.Exchange(ref acceptingSoftwareTrigger, 0);
                lock (contextGate)
                {
                    if (context != null) context.Dispose();
                }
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

        static bool IsSoftwareTarget(FrozenRound round, HandleUse use)
        {
            return use.Card.UsesSoftwareTrigger && (round.Mode != 2 || use.Card.Index == round.MasterIndex);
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
                        if (onReadState != null && IsSoftwareTarget(round, current) && current.Row.Error != null)
                            onReadState(current.Card.Index, current.Row.Error);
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
                    if (master != null && master != use && master.Card.UsesSoftwareTrigger && master.Row.Error != null)
                    {
                        use.Row.Error = "主卡触发失败";
                        return;
                    }
                    lock (use.HandleGate)
                    {
                        if (use.Row.Error != null) return;
                        bool triggered;
                        use.Row.Error = native.ReadStatus(use.Handle, out triggered);
                        if (use.Row.Error != null) return;
                        if (triggered && !DeadlineReached(round))
                        {
                            use.TriggeredInTime = true;
                            use.LastSoftTriggerError = 0;
                            break;
                        }
                    }
                    Thread.Sleep(TriggerPollDelay(round, 20));
                }
                if (!use.TriggeredInTime)
                {
                    lock (use.HandleGate)
                    {
                        use.Row.Error = scope.IsAttemptCancelled(ticket) ? "已取消" : "未触发";
                        if (use.LastSoftTriggerError < 0)
                            use.Row.Error += "（最近一次软件触发失败：" + SdkError("SendSoftwareTrigger", use.LastSoftTriggerError) + "）";
                    }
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

        internal static long ReadbackTimeoutMilliseconds(FrozenRound round)
        {
            int seconds;
            long baseMs = int.TryParse(ConfigurationManager.AppSettings["Station.ReadbackTimeoutSeconds"],
                NumberStyles.None, CultureInfo.InvariantCulture, out seconds) && seconds >= 5 && seconds <= 600
                ? seconds * 1000L : 30000L;
#if SELF_TEST
            int testMs;
            if (int.TryParse(Environment.GetEnvironmentVariable("ARTCAPTURE_READBACK_TIMEOUT_MS"),
                NumberStyles.None, CultureInfo.InvariantCulture, out testMs) && testMs > 0)
                baseMs = testMs;
#endif
            long postTriggerMs = round.SampleRateHertz > 0
                ? (long)Math.Ceiling(Math.Max(0L, (long)round.TotalPoints - round.PreTriggerPoints) * 1000.0 / round.SampleRateHertz)
                : 0;
            return baseMs + postTriggerMs;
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
            int timeoutHits = 0;
            long timeoutMs = ReadbackTimeoutMilliseconds(round);
            // GetReadLength validated the aligned size against the shared hardware cell budget.
            double[] buffer = native == null ? null : new double[checked(use.HardwarePoints * round.Channels.Count)];
            int first = round.PreTriggerPoints == round.TotalPoints ? use.HardwarePoints - round.TotalPoints : 0;
            var readbackClock = Stopwatch.StartNew();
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
                    if (++timeoutHits == 1 && use.TriggeredInTime && onReadState != null)
                        onReadState(use.Card.Index, "已触发，等待数据读回（SDK -200299，可结束等待）");
                    long elapsed = readbackClock.ElapsedMilliseconds;
                    if (elapsed >= timeoutMs)
                    {
                        use.Row.Error = "已触发但读回超时（SDK -200299，等待 " +
                            (timeoutMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + " 秒）";
                        var trace = AcquisitionTrace.Current;
                        if (native != null)
                        {
                            try
                            {
                                bool triggered;
                                string error = native.ReadStatus(use.Handle, out triggered);
                                if (trace != null)
                                    trace.Line("readback final status card=" + use.Card.Index + " triggered=" + triggered +
                                        (error == null ? "" : " error=" + error));
                            }
                            catch (Exception ex)
                            {
                                if (trace != null) trace.Line("readback final status card=" + use.Card.Index + " error=" + ex.Message);
                            }
                        }
                        if (trace != null)
                            trace.Line("readback timeout card=" + use.Card.Index + " hits=" + timeoutHits +
                                " elapsedMs=" + elapsed + " limitMs=" + timeoutMs);
                        return;
                    }
                    Thread.Sleep((int)Math.Min(20, timeoutMs - elapsed));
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
            lock (use.HandleGate)
            {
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
            if (!AcquisitionChannels.IsValidChannelList(round.Channels)) return AcquisitionChannels.Requirement;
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
            bool software = card.UsesSoftwareTrigger && (!masterSlave || master);
            NativeArtScope native = scope as NativeArtScope;
            if (software && native != null && !native.HasSoftwareTrigger)
                return "运行库缺少软件触发接口（ArtScope_ConfigureTriggerSoftWare[Ex] / ArtScope_SendSoftwareTrigger）";
            bool digital = card.Trigger != null && (card.Trigger.IndexOf("数字") >= 0 || card.Trigger.IndexOf("PFI") >= 0);
            int slope = card.Edge != null && card.Edge.IndexOf("下降") >= 0 ? ArtScopeNames.TriggerNegative : ArtScopeNames.TriggerPositive;
            if (masterSlave)
            {
                code = scope.ConfigureTriggerSyncSrc(handle, ArtScopeNames.SyncLine0);
                if (code < 0) return SdkError("ConfigureTriggerSyncSrc", code);
            }
            if (software)
            {
                code = scope.ConfigureTriggerSoftware(handle, 0);
                if (code < 0) return SdkError("ConfigureTriggerSoftWare", code);
            }
            else if (digital && (!masterSlave || master))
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
}
