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
        int ConfigureTriggerSoftware(IntPtr handle, int autoTrigger);
        int SendSoftwareTrigger(IntPtr handle);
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
}
