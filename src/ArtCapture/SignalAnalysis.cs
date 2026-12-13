using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ArtCapture
{
    enum AnalysisRange { After, Before, All, View, Custom }
    enum AnalysisWindow { Hann, BlackmanHarris, Rectangular }
    enum AnalysisFilter { Off, LowPass, HighPass, BandPass, Notch }

    sealed class AnalysisTrace
    {
        public StoredRecord Record;
        public int Channel, ViewFirst, ViewLast;
        bool inverted;
        double multiplier = 1.0;
        double[] transformedData;
        public double Multiplier { get { return multiplier; } }
        public double[] Data { get { return transformedData ?? Record.Samples[Record.Channels.IndexOf(Channel)]; } }
        internal string ChannelCaption { get { return WaveTrace.ChannelCaption(Channel, inverted, multiplier); } }
        internal void InvertForAnalysis()
        {
            ApplyTransformForAnalysis(true, multiplier);
        }
        internal void ApplyTransformForAnalysis(bool invert, double scale)
        {
            double nextMultiplier = WaveTrace.SanitizeMultiplier(scale);
            if (inverted == invert && Math.Abs(multiplier - nextMultiplier) <= 1e-12) return;
            inverted = invert;
            multiplier = nextMultiplier;
            if (!inverted && !WaveTrace.IsScaled(multiplier)) { transformedData = null; return; }
            var raw = Record.Samples[Record.Channels.IndexOf(Channel)];
            double factor = (inverted ? -1.0 : 1.0) * multiplier;
            transformedData = new double[raw.Length];
            for (int i = 0; i < raw.Length; i++) transformedData[i] = factor * raw[i];
        }
        public string Name { get { return "卡" + Record.CardIndex + "·" + ChannelCaption; } }
    }
    sealed class AnalysisOptions
    {
        public AnalysisRange Range = AnalysisRange.After;
        public AnalysisWindow Window = AnalysisWindow.Hann;
        public bool Welch = true, RemoveMean = true, Detrend = false;
        public int SpectrogramWindow = 0;
        public bool PreNoiseCompare, EnableDampedFit, EnableSpectrogram;
        public int Segment = 4096, First = 0, Last = 0;
        public double Threshold = 10, LowHz = 0, HighHz = 0;
        public AnalysisFilter Filter = AnalysisFilter.Off;
        public double Cut1 = 10000, Cut2 = 20000, Q = 12;
        public int NotchCount = 1;
        public double NotchHz = 0;
    }
    sealed class AnalysisPeak
    {
        public int Bin, Harmonic; // 1 = fundamental, 2..5 = harmonics, 0 = interference
        public double Hz, Amplitude, AboveFloor, Dbc;
        public string Kind { get { return Harmonic == 0 ? "噪声" : Harmonic == 1 ? "主频" : Harmonic + "次谐波"; } }
    }
    sealed class WaveStatistics
    {
        public double Mean, AcRms, Rms, Min, Max, Crest, Rise = double.NaN, Fall = double.NaN,
            Width = double.NaN, Duty = double.NaN, Overshoot = double.NaN;
        public int ClippedRun, AbsPeakIndex;
        public double AbsPeak, BaselineOffset, SignedIntegralMvUs, AbsAreaMvUs, EnergyMv2Us;
        public bool Clipped { get { return ClippedRun>=3 && Vpp>10; } }
        public double Vpp { get { return Max - Min; } }
    }
    sealed class SpectrogramResult
    {
        public int Frames, Bins, WindowLength, Hop, PeakSample;
        public double Df, MinDb, MaxDb, PeakHz, PeakDb;
        public int[] FrameCenters;
        public double[] Db;
        public string SourceName;
    }
    sealed class AnalysisSpectrum
    {
        public double[] Amplitude, Db, Floor, FloorAmplitude, BinPower;
        public double Df, Enbw, Snr, Sinad, Thd, NoiseRms, BroadbandRms, SignalRms, NarrowFraction;
        public int UsedPoints, Windows;
        public double LowPassCutoff, HighNoiseFraction;
        public AnalysisPeak Main, Noise;
        public AnalysisPeak[] Peaks;
    }
    struct BandMeasurement
    {
        public int BinCount;
        public double BandRms, PowerFraction, PeakHz, PeakAmplitude;
    }
    sealed class AnalysisResult
    {
        public AnalysisTrace Trace;
        public int First, Last;
        public AnalysisSpectrum Spectrum, Preview, PreNoise;
        public SpectrogramResult Spectrogram;
        public WaveStatistics Stats, FilterStats, ResidualStats;
        public double[] Filtered, Residual;
        public DampedFitResult Fit;
        public double Lag = double.NaN, Correlation = double.NaN, Phase = double.NaN, Ratio = double.NaN;
    }
    sealed class DampedFitResult
    {
        public const double ReliableRSquared = .9;
        public bool IsReliable { get { return !double.IsNaN(RSquared) && RSquared >= ReliableRSquared; } }
        public double FdHz, F0Hz, PeriodSec, AlphaPerSec, DecayTimeSec, DampingRatio, RSquared, RmseMv;
        public double NegativePeak=double.NaN, NegativeTime=double.NaN, PositivePeak=double.NaN, PositiveTime=double.NaN;
        public double[] FitCurve, BaselineCurve, FitResidual;
    }
    static class SignalAnalysis
    {
        internal const int Minimum = 16;
        static int NextPower(int n) { int p = 1; while (p < n) p <<= 1; return p; }
        public static double Db(double amplitude) { return 20 * Math.Log10(Math.Max(1e-15, amplitude)); }
        static double PowerDb(double num, double den)
        { return num <= 0 ? double.NaN : 10 * Math.Log10(num / Math.Max(1e-30, den)); }

        // In-place radix-2 transform, used exclusively on private scratch buffers.
        internal static void Fft(double[] re, double[] im, bool inverse, CancellationToken token)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                while ((j & bit) != 0) { j ^= bit; bit >>= 1; }
                j ^= bit;
                if (i < j) { double tmp = re[i]; re[i] = re[j]; re[j] = tmp; tmp = im[i]; im[i] = im[j]; im[j] = tmp; }
            }
            if (n < 2) return;
            var twiddleRe = new double[n >> 1];
            var twiddleIm = new double[n >> 1];
            for (int len = 2; len <= n; len <<= 1)
            {
                token.ThrowIfCancellationRequested();
                int half = len >> 1;
                double theta = (inverse ? 2 : -2) * Math.PI / len, wr = Math.Cos(theta), wi = Math.Sin(theta);
                double cr = 1, ci = 0;
                for (int m = 0; m < half; m++)
                {
                    if ((m & 63) == 0) { double angle = theta * m; cr = Math.Cos(angle); ci = Math.Sin(angle); }
                    twiddleRe[m] = cr; twiddleIm[m] = ci;
                    double nr = cr * wr - ci * wi; ci = ci * wr + cr * wi; cr = nr;
                }
                for (int start = 0; start < n; start += len)
                {
                    for (int m = 0; m < half; m++)
                    {
                        int j = start + m, k = j + half;
                        double tr = twiddleRe[m], ti = twiddleIm[m];
                        double ar = tr * re[k] - ti * im[k], ai = ti * re[k] + tr * im[k];
                        re[k] = re[j] - ar; im[k] = im[j] - ai;
                        re[j] += ar; im[j] += ai;
                    }
                }
            }
            if (inverse) for (int i = 0; i < n; i++) { re[i] /= n; im[i] /= n; }
        }

        internal static BandMeasurement MeasureBand(AnalysisSpectrum s,double lowHz,double highHz)
        {
            var result=new BandMeasurement{PeakHz=double.NaN,PeakAmplitude=double.NaN};
            if(s==null || s.BinPower==null || !(lowHz<=highHz))return result;
            double totalAc=0,bandAc=0,sum=0;
            for(int i=0;i<s.BinPower.Length;i++){
                double hz=i*s.Df,power=s.BinPower[i];
                if(i>0)totalAc+=power;
                if(hz<lowHz || hz>highHz)continue;
                sum+=power;
                if(i>0)bandAc+=power;
                if(result.BinCount==0 || s.Amplitude[i]>result.PeakAmplitude){
                    result.PeakHz=hz;result.PeakAmplitude=s.Amplitude[i];
                }
                result.BinCount++;
            }
            result.BandRms=Math.Sqrt(sum);
            result.PowerFraction=totalAc>0?100*bandAc/totalAc:0;
            return result;
        }

        internal static AnalysisSpectrum Spectrum(double[] x, int first, int count, double rate, AnalysisOptions o, CancellationToken token)
        {
            int n = Math.Min(count, o.Welch ? o.Segment : 131072);
            return ComputeSpectrum(x, first, count, rate, o, token, n, Math.Max(4096,NextPower(n)), false);
        }

        static double[] WindowWeights(int n,AnalysisWindow window,out double sum,out double squares,bool symmetric=false){
            var w=new double[n];sum=squares=0;
            for(int i=0;i<n;i++){
                double t=2*Math.PI*i/(symmetric?n-1:n);
                w[i]=window==AnalysisWindow.Rectangular?1:window==AnalysisWindow.Hann?.5-.5*Math.Cos(t):
                    .35875-.48829*Math.Cos(t)+.14128*Math.Cos(2*t)-.01168*Math.Cos(3*t);
                sum+=w[i];squares+=w[i]*w[i];
            }
            return w;
        }
        static void TransformFrame(double[] x,int start,double[] w,AnalysisOptions o,double[] re,double[] im,CancellationToken token,int weightStart=0,int validLength=-1){
            int n=validLength<0?w.Length:validLength;double mean=0,slope=0,center=(n-1)*.5;
            if(o.RemoveMean || o.Detrend){
                for(int i=0;i<n;i++){double v=x[start+i];mean+=v;if(o.Detrend)slope+=(i-center)*v;}
                mean/=n;slope/=n*((double)n*n-1)/12;
            }
            Array.Clear(im,0,im.Length);Array.Clear(re,n,re.Length-n);
            for(int i=0;i<n;i++)re[i]=(x[start+i]-mean-slope*(i-center))*w[weightStart+i];
            Fft(re,im,false,token);
        }
        internal static SpectrogramResult ComputeSpectrogram(double[] x,int first,int last,double rate,AnalysisOptions o,CancellationToken token){
            int count=last-first+1;
            if(count<32)return null;
            int window=count<128?Math.Min(32,count/2):Math.Min(1024,Math.Max(64,32*(count/64)));
            // Oversample the frequency grid of short frames; true resolution is set by window length.
            if(o.SpectrogramWindow>0)window=Math.Max(32,Math.Min(count,o.SpectrogramWindow));
            int fft=window>=1024?NextPower(window):Math.Min(1024,Math.Max(256,NextPower(window)*4));
            // Keep at least two thirds of the nominal window at either end. Shorter tapered
            // fragments can move a low-frequency peak when they contain less than a cycle.
            int margin=(window+5)/6,centerSpan=count-1-2*margin;
            int hop=Math.Max(1,(int)Math.Ceiling(centerSpan/140.0)),frames=1+centerSpan/hop,bins=fft/2+1;
            var s=new SpectrogramResult{WindowLength=window,Frames=frames,Bins=bins,Hop=hop,Df=rate/fft,
                FrameCenters=new int[frames],Db=new double[frames*bins],SourceName="原始",PeakDb=double.NegativeInfinity};
            double sum,squares;var w=WindowWeights(window,o.Window,out sum,out squares);
            var edgeWindows=new Dictionary<int, KeyValuePair<double[],double>>();
            var re=new double[fft];var im=new double[fft];double rootTwo=Math.Sqrt(2);
            for(int f=0;f<frames;f++){
                // Keep the event onset visible even when the low-frequency component needs a longer window.
                // At the edges only measured samples contribute to detrending and coherent gain.
                int center=first+margin+f*hop,windowStart=center-window/2;
                int start=Math.Max(first,windowStart),end=Math.Min(last+1,windowStart+window);
                int length=end-start;
                double gain=sum;
                var weights=w;
                if(length<window){
                    KeyValuePair<double[],double> edge;
                    if(!edgeWindows.TryGetValue(length,out edge)){
                        double localSum,localSquares;
                        var local=WindowWeights(length,o.Window,out localSum,out localSquares,true);
                        edge=new KeyValuePair<double[],double>(local,localSum);
                        edgeWindows.Add(length,edge);
                    }
                    weights=edge.Key;gain=edge.Value;
                }
                s.FrameCenters[f]=center;
                TransformFrame(x,start,weights,o,re,im,token);
                for(int k=0;k<bins;k++){
                    double rms=Math.Sqrt(re[k]*re[k]+im[k]*im[k])/gain*(k==0||k==bins-1?1:rootTwo);
                    double db=Db(rms);s.Db[f*bins+k]=db;
                    if(k>0 && db>s.PeakDb){s.PeakDb=db;s.PeakHz=k*s.Df;s.PeakSample=s.FrameCenters[f];}
                }
            }
            s.MaxDb=s.PeakDb;s.MinDb=s.MaxDb-80;
            return s;
        }
        static AnalysisSpectrum ComputeSpectrum(double[] x, int first, int count, double rate, AnalysisOptions o,
            CancellationToken token, int n, int fft, bool referenceOnly)
        {
            double sum,squares;
            var w=WindowWeights(n,o.Window,out sum,out squares);
            var re = new double[fft]; var im = new double[fft];

            int bins = fft/2 + 1;
            var power = new double[bins];
            var s = new AnalysisSpectrum { BinPower = power, Df = rate/fft, Enbw = rate*squares/(sum*sum),
                Amplitude = new double[bins], Db = new double[bins], Floor = new double[bins], FloorAmplitude = new double[bins] };
            for (int offset = 0; offset + n <= count; offset += Math.Max(1,n/2))
            {
                token.ThrowIfCancellationRequested();
                TransformFrame(x,first+offset,w,o,re,im,token);
                for(int k=0;k<bins;k++) power[k]+=re[k]*re[k]+im[k]*im[k];
                s.Windows++; s.UsedPoints = offset+n;
                if (!o.Welch) break;
            }

            for(int k=0;k<bins;k++)
            {
                double sides = k == 0 || k == bins-1 ? 1 : 2;
                double mag2 = power[k]/s.Windows;
                s.Amplitude[k] = sides*Math.Sqrt(mag2)/sum;
                s.Db[k] = Db(s.Amplitude[k]/Math.Sqrt(sides));
                power[k] = mag2*sides/(fft*squares); // one-sided PSD integrated over this bin (mV²)
            }
            if (referenceOnly) return s;
            // Sample the floor over the same physical bandwidth when zero padding interpolates bins.
            const int radius=15;
            int stride=Math.Max(1,fft/n);
            var sorted=new double[2*radius+1];
            for(int k=0;k<bins;k++)
            {
                if((k&2047)==0) token.ThrowIfCancellationRequested();
                int used=0;
                for(int j=-radius;j<=radius;j++){int idx=k+j*stride;if(idx>=0 && idx<bins)sorted[used++]=s.Db[idx];}
                Array.Sort(sorted,0,used);
                s.Floor[k]=(sorted[(used-1)/2]+sorted[used/2])*.5;
                s.FloorAmplitude[k]=Math.Pow(10,s.Floor[k]/20)*(k==0 || k==bins-1?1:Math.Sqrt(2));
            }
            var peaks=new List<AnalysisPeak>();
            int width=(int)Math.Ceiling((o.Window==AnalysisWindow.BlackmanHarris?4:o.Window==AnalysisWindow.Hann?2:1)*fft/(double)n);
            // Keep DC-window leakage in the energy integral, but exclude its main lobe from peak classification.
            for(int k=Math.Max(1,width+1);k<bins-1;k++)
            {
                if(s.Db[k]<=s.Db[k-1] || s.Db[k]<s.Db[k+1] || s.Db[k]-s.Floor[k]<o.Threshold || s.Amplitude[k]<1e-12) continue;
                double l=s.Db[k-1], m=s.Db[k], r=s.Db[k+1], shift=.5*(l-r)/(l-2*m+r);
                shift=Math.Max(-.5,Math.Min(.5,shift));
                double fitted=m-.25*(l-r)*shift;
                peaks.Add(new AnalysisPeak{Bin=k,Hz=(k+shift)*s.Df,Amplitude=Math.Sqrt(2)*Math.Pow(10,fitted/20),AboveFloor=fitted-s.Floor[k]});
            }
            var occupied=new bool[bins]; var separated=new List<AnalysisPeak>();
            foreach(var p in peaks.OrderByDescending(p=>p.Amplitude))
            {
                if(occupied[p.Bin])continue;
                separated.Add(p);
                for(int k=Math.Max(1,p.Bin-width);k<=Math.Min(bins-1,p.Bin+width);k++) occupied[k]=true;
            }
            s.Main=separated.FirstOrDefault(p=>p.Hz>=o.LowHz && (o.HighHz<=0 || p.Hz<=o.HighHz));
            if(s.Main!=null)
            {
                s.Main.Harmonic=1;
                for(int h=2;h<=5;h++){
                    var harmonic=separated.FirstOrDefault(p=>p.Harmonic==0 && Math.Abs(p.Hz-h*s.Main.Hz)<=Math.Max(1.5,width)*s.Df);
                    if(harmonic!=null) harmonic.Harmonic=h;
                }
            }
            var kind=new byte[bins];
            foreach(var p in separated.OrderBy(p=>p.Harmonic==1?2:p.Harmonic>1?1:0))
            {
                p.Dbc=s.Main==null?double.NaN:Db(p.Amplitude/s.Main.Amplitude);
                for(int k=Math.Max(1,p.Bin-width);k<=Math.Min(bins-1,p.Bin+width);k++)
                    kind[k]=(byte)(p.Harmonic==1?1:p.Harmonic>1?2:3);
            }
            double signal=0, distortion=0, narrow=0, background=0, highNoise=0;
            if (s.Main!=null) s.LowPassCutoff=Math.Min(.45*rate, Math.Max(3.5*s.Main.Hz,s.Main.Hz+4*s.Df));
            for(int k=1;k<bins;k++) {
                if (k*s.Df>s.LowPassCutoff && kind[k]!=1 && kind[k]!=2) highNoise+=power[k];
                switch(kind[k]){case 1:signal+=power[k];break;case 2:distortion+=power[k];break;case 3:narrow+=power[k];break;default:background+=power[k];break;}
            }
            double noise=narrow+background;
            s.HighNoiseFraction=noise>0?highNoise/noise:0;
            s.Snr=PowerDb(signal,noise); s.Sinad=PowerDb(signal,noise+distortion);
            s.Thd=signal>0?100*Math.Sqrt(distortion/signal):double.NaN;
            s.NoiseRms=Math.Sqrt(noise); s.BroadbandRms=Math.Sqrt(background);
            s.SignalRms=Math.Sqrt(signal); s.NarrowFraction=noise>0?narrow/noise:0;
            s.Noise=separated.FirstOrDefault(p=>p.Harmonic==0);
            s.Peaks=separated.Where(p=>p.Harmonic>0).OrderBy(p=>p.Harmonic).Concat(separated.Where(p=>p.Harmonic==0).Take(12)).ToArray();
            return s;
        }

        internal static WaveStatistics Measure(double[] x,int first,int n,double rate,CancellationToken token)
        {
            return MeasurePulse(x,first,n,rate,token,0);
        }
        static WaveStatistics MeasurePulse(double[] x,int first,int n,double rate,CancellationToken token,int preTriggerPoints,double fullScaleMv=0){
            var s=new WaveStatistics{Min=x[first],Max=x[first],AbsPeakIndex=first};
            int baselineStart=preTriggerPoints>=16?0:first;
            int baselineCount=preTriggerPoints>=16?Math.Min(x.Length,Math.Min(256,preTriggerPoints)):Math.Min(n,Math.Max(4,Math.Min(32,n/20)));
            for(int i=0;i<baselineCount;i++)s.BaselineOffset+=x[baselineStart+i];
            s.BaselineOffset/=baselineCount;
            // Trapezoidal quadrature: endpoint weights are one half, interior weights one.
            double dtUs=1e6/rate;
            double m2=0;
            for(int i=0;i<n;i++){
                if((i&16383)==0)token.ThrowIfCancellationRequested();
                double v=x[first+i], d=v-s.Mean; s.Mean+=d/(i+1); m2+=d*(v-s.Mean);
                s.Min=Math.Min(s.Min,v); s.Max=Math.Max(s.Max,v);
                if(Math.Abs(v)>s.AbsPeak){s.AbsPeak=Math.Abs(v);s.AbsPeakIndex=first+i;}
                double offset=v-s.BaselineOffset,weight=(i==0 || i==n-1)?.5:1;
                s.SignedIntegralMvUs+=weight*offset;s.AbsAreaMvUs+=weight*Math.Abs(offset);s.EnergyMv2Us+=weight*offset*offset;
            }
            s.SignedIntegralMvUs*=dtUs;s.AbsAreaMvUs*=dtUs;s.EnergyMv2Us*=dtUs;
            s.AcRms=Math.Sqrt(Math.Max(0,m2/n)); s.Rms=Math.Sqrt(s.AcRms*s.AcRms+s.Mean*s.Mean);
            s.Crest=s.Rms>0?Math.Max(Math.Abs(s.Min),Math.Abs(s.Max))/s.Rms:double.NaN;
            if(s.Vpp<=0)return s;
            int lowRun=0,highRun=0;double tolerance=fullScaleMv>0?fullScaleMv/2048:1e-6;
            double lower=fullScaleMv>0?-fullScaleMv:s.Min, upper=fullScaleMv>0?fullScaleMv:s.Max;
            for(int i=first;i<first+n;i++){
                lowRun=x[i]-lower<=tolerance?lowRun+1:0;
                highRun=upper-x[i]<=tolerance?highRun+1:0;
                s.ClippedRun=Math.Max(s.ClippedRun,Math.Max(lowRun,highRun));
            }
            // Estimate plateau levels from a bounded, evenly spaced sample; reject continuous/non-bimodal signals.
            int m=Math.Min(8192,n); var levels=new double[m];
            for(int j=0;j<m;j++)levels[j]=x[first+(int)((long)j*(n-1)/(m-1))];
            Array.Sort(levels);
            double low=levels[m/20], high=levels[m-1-m/20], span=high-low;
            if(span<=0 || levels.Count(v=>Math.Abs(v-low)<.08*span || Math.Abs(v-high)<.08*span)<.75*m)return s;
            double r10=double.NaN,r50=double.NaN,f90=double.NaN,prevRise=double.NaN,period=double.NaN;
            for(int i=1;i<n;i++){
                double a=(x[first+i-1]-low)/span,b=(x[first+i]-low)/span;
                if(a<.1 && b>=.1)r10=i-1+(.1-a)/(b-a);
                if(a<.5 && b>=.5){r50=i-1+(.5-a)/(b-a);if(!double.IsNaN(prevRise)&&double.IsNaN(period))period=r50-prevRise;prevRise=r50;}
                if(a<.9 && b>=.9 && !double.IsNaN(r10) && double.IsNaN(s.Rise))s.Rise=(i-1+(.9-a)/(b-a)-r10)/rate;
                if(a>.9 && b<=.9)f90=i-1+(.9-a)/(b-a);
                if(a>.5 && b<=.5 && !double.IsNaN(r50) && double.IsNaN(s.Width))s.Width=(i-1+(.5-a)/(b-a)-r50)/rate;
                if(a>.1 && b<=.1 && !double.IsNaN(f90) && double.IsNaN(s.Fall))s.Fall=(i-1+(.1-a)/(b-a)-f90)/rate;
            }
            if(!double.IsNaN(s.Width)){s.Overshoot=100*Math.Max(0,s.Max-high)/span;if(period>0)s.Duty=100*s.Width*rate/period;}
            return s;
        }
        internal static AnalysisResult[] Run(AnalysisTrace[] traces,AnalysisTrace primary,AnalysisOptions o,CancellationToken token)
        {
            if(traces.Length==0 || !traces.Contains(primary))throw new ArgumentException("请选择主通道。");
            if(traces.Any(t=>t.Record.SampleRateHertz!=primary.Record.SampleRateHertz) || primary.Record.SampleRateHertz<=0)
                throw new ArgumentException("叠加及互相关需要相同的有效采样频率。");
            int lo=int.MinValue,hi=int.MaxValue;
            foreach(var t in traces){
                int p=t.Record.PreTriggerPoints,n=t.Data.Length;
                int a=0,b=n-1;
                switch(o.Range){
                    case AnalysisRange.After:a=p;break;
                    case AnalysisRange.Before:b=p-1;break;
                    case AnalysisRange.View:a=t.ViewFirst;b=t.ViewLast;break;
                    case AnalysisRange.Custom:a=o.First-primary.Record.PreTriggerPoints+p;b=o.Last-primary.Record.PreTriggerPoints+p;break;
                }
                lo=Math.Max(lo,Math.Max(0,a)-p);hi=Math.Min(hi,Math.Min(b,n-1)-p);
            }
            int count=hi-lo+1;
            if(count<Minimum)throw new ArgumentException("所选通道的公共区间至少需要 "+Minimum+" 点。");
            if(o.HighHz>0 && o.HighHz<o.LowHz)throw new ArgumentException("主频搜索上限应大于等于下限。");
            var results=new AnalysisResult[traces.Length];
            var opts=new ParallelOptions{CancellationToken=token,MaxDegreeOfParallelism=Math.Min(4,Environment.ProcessorCount)};
            Parallel.For(0,traces.Length,opts,i=>{
                var t=traces[i];int first=lo+t.Record.PreTriggerPoints;
                results[i]=new AnalysisResult{Trace=t,First=first,Last=first+count-1,
                    Stats=MeasurePulse(t.Data,first,count,t.Record.SampleRateHertz,token,t.Record.PreTriggerPoints,CardRanges.FullScaleMillivolts(t.Record.Range)*t.Multiplier),
                    Spectrum=Spectrum(t.Data,first,count,t.Record.SampleRateHertz,o,token)};
            });
            var main=results[Array.IndexOf(traces,primary)];
            int pre=Math.Min(primary.Record.PreTriggerPoints,primary.Data.Length);
            if (o.PreNoiseCompare && pre>=64) {
                int windowLength=Math.Min(count,o.Welch?o.Segment:131072);
                int fft=2*(main.Spectrum.Db.Length-1);
                main.PreNoise=ComputeSpectrum(primary.Data,0,pre,primary.Record.SampleRateHertz,o,token,
                    Math.Min(windowLength,pre),fft,true);
            }
            main.Lag=0;main.Correlation=main.Stats.AcRms>0?1:double.NaN;
            main.Phase=main.Spectrum.Main==null?double.NaN:0;main.Ratio=main.Spectrum.Main==null?double.NaN:1;
            var peers=results.Where(r=>r!=main).ToArray();
            if(peers.Length>0 && main.Stats.AcRms>1e-14){
                var prep=PrepareCompare(main,token);
                if(peers.Length==1){token.ThrowIfCancellationRequested();ComparePrepared(main,prep,peers[0],token);}
                else Parallel.For(0,peers.Length,opts,i=>ComparePrepared(main,prep,peers[i],token));
            }
            if(o.Filter!=AnalysisFilter.Off) Preview(main,o,token);
            if(o.EnableSpectrogram){
                main.Spectrogram=ComputeSpectrogram(main.Filtered??primary.Data,main.First,main.Last,primary.Record.SampleRateHertz,o,token);
                if(main.Spectrogram!=null && main.Filtered!=null)main.Spectrogram.SourceName="滤波后";
            }
            if(o.EnableDampedFit)Parallel.For(0,results.Length,opts,i=>{
                var row=results[i];
                var filtered=row==main?main.Filtered:o.Filter==AnalysisFilter.Off?null:FilteredCopy(row,o,token);
                row.Fit=FitDampedSine(row.Trace.Data,filtered,row.First,row.Last,row.Trace.Record.SampleRateHertz,token);
            });
            return results;
        }
        internal static int[] LocateBurst(double[] x,double rate)
        {
            return LocateBurst(x,rate,0,x==null?-1:x.Length-1,200e-6);
        }

        internal static int[] LocateBurst(double[] x,double rate,int searchStart,int searchEnd,double maxWindowSec)
        {
            if(x==null || !(rate>0))return null;
            int origin=Math.Max(0,searchStart),length=Math.Min(searchEnd,x.Length-1)-origin+1;
            if(length<32)return null;
            // Median of three within the search interval; samples outside cannot influence onset.
            var smooth=new double[length];
            for(int j=1;j<length-1;j++){
                int i=origin+j;
                smooth[j]=Math.Max(Math.Min(x[i-1],x[i]),Math.Min(Math.Max(x[i-1],x[i]),x[i+1]));
            }
            smooth[0]=smooth[1];smooth[length-1]=smooth[length-2];
            x=smooth;
            int prefix=Math.Min(64,Math.Max(4,x.Length/16));
            double mean=0,m2=0,min=x[0],max=x[0];
            for(int i=0;i<x.Length;i++){
                if(i<prefix){double d=x[i]-mean;mean+=d/(i+1);m2+=d*(x[i]-mean);}
                min=Math.Min(min,x[i]);max=Math.Max(max,x[i]);
            }
            double span=max-min,noise=12*Math.Sqrt(m2/prefix);
            if(span<=1e-12)return null;
            double threshold=noise>0?Math.Min(.08*span,noise):.08*span;
            // With a nearly silent pretrigger, disregard changes at numerical noise level.
            threshold=Math.Max(.005*span,threshold);
            for(int i=1;i<x.Length;i++)if(Math.Abs(x[i]-x[i-1])>=threshold){
                int first=i+Math.Min((int)Math.Round(.4e-6*rate),(x.Length-i)/20);
                int count=x.Length-first;
                if(maxWindowSec>0)count=(int)Math.Min(count,Math.Round(maxWindowSec*rate));
                if(count<32)return null;
                // Estimate period from alternating prominent extrema. Local peak-to-peak
                // amplitude is insensitive to DC and can follow the decay through zero crossings.
                int extreme=first, direction=0;
                var extrema=new List<int>();
                for(int j=first+1;j<first+count && extrema.Count<24;j++){
                    double change=x[j]-x[extreme];
                    if((direction>=0 && change>=0)||(direction<=0 && change<=0)){
                        if(direction==0 && Math.Abs(change)<.03*span)continue;
                        if(direction==0)direction=Math.Sign(change);
                        extreme=j;
                    }else if(Math.Abs(change)>.045*span){
                        extrema.Add(extreme);direction=-direction;extreme=j;
                    }
                }
                var periods=Enumerable.Range(2,Math.Max(0,extrema.Count-2))
                    .Select(j=>extrema[j]-extrema[j-2]).OrderBy(v=>v).ToArray();
                // Ignore switching-ring extrema that are too close to be a discharge cycle.
                var dischargePeriods=periods.Where(p=>p>=rate/1e6).ToArray();
                int period=dischargePeriods.Length>0?dischargePeriods[dischargePeriods.Length/2]:Math.Max(4,count/4);
                int block=Math.Max(4,period/2),step=Math.Max(1,block/4),quiet=0;
                double peak=0;
                for(int j=0;j+block<=count;j+=step){
                    double low=x[first+j],high=low;
                    for(int k=1;k<block;k++){double v=x[first+j+k];low=Math.Min(low,v);high=Math.Max(high,v);}
                    double envelope=high-low;
                    peak=Math.Max(peak,envelope);
                    quiet=envelope<peak*.12?quiet+step:0;
                    if(quiet>=block && j>=3*period)
                        return new[]{origin+first,origin+first+Math.Min(count-1,Math.Max(31,j))};
                }
                return new[]{origin+first,origin+first+count-1};
            }
            return null;
        }

        // Variable projection: frequency and decay are nonlinear; solve the remaining four
        // coefficients at every trial. Normalized time keeps the baseline column well scaled.
        internal static DampedFitResult FitDampedSine(double[] raw,double[] filtered,int first,int last,double sampleRate,CancellationToken token)
        {
            if(raw==null || first<0 || last>=raw.Length || last-first<15 || !(sampleRate>0) ||
               (filtered!=null && filtered.Length!=raw.Length))return null;
            double[] data=filtered??raw;
            int count=last-first+1;
            int used=Math.Min(count,131072),fft=Math.Max(4096,NextPower(used));
            var spec=ComputeSpectrum(data,first,used,sampleRate,new AnalysisOptions{Welch=false,Detrend=true,Window=AnalysisWindow.Hann},token,used,fft,true);
            int guard=(int)Math.Ceiling(2.0*fft/used);
            var peaks=Enumerable.Range(guard+1,Math.Max(0,spec.Amplitude.Length-guard-2))
                .Where(j=>spec.Amplitude[j]>=spec.Amplitude[j-1] && spec.Amplitude[j]>spec.Amplitude[j+1])
                .OrderByDescending(j=>spec.Amplitude[j]).ToArray();
            var seeds=new List<int>();
            foreach(int peak in peaks){
                if(seeds.All(j=>Math.Abs(j-peak)>guard))seeds.Add(peak);
                if(seeds.Count==4)break;
            }
            int lowPeak=peaks.FirstOrDefault(j=>j*spec.Df<=.15*sampleRate);
            if(lowPeak>0 && !seeds.Contains(lowPeak)){
                if(seeds.Count==4)seeds.RemoveAt(3);
                seeds.Add(lowPeak);
            }
            double fMax=seeds.Count==0?sampleRate/count:seeds.Max()*spec.Df;
            int stride=Math.Min(Math.Max(1,(count-1)/15),Math.Max(1,(int)Math.Floor(sampleRate/(8*Math.Max(1,fMax)))));
            int fullCount=1+(count-1)/stride;
            // First differences remove DC. Subtract their mean to remove a linear baseline.
            double slope=(data[first+(fullCount-1)*stride]-data[first])/(fullCount-1);
            double acEnergy=0;
            for(int j=1;j<fullCount;j++){
                if((j&8191)==0)token.ThrowIfCancellationRequested();
                int i=first+j*stride;
                double d=data[i]-data[i-stride]-slope;acEnergy+=d*d;
            }
            if(acEnergy<=0)return null;
            int half=1;double cumulative=0;
            for(;half<fullCount-1;half++){
                if((half&8191)==0)token.ThrowIfCancellationRequested();
                int i=first+half*stride;double d=data[i]-data[i-stride]-slope;
                cumulative+=d*d;if(cumulative>=acEnergy*.5)break;
            }
            // An exponential has half its energy within tau*ln(2)/2. Retain the
            // high-energy region at the physical grid spacing; never stretch the grid.
            int n=(int)Math.Min(fullCount,Math.Min(32768,Math.Max(512L,24L*half)));
            double duration=(n-1)*stride/sampleRate;
            var u=new double[n];var y=new double[n];var weights=new double[n];
            double mean=0,maxAbs=0;
            for(int j=0;j<n;j++){
                u[j]=j/(double)(n-1);y[j]=data[first+j*stride];mean+=y[j];
                maxAbs=Math.Max(maxAbs,Math.Abs(y[j]));weights[j]=1;
            }
            mean/=n;double energy=y.Sum(v=>(v-mean)*(v-mean));
            if(energy<=1e-24*Math.Max(1,maxAbs*maxAbs)*n)return null;
            if(filtered!=null){
                double scale=energy/n*.01;
                for(int j=0;j<n;j++){
                    int center=first+j*stride,a=Math.Max(first,center-2),b=Math.Min(last,center+2);
                    double sum=0;for(int i=a;i<=b;i++){double d=raw[i]-filtered[i];sum+=d*d;}
                    weights[j]=scale/(scale+sum/(b-a+1));
                }
            }
            double early=0,late=0;
            for(int i=0;i<n/3;i++){early+=Math.Pow(y[i]-mean,2);late+=Math.Pow(y[n-1-i]-mean,2);}
            double env=Math.Max(.02,Math.Min(12,.75*Math.Log((early+1e-30)/(late+1e-30))));
            double best=double.PositiveInfinity,cycles=0,decay=0;
            double[] coeff=null;
            Action<double,double> trial=(f,a)=>{
                if(f<.35 || f>=(n-1)*.49 || a<=0 || a>Math.Max(80,.25*duration*sampleRate))return;
                token.ThrowIfCancellationRequested();
                double[] beta;double err=ProjectDamped(u,y,weights,f,a,out beta);
                if(err<best){best=err;cycles=f;decay=a;coeff=beta;}
            };
            foreach(int peak in seeds)
                foreach(double a in new[]{.1,env,3.0,10.0,.5*Math.Log(2)*(n-1)/half})trial(peak*spec.Df*duration,a);
            // A fractional-cycle pulse may have no oscillatory maximum outside the DC lobe.
            foreach(double f in new[]{.35,.7,1.25})trial(f,env);
            if(coeff==null)return null;
            double df=Math.Min(.5,Math.Max(.05,cycles*.12)),da=Math.Max(.3,decay*.45);
            for(int iter=0;iter<65 && (df>1e-6 || da>1e-5);iter++){
                double f=cycles,a=decay;
                trial(f-df,a);trial(f+df,a);trial(f,a-da);trial(f,a+da);
                if(cycles==f && decay==a){df*=.5;da*=.5;}
            }
            if(fullCount>n){
                int finalCount=Math.Min(fullCount,262144);
                Array.Resize(ref u,finalCount);Array.Resize(ref y,finalCount);Array.Resize(ref weights,finalCount);
                for(int j=n;j<finalCount;j++){
                    if((j&8191)==0)token.ThrowIfCancellationRequested();
                    u[j]=j/(double)(n-1);y[j]=data[first+j*stride];weights[j]=1;
                }
                best=double.PositiveInfinity;trial(cycles,decay);
                if(finalCount>n && n==32768){
                    df=Math.Min(.05,cycles*.001);da=decay*.01;
                    for(int i=0;i<8;i++){
                        double f=cycles,a=decay;
                        trial(f-df,a);trial(f+df,a);trial(f,a-da);trial(f,a+da);
                        df*=.5;da*=.5;
                    }
                }
            }
            var result=new DampedFitResult{FdHz=cycles/duration,AlphaPerSec=decay/duration,
                FitCurve=new double[raw.Length],BaselineCurve=new double[raw.Length],FitResidual=new double[raw.Length]};
            double w=2*Math.PI*result.FdHz,alpha=result.AlphaPerSec;
            result.F0Hz=Math.Sqrt(w*w+alpha*alpha)/(2*Math.PI);
            result.DecayTimeSec=1/alpha;result.PeriodSec=1/result.FdHz;result.DampingRatio=alpha/(2*Math.PI*result.F0Hz);
            double error=0,avg=0,m2=0;
            double attenuation=Math.Exp(-alpha/sampleRate),stepCos=attenuation*Math.Cos(w/sampleRate),
                stepSin=attenuation*Math.Sin(w/sampleRate),cosine=0,sine=0;
            for(int i=0;i<raw.Length;i++){
                if((i&8191)==0)token.ThrowIfCancellationRequested();
                if(i<first){result.FitCurve[i]=result.BaselineCurve[i]=result.FitResidual[i]=double.NaN;continue;}
                double t=(i-first)/sampleRate,b=coeff[2]+coeff[3]*t/duration;
                result.BaselineCurve[i]=b;
                if(((i-first)&255)==0){
                    double envelope=Math.Exp(-alpha*t);
                    cosine=envelope*Math.Cos(w*t);sine=envelope*Math.Sin(w*t);
                }else{
                    double next=cosine*stepCos-sine*stepSin;sine=sine*stepCos+cosine*stepSin;cosine=next;
                }
                double value=b+coeff[0]*cosine+coeff[1]*sine;
                result.FitCurve[i]=value;
                result.FitResidual[i]=data[i]-value;
                if(i<=last){double d=data[i]-avg;avg+=d/(i-first+1);m2+=d*(data[i]-avg);error+=(data[i]-value)*(data[i]-value);}
            }
            result.RSquared=m2>0?1-error/m2:double.NaN;result.RmseMv=Math.Sqrt(error/count);
            if(double.IsNaN(result.RSquared) || double.IsInfinity(result.RSquared) || result.RSquared < -1)return null;
            double phase=Math.Atan2(coeff[1],coeff[0])-Math.Atan(alpha/w);
            for(int j=(int)Math.Ceiling(-phase/Math.PI);j<5;j++){
                double t=(phase+j*Math.PI)/w;if(t>(count-1)/sampleRate)break;
                double peak=Math.Exp(-alpha*t)*(coeff[0]*Math.Cos(w*t)+coeff[1]*Math.Sin(w*t));
                if(peak<0 && double.IsNaN(result.NegativeTime)){result.NegativeTime=t;result.NegativePeak=peak;}
                if(peak>0 && double.IsNaN(result.PositiveTime)){result.PositiveTime=t;result.PositivePeak=peak;}
            }
            return result;
        }

        static double ProjectDamped(double[] t,double[] y,double[] weights,double f,double decay,out double[] beta)
        {
            var m=new double[4,5];beta=new double[4];
            double sumW=0,sumWy=0;
            for(int i=0;i<t.Length;i++){double w=weights[i];sumW+=w;sumWy+=w*y[i];}
            double yMean=sumW>0?sumWy/sumW:0;
            double yy=0,cc=0,cs=0,c=0,ct=0,cy=0,ss=0,s=0,st=0,sy=0,sum=0,time=0,value=0,tt=0,ty=0;
            double step=t[1]-t[0],atten=Math.Exp(-decay*step),angleStep=2*Math.PI*f*step;
            double stepCos=atten*Math.Cos(angleStep),stepSin=atten*Math.Sin(angleStep),cosine=1,sine=0;
            for(int i=0;i<t.Length;i++){
                if((i&127)==0){
                    double envelope=Math.Exp(-decay*t[i]),angle=2*Math.PI*f*t[i];
                    cosine=envelope*Math.Cos(angle);sine=envelope*Math.Sin(angle);
                }else{
                    double next=cosine*stepCos-sine*stepSin;
                    sine=sine*stepCos+cosine*stepSin;cosine=next;
                }
                double weight=weights[i],yc=y[i]-yMean;
                double wc=weight*cosine,ws=weight*sine,wt=weight*t[i],wy=weight*yc;
                cc+=wc*cosine;cs+=wc*sine;c+=wc;ct+=wc*t[i];cy+=wc*yc;
                ss+=ws*sine;s+=ws;st+=ws*t[i];sy+=ws*yc;
                sum+=weight;time+=wt;value+=wy;tt+=wt*t[i];ty+=wt*yc;yy+=wy*yc;
            }
            m[0,0]=cc;m[0,1]=cs;m[0,2]=c;m[0,3]=ct;m[0,4]=cy;
            m[1,1]=ss;m[1,2]=s;m[1,3]=st;m[1,4]=sy;
            m[2,2]=sum;m[2,3]=time;m[2,4]=value;m[3,3]=tt;m[3,4]=ty;
            var rhs=new double[4];for(int j=0;j<4;j++){rhs[j]=m[j,4];for(int k=0;k<j;k++)m[j,k]=m[k,j];}
            for(int j=0;j<4;j++){
                int p=j;for(int i=j+1;i<4;i++)if(Math.Abs(m[i,j])>Math.Abs(m[p,j]))p=i;
                if(Math.Abs(m[p,j])<1e-12)return double.PositiveInfinity;
                for(int k=j;k<5;k++){double tmp=m[p,k];m[p,k]=m[j,k];m[j,k]=tmp;}
                for(int i=j+1;i<4;i++){double r=m[i,j]/m[j,j];for(int k=j;k<5;k++)m[i,k]-=r*m[j,k];}
            }
            for(int j=3;j>=0;j--){double v=m[j,4];for(int k=j+1;k<4;k++)v-=m[j,k]*beta[k];beta[j]=v/m[j,j];}
            for(int j=0;j<4;j++)yy-=beta[j]*rhs[j];
            beta[2]+=yMean;
            return yy<0?0:yy;
        }

        sealed class PreparedCompare
        {
            public int Count, N;
            public double W, Ax, Ay;
            public double[] Ar, Ai;
        }

        static PreparedCompare PrepareCompare(AnalysisResult a,CancellationToken token)
        {
            int count=a.Last-a.First+1,n=NextPower(2*count-1);
            var ar=new double[n];var ai=new double[n];
            double ax=0,ay=0;
            double w=a.Spectrum.Main==null?0:2*Math.PI*a.Spectrum.Main.Hz/a.Trace.Record.SampleRateHertz;
            double cw=w!=0?Math.Cos(w):1,sw=w!=0?-Math.Sin(w):0,c=1,s=0;
            for(int i=0;i<count;i++){
                double v=a.Trace.Data[a.First+i]-a.Stats.Mean;
                ar[i]=v;
                if(w!=0){
                    if((i&127)==0){double angle=w*i;c=Math.Cos(angle);s=-Math.Sin(angle);}
                    else{double nc=c*cw-s*sw;s=s*cw+c*sw;c=nc;}
                    ax+=v*c;ay+=v*s;
                }
            }
            Fft(ar,ai,false,token);
            return new PreparedCompare{Count=count,N=n,W=w,Ax=ax,Ay=ay,Ar=ar,Ai=ai};
        }

        static void ComparePrepared(AnalysisResult a,PreparedCompare prep,AnalysisResult b,CancellationToken token)
        {
            if(b.Stats.AcRms<=1e-14)return;
            int count=prep.Count,n=prep.N;
            var br=new double[n];var bi=new double[n];
            double bx=0,by=0,w=prep.W;
            double cw=w!=0?Math.Cos(w):1,sw=w!=0?-Math.Sin(w):0,c=1,s=0;
            for(int i=0;i<count;i++){
                double v=b.Trace.Data[b.First+i]-b.Stats.Mean;
                br[i]=v;
                if(w!=0){
                    if((i&127)==0){double angle=w*i;c=Math.Cos(angle);s=-Math.Sin(angle);}
                    else{double nc=c*cw-s*sw;s=s*cw+c*sw;c=nc;}
                    bx+=v*c;by+=v*s;
                }
            }
            double ax=prep.Ax,ay=prep.Ay;
            if(ax*ax+ay*ay>0 && bx*bx+by*by>0){
                b.Ratio=Math.Sqrt((bx*bx+by*by)/(ax*ax+ay*ay));b.Phase=Math.Atan2(by*ax-bx*ay,bx*ax+by*ay)*180/Math.PI;
            }
            Fft(br,bi,false,token);
            var ar=prep.Ar;var ai=prep.Ai;
            for(int i=0;i<n;i++){double real=ar[i]*br[i]+ai[i]*bi[i];double imag=ar[i]*bi[i]-ai[i]*br[i];br[i]=real;bi[i]=imag;}
            Fft(br,bi,true,token);
            int best=0;
            for(int k=1-count;k<count;k++)if(Math.Abs(br[(k+n)%n])>Math.Abs(br[(best+n)%n]))best=k;
            int bin=(best+n)%n;
            double left=br[(bin+n-1)%n],mid=br[bin],right=br[(bin+1)%n],den=left-2*mid+right;
            b.Lag=best+(den==0?0:Math.Max(-.5,Math.Min(.5,.5*(left-right)/den)));
            b.Correlation=Math.Max(-1,Math.Min(1,mid/(count*a.Stats.AcRms*b.Stats.AcRms)));
        }
        static double[] FilteredCopy(AnalysisResult r,AnalysisOptions o,CancellationToken token)
        {
            double fs=r.Trace.Record.SampleRateHertz;
            var x=(double[])r.Trace.Data.Clone();
            if(o.Filter==AnalysisFilter.Notch){
                var peaks=o.NotchHz>0?new[]{o.NotchHz}:r.Spectrum.Peaks.Where(p=>p.Harmonic==0).Take(o.NotchCount).Select(p=>p.Hz).ToArray();
                if(peaks.Length==0)return null;
                foreach(double f in peaks)ZeroPhase(x,f,fs,o.Q,2,token);
            }else{
                ZeroPhase(x,o.Cut1,fs,Math.Sqrt(.5),o.Filter==AnalysisFilter.LowPass?0:1,token);
                if(o.Filter==AnalysisFilter.BandPass){
                    if(o.Cut2<=o.Cut1)throw new ArgumentException("带通上截止频率必须大于下截止频率。");
                    ZeroPhase(x,o.Cut2,fs,Math.Sqrt(.5),0,token);
                }
            }
            return x;
        }
        static void Preview(AnalysisResult r,AnalysisOptions o,CancellationToken token)
        {
            var x=FilteredCopy(r,o,token);
            if(x==null)throw new ArgumentException("当前区间没有可陷波的噪声峰。");
            double fs=r.Trace.Record.SampleRateHertz;
            r.Filtered=x;r.Residual=new double[x.Length];
            for(int i=0;i<x.Length;i++)r.Residual[i]=r.Trace.Data[i]-x[i];
            int n=r.Last-r.First+1;
            r.FilterStats=MeasurePulse(x,r.First,n,fs,token,r.Trace.Record.PreTriggerPoints);r.ResidualStats=MeasurePulse(r.Residual,r.First,n,fs,token,r.Trace.Record.PreTriggerPoints);
            r.Preview=Spectrum(x,r.First,n,fs,o,token);
        }
        static void ZeroPhase(double[] x,double hz,double fs,double q,int mode,CancellationToken token)
        {
            if(!(hz>0 && hz<fs*.5 && q>0))throw new ArgumentException("滤波频率须介于 0 和 Nyquist 频率之间，Q 必须大于零。");
            double[] qs=mode==2?new[]{q}:new[]{.5/Math.Cos(Math.PI/8),.5/Math.Cos(3*Math.PI/8)};
            int pad=Math.Min(x.Length-1,3*(2*qs.Length+1));
            var work=new double[x.Length+2*pad];
            Array.Copy(x,0,work,pad,x.Length);
            for(int j=1;j<=pad;j++){
                work[pad-j]=2*x[0]-x[j];
                work[pad+x.Length-1+j]=2*x[x.Length-1]-x[x.Length-1-j];
            }
            double w=2*Math.PI*hz/fs,c=Math.Cos(w);
            double half=w*0.5,sinHalf=Math.Sin(half),cosHalf=Math.Cos(half);
            double oneMinusC=2*sinHalf*sinHalf,onePlusC=2*cosHalf*cosHalf;
            for(int pass=0;pass<2;pass++)foreach(double quality in qs){
                double alpha=Math.Sin(w)/(2*quality),a0=1+alpha;
                double b0=(mode==2?1:mode==0?oneMinusC*0.5:onePlusC*0.5)/a0,b1=(mode==2?-2*c:mode==0?oneMinusC:-onePlusC)/a0;
                double a1=-2*c/a0,a2=(1-alpha)/a0;
                double initial=work[pass==0?0:work.Length-1],y0=mode==1?0:initial;
                double z1=y0-b0*initial,z2=b0*initial-a2*y0;
                for(int j=0;j<work.Length;j++){
                    if((j&16383)==0)token.ThrowIfCancellationRequested();
                    int i=pass==0?j:work.Length-1-j;double v=work[i],y=b0*v+z1;
                    z1=b1*v-a1*y+z2;z2=b0*v-a2*y;work[i]=y;
                }
            }
            Array.Copy(work,pad,x,0,x.Length);
        }
    }
}

