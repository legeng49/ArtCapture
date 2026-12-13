using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed class RoundController
    {
        internal const long MaximumRoundCells = 20000000L;
        internal const int MaximumChannelPoints = 1000000;
        internal const int MinimumRateHz = 1000, MaximumRateHz = 100000000;
        readonly Control ui;
        readonly AppSession session;
        readonly SimulatedBackend backend;
        readonly Dictionary<string, StoredRecord> records = new Dictionary<string, StoredRecord>();
        readonly List<string> orderParts = new List<string>();
        List<CardSlot> activeSlots = new List<CardSlot>();
        int nextRoundNumber = 1;
        int nextAttempt = 1;
        int activeAttempt;
        public int TotalAcquisitions { get { return activeAttempt; } }
        int nextOperationId = 1;
        int activeRoundNumber;
        bool roundActive;
        int hardwareAttempts;
        FrozenRound activeSettings;
        Func<SoftwareTriggerResult> hardwareSoftwareTrigger;
        bool sendingSoftwareTrigger;
        SoftwareTriggerResult lastSoftwareTriggerFailure;
        public bool HardwareBusy { get { return hardwareAttempts > 0; } }
        int publishedSuccessCount;
        string note = "";
        string diagnosticLocation;
        readonly List<StoredRecord> history = new List<StoredRecord>();
        readonly List<StoredRecord> lastPublished = new List<StoredRecord>();
        readonly List<string> lateParts = new List<string>();

        public RoundController(Control ui, AppSession session)
        {
            this.ui = ui;
            this.session = session;
            int step = session.Request.SimStepMs;
            int last = session.Request.SimLastMs;
            backend = session.Simulated
                ? new SimulatedBackend(session.Cards, step, last, session.Request.SimFaults, session.Request.SimHoldRound, session.Request.SimShape)
                : null;
            if (backend != null)
            {
                backend.SetLateHandler(OnLate);
            }
        }

        public bool CanStart
        {
            get { return !roundActive && (session.Simulated || (session.Scope != null && session.Scope.LibraryLoaded && session.Cards.Count > 0)); }
        }

        public bool CanEndWait
        {
            get { return roundActive; }
        }

        public bool CanSendSoftwareTrigger
        {
            get
            {
                return roundActive && !sendingSoftwareTrigger &&
                    activeSettings.TriggerClock.ElapsedMilliseconds < activeSettings.TriggerDeadlineMilliseconds &&
                    (backend != null || hardwareSoftwareTrigger != null) &&
                    activeSlots.Exists(IsWaitingForSoftware);
            }
        }

        static bool IsSoftwareTarget(CardSlot slot)
        {
            return slot.Role != "slave" && slot.Card.UsesSoftwareTrigger;
        }

        static bool IsWaitingForSoftware(CardSlot slot)
        {
            return IsSoftwareTarget(slot) && !slot.Terminal &&
                (slot.Phase == "waiting" || slot.Phase == "master-enabled");
        }

        public void SendSoftwareTrigger()
        {
            if (!CanSendSoftwareTrigger) return;
            if (backend != null)
            {
                var result = new SoftwareTriggerResult();
                foreach (CardSlot slot in activeSlots)
                {
                    if (!IsWaitingForSoftware(slot) || !backend.SendSoftwareTrigger(slot.OperationId)) continue;
                    slot.Phase = "software-sent";
                    result.Sent++;
                }
                NoteSoftwareTrigger(result.Message);
                return;
            }

            var slots = activeSlots;
            var sendTrigger = hardwareSoftwareTrigger;
            sendingSoftwareTrigger = true;
            RaiseChanged();
            ThreadPoolStart(delegate
            {
                string message;
                SoftwareTriggerResult result = null;
                try { result = sendTrigger(); message = result.Message; }
                catch (Exception ex) { message = "软件触发发送失败：" + ex.Message; }
                Send(delegate
                {
                    if (!ReferenceEquals(slots, activeSlots)) return;
                    sendingSoftwareTrigger = false;
                    if (roundActive)
                    {
                        if (result != null && result.ErrorCode < 0) lastSoftwareTriggerFailure = result;
                        NoteSoftwareTrigger(message);
                    }
                    else
                    {
                        orderParts.Add(message);
                        RaiseChanged();
                    }
                });
            });
        }

        void NoteSoftwareTrigger(string message)
        {
            note = message;
            orderParts.Add(message);
            RaiseChanged();
        }

        string SoftwareWaitingHint()
        {
            double seconds = (double)activeSettings.PreTriggerPoints / activeSettings.SampleRateHertz;
            return seconds >= 0.1
                ? "已启动，等待软件触发（预触发约需 " + seconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                    " s 填满，随后可按 F6 发送）。"
                : "已启动，等待软件触发。可按 F6 发送。";
        }

        public bool CanSave
        {
            get { return publishedSuccessCount > 0; }
        }

        public string OrderLog
        {
            get { return orderParts.Count == 0 ? "顺序：尚未开始" : "顺序：" + string.Join(" → ", orderParts.ToArray()); }
        }

        public string LateLog
        {
            get { return lateParts.Count == 0 ? "迟到：无" : "迟到：" + string.Join(" | ", lateParts.ToArray()); }
        }

        public string Note
        {
            get { return note; }
        }

        public event EventHandler Changed;

        public string RecordSummary()
        {
            if (session.Cards.Count == 0)
            {
                return "记录摘要：尚无采集卡";
            }
            StringBuilder builder = new StringBuilder();
            builder.Append("记录摘要：");
            for (int i = 0; i < session.Cards.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append("；");
                }
                CardInfo card = session.Cards[i];
                builder.Append("第");
                builder.Append(card.Index.ToString());
                builder.Append("张卡 ");
                StoredRecord record;
                if (!records.TryGetValue(card.DeviceId, out record))
                {
                    builder.Append("无");
                }
                else
                {
                    builder.Append("第");
                    builder.Append(record.RoundNumber.ToString());
                    builder.Append("轮 标记");
                    builder.Append(record.Stamp.ToString());
                }
            }
            return builder.ToString();
        }

        public string StatsLine()
        {
            if (backend == null)
            {
                string runtime = session.Scope != null && session.Scope.LibraryLoaded ? "资源 SDK 已加载" : "资源 SDK 未识别";
                return diagnosticLocation == null ? runtime : runtime + " · " + diagnosticLocation;
            }
            return "资源 " + backend.FormatStats();
        }

        string ModePrefix { get { return session.Simulated ? "模拟 · " : "硬件 · "; } }

        public string StatusFor(string deviceId)
        {
            for (int i = 0; i < activeSlots.Count; i++)
            {
                if (activeSlots[i].DeviceId == deviceId && activeSlots[i].StatusText != null)
                {
                    return activeSlots[i].StatusText;
                }
            }
            StoredRecord record;
            if (records.TryGetValue(deviceId, out record))
            {
                return ModePrefix + "第" + record.RoundNumber.ToString() + "轮 读取完成";
            }
            return null;
        }

        public void Start(FrozenRound round, Action<string> reject)
        {
            if (!CanStart)
            {
                reject("当前不能开始新的一轮。");
                return;
            }
            if (round.Cards.Count == 0)
            {
                reject("没有参与本轮的采集卡。");
                return;
            }
            if (round.Mode == 2 && !round.Cards.Exists(card => card.Index == round.MasterIndex))
            {
                reject("所选主卡未参与本轮采集。");
                return;
            }
            if (round.TotalPoints <= 0)
            {
                reject("每通道总点数 N 必须大于 0。");
                return;
            }
            if (round.PreTriggerPoints < 0 || round.PreTriggerPoints > round.TotalPoints)
            {
                reject("预触发点数 P 必须满足 0≤P≤N。");
                return;
            }
            if (round.TotalPoints > MaximumChannelPoints)
            {
                reject("每通道点数超过本程序上限 1000000。");
                return;
            }
            if (round.Channels.Count == 0)
            {
                reject("至少启用一个通道。");
                return;
            }
            long volume = (long)round.TotalPoints * round.Channels.Count * round.Cards.Count;
            if (volume > MaximumRoundCells)
            {
                reject("本轮总样点超过本程序缓冲上限 20000000。");
                return;
            }
            if (round.SampleRateHertz < MinimumRateHz || round.SampleRateHertz > MaximumRateHz)
            {
                reject("采样率超出本程序接受的范围。");
                return;
            }

            if (round.TriggerWaitSeconds <= 0)
            {
                round.TriggerWaitSeconds = 60;
            }
            round.TriggerClock = System.Diagnostics.Stopwatch.StartNew();
            round.TriggerDeadlineMilliseconds = (long)round.TriggerWaitSeconds * 1000L;
            if (backend != null)
            {
                backend.SetTriggerDeadline(round.TriggerClock, round.TriggerDeadlineMilliseconds);
            }
            int roundNumber = nextRoundNumber;
            int attempt = nextAttempt++;
            activeRoundNumber = roundNumber;
            activeAttempt = attempt;
            diagnosticLocation = null;
            activeSettings = round;
            hardwareSoftwareTrigger = null;
            sendingSoftwareTrigger = false;
            lastSoftwareTriggerFailure = null;
            activeSlots = new List<CardSlot>();
            orderParts.Clear();
            publishedSuccessCount = 0;
            lastPublished.Clear();
            for (int i = 0; i < round.Cards.Count; i++)
            {
                FrozenCard card = round.Cards[i];
                CardSlot slot = new CardSlot();
                slot.OperationId = nextOperationId++;
                slot.RoundNumber = roundNumber;
                slot.Attempt = attempt;
                slot.DeviceId = card.DeviceId;
                slot.Index = card.Index;
                slot.Card = card;
                slot.ModeName=round.Mode==0?"全部独立触发":round.Mode==1?"单卡采集":"主从同步";
                slot.Role = RoleOf(round, card.Index);
                slot.SampleRateHertz = round.SampleRateHertz;
                slot.TotalPoints = round.TotalPoints;
                slot.PreTriggerPoints = round.PreTriggerPoints;
                slot.Channels = new List<int>(round.Channels);
                slot.StatusText = ModePrefix + "第" + roundNumber.ToString() + "轮 准备";
                activeSlots.Add(slot);
            }
            object ticket = session.Simulated || session.Scope == null ? null : session.Scope.BeginAttempt();
            if (!session.Simulated) hardwareAttempts++;
            roundActive = true;
            if (round.Mode == 0)
            {
                orderParts.Add("各卡独立等待触发");
            }
            else if (round.Mode == 1)
            {
                orderParts.Add("仅第" + round.Cards[0].Index.ToString() + "张卡");
            }
            note = roundNumber == 1 ? "第 1 轮已冻结公共采样率、通道、N 和 P。" : "第 " + roundNumber.ToString() + " 轮已开始。";
            RaiseChanged();

            List<CardSlot> slots = activeSlots;
            FrozenRound frozen = round;
            if (!session.Simulated)
            {
                ThreadPoolStart(delegate { RunHardware(ticket, frozen, slots); });
                return;
            }
            ThreadPoolStart(delegate
            {
                if (frozen.Mode == 2)
                {
                    TriggerGroup group = backend.CreateGroup();
                    bool slavesReady = true;
                    int slaves = 0;
                    for (int i = 0; i < slots.Count; i++)
                    {
                        if (slots[i].Role != "slave")
                        {
                            continue;
                        }
                        slaves++;
                        Launch(slots[i], frozen, group);
                        WaitForPhase(slots[i], "waiting");
                        if (slots[i].Terminal || slots[i].Phase != "waiting")
                        {
                            slavesReady = false;
                        }
                    }
                    if (slaves == 0)
                    {
                        slavesReady = true;
                    }
                    if (!slavesReady)
                    {
                        backend.CloseGroup(group);
                        AbandonUnfinished(slots, "从卡未能全部就绪，未发出主触发。");
                        return;
                    }
                    for (int i = 0; i < slots.Count; i++)
                    {
                        if (slots[i].Role == "master" && !slots[i].Terminal)
                        {
                            Launch(slots[i], frozen, group);
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < slots.Count; i++)
                    {
                        Launch(slots[i], frozen, null);
                    }
                }
            });
        }

        void AbandonUnfinished(List<CardSlot> slots, string message)
        {
            Send(delegate
            {
                if (!IsActiveRound(slots))
                {
                    if (slots != null && slots.Count > 0)
                    {
                        lateParts.Add("旧尝试" + slots[0].Attempt.ToString() + "收尾于活动尝试" + activeAttempt.ToString());
                        RaiseChanged();
                    }
                    return;
                }
                for (int i = 0; i < slots.Count; i++)
                {
                    CardSlot slot = slots[i];
                    if (slot.Terminal)
                    {
                        continue;
                    }
                    slot.Terminal = true;
                    slot.Success = false;
                    slot.Phase = "cancelled";
                    slot.StatusText = IncompleteText(slot.DeviceId);
                }
                FinishRound(slots, message);
            });
        }

        public void EndWait()
        {
            if (!roundActive)
            {
                return;
            }
            if (session.Scope != null) session.Scope.RequestCancel();
            for (int i = 0; i < activeSlots.Count; i++)
            {
                CardSlot slot = activeSlots[i];
                if (slot.Terminal)
                {
                    continue;
                }
                if (slot.Success && slot.Samples != null)
                {
                    slot.Terminal = true;
                    continue;
                }
                slot.Terminal = true;
                slot.Success = false;
                if (backend != null)
                {
                    backend.Cancel(slot.OperationId);
                }
                StoredRecord previous;
                if (records.TryGetValue(slot.DeviceId, out previous))
                {
                    slot.StatusText = ModePrefix + "本轮未完成，记录仍为第" + previous.RoundNumber.ToString() + "轮";
                }
                else
                {
                    slot.StatusText = ModePrefix + "本轮未完成";
                }
            }
            List<CardSlot> ending = activeSlots;
            string message = "已结束等待，并立即发布本轮已完成的卡。";
            if (lastSoftwareTriggerFailure != null)
                message += " 最近一次软件触发失败：第" + lastSoftwareTriggerFailure.ErrorCardIndex +
                    "张卡（SDK " + lastSoftwareTriggerFailure.ErrorCode + "）。";
            FinishRound(ending, message, true);
        }

        string IncompleteText(string deviceId)
        {
            StoredRecord previous;
            if (records.TryGetValue(deviceId, out previous))
            {
                return ModePrefix + "本轮未完成，记录仍为第" + previous.RoundNumber.ToString() + "轮";
            }
            return ModePrefix + "本轮未完成";
        }

        bool IsActiveRound(List<CardSlot> slots)
        {
            if (!roundActive || slots == null || slots.Count == 0 || !object.ReferenceEquals(slots, activeSlots))
            {
                return false;
            }
            return slots[0].RoundNumber == activeRoundNumber;
        }

        bool IsActiveSlot(CardSlot slot)
        {
            if (slot == null || !roundActive || slot.RoundNumber != activeRoundNumber)
            {
                return false;
            }
            for (int i = 0; i < activeSlots.Count; i++)
            {
                if (object.ReferenceEquals(activeSlots[i], slot))
                {
                    return true;
                }
            }
            return false;
        }

        static string RoleOf(FrozenRound round, int cardIndex)
        {
            if (round.Mode == 1)
            {
                return "single";
            }
            if (round.Mode == 2)
            {
                return cardIndex == round.MasterIndex ? "master" : "slave";
            }
            return "independent";
        }

        void Launch(CardSlot slot, FrozenRound round, TriggerGroup group)
        {
            SimOperation operation = new SimOperation();
            operation.OperationId = slot.OperationId;
            operation.RoundNumber = slot.RoundNumber;
            operation.Role = slot.Role;
            operation.Card = slot.Card;
            operation.TotalPoints = round.TotalPoints;
            operation.PreTriggerPoints = round.PreTriggerPoints;
            operation.Channels = round.Channels;
            operation.Sync = group;
            backend.StartOperation(operation, OnState, OnCompleted, OnFailed);
        }

        void WaitForPhase(CardSlot slot, string phase)
        {
            lock (slot)
            {
                while (slot.Phase != phase && !slot.Terminal)
                {
                    Monitor.Wait(slot, 200);
                }
            }
        }

        void OnState(int operationId, string phase)
        {
            Send(delegate
            {
                CardSlot slot = Find(operationId);
                if (!IsActiveSlot(slot) || slot.Terminal)
                {
                    return;
                }
                slot.Phase = phase;
                if (phase == "waiting" && slot.Role == "slave")
                {
                    orderParts.Add("从卡第" + slot.Index.ToString() + "张卡等待");
                    slot.StatusText = ModePrefix + "第" + slot.RoundNumber.ToString() + "轮 等待触发";
                }
                else if (phase == "master-enabled")
                {
                    orderParts.Add("主卡第" + slot.Index.ToString() + "张卡启用");
                    slot.StatusText = ModePrefix + "第" + slot.RoundNumber.ToString() + "轮 主卡已启用";
                }
                else if (phase == "master-triggered")
                {
                    orderParts.Add("主触发1次");
                    slot.StatusText = ModePrefix + "第" + slot.RoundNumber.ToString() + "轮 主卡已触发";
                }
                else if (phase == "waiting")
                {
                    slot.StatusText = ModePrefix + "第" + slot.RoundNumber.ToString() + "轮 等待触发";
                }
                if (IsWaitingForSoftware(slot))
                {
                    slot.StatusText = ModePrefix + "已启动，等待软件触发";
                    note = SoftwareWaitingHint();
                }
                if (phase == "cancelled")
                {
                    slot.Terminal = true;
                    slot.Success = false;
                    slot.StatusText = IncompleteText(slot.DeviceId);
                    MaybeFinish();
                }
                lock (slot)
                {
                    Monitor.PulseAll(slot);
                }
                RaiseChanged();
            });
        }

        void OnCompleted(int operationId, int stamp, double[][] samples)
        {
            Send(delegate
            {
                CardSlot slot = Find(operationId);
                if (!IsActiveSlot(slot) || slot.Terminal)
                {
                    return;
                }
                if (!SampleMatches(slot, samples))
                {
                    return;
                }
                slot.Terminal = true;
                slot.Success = true;
                slot.Stamp = stamp;
                slot.Samples = samples;
                slot.StatusText = ModePrefix + "第" + slot.RoundNumber.ToString() + "轮 读取完成";
                slot.Phase = "completed";
                int readBack = 0;
                for (int i = 0; i < activeSlots.Count; i++)
                {
                    if (activeSlots[i].Success)
                    {
                        readBack++;
                    }
                }
                note = "本轮已读完 " + readBack.ToString() + " 张，尚未发布。";
                lock (slot)
                {
                    Monitor.PulseAll(slot);
                }
                MaybeFinish();
                RaiseChanged();
            });
        }

        void OnFailed(int operationId, string message)
        {
            Send(delegate
            {
                CardSlot slot = Find(operationId);
                if (!IsActiveSlot(slot) || slot.Terminal)
                {
                    return;
                }
                slot.Terminal = true;
                slot.Success = false;
                slot.StatusText = ModePrefix + "失败：" + message;
                slot.Phase = "failed";
                lock (slot)
                {
                    Monitor.PulseAll(slot);
                }
                MaybeFinish();
                RaiseChanged();
            });
        }

        void OnLate(int operationId, int stamp, double[][] samples)
        {
            OnCompleted(operationId, stamp, samples);
        }

        static bool SampleMatches(CardSlot slot, double[][] samples)
        {
            if (samples == null || slot.Channels == null || samples.Length != slot.Channels.Count)
            {
                return false;
            }
            for (int i = 0; i < samples.Length; i++)
            {
                if (samples[i] == null || samples[i].Length != slot.TotalPoints)
                {
                    return false;
                }
            }
            return samples.Length > 0 && slot.TotalPoints > 0;
        }

        void MaybeFinish()
        {
            if (!roundActive)
            {
                return;
            }
            for (int i = 0; i < activeSlots.Count; i++)
            {
                if (!activeSlots[i].Terminal)
                {
                    return;
                }
            }
            FinishRound(activeSlots, "本轮参与卡已全部结束。", activeSlots.Exists(s => s.Phase == "cancelled") &&
                activeSettings.TriggerClock.ElapsedMilliseconds >= activeSettings.TriggerDeadlineMilliseconds);
        }

        void FinishRound(List<CardSlot> slots, string message, bool suggestSoftwareTrigger = false)
        {
            if (!IsActiveRound(slots))
            {
                return;
            }
            int success = 0;
            List<StoredRecord> published = new List<StoredRecord>();
            for (int i = 0; i < slots.Count; i++)
            {
                if (slots[i].Success)
                {
                    success++;
                }
            }
            for (int i = 0; i < slots.Count; i++)
            {
                CardSlot slot = slots[i];
                if (!slot.Success || slot.Samples == null)
                {
                    continue;
                }
                StoredRecord record = new StoredRecord();
                record.ModeName=(session.Simulated?"模拟 · ":"")+slot.ModeName;
                record.TriggerSource = slot.Role == "slave" ? "从卡同步" :
                    slot.Card.UsesSoftwareTrigger ? "软件触发" :
                    slot.Card.Trigger == "模拟边沿" ? "CH" + slot.Card.Channel : "PFI";
                record.RoundNumber = slot.RoundNumber;
                record.CardIndex = slot.Index;
                record.DeviceId = slot.DeviceId;
                record.Model = slot.Card.Model;
                record.SlotLabel = slot.Card.SlotLabel;
                record.Stamp = slot.Stamp;
                record.SampleCount = slot.Samples[0].Length;
                record.SampleRateHertz = slot.SampleRateHertz;
                record.TotalPoints = slot.TotalPoints;
                record.PreTriggerPoints = slot.PreTriggerPoints;
                record.Channels = new List<int>(slot.Channels);
                record.Unit = "mV";
                record.Range = slot.Card.Range;
                record.ThresholdMillivolts = slot.Card.ThresholdMillivolts;
                record.Trigger = slot.Card.Trigger;
                record.Edge = slot.Card.Edge;
                record.Samples = slot.Samples;
                records[slot.DeviceId] = record;
                published.Add(record);
                for (int h = history.Count - 1; h >= 0; h--)
                {
                    if (history[h].DeviceId == record.DeviceId)
                    {
                        history.RemoveAt(h);
                    }
                }
                history.Add(record);
            }
            if (success > 0 && slots[0].RoundNumber >= nextRoundNumber)
            {
                nextRoundNumber = slots[0].RoundNumber + 1;
            }
            lastPublished.Clear();
            for (int i = 0; i < published.Count; i++)
            {
                lastPublished.Add(published[i]);
            }
            publishedSuccessCount = success;
            roundActive = false;
            hardwareSoftwareTrigger = null;
            note = message + (success == 0 ? " 本轮没有完成的卡，保存全部保持禁用。" : " 本轮完成 " + success.ToString() + " 张卡。");
            if (success == 0 && suggestSoftwareTrigger && slots.Exists(s => s.Role != "slave" && !s.Card.UsesSoftwareTrigger))
                note += " 可改用「软件触发」后重试。";
            RaiseChanged();
        }

        public List<StoredRecord> LastPublished()
        {
            return new List<StoredRecord>(lastPublished);
        }

        public List<StoredRecord> AllHistory()
        {
            return new List<StoredRecord>(history);
        }

        public StoredRecord HistoryFor(string deviceId)
        {
            StoredRecord record;
            if (records.TryGetValue(deviceId, out record))
            {
                return record;
            }
            return null;
        }

        public string HistoryLine()
        {
            if (records.Count == 0)
            {
                return "历史明细：无";
            }
            StringBuilder builder = new StringBuilder();
            builder.Append("历史明细：");
            bool any = false;
            for (int i = 0; i < session.Cards.Count; i++)
            {
                StoredRecord record;
                if (!records.TryGetValue(session.Cards[i].DeviceId, out record))
                {
                    continue;
                }
                if (any)
                {
                    builder.Append("；");
                }
                any = true;
                builder.Append("第");
                builder.Append(record.CardIndex.ToString());
                builder.Append("张卡 设备");
                builder.Append(record.DeviceId);
                builder.Append(" 轮");
                builder.Append(record.RoundNumber.ToString());
                builder.Append(" ");
                builder.Append(FormatChannels(record.Channels));
                builder.Append(" 率");
                builder.Append(record.SampleRateHertz.ToString());
                builder.Append(" N");
                builder.Append(record.TotalPoints.ToString());
                builder.Append(" P");
                builder.Append(record.PreTriggerPoints.ToString());
                builder.Append(" 单位");
                builder.Append(record.Unit);
                builder.Append(" 每通道");
                builder.Append(record.SampleCount.ToString());
                builder.Append("点");
                AppendSampleProof(builder, record);
            }
            if (!any)
            {
                return "历史明细：无";
            }
            return builder.ToString();
        }

        static string FormatChannels(List<int> channels)
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < channels.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append("+");
                }
                builder.Append("CH");
                builder.Append(channels[i].ToString());
            }
            return builder.ToString();
        }

        static void AppendSampleProof(StringBuilder builder, StoredRecord record)
        {
            if (record.Samples == null || record.Samples.Length == 0 || record.Samples[0] == null || record.Samples[0].Length == 0)
            {
                return;
            }
            double[] first = record.Samples[0];
            builder.Append(" 首点");
            builder.Append(first[0].ToString(System.Globalization.CultureInfo.InvariantCulture));
            int after = record.PreTriggerPoints;
            if (after >= 0 && after < first.Length)
            {
                builder.Append(" 触发后");
                builder.Append(first[after].ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        CardSlot Find(int operationId)
        {
            for (int i = 0; i < activeSlots.Count; i++)
            {
                if (activeSlots[i].OperationId == operationId)
                {
                    return activeSlots[i];
                }
            }
            return null;
        }

        void RaiseChanged()
        {
            EventHandler handler = Changed;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        void RunHardware(object ticket, FrozenRound round, List<CardSlot> slots)
        {
            IArtScope scope = session.Scope;
            List<HardwareCard> done = null;
            string failure = null;
            string diagnostic = null;
            NativeArtScope native = scope as NativeArtScope;
            AcquisitionTrace trace = null;
            Func<SoftwareTriggerResult> dispatch = null;
            try
            {
                if (native != null)
                {
                    trace = AcquisitionTrace.Start(native, round);
                    diagnostic = trace.Location == null ? "诊断文件无法写入" : "采集诊断 " + trace.Location;
                }
                done = HardwareRound.Execute(scope, ticket, round, delegate(HardwareCard card)
                {
                    Send(delegate { RememberHardware(slots, card); });
                }, delegate(int[] started)
                {
                    Post(delegate
                    {
                        if (!IsActiveRound(slots)) return;
                        diagnosticLocation = diagnostic;
                        hardwareSoftwareTrigger = dispatch;
                        foreach (CardSlot slot in slots)
                        {
                            if (slot.Terminal || Array.IndexOf(started, slot.Index) < 0) continue;
                            slot.Phase = "waiting";
                            slot.StatusText = ModePrefix + (IsSoftwareTarget(slot) ? "已启动，等待软件触发" : "已启动，等待触发");
                        }
                        note = dispatch != null ? SoftwareWaitingHint() :
                            "已启动 " + started.Length + " 张卡，可以发送触发信号。";
                        RaiseChanged();
                    });
                }, delegate(int index, string state)
                {
                    Post(delegate
                    {
                        if (!IsActiveRound(slots)) return;
                        CardSlot slot = slots.Find(s => s.Index == index);
                        if (slot == null || slot.Terminal) return;
                        slot.Phase = "reading";
                        if (lastSoftwareTriggerFailure != null && lastSoftwareTriggerFailure.ErrorCardIndex == index &&
                            state.StartsWith("已触发", StringComparison.Ordinal))
                            lastSoftwareTriggerFailure = null;
                        slot.StatusText = ModePrefix + state;
                        note = "第" + index + "张卡：" + state;
                        RaiseChanged();
                    });
                }, action => dispatch = action);
            }
            catch (Exception ex)
            {
                failure = "硬件采集失败：" + ex.Message;
            }
            finally
            {
                if (trace != null)
                {
                    if (failure != null) trace.Line(failure);
                    if (done != null)
                        foreach (HardwareCard card in done)
                            trace.Line("result card=" + card.Index + " " + (card.Success ? "OK" : (card.Error ?? "未完成")));
                    trace.Dispose();
                }
            }
            Send(delegate
            {
                hardwareAttempts--;
                if (activeAttempt == slots[0].Attempt) diagnosticLocation = diagnostic;
                if (!IsActiveRound(slots)) { RaiseChanged(); return; }
                if (failure != null)
                {
                    foreach (CardSlot slot in slots)
                    {
                        slot.Terminal = true;
                        if (!slot.Success) slot.StatusText = failure;
                    }
                    FinishRound(slots, failure);
                    return;
                }
                PublishHardware(slots, done);
            });
        }

        void RememberHardware(List<CardSlot> slots, HardwareCard card)
        {
            if (!IsActiveRound(slots) || card == null || !card.Success || card.Samples == null)
            {
                return;
            }
            for (int i = 0; i < slots.Count; i++)
            {
                if (slots[i].Index != card.Index)
                {
                    continue;
                }
                slots[i].Success = true;
                slots[i].Samples = card.Samples;
                slots[i].Terminal = true;
                slots[i].Stamp = slots[i].RoundNumber * 1000 + slots[i].Index;
                slots[i].StatusText = "第" + slots[i].RoundNumber.ToString() + "轮 读取完成";
            }
            RaiseChanged();
        }

        void PublishHardware(List<CardSlot> slots, List<HardwareCard> done)
        {
            if (!IsActiveRound(slots))
            {
                return;
            }
            for (int i = 0; i < slots.Count; i++)
            {
                CardSlot slot = slots[i];
                HardwareCard card = null;
                for (int j = 0; j < done.Count; j++)
                {
                    if (done[j].Index == slot.Index)
                    {
                        card = done[j];
                        break;
                    }
                }
                slot.Terminal = true;
                if (card != null && card.Success && card.Samples != null)
                {
                    slot.Success = true;
                    slot.Samples = card.Samples;
                    slot.Stamp = slot.RoundNumber * 1000 + slot.Index;
                    slot.StatusText = "第" + slot.RoundNumber.ToString() + "轮 读取完成";
                }
                else
                {
                    slot.Success = false;
                    slot.StatusText = "第" + slot.RoundNumber.ToString() + "轮 失败" + (card == null || card.Error == null ? "" : "：" + card.Error);
                }
            }
            int success = 0;
            for (int i = 0; i < slots.Count; i++)
            {
                if (slots[i].Success)
                {
                    success++;
                }
            }
            string summary = success == 0 ? "本轮没有完成的卡。" : "已读回 " + success.ToString() + " 张卡。";
            HardwareCard firstFailure = done.Find(delegate(HardwareCard card) { return !card.Success && !string.IsNullOrEmpty(card.Error); });
            if (firstFailure != null)
                summary += "第" + firstFailure.Index + "张卡：" + firstFailure.Error + (diagnosticLocation == null ? "" : "。见运行明细。");
            FinishRound(slots, summary, done.Exists(card => !card.Success && card.Error != null &&
                card.Error.StartsWith("未触发", StringComparison.Ordinal)));
        }

        void Send(Action action)
        {
            try
            {
                if (ui.IsDisposed || !ui.IsHandleCreated)
                {
                    return;
                }
                if (ui.InvokeRequired)
                {
                    ui.Invoke(action);
                }
                else
                {
                    action();
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        void Post(Action action)
        {
            try
            {
                if (ui.IsDisposed || !ui.IsHandleCreated)
                {
                    return;
                }
                if (ui.InvokeRequired)
                {
                    ui.BeginInvoke(action);
                }
                else
                {
                    action();
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        static void ThreadPoolStart(Action action)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                action();
            });
        }

        sealed class CardSlot
        {
            public string ModeName;
            public int OperationId;
            public int RoundNumber;
            public int Attempt;
            public string DeviceId;
            public int Index;
            public string Role;
            public FrozenCard Card;
            public bool Terminal;
            public bool Success;
            public int Stamp;
            public string Phase;
            public string StatusText;
            public int SampleRateHertz;
            public int TotalPoints;
            public int PreTriggerPoints;
            public List<int> Channels;
            public double[][] Samples;
        }
    }
}
