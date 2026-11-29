using System;
using System.Collections.Generic;

namespace ArtCapture
{
    static class CardRanges
    {
        public const string OneVolt = "±1 V";
        public const string FiveVolts = "±5 V";
        public const string TenVolts = "±10 V";

        static readonly string[] standard = { OneVolt, FiveVolts };
        static readonly string[] wide = { OneVolt, TenVolts };
        static readonly string[] unknown = new string[0];

        public static double FullScaleMillivolts(string range)
        {
            return range == OneVolt ? 1000 : range == FiveVolts ? 5000 : range == TenVolts ? 10000 : 0;
        }

        public static string[] ForModel(string model)
        {
            if (model == "PXIe8586-D0") return wide;
            if (model == "PXIe8586") return standard;
            return unknown;
        }

        public static bool TryGetSdkCode(string model, string range, out int code)
        {
            code = -1;
            if (Array.IndexOf(ForModel(model), range) < 0) return false;

            // ART_SCOPE.h defines these bipolar input ranges by their peak-to-peak span.
            switch (range)
            {
                case OneVolt: code = 2; break;   // ARTSCOPE_RANGE_2Vpp
                case FiveVolts: code = 1; break;  // ARTSCOPE_RANGE_10Vpp
                case TenVolts: code = 0; break;   // ARTSCOPE_RANGE_20Vpp
                default: return false;
            }
            return true;
        }
    }

    sealed class CardInfo
    {
        public int Index;
        public string Model;
        public string DeviceId;
        public string SlotLabel;
        public int PhysicalSlot;
        public bool ManualSlot;
        public string ResourceName;
        public string DiscoveryIssue;
        public string[] Ranges { get { return CardRanges.ForModel(Model); } }
    }

    sealed class AppSession
    {
        public LaunchRequest Request;
        public bool Simulated;
        public string WindowTitle;
        public string BannerTitle;
        public string BannerBody;
        public string ControlBoard;
        public List<CardInfo> Cards = new List<CardInfo>();
        public ProbeResult Probe;
        public IArtScope Scope;
        public int ExitCode;

        public static AppSession Create(LaunchRequest request)
        {
            AppSession session = new AppSession();
            session.Request = request;
            if (request.Simulate)
            {
                session.Simulated = true;
                session.Cards = CreateSimulated(request.Cards);
                session.BannerTitle = "模拟 · " + request.Cards.ToString() + " 张卡";
                session.BannerBody = "当前为模拟设备，不是硬件发现结果。共 " + request.Cards.ToString()
                    + " 张采集卡，每张卡持续标注“模拟”。当前只显示设置页。";
                session.ControlBoard = "控制板 PXIe-76K3：模拟数据未包含控制板。";
                session.WindowTitle = "四／五卡数据采集 — 模拟 · " + request.Cards.ToString() + " 张卡";
            }
            else
            {
                session.Simulated = false;
                session.Probe = DeviceProbe.Probe();
                session.Scope = NativeArtScope.TryLoad();
                session.BannerTitle = session.Scope.LibraryLoaded ? "正在检测采集卡" : "设备接口待接入";
                session.BannerBody = session.Probe.Summary;
                session.ControlBoard = "控制板型号请在机箱或 ArtDMC 中核对。" + ArtScopeVersion.Line();
                session.WindowTitle = "四／五卡数据采集";
            }
            return session;
        }

        static List<CardInfo> CreateSimulated(int count)
        {
            List<CardInfo> cards = new List<CardInfo>();
            for (int i = 0; i < count; i++)
            {
                bool standard = (i % 2) == 0;
                CardInfo card = new CardInfo();
                card.Index = i + 1;
                if (standard)
                {
                    int serial = (i / 2) + 1;
                    card.Model = "PXIe8586";
                    card.DeviceId = "SIM-8586-" + serial.ToString();
                }
                else
                {
                    int serial = (i / 2) + 1;
                    card.Model = "PXIe8586-D0";
                    card.DeviceId = "SIM-8586D0-" + serial.ToString();
                }
                card.SlotLabel = "模拟槽" + card.Index.ToString();
                cards.Add(card);
            }
            return cards;
        }
    }
}
