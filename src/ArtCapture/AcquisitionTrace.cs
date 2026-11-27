using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Threading;

namespace ArtCapture
{
    // The native readers inherit their acquisition worker's execution context.
    sealed class AcquisitionTrace : IDisposable
    {
        static readonly AsyncLocal<AcquisitionTrace> active = new AsyncLocal<AcquisitionTrace>();
        public static AcquisitionTrace Current { get { return active.Value; } }

        readonly object gate = new object();
        readonly Dictionary<string, string> previous = new Dictionary<string, string>();
        readonly Stopwatch clock = Stopwatch.StartNew();
        StreamWriter writer;
        public string Location { get; private set; }
        internal static volatile string LastDirectory;

        internal static AcquisitionTrace OpenReport(string prefix, NativeArtScope scope)
        {
            var trace = new AcquisitionTrace();
            string file = prefix + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt";
            if (!trace.Open(AppDomain.CurrentDomain.BaseDirectory, file))
                trace.Open(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArtCapture"), file);
            trace.Line("ArtCapture " + typeof(AcquisitionTrace).Assembly.GetName().Version + " " +
                (Environment.Is64BitProcess ? "x64" : "x86") + (scope == null ? "" : "  SDK=" + scope.LoadedPath + "  version=" + DriverVersions.LibraryFile(scope.LoadedPath)));
            return trace;
        }

        public static AcquisitionTrace Start(NativeArtScope scope, FrozenRound round)
        {
            var trace = OpenReport("capture", scope);
            active.Value = trace;
            trace.Line("mode=" + (round.Mode == 2 ? "master/slave" : round.Mode == 1 ? "single" : "independent") +
                " masterIndex=" + round.MasterIndex + " channels=" + string.Join(",", round.Channels) + " Hz=" + round.SampleRateHertz +
                " N=" + round.TotalPoints + " P=" + round.PreTriggerPoints + " waitSeconds=" + round.TriggerWaitSeconds);
            foreach (FrozenCard card in round.Cards)
                trace.Line("card=" + card.Index + " resource=" + card.ResourceName + " model=" + card.Model + " range=" + card.Range +
                    " trigger=" + card.Trigger + " CH=" + card.Channel + " edge=" + card.Edge + " level_mV=" + card.ThresholdMillivolts.ToString(CultureInfo.InvariantCulture));
            return trace;
        }

        bool Open(string root, string file)
        {
            try
            {
                string directory = Directory.CreateDirectory(Path.Combine(root, "AcquisitionLogs")).FullName;
                string path = Path.Combine(directory, file);
                writer = new StreamWriter(path, false, new UTF8Encoding(true)) { AutoFlush = true };
                Location = path;
                LastDirectory = directory;
                return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            return false;
        }

        public void Call(IntPtr handle, string name, int code, string detail)
        {
            string key = "handle=" + handle.ToInt64() + " ArtScope_" + name;
            string value = "code=" + code + " " + detail;
            lock (gate)
            {
                if (name == "AcquisitionStatus" || name == "FetchVoltage")
                {
                    string last;
                    if (previous.TryGetValue(key, out last) && last == value) return;
                    previous[key] = value;
                }
                Write(key + " " + value);
            }
        }

        void Write(string message)
        {
            if (writer == null) return;
            try { writer.WriteLine("+" + clock.ElapsedMilliseconds + " ms  " + message); }
            catch (IOException) { CloseWriter(); }
        }

        public void Line(string message) { lock (gate) Write(message); }

        void CloseWriter()
        {
            try { if (writer != null) writer.Dispose(); }
            catch (IOException) { }
            writer = null;
        }

        public void Dispose()
        {
            active.Value = null;
            lock (gate) CloseWriter();
        }
    }
}
