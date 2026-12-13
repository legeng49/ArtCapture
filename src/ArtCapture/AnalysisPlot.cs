using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Linq;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed class AnalysisPlot : Control
    {
        internal readonly bool Frequency;
        internal AnalysisResult[] Results = new AnalysisResult[0];
        internal AnalysisResult Main;
        internal bool PreNoiseVisible, ShowFit, ShowFitResidual, ShowTimeAxis;
        internal bool SpectrogramMode;
        bool HeatMode {get{return Frequency && SpectrogramMode;}}
        SpectrogramResult Heat {get{return Main==null?null:Main.Spectrogram;}}
        int specFirst,specLast,specCursorBin,specBinFirst,specBinLast;
        internal int SpecFrameFirst { get { return specFirst; } }
        internal int SpecFrameLast { get { return specLast; } }
        internal int SpecBinFirst { get { return specBinFirst; } }
        internal int SpecBinLast { get { return specBinLast; } }
        Point heatPress,heatPointer;
        bool heatPressed,heatSelecting;
        internal bool OverlayChannels;
        bool MultiTime {get{return !Frequency && OverlayChannels && Results.Length>1;}}
        Bitmap heatBitmap;
        SpectrogramResult cachedHeat;
        int cachedFirst,cachedLast,cachedBinFirst,cachedBinLast;
        static readonly Color[] HeatStops={Color.FromArgb(20,11,51),Color.FromArgb(76,44,129),Color.FromArgb(176,55,112),Color.FromArgb(245,130,61),Color.FromArgb(255,242,141)};
        static readonly int[] HeatColors=MakeHeatColors();
        static int[] MakeHeatColors(){
            var colors=new int[256];
            for(int i=0;i<colors.Length;i++){
                double scaled=i*4/255.0;int k=Math.Min(3,(int)scaled);double f=scaled-k;
                Color a=HeatStops[k],b=HeatStops[k+1];
                colors[i]=Color.FromArgb((int)Math.Round(a.R+(b.R-a.R)*f),(int)Math.Round(a.G+(b.G-a.G)*f),(int)Math.Round(a.B+(b.B-a.B)*f)).ToArgb();
            }
            return colors;
        }
        int hoverIndex=-1;
        internal int HoverIndex { get { return hoverIndex; } }
        bool HasPreNoise { get { return PreNoiseVisible && Main!=null && Main.PreNoise!=null; } }
        internal bool Linear, LogX, Floor, Raw=true, Filtered=true, Residual;
        internal double Highlight=double.NaN;
        internal int CursorIndex=-1;
        internal event Action<int,int> SelectedRange;
        int first,last,pressX,startRange,originalFirst,originalLast;
        internal int ViewFirst { get { return first; } }
        internal int ViewLast { get { return last; } }
        bool dragging,locked,selectingBand;
        int bandEnd;
        internal int BandFirst=-1,BandLast=-1;
        internal event Action BandChanged;
        internal AnalysisPlot(bool frequency){
            Frequency=frequency;Floor=frequency;Name=frequency?"analysisSpectrum":"analysisTime";TabStop=true;
            SetStyle(ControlStyles.Selectable|ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
            Dock=DockStyle.Fill;Cursor=Cursors.Cross;
        }
        int Px(int n){return (int)Math.Round(n*DeviceDpi/96.0);}
        Rectangle Area{get{return new Rectangle(Px(58),Px(30),Math.Max(1,Width-Px(HeatMode?157:75)),Math.Max(1,Height-Px(55)));}}
        Rectangle UnitBounds{get{return new Rectangle(Px(2),Px(2),Area.Left-Px(7),Px(16));}}
        Rectangle TickBounds(int center){return new Rectangle(0,center-Px(9),Area.Left-Px(5),Px(18));}
        int End{get{return Main==null?0:Frequency?Main.Spectrum.Db.Length-1:Main.Trace.Data.Length-1;}}
        internal static string F(double v){return double.IsNaN(v)||double.IsInfinity(v)?"—":v.ToString("0.###",CultureInfo.InvariantCulture);}
        internal static string Hz(double v){return v>=1e6?F(v/1e6)+" MHz":v>=1000?F(v/1000)+" kHz":F(v)+" Hz";}
        internal static string Time(double sec){return Math.Abs(sec)>=.001?F(sec*1000)+" ms":Math.Abs(sec)>=1e-6?F(sec*1e6)+" µs":F(sec*1e9)+" ns";}
        internal void Bind(AnalysisResult[] data,AnalysisResult main){
            int oldEnd=End;double oldDf=Main==null?0:Main.Spectrum.Df;
            if(dragging || heatPressed){dragging=selectingBand=heatPressed=heatSelecting=false;Capture=false;}
            if(main==null || Main==null || main.Spectrogram!=Heat){
                ReleaseHeat();specBinFirst=0;specBinLast=main==null || main.Spectrogram==null?0:main.Spectrogram.Bins-1;specFirst=0;specLast=main==null || main.Spectrogram==null?0:main.Spectrogram.Frames-1;
            }
            Results=data;Main=main;
            if(last<=first || End!=oldEnd || (Frequency && main!=null && main.Spectrum.Df!=oldDf)){
                first=0;last=End;
                if(HeatMode && BandFirst>=0){BandFirst=BandLast=-1;if(BandChanged!=null)BandChanged();}
                Reset();
            }
            else {hoverIndex=CursorIndex=-1;locked=false;Invalidate();}
        }
        internal void Reset(){
            dragging=selectingBand=heatPressed=heatSelecting=false;if(Capture)Capture=false;
            if(HeatMode){specBinFirst=0;specBinLast=Heat==null?0:Heat.Bins-1;specFirst=0;specLast=Heat==null?0:Heat.Frames-1;locked=false;CursorIndex=-1;Invalidate();return;}
            first=0;last=End;hoverIndex=CursorIndex=-1;locked=false;
            if(BandFirst>=0){BandFirst=BandLast=-1;if(BandChanged!=null)BandChanged();}
            Invalidate();
        }
        double Axis(double index){return Frequency && LogX?Math.Log10(Math.Max(1,index)):index;}
        double Inverse(double v){return Frequency && LogX?Math.Pow(10,v):v;}
        int At(int x){
            var a=Area;double f=Math.Max(0,Math.Min(1,(x-a.Left)/(double)a.Width));
            return Math.Max(first,Math.Min(last,(int)Math.Round(Inverse(Axis(first)+f*(Axis(last)-Axis(first))))));
        }
        float X(int i){return Area.Left+(float)((Axis(i)-Axis(first))/Math.Max(1e-12,Axis(last)-Axis(first))*Area.Width);}
        struct TimeCurve{
            internal string Key;
            internal double[] Value;
            internal int Offset,ChannelIndex;
            internal TimeCurve(string name,double[] data,int offset=0,int channelIndex=-1){
                Key=name;Value=data;Offset=offset;ChannelIndex=channelIndex;
            }
            internal double Sample(int k){int i=k+Offset;return i<0 || i>=Value.Length?double.NaN:Value[i];}
        }
        List<TimeCurve> EnabledSeries(){
            var list=new List<TimeCurve>();
            if(Main!=null){
                if(MultiTime){
                    for(int j=0;j<Results.Length;j++){
                        var r=Results[j];
                        list.Add(new TimeCurve(r.Trace.Name,r.Trace.Data,r.Trace.Record.PreTriggerPoints-Main.Trace.Record.PreTriggerPoints,j));
                    }
                }else if(Raw)list.Add(new TimeCurve("原始",Main.Trace.Data));
                if(Filtered && Main.Filtered!=null)list.Add(new TimeCurve("滤波后",Main.Filtered));
                if(ShowFit && Main.Fit!=null)list.Add(new TimeCurve("拟合曲线",Main.Fit.FitCurve));
                if(Residual && Main.Residual!=null)list.Add(new TimeCurve("噪声残差",Main.Residual));
                if(ShowFitResidual && Main.Fit!=null && Main.Fit.FitResidual!=null)
                    list.Add(new TimeCurve("拟合残差",Main.Fit.FitResidual));
            }
            return list;
        }
        internal void SetHover(int i){
            int next=!Frequency && locked && !dragging && CursorIndex>=first && CursorIndex<=last && i>=first && i<=last?i:-1;
            if(next!=hoverIndex){hoverIndex=next;Invalidate();}
        }
        internal void SetCursor(int i){
            hoverIndex=-1;
            CursorIndex=i>=0 && Main!=null && (Frequency || EnabledSeries().Count>0)?Math.Max(first,Math.Min(last,i)):-1;
            Invalidate();
        }
        internal void RefreshCurves(){if(EnabledSeries().Count==0){hoverIndex=CursorIndex=-1;locked=false;}Invalidate();}
        internal string[] Readout(){
            if(HeatMode){
                var s=Heat;
                if(s==null || CursorIndex<specFirst || CursorIndex>specLast)return new string[0];
                int sample=s.FrameCenters[CursorIndex],offset=CursorIndex*s.Bins,peak=1;
                for(int b=2;b<s.Bins;b++)if(s.Db[offset+b]>s.Db[offset+peak])peak=b;
                return new[]{"#"+sample+" · "+Time((sample-Main.Trace.Record.PreTriggerPoints)/(double)Main.Trace.Record.SampleRateHertz),
                    "频率 "+Hz(specCursorBin*s.Df)+" · "+F(s.Db[offset+specCursorBin])+" dBmV",
                    "帧主峰 "+Hz(peak*s.Df)+" · "+F(s.Db[offset+peak])+" dBmV"};
            }
            if(Main==null || CursorIndex<first || CursorIndex>last)return new string[0];
            int k=CursorIndex;
            if(Frequency){
                var lines=new List<string>{Hz(k*Main.Spectrum.Df)};
                lines.AddRange(Results.Select(r=>r.Trace.Name+"   "+F(r.Spectrum.Db[k])+" dBmV   "+F(r.Spectrum.Amplitude[k])+" mVpk   Δ "+F(r.Spectrum.Db[k]-Main.Spectrum.Db[k])+" dB"));
                if(HasPreNoise){
                    double reference=Main.PreNoise.Db[k],delta=Main.Spectrum.Db[k]-reference;
                    lines.Add("前段底噪 "+F(reference)+" dBmV (Δ "+(delta>0?"+":"")+F(delta)+" dB)");
                }
                return lines.ToArray();
            }
            var curves=EnabledSeries();if(curves.Count==0){hoverIndex=CursorIndex=-1;locked=false;return new string[0];}
            var readings=new[]{"#"+k+"    "+Time((k-Main.Trace.Record.PreTriggerPoints)/(double)Main.Trace.Record.SampleRateHertz)}
                .Concat(curves.Select(s=>double.IsNaN(s.Sample(k))?s.Key+" —":s.Key+"   "+F(s.Sample(k))+" mV")).ToList();
            if(hoverIndex>=first && hoverIndex<=last && hoverIndex!=k){
                int steps=hoverIndex-k;
                double dt=steps/(double)Main.Trace.Record.SampleRateHertz;
                var data=Filtered && Main.Filtered!=null?Main.Filtered:MultiTime?Main.Trace.Data:curves[0].Value;
                double delta=data[hoverIndex]-data[k];
                string voltage=double.IsNaN(delta)||double.IsInfinity(delta)?"—":(delta>0?"+":"")+F(delta)+" mV";
                string sign=steps>0?"+":"";
                readings.Add("Δ #"+sign+steps+" · Δt "+sign+Time(dt)+" · "+Hz(1/Math.Abs(dt))+" · ΔV "+voltage);
            }
            return readings.ToArray();
        }
        protected override bool IsInputKey(Keys k){return k==Keys.Left || k==Keys.Right || base.IsInputKey(k);}
        internal bool Step(int delta){
            if(Frequency || CursorIndex<0 || EnabledSeries().Count==0)return false;
            locked=true;SetCursor(CursorIndex+delta);return true;
        }
        internal void WheelAt(Point screen,int delta){
            Point local=PointToClient(screen);OnMouseWheel(new MouseEventArgs(MouseButtons.None,0,local.X,local.Y,delta));
        }
        protected override void OnKeyDown(KeyEventArgs e){
            if(!Frequency && CursorIndex>=0 && (e.KeyCode==Keys.Left||e.KeyCode==Keys.Right)){
                e.Handled=Step(e.KeyCode==Keys.Left?-1:1);
            }base.OnKeyDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e){
            base.OnMouseMove(e);if(Main==null)return;
            if(HeatMode){
                if(heatPressed)UpdateHeatDrag(e.Location);
                else if(!locked)HeatCursorAt(e.Location);
                return;
            }
            if(selectingBand){bandEnd=At(e.X);Invalidate();return;}
            if(dragging && Frequency){
                int span=originalLast-originalFirst;
                double delta=(pressX-e.X)/(double)Area.Width;
                int next=LogX?(int)Math.Round(Inverse(Axis(originalFirst)+delta*(Axis(originalLast)-Axis(originalFirst)))):originalFirst+(int)Math.Round(delta*span);
                first=Math.Max(0,Math.Min(End-span,next));last=first+span;Invalidate();return;
            }
            if(dragging || (!locked && Area.Contains(e.Location)))SetCursor(At(e.X));
            else if(!locked)SetCursor(-1);
            else SetHover(Area.Contains(e.Location)?At(e.X):-1);
        }
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(Main==null||!Area.Contains(e.Location))return;
            if(e.Button==MouseButtons.Right){if(heatPressed){heatPressed=heatSelecting=false;Capture=false;}locked=false;SetCursor(-1);return;}
            if(e.Button!=MouseButtons.Left)return;
            if(HeatMode){
                if(Heat==null)return;
                Focus();heatPress=heatPointer=e.Location;heatPressed=true;heatSelecting=false;
                Capture=true;HeatCursorAt(e.Location);locked=true;return;
            }
            Focus();dragging=true;Capture=true;pressX=e.X;startRange=At(e.X);originalFirst=first;originalLast=last;
            selectingBand=Frequency && (ModifierKeys&Keys.Shift)!=0;
            bandEnd=startRange;SetCursor(selectingBand?-1:startRange);}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);
            if(heatPressed && e.Button==MouseButtons.Left){
                UpdateHeatDrag(e.Location);
                if(heatSelecting)SetSpectrogramView(FrameAt(heatPress.X),FrameAt(heatPointer.X),BinAt(heatPress.Y),BinAt(heatPointer.Y));
                heatPressed=heatSelecting=false;Capture=false;Invalidate();return;
            }
            if(!dragging||e.Button!=MouseButtons.Left)return;
            int stop=At(e.X);bool wasBand=selectingBand;
            dragging=selectingBand=false;Capture=false;
            if(wasBand){
                if(stop!=startRange){BandFirst=Math.Min(startRange,stop);BandLast=Math.Max(startRange,stop);if(BandChanged!=null)BandChanged();}
                Invalidate();return;
            }
            if(!Frequency && Math.Abs(e.X-pressX)>Px(3) && SelectedRange!=null){locked=false;SelectedRange(Math.Min(startRange,stop),Math.Max(startRange,stop));}
            else if(!Frequency){locked=true;SetCursor(stop);}Invalidate();}
        protected override void OnMouseCaptureChanged(EventArgs e){base.OnMouseCaptureChanged(e);if(!Capture){if(heatSelecting){locked=false;CursorIndex=-1;}dragging=selectingBand=heatPressed=heatSelecting=false;Invalidate();}}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);SetHover(-1);if(!locked&&!dragging){CursorIndex=-1;Invalidate();}}
        protected override void OnMouseDoubleClick(MouseEventArgs e){base.OnMouseDoubleClick(e);if(e.Button==MouseButtons.Left)Reset();}
        protected override void OnMouseWheel(MouseEventArgs e){base.OnMouseWheel(e);if(Main==null)return;
            if(HeatMode){
                if(Heat==null || !Area.Contains(e.Location))return;
                if((ModifierKeys&Keys.Shift)!=0)
                    ZoomHeatAxis(ref specBinFirst,ref specBinLast,BinAt(e.Y),Heat.Bins,4,e.Delta);
                else
                    ZoomHeatAxis(ref specFirst,ref specLast,FrameAt(e.X),Heat.Frames,2,e.Delta);
                if(!locked)HeatCursorAt(e.Location);
                else if(CursorIndex<specFirst || CursorIndex>specLast || specCursorBin<specBinFirst || specCursorBin>specBinLast){locked=false;CursorIndex=-1;}
                Invalidate();return;
            }
            int anchor=At(e.X),span=last-first;int next=(int)Math.Min(End,Math.Max(3,Math.Round(span*Math.Pow(.65,e.Delta/120.0))));
            first=Math.Max(0,Math.Min(End-next,anchor-(int)Math.Round((anchor-first)*(next/(double)Math.Max(1,span)))));last=first+next;SetCursor(anchor);}
        string TickLabel(int bin){
            if(HeatMode)bin=Heat.FrameCenters[bin];
            else if(Frequency)return Hz(bin*Main.Spectrum.Df);
            if(!ShowTimeAxis)return "#"+bin;
            int delta=bin-Main.Trace.Record.PreTriggerPoints;
            return delta==0?"0 µs":Time(delta/(double)Main.Trace.Record.SampleRateHertz);
        }
        static void DrawLabel(Graphics g,string s,Font font,Rectangle rect,Color ink,TextFormatFlags flags){
            TextRenderer.DrawText(g,s,font,rect,ink,flags|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine);
        }
        protected override void OnPaint(PaintEventArgs e){
            base.OnPaint(e);var g=e.Graphics;var t=UiTheme.Current;g.Clear(t.CanvasBack);
            var a=Area;if(HeatMode){DrawHeat(g,a);return;}
            if(Main==null||last<=first||Height<Px(52))return;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            var curves=EnabledSeries();
            var values=new List<double[]>();var colors=new List<Color>();
            int fitSeries=-1,fitResidualSeries=-1;
            int preNoiseSeries=-1,previewSeries=-1,floorSeries=-1,baseSeries=-1,filteredSeries=-1,mutedRaw=-1;
            if(Frequency){
                foreach(var r in Results){
                    values.Add(Linear?r.Spectrum.Amplitude:r.Spectrum.Db);colors.Add(t.Channels[Array.IndexOf(Results,r)%t.Channels.Length]);
                    if(r==Main)baseSeries=values.Count-1;
                }
                if(HasPreNoise){preNoiseSeries=values.Count;values.Add(Linear?Main.PreNoise.Amplitude:Main.PreNoise.Db);colors.Add(t.Warning);}
                if(Floor){floorSeries=values.Count;values.Add(Linear?Main.Spectrum.FloorAmplitude:Main.Spectrum.Floor);colors.Add(t.TextMuted);}
                if(Main.Preview!=null){previewSeries=values.Count;values.Add(Linear?Main.Preview.Amplitude:Main.Preview.Db);colors.Add(t.Success);}
            }else foreach(var s in curves){
                Color color=t.Warning;
                if(s.ChannelIndex>=0)color=t.Channels[s.ChannelIndex%t.Channels.Length];
                else if(s.Key=="原始"){
                    color=t.Primary;
                    if(Filtered && Main.Filtered!=null){mutedRaw=values.Count;color=Color.FromArgb(115,t.TextMuted);}
                }else if(s.Key=="滤波后"){filteredSeries=values.Count;color=t.Success;}
                if(s.Key=="拟合曲线"){fitSeries=values.Count;color=t.Danger;}
                if(s.Key=="拟合残差"){fitResidualSeries=values.Count;color=t.Channels[4];}
                values.Add(s.Value);colors.Add(color);
            }
            double low=double.PositiveInfinity,high=double.NegativeInfinity;
            for(int j=0;j<values.Count;j++){
                var v=values[j];int offset=Frequency?0:curves[j].Offset;
                int min,max;bool fit=(fitSeries>=0 && v==values[fitSeries]) || (fitResidualSeries>=0 && v==values[fitResidualSeries]);
                int lo=Math.Max(0,(fit?Math.Max(first,Main.First):first)+offset),hi=Math.Min(v.Length-1,last+offset);
                if(lo>hi)continue;
                SampleExtrema.For(v).Find(lo,hi,out min,out max);if(!double.IsNaN(v[min]) && !double.IsInfinity(v[min]) && !double.IsNaN(v[max]) && !double.IsInfinity(v[max])){
                    low=Math.Min(low,v[min]);high=Math.Max(high,v[max]);
                }else for(int k=lo;k<=hi;k++)if(!double.IsNaN(v[k]) && !double.IsInfinity(v[k])){
                    low=Math.Min(low,v[k]);high=Math.Max(high,v[k]);
                }}
            if(double.IsPositiveInfinity(low)){low=-1;high=1;} if(Frequency&&!Linear)low=Math.Max(low,high-110);
            double pad=Math.Max(1e-8,(high-low)*.07);low-=pad;high+=pad;
            Func<double,float> y=v=>a.Bottom-(float)((Math.Min(high,Math.Max(low,v))-low)/(high-low)*a.Height);
            DrawLabel(g,Frequency?(Linear?"mVpk":"dBmV"):"mV",UiTheme.Hint,UnitBounds,t.TextSecondary,TextFormatFlags.Right);
            using(var pen=new Pen(t.GridMajor){DashStyle=DashStyle.Dot}){
                for(int i=0;i<=4;i++){
                    int yy=a.Bottom-a.Height*i/4;g.DrawLine(pen,a.Left,yy,a.Right,yy);
                    DrawLabel(g,(low+(high-low)*i/4).ToString("0.##"),UiTheme.MonoCompact,TickBounds(yy),t.TextMuted,TextFormatFlags.Right|TextFormatFlags.VerticalCenter);
                }
                DrawXTicks(g,a,last,pen);
            }
            var clip=g.Save();g.SetClip(a);
            if(Frequency && (selectingBand || BandFirst>=0)){
                int lo=selectingBand?Math.Min(startRange,bandEnd):BandFirst;
                int hi=selectingBand?Math.Max(startRange,bandEnd):BandLast;
                if(lo<=last && hi>=first){
                    float x1=X(Math.Max(first,lo)),x2=X(Math.Min(last,hi));
                    using(var brush=new SolidBrush(Color.FromArgb(36,t.Primary)))g.FillRectangle(brush,x1,a.Top,Math.Max(1,x2-x1),a.Height);
                    using(var pen=new Pen(t.Primary,Px(1)){DashStyle=DashStyle.Dash}){
                        if(lo>=first)g.DrawLine(pen,x1,a.Top,x1,a.Bottom);
                        if(hi<=last)g.DrawLine(pen,x2,a.Top,x2,a.Bottom);
                    }
                }
            }
            if(!Frequency){
                int l=dragging?Math.Min(startRange,CursorIndex):Main.First,h=dragging?Math.Max(startRange,CursorIndex):Main.Last;
                using(var brush=new SolidBrush(Color.FromArgb(28,t.Primary)))g.FillRectangle(brush,X(l),a.Top,Math.Max(1,X(h)-X(l)),a.Height);
                using(var p=new Pen(t.Primary)){g.DrawLine(p,X(l),a.Top,X(l),a.Bottom);g.DrawLine(p,X(h),a.Top,X(h),a.Bottom);}
                float xp=X(Main.Trace.Record.PreTriggerPoints);using(var p=new Pen(t.TriggerLine){DashStyle=DashStyle.Dash})g.DrawLine(p,xp,a.Top,xp,a.Bottom);
                if(xp>=a.Left && xp<=a.Right-Px(12))DrawLabel(g,"P",UiTheme.Hint,new Rectangle((int)xp+2,a.Top,Px(24),Px(18)),t.Warning,TextFormatFlags.Left);
            }else if(!double.IsNaN(Highlight)){float pos=X((int)Math.Round(Highlight/Main.Spectrum.Df));using(var b=new SolidBrush(Color.FromArgb(48,t.Primary)))g.FillRectangle(b,pos-Px(6),a.Top,Px(12),a.Height);}
            for(int j=0;j<values.Count;j++){
                var v=values[j];
                if(j==fitSeries || j==fitResidualSeries){
                    if(last<Main.First)continue;
                    int start=Math.Max(first,Main.First);
                    int transition=Math.Max(start,Math.Min(last,Main.Last));
                    var fitClip=g.Save();
                    int leftPixel=(int)Math.Ceiling(X(start));
                    g.IntersectClip(Rectangle.FromLTRB(leftPixel,a.Top,a.Right+1,a.Bottom+1));
                    using(var pen=new Pen(colors[j],Px(2))){
                        for(int part=0;part<2;part++){
                            int left=part==0?start:transition,right=part==0?transition:last;
                            if(right<=left)continue;
                            pen.DashStyle=j==fitResidualSeries?DashStyle.DashDot:part==0?DashStyle.Solid:DashStyle.Dash;
                            var path=new List<PointF>();int steps=Math.Min(right-left,a.Width*2);
                            for(int p=0;p<=steps;p++){
                                int i=left+(int)((long)p*(right-left)/steps);
                                if(double.IsNaN(v[i]) || double.IsInfinity(v[i])){
                                    if(path.Count>1)g.DrawLines(pen,path.ToArray());path.Clear();continue;
                                }
                                // Clip the line with Graphics.SetClip instead of flattening extrapolated peaks at an axis limit.
                                double fraction=Math.Max(-2,Math.Min(3,(v[i]-low)/(high-low)));
                                path.Add(new PointF(X(i),a.Bottom-(float)(fraction*a.Height)));
                            }
                            if(path.Count>1)g.DrawLines(pen,path.ToArray());
                        }
                    }
                    g.Restore(fitClip);
                    continue;
                }
                var points=new List<PointF>();var index=SampleExtrema.For(v);
                int offset=Frequency?0:curves[j].Offset;
                int previous=Frequency && LogX?Math.Max(1,first)-1:first-1;
                for(int pixel=0;pixel<=a.Width;pixel++){
                    int stop=At(a.Left+pixel);if(stop<=previous)continue;
                    int begin=Math.Max(0,previous+1+offset),end=Math.Min(v.Length-1,stop+offset);
                    previous=stop;
                    if(begin>end)continue;
                    int min,max;index.Find(begin,end,out min,out max);
                    if(min==max){points.Add(new PointF(X(min-offset),y(v[min])));}
                    else if(min<max){points.Add(new PointF(X(min-offset),y(v[min])));points.Add(new PointF(X(max-offset),y(v[max])));}
                    else{points.Add(new PointF(X(max-offset),y(v[max])));points.Add(new PointF(X(min-offset),y(v[min])));}
                }
                if(points.Count<2)continue;
                if(j==baseSeries){var polygon=new List<PointF>(points){new PointF(points[points.Count-1].X,a.Bottom),new PointF(points[0].X,a.Bottom)};
                    using(var fill=new LinearGradientBrush(a,Color.FromArgb(78,colors[j]),Color.FromArgb(8,colors[j]),90f))g.FillPolygon(fill,polygon.ToArray());}
                bool primaryRaw=MultiTime && curves[j].ChannelIndex>=0 && Results[curves[j].ChannelIndex]==Main;
                float width=j==baseSeries || primaryRaw?1.8f:j==mutedRaw?1.1f:j==filteredSeries?1.7f:1.3f;
                using(var p=new Pen(colors[j],width)){
                    if(j==floorSeries || j==previewSeries)p.DashStyle=DashStyle.Dash;
                    if(j==preNoiseSeries)p.DashStyle=DashStyle.DashDot;
                    g.DrawLines(p,points.ToArray());
                }
            }
            var labels=new List<Rectangle>();
            if(Frequency){
                var legend=DrawSpectrumLegend(g,a,Floor,Main.Preview!=null);
                if(!legend.IsEmpty)labels.Add(legend);
                foreach(var peak in Main.Spectrum.Peaks.Where(p=>p.Harmonic!=0||p==Main.Spectrum.Noise)){
                    int x=(int)X(peak.Bin),yy=(int)y(Linear?Main.Spectrum.Amplitude[peak.Bin]:Main.Spectrum.Db[peak.Bin]);
                    string label=peak.Harmonic==1?"★ 主频":peak.Harmonic>1?"◆ "+peak.Harmonic+"次":"▲ 噪声";
                    int w=TextRenderer.MeasureText(label,UiTheme.Hint).Width+4;
                    var rect=new Rectangle(Math.Min(a.Right-w,Math.Max(a.Left,x)),Math.Max(a.Top,yy-Px(20)),w,Px(19));
                    if(peak.Bin<first || peak.Bin>last)continue;
                    rect=PlacePeakLabel(a,rect,labels);
                    if(rect.IsEmpty)continue;
                    labels.Add(rect);
                    var ink=peak.Harmonic==1?t.Primary:peak.Harmonic==0?t.Warning:t.Success;
                    Rounded.Box(g,rect,Px(4),t.SurfaceBack,ink);DrawLabel(g,label,UiTheme.Hint,rect,ink,TextFormatFlags.HorizontalCenter);
                }
            }
            var lines=Readout();
            if(lines.Length>0){
                float xx=X(CursorIndex);using(var p=new Pen(t.Crosshair){DashStyle=DashStyle.Dash})g.DrawLine(p,xx,a.Top,xx,a.Bottom);
                for(int j=0;j<(Frequency?Results.Length:curves.Count);j++){
                    double sample=Frequency?values[j][CursorIndex]:curves[j].Sample(CursorIndex);
                    if(double.IsNaN(sample) || double.IsInfinity(sample))continue;
                    float yy=y(sample);using(var b=new SolidBrush(colors[j]))g.FillEllipse(b,xx-3,yy-3,6,6);}
                if(!Frequency && hoverIndex>=first && hoverIndex<=last && hoverIndex!=CursorIndex){
                    float activeX=X(hoverIndex);
                    using(var pen=new Pen(Color.FromArgb(155,t.Crosshair)){DashStyle=DashStyle.Dot})
                        g.DrawLine(pen,activeX,a.Top,activeX,a.Bottom);
                    for(int j=0;j<curves.Count;j++){
                        double v=curves[j].Sample(hoverIndex);if(double.IsNaN(v)||double.IsInfinity(v))continue;
                        using(var brush=new SolidBrush(colors[j]))g.FillEllipse(brush,activeX-Px(3),y(v)-Px(3),Px(6),Px(6));
                    }
                }
                if(Frequency && preNoiseSeries>=0){
                    float yy=y(values[preNoiseSeries][CursorIndex]);int radius=Px(3);
                    using(var brush=new SolidBrush(colors[preNoiseSeries]))g.FillEllipse(brush,xx-radius,yy-radius,2*radius,2*radius);
                }
                int line=UiTheme.MonoCompact.Height+3,rows=Math.Max(1,Math.Min(lines.Length,(a.Height-10)/line)),cols=(lines.Length+rows-1)/rows;
                int dot=Px(6),inset=dot+Px(4);
                int each=lines.Max(s=>TextRenderer.MeasureText(s,UiTheme.MonoCompact).Width)+inset+8,w=Math.Min(a.Width,each*cols+8),h=Math.Min(a.Height,line*rows+8);
                var box=PlaceHud(a,new Size(w,h),(int)xx,labels);
                Rounded.Box(g,box,Px(5),t.HudBack,t.HudBorder);
                for(int i=0;i<lines.Length;i++){
                    int x=box.Left+5+(i/rows)*(w/cols),top=box.Top+3+i%rows*line,indent=i>0 && i<=colors.Count?inset:0;
                    if(i>0 && i<=colors.Count)using(var brush=new SolidBrush(colors[i-1]))g.FillEllipse(brush,x,top+(line-dot)/2,dot,dot);
                    DrawLabel(g,lines[i],UiTheme.MonoCompact,new Rectangle(x+indent,top,Math.Max(1,w/cols-indent-5),line),t.TextPrimary,TextFormatFlags.EndEllipsis);
                }
            }
            g.Restore(clip);
        }
        void DrawXTicks(Graphics g,Rectangle a,int end,Pen grid){
            int previousRight=int.MinValue;
            int endWidth=TextRenderer.MeasureText(g,TickLabel(end),UiTheme.MonoCompact,Size.Empty,TextFormatFlags.NoPadding).Width+Px(2);
            for(int i=0;i<=4;i++){
                int xx=a.Left+a.Width*i/4,bin=HeatMode?FrameAt(xx):At(xx);if(grid!=null)g.DrawLine(grid,xx,a.Top,xx,a.Bottom);
                string label=TickLabel(bin);
                int width=Math.Min(a.Width,TextRenderer.MeasureText(g,label,UiTheme.MonoCompact,Size.Empty,TextFormatFlags.NoPadding).Width+Px(2));
                int left=i==0?a.Left:i==4?a.Right-width:xx-width/2;
                if(i>0 && (left<previousRight+Px(3) || (i<4 && left+width+Px(3)>a.Right-endWidth)))continue;
                previousRight=left+width;
                var align=i==0?TextFormatFlags.Left:i==4?TextFormatFlags.Right:TextFormatFlags.HorizontalCenter;
                DrawLabel(g,label,UiTheme.MonoCompact,new Rectangle(left,a.Bottom+2,width,Px(20)),UiTheme.Current.TextSecondary,align);
            }
        }
        void ReleaseHeat(){
            if(heatBitmap!=null){heatBitmap.Dispose();heatBitmap=null;}
            cachedHeat=null;
        }
        protected override void Dispose(bool disposing){if(disposing)ReleaseHeat();base.Dispose(disposing);}
        static int CellAt(int pixel,int pixels,int span){
            return (int)Math.Round(Math.Max(0,Math.Min(1,pixel/(double)Math.Max(1,pixels-1)))*span);
        }
        int FrameAt(int x){return specFirst+CellAt(x-Area.Left,Area.Width,specLast-specFirst);}
        static void ZoomHeatAxis(ref int lo,ref int hi,int anchor,int count,int minSpan,int delta){
            int old=hi-lo;
            int span=(int)Math.Min(count-1,Math.Max(minSpan,Math.Round(old*Math.Pow(.65,delta/120.0))));
            lo=Math.Max(0,Math.Min(count-1-span,anchor-(int)Math.Round((anchor-lo)*span/(double)Math.Max(1,old))));
            hi=lo+span;
        }
        static void HeatRange(int a,int b,int count,int minSpan,out int lo,out int hi){
            lo=Math.Max(0,Math.Min(count-1,Math.Min(a,b)));
            hi=Math.Min(count-1,Math.Max(lo+minSpan,Math.Max(a,b)));
            lo=Math.Max(0,Math.Min(lo,hi-minSpan));
        }
        internal void SetSpectrogramView(int frameFirst,int frameLast,int binFirst,int binLast){
            if(Heat==null)return;
            HeatRange(frameFirst,frameLast,Heat.Frames,2,out specFirst,out specLast);
            HeatRange(binFirst,binLast,Heat.Bins,4,out specBinFirst,out specBinLast);
            locked=false;CursorIndex=-1;Invalidate();
        }
        int BinAt(int y){return specBinFirst+CellAt(Area.Bottom-1-y,Area.Height,specBinLast-specBinFirst);}
        int YForBin(int bin){return Area.Bottom-1-(int)Math.Round((bin-specBinFirst)*(Area.Height-1)/(double)Math.Max(1,specBinLast-specBinFirst));}
        void UpdateHeatDrag(Point point){
            var a=Area;
            heatPointer=new Point(Math.Max(a.Left,Math.Min(a.Right-1,point.X)),Math.Max(a.Top,Math.Min(a.Bottom-1,point.Y)));
            if(Math.Max(Math.Abs(heatPointer.X-heatPress.X),Math.Abs(heatPointer.Y-heatPress.Y))>Px(4))heatSelecting=true;
            if(heatSelecting){CursorIndex=-1;Invalidate();}
        }
        internal void SetSpectrogramCursor(int frame,int bin){
            CursorIndex=HeatMode && Heat!=null && frame>=specFirst && frame<=specLast?frame:-1;
            specCursorBin=Heat==null?0:Math.Max(specBinFirst,Math.Min(specBinLast,bin));Invalidate();
        }
        void HeatCursorAt(Point p){
            var a=Area;
            if(Heat==null || !a.Contains(p)){SetSpectrogramCursor(-1,0);return;}
            SetSpectrogramCursor(FrameAt(p.X),BinAt(p.Y));
        }
        void EnsureHeatBitmap(Rectangle area){
            var s=Heat;
            if(cachedHeat==s && cachedFirst==specFirst && cachedLast==specLast && cachedBinFirst==specBinFirst && cachedBinLast==specBinLast && heatBitmap!=null && heatBitmap.Size==area.Size)return;
            ReleaseHeat();
            var bmp=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppArgb);
            try{
                var bits=bmp.LockBits(new Rectangle(Point.Empty,bmp.Size),ImageLockMode.WriteOnly,bmp.PixelFormat);
                try{
                    var offsets=new int[bmp.Width];var row=new int[bmp.Width];
                    for(int x=0;x<bmp.Width;x++)offsets[x]=(specFirst+CellAt(x,bmp.Width,specLast-specFirst))*s.Bins;
                    int prior=-1;double scale=255/(s.MaxDb-s.MinDb);
                    for(int y=0;y<bmp.Height;y++){
                        int bin=specBinFirst+CellAt(bmp.Height-1-y,bmp.Height,specBinLast-specBinFirst);
                        if(bin!=prior){
                            for(int x=0;x<row.Length;x++){
                                double level=(s.Db[offsets[x]+bin]-s.MinDb)*scale;
                                row[x]=HeatColors[(int)Math.Max(0,Math.Min(255,level))];
                            }
                            prior=bin;
                        }
                        Marshal.Copy(row,0,IntPtr.Add(bits.Scan0,y*bits.Stride),row.Length);
                    }
                }finally{bmp.UnlockBits(bits);}
            }catch{bmp.Dispose();throw;}
            heatBitmap=bmp;cachedHeat=s;cachedFirst=specFirst;cachedLast=specLast;cachedBinFirst=specBinFirst;cachedBinLast=specBinLast;
        }
        void DrawHeat(Graphics g,Rectangle a){
            var t=UiTheme.Current;var s=Heat;
            if(s==null){
                DrawLabel(g,"当前选段点数不足，无法生成时频图（需至少 32 点）",UiTheme.Hint,ClientRectangle,t.TextMuted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                return;
            }
            if(a.Width<Px(16)||a.Height<Px(16))return;
            EnsureHeatBitmap(a);g.DrawImageUnscaled(heatBitmap,a.Location);
            double bottomHz=s.Df*specBinFirst,topHz=s.Df*specBinLast;
            double unit=topHz>=1e6?1e6:topHz>=1000?1000:1;
            DrawLabel(g,unit==1e6?"MHz":unit==1000?"kHz":"Hz",UiTheme.Hint,UnitBounds,t.TextSecondary,TextFormatFlags.Right);
            for(int i=0;i<=4;i++){
                int y=a.Bottom-1-(a.Height-1)*i/4;
                DrawLabel(g,F((bottomHz+(topHz-bottomHz)*i/4)/unit),UiTheme.MonoCompact,TickBounds(y),t.TextMuted,TextFormatFlags.Right|TextFormatFlags.VerticalCenter);
            }
            DrawXTicks(g,a,specLast,null);
            var bar=new Rectangle(a.Right+Px(6),a.Top,Px(10),a.Height);
            using(var brush=new LinearGradientBrush(bar,HeatStops[4],HeatStops[0],90f)){
                brush.InterpolationColors=new ColorBlend{Colors=HeatStops.Reverse().ToArray(),Positions=new[]{0f,.25f,.5f,.75f,1f}};
                g.FillRectangle(brush,bar);
            }
            int labelX=bar.Right+Px(3);
            foreach(bool top in new[]{true,false}){
                var rect=new Rectangle(labelX,top?bar.Top:bar.Bottom-UiTheme.MonoCompact.Height,Math.Max(1,Width-labelX),UiTheme.MonoCompact.Height);
                DrawLabel(g,(top?s.MaxDb:s.MinDb).ToString("0.0",CultureInfo.InvariantCulture)+" dBmV",UiTheme.MonoCompact,rect,t.TextSecondary,TextFormatFlags.Left);
            }
            string name="时频 · "+s.SourceName+" · 窗"+s.WindowLength+"点 · Δf "+Hz(s.Df);
            int tagWidth=Math.Min(a.Width,TextRenderer.MeasureText(name,UiTheme.Hint).Width+Px(8));
            var tag=new Rectangle(a.Left+Px(3),a.Top+Px(3),tagWidth,UiTheme.Hint.Height+Px(4));
            Rounded.Box(g,tag,Px(4),t.HudBack,t.HudBorder);
            DrawLabel(g,name,UiTheme.Hint,tag,t.TextPrimary,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
            if(heatSelecting){
                var box=Rectangle.FromLTRB(Math.Min(heatPress.X,heatPointer.X),Math.Min(heatPress.Y,heatPointer.Y),
                    Math.Max(heatPress.X,heatPointer.X),Math.Max(heatPress.Y,heatPointer.Y));
                using(var brush=new SolidBrush(Color.FromArgb(55,Color.LightSkyBlue)))g.FillRectangle(brush,box);
                using(var pen=new Pen(Color.White,Px(1)))g.DrawRectangle(pen,box);
                return;
            }
            var lines=Readout();if(lines.Length==0)return;
            int cx=a.Left+(int)Math.Round((CursorIndex-specFirst)*(a.Width-1)/(double)Math.Max(1,specLast-specFirst));
            int cy=YForBin(specCursorBin);
            using(var pen=new Pen(Color.White){DashStyle=DashStyle.Dash}){
                g.DrawLine(pen,cx,a.Top,cx,a.Bottom-1);g.DrawLine(pen,a.Left,cy,a.Right-1,cy);
            }
            int lineHeight=UiTheme.MonoCompact.Height+Px(2);
            int width=Math.Min(a.Width,lines.Max(v=>TextRenderer.MeasureText(v,UiTheme.MonoCompact).Width)+Px(12));
            var hud=PlaceHud(a,new Size(width,Math.Min(a.Height,3*lineHeight+Px(6))),cx,new List<Rectangle>{tag});
            Rounded.Box(g,hud,Px(4),t.HudBack,t.HudBorder);
            for(int i=0;i<lines.Length;i++)
                DrawLabel(g,lines[i],UiTheme.MonoCompact,new Rectangle(hud.Left+Px(5),hud.Top+Px(3)+i*lineHeight,width-Px(8),lineHeight),t.TextPrimary,TextFormatFlags.EndEllipsis);
        }
        Rectangle DrawSpectrumLegend(Graphics g,Rectangle area,bool floor,bool preview){
            var names=new List<string>();
            if(floor)names.Add("底噪");
            if(preview)names.Add("滤波");
            if(HasPreNoise)names.Add("前段底噪");
            int count=names.Count;
            if(count==0)return Rectangle.Empty;
            var t=UiTheme.Current;
            var font=UiTheme.Hint;
            var measure=TextRenderer.MeasureText(g,"底噪",font,Size.Empty,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine);
            var widths=names.Select(s=>TextRenderer.MeasureText(g,s,font,Size.Empty,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine).Width).ToArray();
            int width=widths.Sum()+count*Px(27),height=measure.Height+Px(6);
            var box=new Rectangle(area.Right-width-Px(7),area.Top+Px(3),width+Px(4),height);
            if(!area.Contains(box))return Rectangle.Empty;
            Rounded.Box(g,box,Px(4),Color.FromArgb(220,t.SurfaceBack),t.Divider);
            int left=box.Left+Px(4);
            for(int i=0;i<count;i++){
                string name=names[i];
                using(var pen=new Pen(name=="前段底噪"?t.Warning:name=="底噪"?t.TextMuted:t.Success,Px(1)){
                    DashStyle=name=="前段底噪"?DashStyle.DashDot:DashStyle.Dash})
                    g.DrawLine(pen,left,box.Top+height/2,left+Px(15),box.Top+height/2);
                DrawLabel(g,name,font,new Rectangle(left+Px(18),box.Top,widths[i]+Px(2),height),t.TextSecondary,TextFormatFlags.VerticalCenter);
                left+=widths[i]+Px(27);
            }
            return box;
        }
        Rectangle PlaceHud(Rectangle area,Size size,int cursorX,List<Rectangle> occupied){
            int gap=Px(4);
            int right=cursorX+Px(8),left=cursorX-size.Width-Px(8);
            int[] sides=right+size.Width<=area.Right?new[]{right,left}:new[]{left,right};
            var tops=new List<int>{area.Top+Px(2)};
            foreach(var r in occupied)tops.Add(r.Bottom+gap);
            tops.Sort();
            var best=Rectangle.Empty;long least=long.MaxValue;
            foreach(int top in tops)foreach(int side in sides){
                var candidate=new Rectangle(Math.Max(area.Left,Math.Min(side,area.Right-size.Width)),
                    Math.Max(area.Top,Math.Min(top,area.Bottom-size.Height)),size.Width,size.Height);
                long overlap=0;
                foreach(var r in occupied){
                    var intersection=Rectangle.Intersect(candidate,Rectangle.Inflate(r,gap,gap));
                    overlap+=(long)intersection.Width*intersection.Height;
                }
                if(overlap==0)return candidate;
                if(overlap<least){least=overlap;best=candidate;}
            }
            return best;
        }
        static Rectangle PlacePeakLabel(Rectangle area,Rectangle anchor,List<Rectangle> placed){
            if(area.Contains(anchor) && !placed.Any(anchor.IntersectsWith))return anchor;
            // Candidate edges include the plot boundaries and the free space beside each label.
            var xs=new List<int>{anchor.X,area.Left,area.Right-anchor.Width};
            var ys=new List<int>{anchor.Y,area.Top,area.Bottom-anchor.Height};
            foreach(var r in placed){
                xs.Add(r.Right+2);xs.Add(r.Left-anchor.Width-2);
                ys.Add(r.Top-anchor.Height-2);ys.Add(r.Bottom+2);
            }
            var best=Rectangle.Empty;double distance=double.PositiveInfinity;
            foreach(int x in xs)foreach(int y in ys){
                var candidate=new Rectangle(x,y,anchor.Width,anchor.Height);
                if(!area.Contains(candidate) || placed.Any(candidate.IntersectsWith))continue;
                double dx=x-anchor.X,dy=y-anchor.Y,cost=dx*dx+dy*dy;
                if(cost<distance){best=candidate;distance=cost;}
            }
            return best;
        }
    }
}

