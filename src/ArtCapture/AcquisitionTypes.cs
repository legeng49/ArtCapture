using System;
using System.Collections.Generic;

namespace ArtCapture
{
    sealed class FrozenCard
    {
        public int Index;
        public string DeviceId;
        public string Model;
        public string SlotLabel;
        public string ResourceName;
        public string Range;
        public string Trigger;
        public int Channel;
        public double ThresholdMillivolts;
        public string Edge;
    }

    sealed class FrozenRound
    {
        public int Mode;
        public int MasterIndex;
        public int SampleRateHertz;
        public int TotalPoints;
        public int PreTriggerPoints;
        public int TriggerWaitSeconds;
        public System.Diagnostics.Stopwatch TriggerClock;
        public long TriggerDeadlineMilliseconds;
        public List<int> Channels = new List<int>();
        public List<FrozenCard> Cards = new List<FrozenCard>();
    }

    sealed class StoredRecord
    {
        public string ModeName,TriggerSource;
        public int RoundNumber;
        public int CardIndex;
        public string DeviceId;
        public string Model;
        public string SlotLabel;
        public int Stamp;
        public int SampleCount;
        public int SampleRateHertz;
        public int TotalPoints;
        public int PreTriggerPoints;
        public List<int> Channels = new List<int>();
        public string Unit;
        public string Range;
        public double ThresholdMillivolts;
        public string Trigger;
        public string Edge;
        public double[][] Samples;
    }

    sealed class TriggerGroup
    {
        public readonly object Gate = new object();
        public bool Triggered;
        public bool Closed;
        public int TriggerCount;
    }
}
