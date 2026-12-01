using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace ArtCapture
{
    sealed class SimOperation
    {
        public int OperationId;
        public int RoundNumber;
        public string Role;
        public FrozenCard Card;
        public int TotalPoints;
        public int PreTriggerPoints;
        public List<int> Channels;
        public TriggerGroup Sync;
    }

    sealed class SimulatedBackend
    {
        readonly object gate = new object();
        readonly Dictionary<string, SimDevice> devices = new Dictionary<string, SimDevice>();
        readonly Dictionary<int, OpState> operations = new Dictionary<int, OpState>();
        readonly Dictionary<int, string> faults = new Dictionary<int, string>();
        readonly int cardCount;
        readonly int stepMs;
        readonly int lastMs;
        readonly int holdRound;
        readonly string shape;
        Stopwatch triggerClock;
        long triggerDeadlineMs;

        public void SetTriggerDeadline(Stopwatch clock, long deadlineMilliseconds)
        {
            triggerClock = clock;
            triggerDeadlineMs = deadlineMilliseconds;
        }

        public SimulatedBackend(IList<CardInfo> cards, int stepMs, int lastMs, IList<string> faultArgs, int holdRound, string shape)
        {
            cardCount = cards.Count;
            this.stepMs = stepMs > 0 ? stepMs : 300;
            this.lastMs = lastMs;
            this.holdRound = holdRound;
            this.shape = shape ?? "";
            for (int i = 0; i < cards.Count; i++)
            {
                SimDevice device = new SimDevice();
                device.Id = cards[i].DeviceId;
                devices[device.Id] = device;
            }
            if (faultArgs == null)
            {
                return;
            }
            for (int i = 0; i < faultArgs.Count; i++)
            {
                string raw = faultArgs[i];
                int eq = raw.IndexOf('=');
                if (eq <= 0 || eq == raw.Length - 1)
                {
                    continue;
                }
                string kind = raw.Substring(eq + 1).Trim().ToLowerInvariant();
                if (kind != "config" && kind != "short" && kind != "never")
                {
                    continue;
                }
                string who = raw.Substring(0, eq).Trim();
                if (string.Equals(who, "all", StringComparison.OrdinalIgnoreCase))
                {
                    for (int card = 1; card <= cardCount; card++)
                    {
                        faults[card] = kind;
                    }
                }
                else
                {
                    int index;
                    if (int.TryParse(who, out index))
                    {
                        faults[index] = kind;
                    }
                }
            }
        }

        public TriggerGroup CreateGroup()
        {
            return new TriggerGroup();
        }

        public void CloseGroup(TriggerGroup group)
        {
            if (group == null)
            {
                return;
            }
            lock (group.Gate)
            {
                if (group.Triggered)
                {
                    return;
                }
                group.Closed = true;
                Monitor.PulseAll(group.Gate);
            }
        }

        public void StartOperation(SimOperation operation, Action<int, string> onState, Action<int, int, double[][]> onCompleted, Action<int, string> onFailed)
        {
            SimDevice device;
            lock (gate)
            {
                device = devices[operation.Card.DeviceId];
                OpState existing;
                if (operations.TryGetValue(operation.OperationId, out existing))
                {
                    if (existing.Cancelled)
                    {
                        return;
                    }
                    existing.ManualTrigger = operation.Role != "slave" && operation.Card.UsesSoftwareTrigger;
                    existing.Group = operation.Sync;
                    existing.CardIndex = operation.Card.Index;
                    existing.TotalPoints = operation.TotalPoints;
                    existing.PreTriggerPoints = operation.PreTriggerPoints;
                    existing.Channels = operation.Channels;
                }
                else
                {
                    OpState state = new OpState();
                    state.OperationId = operation.OperationId;
                    state.DeviceId = device.Id;
                    state.CardIndex = operation.Card.Index;
                    state.ManualTrigger = operation.Role != "slave" && operation.Card.UsesSoftwareTrigger;
                    state.Group = operation.Sync;
                    state.TotalPoints = operation.TotalPoints;
                    state.PreTriggerPoints = operation.PreTriggerPoints;
                    state.Channels = operation.Channels;
                    operations[operation.OperationId] = state;
                }
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                RunOperation(device, operation, onState, onCompleted, onFailed);
            });
        }

        public bool SendSoftwareTrigger(int operationId)
        {
            OpState state;
            lock (gate)
                if (!operations.TryGetValue(operationId, out state)) return false;
            lock (state)
            {
                if (!state.WaitingForSoftware || state.SoftwareTriggered || state.Cancelled || TriggerDeadlineReached())
                    return false;
                state.SoftwareTriggered = true;
                Monitor.PulseAll(state);
                return true;
            }
        }

        public void Cancel(int operationId)
        {
            OpState state = null;
            TriggerGroup group = null;
            lock (gate)
            {
                if (!operations.TryGetValue(operationId, out state))
                {
                    state = new OpState();
                    state.OperationId = operationId;
                    state.Cancelled = true;
                    operations[operationId] = state;
                }
                else
                {
                    lock (state) state.Cancelled = true;
                    group = state.Group;
                }
            }
            lock (state)
            {
                Monitor.PulseAll(state);
            }
            if (group != null)
            {
                lock (group.Gate)
                {
                    Monitor.PulseAll(group.Gate);
                }
            }
            if (state.CardIndex == 0 || state.Channels == null)
            {
                return;
            }
            int cardIndex = state.CardIndex;
            int points = state.TotalPoints;
            int pre = state.PreTriggerPoints;
            List<int> channels = state.Channels;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Thread.Sleep(900);
                int staleStamp = 888000 + cardIndex;
                double[][] stale = BuildSamples(channels, points, pre, staleStamp);
                Action<int, int, double[][]> handler = onLate;
                if (handler != null)
                {
                    handler(operationId, staleStamp, stale);
                }
            });
        }

        Action<int, int, double[][]> onLate;

        public void SetLateHandler(Action<int, int, double[][]> handler)
        {
            onLate = handler;
        }

        public string FormatStats()
        {
            lock (gate)
            {
                List<string> parts = new List<string>();
                foreach (KeyValuePair<string, SimDevice> pair in devices)
                {
                    SimDevice device = pair.Value;
                    parts.Add(device.Id + " 获取" + device.Acquired.ToString() + " 释放" + device.Released.ToString());
                }
                return string.Join(" | ", parts.ToArray());
            }
        }

        void RunOperation(SimDevice device, SimOperation operation, Action<int, string> onState, Action<int, int, double[][]> onCompleted, Action<int, string> onFailed)
        {
            Acquire(device, operation.OperationId);
            if (IsCancelled(operation.OperationId))
            {
                Release(device, operation.OperationId);
                onState(operation.OperationId, "cancelled");
                return;
            }
            string fault = FaultFor(operation.Card.Index);
            if (fault == "config")
            {
                if (operation.Role == "master")
                {
                    CloseGroup(operation.Sync);
                }
                Release(device, operation.OperationId);
                onFailed(operation.OperationId, "模拟配置被拒绝");
                return;
            }
            if (operation.Role == "slave")
            {
                onState(operation.OperationId, "waiting");
                if (!WaitGroup(operation.Sync, operation.OperationId))
                {
                    Release(device, operation.OperationId);
                    onState(operation.OperationId, "cancelled");
                    return;
                }
                FinishRead(device, operation, fault, onCompleted, onFailed);
                return;
            }
            bool manual = operation.Card.UsesSoftwareTrigger;
            if (manual)
            {
                OpState state;
                lock (gate) state = operations[operation.OperationId];
                lock (state) state.WaitingForSoftware = state.ManualTrigger && !state.Cancelled;
            }
            if (operation.Role == "master")
            {
                onState(operation.OperationId, "master-enabled");
                if (!Wait(operation.OperationId, DelayFor(operation, fault)))
                {
                    if (manual) CloseGroup(operation.Sync);
                    Release(device, operation.OperationId);
                    onState(operation.OperationId, "cancelled");
                    return;
                }
                if (fault == "short")
                {
                    CloseGroup(operation.Sync);
                    Release(device, operation.OperationId);
                    onFailed(operation.OperationId, "读取点数不足");
                    return;
                }
                if (!FireGroup(operation.Sync))
                {
                    Release(device, operation.OperationId);
                    onState(operation.OperationId, "cancelled");
                    return;
                }
                onState(operation.OperationId, "master-triggered");
                FinishRead(device, operation, "", onCompleted, onFailed);
                return;
            }
            onState(operation.OperationId, "waiting");
            int delay = DelayFor(operation, fault);
            if (!Wait(operation.OperationId, delay))
            {
                Release(device, operation.OperationId);
                onState(operation.OperationId, "cancelled");
                return;
            }
            FinishRead(device, operation, fault, onCompleted, onFailed);
        }

        void FinishRead(SimDevice device, SimOperation operation, string fault, Action<int, int, double[][]> onCompleted, Action<int, string> onFailed)
        {
            if (fault == "short")
            {
                Release(device, operation.OperationId);
                onFailed(operation.OperationId, "读取点数不足");
                return;
            }
            int stamp = operation.RoundNumber * 1000 + operation.Card.Index;
            double[][] samples = BuildSamples(operation.Channels, operation.TotalPoints, operation.PreTriggerPoints, stamp);
            Release(device, operation.OperationId);
            onCompleted(operation.OperationId, stamp, samples);
        }

        bool WaitGroup(TriggerGroup group, int operationId)
        {
            if (group == null)
            {
                return false;
            }
            while (true)
            {
                if (IsCancelled(operationId))
                {
                    return false;
                }
                bool triggered;
                lock (group.Gate)
                {
                    triggered = group.Triggered;
                    if (!group.Triggered && !group.Closed)
                    {
                        Monitor.Wait(group.Gate, 50);
                        continue;
                    }
                }
                if (IsCancelled(operationId))
                {
                    return false;
                }
                return triggered;
            }
        }

        bool FireGroup(TriggerGroup group)
        {
            if (group == null)
            {
                return false;
            }
            lock (group.Gate)
            {
                if (group.Closed || group.Triggered)
                {
                    return false;
                }
                group.Triggered = true;
                group.TriggerCount++;
                Monitor.PulseAll(group.Gate);
                return true;
            }
        }

        double[][] BuildSamples(List<int> channels, int count, int preTrigger, int stamp)
        {
            int width = channels == null ? 0 : channels.Count;
            if (shape == "flat" || shape == "zero")
            {
                double value = shape == "zero" ? 0 : 250;
                return ConstantSamples(width, count, value);
            }
            if (count == 1)
            {
                return PointSamples(channels);
            }
            if (IsKnownFixture(channels, count, preTrigger))
            {
                return KnownFixture();
            }
            double[][] samples = new double[width][];
            for (int c = 0; c < width; c++)
            {
                double[] column = new double[count];
                for (int i = 0; i < count; i++)
                {
                    double value = stamp + i;
                    if (i < preTrigger)
                    {
                        value = -value;
                    }
                    column[i] = value;
                }
                samples[c] = column;
            }
            return samples;
        }

        static bool IsKnownFixture(List<int> channels, int count, int preTrigger)
        {
            return count == 10 && preTrigger == 3 && channels != null && channels.Count == 2 && channels[0] == 0 && channels[1] == 2;
        }

        static double[][] KnownFixture()
        {
            double[] ch0 = new double[] { 250, 0, 10, 20, 30, 40, 50, 60, 70, 80 };
            double[] ch2 = new double[] { -125.5, 0, -10, -20, -30, -40, -50, -60, -70, -80 };
            return new double[][] { ch0, ch2 };
        }

        static double[][] ConstantSamples(int width, int count, double value)
        {
            double[][] samples = new double[width][];
            for (int c = 0; c < width; c++)
            {
                double[] column = new double[count];
                for (int i = 0; i < count; i++)
                {
                    column[i] = value;
                }
                samples[c] = column;
            }
            return samples;
        }

        static double[][] PointSamples(List<int> channels)
        {
            int width = channels == null ? 0 : channels.Count;
            double[][] samples = new double[width][];
            for (int c = 0; c < width; c++)
            {
                double value = 0;
                int channel = channels[c];
                if (channel == 0)
                {
                    value = 250;
                }
                else if (channel == 2)
                {
                    value = -125.5;
                }
                samples[c] = new double[] { value };
            }
            return samples;
        }

        int DelayFor(SimOperation operation, string fault)
        {
            if (fault == "never")
            {
                return -1;
            }
            if (holdRound > 0 && operation.RoundNumber >= holdRound && operation.Role != "master" && operation.Role != "slave")
            {
                return -1;
            }
            if (operation.Role == "master" || operation.Role == "single")
            {
                return stepMs;
            }
            bool lastOfFive = cardCount >= 5 && operation.Card.Index == cardCount;
            if (lastOfFive)
            {
                return lastMs > 0 ? lastMs : 20000;
            }
            return operation.Card.Index * stepMs;
        }

        string FaultFor(int cardIndex)
        {
            string kind;
            if (faults.TryGetValue(cardIndex, out kind))
            {
                return kind;
            }
            return "";
        }

        bool TriggerDeadlineReached()
        {
            return triggerClock != null && triggerDeadlineMs > 0 && triggerClock.ElapsedMilliseconds >= triggerDeadlineMs;
        }

        bool IsCancelled(int operationId)
        {
            lock (gate)
            {
                OpState state;
                if (!operations.TryGetValue(operationId, out state))
                {
                    return true;
                }
                return state.Cancelled;
            }
        }

        bool Wait(int operationId, int delayMs)
        {
            OpState state;
            lock (gate)
            {
                state = operations[operationId];
            }
            lock (state)
            {
                if (state.Cancelled)
                {
                    return false;
                }
                if (state.ManualTrigger)
                {
                    while (!state.SoftwareTriggered && !state.Cancelled && !TriggerDeadlineReached())
                        Monitor.Wait(state, 50);
                    state.WaitingForSoftware = false;
                    return state.SoftwareTriggered && !state.Cancelled;
                }
                if (delayMs < 0)
                {
                    while (!state.Cancelled && !TriggerDeadlineReached())
                    {
                        Monitor.Wait(state, 50);
                    }
                    return false;
                }
                int left = delayMs;
                while (left > 0 && !state.Cancelled && !TriggerDeadlineReached())
                {
                    int slice = left > 50 ? 50 : left;
                    Monitor.Wait(state, slice);
                    left -= slice;
                }
                return !state.Cancelled && !TriggerDeadlineReached();
            }
        }

        void Acquire(SimDevice device, int operationId)
        {
            lock (device)
            {
                while (device.Busy)
                {
                    Monitor.Wait(device);
                }
                device.Busy = true;
                device.HeldOperation = operationId;
                device.Acquired++;
            }
        }

        void Release(SimDevice device, int operationId)
        {
            lock (device)
            {
                if (!device.Busy || device.HeldOperation != operationId)
                {
                    return;
                }
                device.Busy = false;
                device.HeldOperation = 0;
                device.Released++;
                Monitor.PulseAll(device);
            }
        }

        sealed class SimDevice
        {
            public string Id;
            public bool Busy;
            public int HeldOperation;
            public int Acquired;
            public int Released;
        }

        sealed class OpState
        {
            public int OperationId;
            public string DeviceId;
            public int CardIndex;
            public int TotalPoints;
            public int PreTriggerPoints;
            public List<int> Channels;
            public TriggerGroup Group;
            public bool Cancelled;
            public bool ManualTrigger;
            public bool WaitingForSoftware;
            public bool SoftwareTriggered;
        }
    }
}
