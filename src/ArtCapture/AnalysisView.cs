using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed class AnalysisView : Panel
    {
        sealed class ChannelChip : ModernButton
        {
            internal int ColorIndex;
            protected override void OnPaint(PaintEventArgs e)
            {
                var t=UiTheme.Current;var color=t.Channels[ColorIndex%t.Channels.Length];
                Rounded.ClearParent(e.Graphics,this);
                Rounded.Box(e.Graphics,ClientRectangle,Height/2,Checked?t.InfoSoft:t.SurfaceBack,Checked?color:t.Border);
                int dot=Math.Max(5,DeviceDpi/14);
                using(var brush=new SolidBrush(color)) e.Graphics.FillEllipse(brush,dot,(Height-dot)/2,dot,dot);
                Rounded.Text(e.Graphics,Text,Font,new Rectangle(dot*2,0,Width-dot*2,Height),t.TextPrimary);
            }
        }
        sealed class TabButton : ModernButton
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                var t=UiTheme.Current;e.Graphics.Clear(t.SurfaceBack);
                Rounded.Text(e.Graphics,Text,Font,ClientRectangle,Checked?t.Primary:t.TextSecondary);
                if(Checked)using(var p=new Pen(t.Primary,Math.Max(2,DeviceDpi/48)))e.Graphics.DrawLine(p,3,Height-2,Width-3,Height-2);
            }
        }
        struct ViewPreferences
        {
            internal bool Welch,RemoveMean,Floor,PreNoise,Linear,LogX,ShowTimeAxis;
            internal int Window, StftSize, BurstOrigin, BurstMaxWindow;
            internal static ViewPreferences Defaults {get{return new ViewPreferences{Welch=true,RemoveMean=true,Floor=true};}}
        }
        const string AnalysisPreferencesKey = @"Software\ArtCapture\Analysis";
        readonly bool persistPreferences;
        static ViewPreferences preferences=ViewPreferences.Defaults;

        void LoadPreferences()
        {
            preferences = ViewPreferences.Defaults;
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(AnalysisPreferencesKey))
                {
                    if (key == null) return;
                    Func<string, int, int, int> read = (name, fallback, maximum) => {
                        var value = key.GetValue(name);
                        return value is int && (int)value >= 0 && (int)value <= maximum ? (int)value : fallback;
                    };
                    preferences = new ViewPreferences {
                        Welch = read("Welch", 1, 1) == 1, RemoveMean = read("RemoveMean", 1, 1) == 1,
                        Floor = read("Floor", 1, 1) == 1, PreNoise = read("PreNoise", 0, 1) == 1,
                        Linear = read("Linear", 0, 1) == 1, LogX = read("LogX", 0, 1) == 1,
                        ShowTimeAxis = read("ShowTimeAxis", 0, 1) == 1, Window = read("Window", 0, 2),
                        StftSize = read("StftSize", 0, 7), BurstOrigin = read("BurstOrigin", 0, 2),
                        BurstMaxWindow = read("BurstMaxWindow", 0, 4)
                    };
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }

        internal void SavePreferences()
        {
            if (!persistPreferences || Environment.GetEnvironmentVariable("ARTCAPTURE_NO_PREFS") == "1") return;
            var values = new Dictionary<string, int> {
                { "Welch", preferences.Welch ? 1 : 0 }, { "Window", preferences.Window },
                { "RemoveMean", preferences.RemoveMean ? 1 : 0 }, { "Floor", preferences.Floor ? 1 : 0 },
                { "PreNoise", preferences.PreNoise ? 1 : 0 }, { "Linear", preferences.Linear ? 1 : 0 },
                { "LogX", preferences.LogX ? 1 : 0 }, { "ShowTimeAxis", preferences.ShowTimeAxis ? 1 : 0 },
                { "StftSize", preferences.StftSize }, { "BurstOrigin", preferences.BurstOrigin },
                { "BurstMaxWindow", preferences.BurstMaxWindow }
            };
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(AnalysisPreferencesKey))
                    foreach (var value in values) key.SetValue(value.Key, value.Value);
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }
        internal static void ResetSessionPreferences(){preferences=ViewPreferences.Defaults;}
        ModernButton applyBandPass, enableDampedFit, showDampedFit, showFitResidual, copyFit;
        readonly Label fitSummary=new Label{AutoSize=true,Font=UiTheme.MonoCompact}, clipNotice=new Label{AutoSize=true,Font=UiTheme.Hint};
        string estimate="";
        readonly List<AnalysisTrace> available;
        readonly HashSet<AnalysisTrace> selected=new HashSet<AnalysisTrace>();
        internal AnalysisTrace Primary;
        internal AnalysisResult[] Results=new AnalysisResult[0];
        internal AnalysisResult Main {get{return Results.FirstOrDefault(r=>r.Trace==Primary);}}
        readonly Panel page=new Panel(), left=new Panel(),right=new SectionCard(), bodyScroll=new Panel{AutoScroll=true};
        readonly FlowLayoutPanel top=new FlowLayoutPanel(), chips=new FlowLayoutPanel(),spectools=new FlowLayoutPanel(),timetools=new FlowLayoutPanel(), tabs=new FlowLayoutPanel();
        readonly SplitContainer columns=new SplitContainer(), plots=new SplitContainer{Orientation=Orientation.Horizontal};
        readonly SectionCard spectrumCard=new SectionCard(),timeCard=new SectionCard();
        readonly TableLayoutPanel kpis=new TableLayoutPanel{ColumnCount=4,RowCount=1};
        readonly Label[] metric=new Label[4], detail=new Label[4];
        readonly Label status=new Label(),interval=new Label();
        internal readonly AnalysisPlot SpectrumPlot=new AnalysisPlot(true),TimePlot=new AnalysisPlot(false);
        readonly ThemedComboBox burstOrigin=new ThemedComboBox(), burstMaxWindow=new ThemedComboBox();
        readonly ThemedComboBox stftSize=new ThemedComboBox();
        readonly ThemedComboBox range=new ThemedComboBox(),window=new ThemedComboBox(),filter=new ThemedComboBox(),segment=new ThemedComboBox();
        readonly ThemedNumericUpDown firstBox=new ThemedNumericUpDown(),lastBox=new ThemedNumericUpDown(),
            threshold=new ThemedNumericUpDown(),minHz=new ThemedNumericUpDown(),maxHz=new ThemedNumericUpDown(),
            cut1=new ThemedNumericUpDown(),cut2=new ThemedNumericUpDown(),q=new ThemedNumericUpDown(),topK=new ThemedNumericUpDown();
        readonly Font big=new Font("Consolas",15.5f,FontStyle.Bold);
        readonly ModernButton pick=new ModernButton(),export=new ModernButton(),units=new ModernButton(),estimator=new ModernButton();
        readonly DataGridView peaks=Grid(),matrix=Grid(),stats=Grid();
        readonly Panel[] pages={new Panel(),new Panel(),new Panel()};
        readonly ModernButton[] tabButtons=new ModernButton[3];
        const string CurveShortcuts="左键框选/锁点 · 移鼠测差 · 右键解锁 · 滚轮缩放 · 双击复位 · ←/→ 逐点";
        readonly Label shortcuts=new Label{Name="analysisShortcuts",Font=UiTheme.Hint,TextAlign=ContentAlignment.MiddleRight,
            Text=CurveShortcuts};
        readonly SectionCard compareDetail=new SectionCard{Name="channelCompareDetail",Dock=DockStyle.Bottom};
        readonly Label compareText=new Label{Dock=DockStyle.Fill,Font=UiTheme.Hint};
        ModernButton overlayTime,preNoiseCompare,recommendFilter,clearNotch;
        readonly Label comparison=new Label{AutoSize=true};
        readonly Label estimateClipNotice=new Label{Name="estimateClipNotice",AutoSize=true,Font=UiTheme.Hint,Visible=false};
        ContextMenuStrip activeMenu;
        Action fitFrequencyPage;
        CancellationTokenSource running;
        bool building=true,relative,welch=true,removeMean=true,detrend,laying;
        double notch;
        internal event Action CloseRequested;
        int Px(int n){return (int)Math.Round(n*DeviceDpi/96.0);}
        static string F(double v){return AnalysisPlot.F(v);}
        static string Hz(double v){return AnalysisPlot.Hz(v);}
        static string T(double v){return double.IsNaN(v)?"不适用":AnalysisPlot.Time(v);}
        static ModernButton Button(string name,string text,Action click){
            var b=new ModernButton{Name=name,Text=text,Font=UiTheme.ToolSmall,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Margin=new Padding(2)};
            b.Click+=delegate{click();};return b;
        }
        ModernButton Toggle(FlowLayoutPanel p,string name,string text,bool on,Action<bool> changed){
            ModernButton b=null;b=Button(name,text,delegate{b.Checked=!b.Checked;b.Invalidate();changed(b.Checked);});
            b.Role=ButtonRole.Toggle;b.Checked=on;b.DimWhenOff=true;p.Controls.Add(b);return b;
        }
        Label Caption(string s){return new Label{Text=s,AutoSize=true,Font=UiTheme.Hint,Margin=new Padding(Px(4),Px(6),0,0)};}
        void Line(FlowLayoutPanel p){var line=new Panel{Width=1,Height=Px(20),Name="analysisDivider",Margin=new Padding(Px(4))};line.Paint+=delegate(object sender,PaintEventArgs e){e.Graphics.Clear(UiTheme.Current.Divider);};p.Controls.Add(line);}
        void Combo(FlowLayoutPanel p,ComboBox box,string name,int w,params string[] items){
            box.Name=name;box.Font=UiTheme.ToolSmall;box.DropDownStyle=ComboBoxStyle.DropDownList;box.Width=Px(w);box.Items.AddRange(items);box.SelectedIndex=0;p.Controls.Add(box);}
        void Number(FlowLayoutPanel p,NumericUpDown box,string name,decimal min,decimal max,decimal val,int w){
            box.Name=name;box.Font=UiTheme.MonoCompact;box.Minimum=min;box.Maximum=max;box.Value=val;box.Width=Px(w);p.Controls.Add(box);}
        static DataGridView Grid(){
            return new DataGridView{ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
                RowHeadersVisible=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,BorderStyle=BorderStyle.None,
                AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.DisplayedCells,EnableHeadersVisualStyles=false,Font=UiTheme.Hint,Dock=DockStyle.Fill};
        }
        static void Columns(DataGridView g,params string[] names){foreach(string name in names){var c=new DataGridViewTextBoxColumn{HeaderText=name,SortMode=DataGridViewColumnSortMode.NotSortable};g.Columns.Add(c);}}
        internal AnalysisView(List<AnalysisTrace> all,AnalysisTrace primary) : this(all, primary, false) { }

        internal AnalysisView(List<AnalysisTrace> all,AnalysisTrace primary,bool persist){
            persistPreferences = persist && Environment.GetEnvironmentVariable("ARTCAPTURE_NO_PREFS") != "1";
            if (persistPreferences) LoadPreferences();
            available=all;Primary=primary;selected.Add(primary);Name="analysisView";Dock=DockStyle.Fill;Font=UiTheme.Sidebar;
            Controls.AddRange(new Control[]{top,interval,status,shortcuts,bodyScroll});bodyScroll.Controls.Add(page);page.Controls.Add(columns);columns.Panel1.Controls.Add(left);left.Dock=DockStyle.Fill;
            columns.Panel2.Controls.Add(right);right.Dock=DockStyle.Fill;left.Controls.AddRange(new Control[]{kpis,plots});
            columns.FixedPanel=FixedPanel.Panel2;columns.SplitterWidth=Px(7);plots.SplitterWidth=Px(7);
            columns.Paint+=DrawGrip;plots.Paint+=DrawGrip;
            columns.Panel1MinSize=50;columns.Panel2MinSize=50;plots.Panel1MinSize=50;plots.Panel2MinSize=50;
            plots.Panel1.Controls.Add(spectrumCard);plots.Panel2.Controls.Add(timeCard);
            spectrumCard.Dock=timeCard.Dock=DockStyle.Fill;
            SpectrumPlot.Parent=spectrumCard;TimePlot.Parent=timeCard;
            top.Padding=new Padding(Px(3));
            var back=Button("backFromAnalysis","← 返回波形",delegate{if(CloseRequested!=null)CloseRequested();});back.Role=ButtonRole.Primary;top.Controls.Add(back);
            pick.Name="analysisChannels";pick.AutoSize=true;pick.Click+=delegate{ChannelMenu();};top.Controls.Add(pick);Line(top);
            top.Controls.Add(Caption("区间"));Combo(top,range,"analysisRange",111,"触发后","触发前底噪","全段","当前视野","自定义区间");
            Number(top,firstBox,"analysisFirst",0,1000000,0,74);top.Controls.Add(Caption("至"));Number(top,lastBox,"analysisLast",0,1000000,primary.Data.Length-1,74);
            relative=SpectrumPlot.ShowTimeAxis=TimePlot.ShowTimeAxis=preferences.ShowTimeAxis;
            units.Text=relative?"µs":"点";units.AutoSize=true;units.Click+=delegate{preferences.ShowTimeAxis=relative=!relative;SpectrumPlot.ShowTimeAxis=TimePlot.ShowTimeAxis=relative;SpectrumPlot.Invalidate();TimePlot.Invalidate();UpdateRangeInputs();};top.Controls.Add(units);Line(top);
            welch=preferences.Welch;removeMean=preferences.RemoveMean;
            estimator.Text=welch?"Welch 降噪谱":"单窗 FFT";estimator.Name="analysisEstimator";estimator.AutoSize=true;estimator.Click+=delegate{preferences.Welch=welch=!welch;estimator.Text=welch?"Welch 降噪谱":"单窗 FFT";Recalculate();};top.Controls.Add(estimator);
            Combo(top,window,"analysisWindow",116,"Hann","Blackman-Harris","Rectangular");window.SelectedIndex=preferences.Window;
            Toggle(top,"analysisDC","去直流",removeMean,v=>{preferences.RemoveMean=removeMean=v;Recalculate();});
            export.Text="导出 ▾";export.Name="analysisExport";export.AutoSize=true;export.Click+=delegate{ExportMenu();};top.Controls.Add(export);
            for(int i=0;i<4;i++){
                kpis.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,25));var box=new SectionCard{Dock=DockStyle.Fill,Margin=new Padding(0,0,Px(i==3?0:6),0)};
                kpis.Controls.Add(box,i,0);int idx=i;
                box.Paint+=delegate(object sender,PaintEventArgs e){using(var b=new SolidBrush(Ink(idx)))e.Graphics.FillRectangle(b,1,Px(9),Px(3),box.Height-Px(18));};
                var label=Caption(new[]{"主信号频率","主要噪声频率","信噪比 / 失真","选段时域幅值"}[i]);label.Font=UiTheme.CardTitle;
                metric[i]=new Label{Font=big,AutoEllipsis=true};detail[i]=new Label{Font=UiTheme.Hint,AutoEllipsis=true};
                box.Controls.AddRange(new Control[]{label,metric[i],detail[i]});
                box.Resize+=delegate{int x=Px(10),w=Math.Max(1,box.Width-2*x);label.Location=new Point(x,Px(5));metric[idx].SetBounds(x,Px(26),w,Px(30));detail[idx].SetBounds(x,Px(56),w,Math.Max(Px(18),box.Height-Px(57)));};
            }
            BuildChartHeader(spectrumCard,SpectrumPlot,chips,spectools,"频谱叠加");
            BuildChartHeader(timeCard,TimePlot,null,timetools,"时域与选段");
            SpectrumPlot.Linear=preferences.Linear;SpectrumPlot.LogX=preferences.LogX;SpectrumPlot.Floor=preferences.Floor;
            Toggle(spectools,"linearAmplitude",preferences.Linear?"线性 mV":"dBmV",preferences.Linear,v=>{preferences.Linear=SpectrumPlot.Linear=v;spectools.Controls["linearAmplitude"].Text=v?"线性 mV":"dBmV";SpectrumPlot.Invalidate();});
            Toggle(spectools,"logFrequency",preferences.LogX?"对数频率":"线性频率",preferences.LogX,v=>{preferences.LogX=SpectrumPlot.LogX=v;spectools.Controls["logFrequency"].Text=v?"对数频率":"线性频率";SpectrumPlot.Invalidate();});
            Toggle(spectools,"noiseFloor","底噪线",preferences.Floor,v=>{preferences.Floor=SpectrumPlot.Floor=v;SpectrumPlot.Invalidate();});
            preNoiseCompare=Toggle(spectools,"preNoiseCompare","前段底噪谱",preferences.PreNoise && primary.Record.PreTriggerPoints>=64,v=>{preferences.PreNoise=SpectrumPlot.PreNoiseVisible=v;SpectrumPlot.Invalidate();Recalculate();});
            Toggle(spectools,"spectrogramMode","时频图",false,on=>{
                SpectrumPlot.SpectrogramMode=on;stftSize.Enabled=on;
                shortcuts.Text=on?"左键框选放大/锁点 · 滚轮缩时 · Shift+滚轮缩频 · 右键解锁 · 双击复位":CurveShortcuts;Arrange();
                foreach(string key in new[]{"linearAmplitude","logFrequency","noiseFloor"})spectools.Controls[key].Enabled=!on;
                SpectrumPlot.SetCursor(-1);SpectrumPlot.Invalidate();Recalculate();
            });
            spectools.Controls.Add(Button("resetSpectrum","复位",SpectrumPlot.Reset));
            Toggle(timetools,"showRaw","原始",true,v=>{TimePlot.Raw=v;TimePlot.RefreshCurves();});
            overlayTime=Toggle(timetools,"overlayTime","多路叠加",false,on=>{
                TimePlot.OverlayChannels=on;timetools.Controls["showRaw"].Enabled=!on;TimePlot.RefreshCurves();
            });
            overlayTime.Enabled=false;
            Toggle(timetools,"showFiltered","滤波后",true,v=>{TimePlot.Filtered=v;TimePlot.RefreshCurves();});
            Toggle(timetools,"showResidual","噪声残差",false,v=>{TimePlot.Residual=v;TimePlot.RefreshCurves();});
            timetools.Controls.Add(Button("resetTime","全段视野",TimePlot.Reset));
            showDampedFit=Toggle(timetools,"showDampedFit","拟合曲线",false,v=>{TimePlot.ShowFit=v;TimePlot.RefreshCurves();});
            showFitResidual=Toggle(timetools,"showFitResidual","拟合残差",false,v=>{TimePlot.ShowFitResidual=v;TimePlot.RefreshCurves();});
            showDampedFit.Enabled=showFitResidual.Enabled=false;
            timetools.Controls.Add(Button("locateBurst","定位放电段",delegate{
                int start=burstOrigin.SelectedIndex==2?TimePlot.ViewFirst:burstOrigin.SelectedIndex==1?Primary.Record.PreTriggerPoints:0;
                int end=burstOrigin.SelectedIndex==2?TimePlot.ViewLast:Primary.Data.Length-1;
                if(end-start+1<32){status.Text="定位区间不足 32 点，请扩大视野或更改定位起点。";return;}
                double[] limits={200e-6,.001,.005,.020,0};
                var bounds=SignalAnalysis.LocateBurst(Primary.Data,Primary.Record.SampleRateHertz,start,end,limits[burstMaxWindow.SelectedIndex]);
                if(bounds==null){status.Text="未找到有足够样点的放电起跳。";return;}
                SelectRange(bounds[0],bounds[1]);
            }));
            TimePlot.SelectedRange+=SelectRange;
            SpectrumPlot.BandChanged+=UpdateBandEstimate;
            BuildTabs();
            range.SelectedIndexChanged+=delegate{if(!building){if(range.SelectedIndex!=4)UpdateRangeInputs();Recalculate();}};
            window.SelectedIndexChanged+=delegate{preferences.Window=window.SelectedIndex;Recalculate();};
            foreach(var box in new[]{firstBox,lastBox})box.ValueChanged+=delegate{if(!building){building=true;range.SelectedIndex=4;building=false;Recalculate();}};
            status.Font=UiTheme.MonoCompact;status.AutoEllipsis=true;interval.Font=UiTheme.Hint;interval.AutoEllipsis=true;
            status.TextChanged+=delegate{Arrange();};SizeChanged+=delegate{Arrange();};columns.SplitterMoved+=delegate{ArrangeLeft();};
            UiTheme.ThemeChanged+=Restyle;
            building=false;UpdateRangeInputs();Restyle();Arrange();
        }
        Color Ink(int idx){var t=UiTheme.Current;return new[]{t.Primary,t.Warning,t.Success,t.TextSecondary}[idx];}
        void BuildChartHeader(Control card,AnalysisPlot plot,FlowLayoutPanel legend,FlowLayoutPanel tools,string text){
            var header=new FlowLayoutPanel{Dock=DockStyle.Top,WrapContents=true,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Padding=new Padding(Px(5)),Margin=Padding.Empty};
            var title=Caption(text);title.Font=UiTheme.CardTitle;header.Controls.Add(title);
            if(legend!=null){legend.AutoSize=true;legend.AutoSizeMode=AutoSizeMode.GrowAndShrink;header.Controls.Add(legend);}
            tools.AutoSize=true;tools.AutoSizeMode=AutoSizeMode.GrowAndShrink;header.Controls.Add(tools);card.Controls.Add(header);plot.BringToFront();
        }
        void SelectRange(int a,int b){building=true;range.SelectedIndex=4;SetBox(firstBox,DisplayIndex(a));SetBox(lastBox,DisplayIndex(b));building=false;Recalculate();}
        decimal DisplayIndex(int i){return relative?((decimal)i-Primary.Record.PreTriggerPoints)*1000000/Primary.Record.SampleRateHertz:i;}
        int IndexOf(decimal value){return relative?(int)Math.Round(value*Primary.Record.SampleRateHertz/1000000)+Primary.Record.PreTriggerPoints:(int)value;}
        static void SetBox(NumericUpDown b,decimal value){b.Value=Math.Min(b.Maximum,Math.Max(b.Minimum,value));}
        void UpdateRangeInputs(){
            bool old=building;building=true;int p=Primary.Record.PreTriggerPoints,n=Primary.Data.Length;
            int a=0,b=n-1;
            switch(range.SelectedIndex){case 0:a=p;break;case 1:b=p-1;break;case 3:a=Primary.ViewFirst;b=Primary.ViewLast;break;case 4:if(Main!=null){a=Main.First;b=Main.Last;}break;}
            foreach(var box in new[]{firstBox,lastBox}){box.DecimalPlaces=relative?4:0;box.Minimum=DisplayIndex(0);box.Maximum=DisplayIndex(n-1);box.Increment=relative?1000000m/Primary.Record.SampleRateHertz:1;}
            SetBox(firstBox,DisplayIndex(a));SetBox(lastBox,DisplayIndex(b));units.Text=relative?"µs":"点";building=old;
        }
        void BuildTabs(){
            right.Controls.Add(tabs);tabs.Dock=DockStyle.Top;tabs.Height=Px(38);tabs.WrapContents=false;
            for(int i=0;i<3;i++){
                int idx=i;var b=new TabButton{Name="analysisTab"+i,Text=new[]{"频率与滤波","多通道汇总","时域与脉冲"}[i],AutoSize=true,Font=UiTheme.ToolSmall};
                b.Click+=delegate{ShowTab(idx);};tabButtons[i]=b;tabs.Controls.Add(b);
                right.Controls.Add(pages[i]);pages[i].Dock=DockStyle.Fill;
            }
            Columns(peaks,"类别","频率","mVpk","dBc","+dB");peaks.Columns.Add(new DataGridViewButtonColumn{HeaderText="",Name="notchPeak"});
            peaks.DefaultCellStyle.Padding=Padding.Empty;
            peaks.ColumnHeadersDefaultCellStyle.Padding=Padding.Empty;
            peaks.Columns[5].AutoSizeMode=DataGridViewAutoSizeColumnMode.None;
            peaks.CellPainting+=PaintPeakType;
            foreach(DataGridViewColumn c in peaks.Columns.Cast<DataGridViewColumn>().Skip(1).Take(4)){
                c.DefaultCellStyle.Font=UiTheme.MonoCompact;c.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleRight;
            }
            peaks.CellClick+=delegate(object sender,DataGridViewCellEventArgs e){
                if(e.RowIndex<0 || Main==null)return;var peak=peaks.Rows[e.RowIndex].Tag as AnalysisPeak;if(peak==null)return;
                SpectrumPlot.Highlight=peak.Hz;SpectrumPlot.Invalidate();
                if(e.ColumnIndex==5 && peak.Harmonic==0){notch=peak.Hz;if(filter.SelectedIndex!=4)filter.SelectedIndex=4;else Recalculate();}
            };
            var settings=new FlowLayoutPanel{Dock=DockStyle.Bottom,WrapContents=true,AutoScroll=true,Padding=new Padding(4)};
            Func<string,Control,Label> add=(s,c)=>{
                var pair=new FlowLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,WrapContents=false,Margin=new Padding(1)};
                var label=new FieldLabel{Text=s,AutoSize=true,Font=UiTheme.Hint,Margin=new Padding(Px(4),Px(6),0,0)};
                pair.Controls.Add(label);pair.Controls.Add(c);settings.Controls.Add(pair);
                UiTheme.BindField(c,label);return label;
            };
            var dummy=new FlowLayoutPanel();
            Number(dummy,threshold,"peakThreshold",6,30,10,45);add("阈值 dB",threshold);
            Number(dummy,minHz,"searchLow",0,50000000,0,78);add("主频下限 Hz",minHz);
            Number(dummy,maxHz,"searchHigh",0,50000000,0,78);add("上限 Hz (0=全带)",maxHz);
            Combo(dummy,segment,"welchSize",78,"1024","2048","4096","8192","16384","32768","65536");segment.SelectedIndex=2;add("Welch 点数",segment);
            Combo(dummy,stftSize,"stftSize",76,"自动","256","512","1024","2048","4096","8192","16384");
            add("时频窗长",stftSize);stftSize.Enabled=SpectrumPlot.SpectrogramMode;
            stftSize.SelectedIndex = preferences.StftSize;
            stftSize.SelectedIndexChanged+=delegate{preferences.StftSize=stftSize.SelectedIndex;Recalculate();};
            Toggle(settings,"analysisDetrend","去趋势",false,v=>{detrend=v;Recalculate();});
            Combo(dummy,filter,"analysisFilter",74,"关闭","低通","高通","带通","陷波");add("预览滤波",filter);
            Number(dummy,cut1,"cutLow",1,50000000,10000,76);var lowLabel=add("截止 Hz",cut1);
            Number(dummy,cut2,"cutHigh",1,50000000,20000,76);add("高截止 Hz",cut2);
            Number(dummy,q,"notchQ",1,1000,12,49);add("Q",q);Number(dummy,topK,"notchCount",1,12,1,44);add("陷波 Top K",topK);
            recommendFilter=Button("recommendFilter","一键推荐",RecommendFilter);
            clearNotch=Button("clearNotch","自动 Top K",delegate{notch=0;Recalculate();});
            clearNotch.Enabled=recommendFilter.Enabled=false;
            applyBandPass=Button("applyBandPass","设为带通",ApplyBandPass);
            applyBandPass.Enabled=false;
            settings.Controls.AddRange(new Control[]{recommendFilter,clearNotch,applyBandPass});
            dummy.Dispose();
            var column=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,AutoScroll=true,WrapContents=false,Padding=new Padding(Px(6))};
            pages[0].Controls.Add(column);peaks.Dock=settings.Dock=DockStyle.None;settings.AutoScroll=false;
            var preview=new SectionCard();comparison.Font=UiTheme.MonoCompact;comparison.Location=new Point(Px(8),Px(8));preview.Controls.AddRange(new Control[]{comparison,estimateClipNotice});
            foreach(var pair in new[]{new KeyValuePair<string,Control>("显著频率",peaks),new KeyValuePair<string,Control>("识别与滤波参数",settings),new KeyValuePair<string,Control>("选段估计",preview)}){
                var heading=Caption(pair.Key);heading.Font=UiTheme.CardTitle;column.Controls.Add(heading);column.Controls.Add(pair.Value);
            }
            fitFrequencyPage=delegate{
                int width=Math.Max(Px(190),column.ClientSize.Width-column.Padding.Horizontal-peaks.Margin.Horizontal);
                peaks.Width=settings.Width=preview.Width=width;
                peaks.Columns[5].Width=Px(40);
                peaks.Height=Math.Max(Px(75),Math.Min(Math.Max(Px(160),pages[0].Height/2),peaks.ColumnHeadersHeight+(peaks.Rows.Count+1)*peaks.RowTemplate.Height+3));
                settings.Height=settings.GetPreferredSize(new Size(width,0)).Height+Px(8);
                comparison.MaximumSize=estimateClipNotice.MaximumSize=new Size(width-Px(18),0);
                estimateClipNotice.Location=new Point(comparison.Left,comparison.Top+comparison.PreferredHeight+Px(4));
                preview.Height=estimateClipNotice.Text.Length==0?comparison.PreferredHeight+Px(18):
                    estimateClipNotice.Top+estimateClipNotice.PreferredHeight+Px(9);
            };
            column.ClientSizeChanged+=delegate{fitFrequencyPage();};comparison.TextChanged+=delegate{fitFrequencyPage();};estimateClipNotice.TextChanged+=delegate{fitFrequencyPage();};
            Columns(matrix,"通道","主频","主噪声","SNR","Vpp","ΔN","Δt","r","Δφ","幅比","幅比 dB");
            matrix.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.None;
            matrix.DefaultCellStyle.Padding=Padding.Empty;
            matrix.Columns[3].ToolTipText="信噪比 (dB)";
            matrix.Columns[4].ToolTipText="峰峰值 (mV)";
            matrix.Columns[8].ToolTipText="相位差 (°)";
            matrix.CellFormatting+=delegate(object sender,DataGridViewCellFormattingEventArgs e){
                if(e.RowIndex<0 || e.ColumnIndex<1 || e.ColumnIndex>5 || e.Value==null)return;
                string full=e.Value.ToString();
                matrix.Rows[e.RowIndex].Cells[e.ColumnIndex].ToolTipText=full;
                if(e.ColumnIndex<=2)e.Value=full.Replace(" MHz","M").Replace(" kHz","k").Replace(" Hz","");
                else{
                    double value;
                    if(double.TryParse(full,NumberStyles.Float,CultureInfo.InvariantCulture,out value))
                        e.Value=value.ToString("0.##",CultureInfo.InvariantCulture);
                }
                e.FormattingApplied=true;
            };
            compareDetail.Padding=new Padding(Px(8),Px(5),Px(8),Px(5));compareDetail.Controls.Add(compareText);
            compareDetail.SizeChanged+=delegate{FitCompareDetail();};
            pages[1].Controls.Add(matrix);pages[1].Controls.Add(compareDetail);var copy=Button("copyAnalysis","复制汇总",()=>Copy());copy.Dock=DockStyle.Bottom;pages[1].Controls.Add(copy);matrix.BringToFront();
            matrix.SelectionChanged+=delegate{UpdateCompareDetail();};
            matrix.CellDoubleClick+=delegate(object sender,DataGridViewCellEventArgs e){if(e.RowIndex>=0 && matrix.Rows[e.RowIndex].Tag is AnalysisResult)ChoosePrimary(((AnalysisResult)matrix.Rows[e.RowIndex].Tag).Trace);};
            Columns(stats,"参数","原始","滤波后","残差");pages[2].Controls.Add(stats);
            var fitPanel=new FlowLayoutPanel{Dock=DockStyle.Top,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoSize=true,Padding=new Padding(Px(5))};
            var actions=new FlowLayoutPanel{AutoSize=true,WrapContents=false};
            enableDampedFit=Toggle(actions,"enableDampedFit","欠阻尼拟合",false,v=>{
                TimePlot.ShowFit=showDampedFit.Checked=v;
                if(!v)TimePlot.ShowFitResidual=showFitResidual.Checked=false;
                Recalculate();
            });
            copyFit=Button("copyDampedFit","复制拟合",delegate{if(Main!=null && Main.Fit!=null)Clipboard.SetText(fitSummary.Text);});
            var location=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=Padding.Empty};
            var originLabel=new FieldLabel{Text="定位起点",AutoSize=true,Font=UiTheme.Hint,Margin=new Padding(0,Px(5),0,0)};
            var limitLabel=new FieldLabel{Text="定位上限",AutoSize=true,Font=UiTheme.Hint,Margin=new Padding(Px(4),Px(5),0,0)};
            location.Controls.Add(originLabel);Combo(location,burstOrigin,"burstOrigin",76,"全段","触发点","当前视野");
            location.Controls.Add(limitLabel);Combo(location,burstMaxWindow,"burstMaxWindow",72,"200 µs","1 ms","5 ms","20 ms","不限");
            burstOrigin.SelectedIndex = preferences.BurstOrigin;
            burstMaxWindow.SelectedIndex = preferences.BurstMaxWindow;
            burstOrigin.SelectedIndexChanged += delegate { preferences.BurstOrigin = burstOrigin.SelectedIndex; };
            burstMaxWindow.SelectedIndexChanged += delegate { preferences.BurstMaxWindow = burstMaxWindow.SelectedIndex; };
            UiTheme.BindField(burstOrigin,originLabel);UiTheme.BindField(burstMaxWindow,limitLabel);
            actions.Controls.Add(copyFit);fitPanel.Controls.AddRange(new Control[]{actions,location,fitSummary,clipNotice});pages[2].Controls.Add(fitPanel);stats.BringToFront();
            fitPanel.SizeChanged+=delegate{int w=Math.Max(Px(140),fitPanel.ClientSize.Width-Px(18));clipNotice.MaximumSize=fitSummary.MaximumSize=new Size(w,0);};
            foreach(var box in new[]{threshold,minHz,maxHz,cut1,cut2,q,topK})box.ValueChanged+=delegate{if(box==topK)notch=0;Recalculate();};
            Action updateFilterFields=delegate{
                var mode=(AnalysisFilter)filter.SelectedIndex;
                bool band=mode==AnalysisFilter.BandPass;
                lowLabel.Text=band?"低截止 Hz":"截止 Hz";
                cut1.Enabled=band||mode==AnalysisFilter.LowPass||mode==AnalysisFilter.HighPass;
                cut2.Enabled=band;q.Enabled=topK.Enabled=mode==AnalysisFilter.Notch;
            };
            updateFilterFields();
            segment.SelectedIndexChanged+=delegate{Recalculate();};
            filter.SelectedIndexChanged+=delegate{updateFilterFields();if(filter.SelectedIndex!=4)notch=0;Recalculate();};
            ShowTab(0);
        }
        void UpdateCompareDetail(){
            var row=matrix.SelectedRows.Count==0?Main:matrix.SelectedRows[0].Tag as AnalysisResult;
            if(row==null){compareText.Text="请选择通道";return;}
            var s=row.Spectrum;
            compareText.Text=row.Trace.Name+(row.Trace==Primary?" · 主参考通道":"  相对 "+Primary.Name)
                +"\n主频 "+(s.Main==null?"—":Hz(s.Main.Hz))+" · 主噪声 "+(s.Noise==null?"—":Hz(s.Noise.Hz))
                +"\nSNR "+F(s.Snr)+" dB · SINAD "+F(s.Sinad)+" dB · THD "+F(s.Thd)+"%"
                +"\nΔN "+F(row.Lag)+" 点 · Δt "+T(row.Lag/row.Trace.Record.SampleRateHertz)+" · r "+F(row.Correlation)
                +"\nΔφ "+F(row.Phase)+"° · 幅比 "+F(row.Ratio)+" 倍 / "+(row.Ratio>0?F(SignalAnalysis.Db(row.Ratio)):"—")+" dB";
            var fit=row.Fit;
            if(fit!=null && !fit.IsReliable)compareText.Text+="\n拟合不可用 · R² "+F(fit.RSquared);
            else if(fit!=null)compareText.Text+="\n拟合 fd "+Hz(fit.FdHz)+" · τ "+T(fit.DecayTimeSec)+" · ζ "+F(fit.DampingRatio)
                +" · R² "+F(fit.RSquared)+" · 首负/正峰 "+F(fit.NegativePeak)+"/"+F(fit.PositivePeak)+" mV";
            FitCompareDetail();
        }
        void FitCompareDetail(){
            int width=compareDetail.ClientSize.Width-compareDetail.Padding.Horizontal;
            if(width<Px(100))return;
            int height=TextRenderer.MeasureText(compareText.Text,compareText.Font,new Size(width,int.MaxValue),
                TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl).Height+compareDetail.Padding.Vertical+Px(3);
            if(compareDetail.Height!=height)compareDetail.Height=height;
        }
        void UpdateBandEstimate(){
            var plot=SpectrumPlot;
            int lo=plot.BandFirst,hi=plot.BandLast;
            bool selected=!plot.SpectrogramMode && Main!=null && Main==plot.Main && lo>=0 && hi>lo;
            applyBandPass.Enabled=selected && lo>0 && hi<Main.Spectrum.Db.Length-1 && running==null;
            if(!selected){comparison.Text=estimate;return;}
            var s=Main.Spectrum;double low=lo*s.Df,high=hi*s.Df;
            var band=SignalAnalysis.MeasureBand(s,low,high);
            comparison.Text=estimate+"\n频带 "+Hz(low)+" – "+Hz(high)+" · 带内 RMS "+F(band.BandRms)
                +" mVrms (占总AC "+F(band.PowerFraction)+"%)\n带内峰值 "+Hz(band.PeakHz)+" · "+F(band.PeakAmplitude)+" mVpk";
        }
        void ApplyBandPass(){
            if(!applyBandPass.Enabled || Main==null)return;
            decimal df=(decimal)Main.Spectrum.Df;
            building=true;
            try{
                var boxes=new[]{cut1,cut2};
                var bins=new[]{SpectrumPlot.BandFirst,SpectrumPlot.BandLast};
                for(int i=0;i<boxes.Length;i++){
                    var hz=df*bins[i];
                    boxes[i].Minimum=.001m;
                    boxes[i].DecimalPlaces=hz==Math.Truncate(hz)?0:3;
                    boxes[i].Width=Px(boxes[i].DecimalPlaces==0?80:115);
                    SetBox(boxes[i],hz);
                }
                filter.SelectedIndex=(int)AnalysisFilter.BandPass;
            }finally{building=false;}
            Recalculate();
        }
        void RecommendFilter(){
            if(Main==null)return;
            var s=Main.Spectrum;
            int peaksCount=s.Peaks.Count(p=>p.Harmonic==0);
            bool pulse=false;
            if(s.Main!=null && Main.Last-Main.First+1<4096 && s.Main.Hz<.08*Primary.Record.SampleRateHertz){
                double maxJump=0,sumJump=0;var raw=Primary.Data;
                for(int i=Main.First+2;i<=Main.Last;i++){
                    double d=raw[i]-2*raw[i-1]+raw[i-2];sumJump+=d*d;maxJump=Math.Max(maxJump,Math.Abs(d));
                }
                pulse=maxJump>.15*Main.Stats.Vpp && maxJump*maxJump*(Main.Last-Main.First)>12*sumJump;
            }
            bool useNotch=!pulse && s.NarrowFraction>=.35 && peaksCount>0;
            if(s.Main==null || (!pulse && !useNotch && (s.HighNoiseFraction<=.5 || s.LowPassCutoff<=s.Main.Hz || s.NoiseRms<=s.SignalRms*1e-6))){
                status.Text="当前频谱无需推荐滤波，已保留当前设置。";return;
            }
            building=true;
            try{
                notch=0;
                if(useNotch){filter.SelectedIndex=(int)AnalysisFilter.Notch;SetBox(topK,Math.Min(peaksCount,3));SetBox(q,15);}
                else{filter.SelectedIndex=(int)AnalysisFilter.LowPass;SetBox(cut1,(decimal)Math.Round(pulse?Math.Min(.45*Primary.Record.SampleRateHertz,4.8*s.Main.Hz):s.LowPassCutoff));}
            }finally{building=false;}
            Recalculate();
        }
        internal void ShowTab(int index){for(int i=0;i<3;i++){pages[i].Visible=index==i;if(index==i)pages[i].BringToFront();if(tabButtons[i]!=null){tabButtons[i].Checked=i==index;tabButtons[i].Invalidate();}}tabs.BringToFront();
            // Docking order reserves the tab band before the selected fill panel.
            pages[index].BringToFront();if(index==1)FitMatrixColumns();}
        void FitMatrixColumns(){
            if(matrix.Visible && matrix.Rows.Count>0)matrix.AutoResizeColumns(DataGridViewAutoSizeColumnsMode.AllCells);
        }
        void Arrange(){
            if(laying||ClientSize.Width<100)return;laying=true;
            try{
                // DisplayedCells underestimates some mixed CJK/Latin labels on a per-monitor DPI change.
                if (stats.Columns.Count == 4) {
                    stats.Columns[0].MinimumWidth = Px(110);
                    for (int i = 1; i < stats.Columns.Count; i++) stats.Columns[i].MinimumWidth = Px(74);
                }
                int pad=Px(6),w=ClientSize.Width-2*pad;bool narrow=w<Px(850);
                top.SetBounds(pad,pad,w,Math.Max(Px(43),top.GetPreferredSize(new Size(w,0)).Height+Px(3)));
                interval.SetBounds(2*pad,top.Bottom,w-2*pad,Px(21));status.SetBounds(2*pad,ClientSize.Height-Px(23),w-2*pad,Px(22));
                // Measure against the label's own DPI; keep room for mixed Chinese text and arrow glyphs.
                int hintWidth=shortcuts.GetPreferredSize(Size.Empty).Width+Px(32);
                int needed=TextRenderer.MeasureText(status.Text,status.Font).Width+Px(12);
                shortcuts.Visible=!narrow && status.Width>=hintWidth+needed;
                if(shortcuts.Visible){
                    shortcuts.SetBounds(status.Right-hintWidth,status.Top,hintWidth,status.Height);
                    status.Width-=hintWidth+Px(4);
                }
                bodyScroll.SetBounds(pad,interval.Bottom,w,Math.Max(60,status.Top-interval.Bottom-Px(4)));
                int count=selected.Count;
                int extra=Math.Max(0,count-6)*(UiTheme.MonoCompact.Height+3)*(narrow?2:1);
                int h=Math.Max(bodyScroll.Height,Px(narrow?1240:470)+extra);
                if(h>bodyScroll.Height)w-=SystemInformation.VerticalScrollBarWidth;
                page.Size=new Size(Math.Max(Px(330),w),h);
                int old=columns.SplitterDistance;bool wasHorizontal=columns.Orientation==Orientation.Horizontal;
                columns.SetBounds(0,0,w,h);
                columns.Orientation=narrow?Orientation.Horizontal:Orientation.Vertical;
                if(narrow)columns.SplitterDistance=Math.Max(60,columns.Height-Px(450));
                else if(wasHorizontal || old<150 || right.Width<Px(260)||right.Width>Px(460))columns.SplitterDistance=Math.Max(60,columns.Width-Px(380));
                ArrangeLeft();
            }finally{laying=false;}
        }
        void ArrangeLeft(){
            if(left.Width<100||left.Height<100)return;bool small=left.Width<Px(620);
            int desired=small?2:4;
            if(kpis.ColumnCount!=desired){
                kpis.SuspendLayout();
                var cards=metric.Select(m=>m.Parent).ToArray();
                kpis.Controls.Clear();kpis.ColumnStyles.Clear();kpis.RowStyles.Clear();
                kpis.ColumnCount=desired;kpis.RowCount=4/desired;
                for(int i=0;i<desired;i++)kpis.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/desired));
                for(int i=0;i<kpis.RowCount;i++)kpis.RowStyles.Add(new RowStyle(SizeType.Percent,100f/kpis.RowCount));
                for(int i=0;i<4;i++)kpis.Controls.Add(cards[i],i%desired,i/desired);
                kpis.ResumeLayout();
            }
            int cardHeight=Px(small?93:96);
            if(detail[2]!=null && Main!=null && Main.Preview!=null){
                int textWidth=Math.Max(1,left.Width/desired-Px(28));
                var textSize=TextRenderer.MeasureText(detail[2].Text,detail[2].Font,new Size(textWidth,int.MaxValue),
                    TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl);
                cardHeight=Math.Max(cardHeight,Px(61)+textSize.Height);
            }
            kpis.SetBounds(0,0,left.Width,cardHeight*kpis.RowCount);int y=kpis.Bottom+Px(6);
            int oldHeight=plots.Height;plots.SetBounds(0,y,left.Width,Math.Max(112,left.Height-y));
            if(oldHeight!=plots.Height || plots.SplitterDistance<65)plots.SplitterDistance=Math.Max(51,Math.Min(plots.Height-55,(int)(plots.Height*.57)));
        }
        void PaintPeakType(object sender,DataGridViewCellPaintingEventArgs e){
            if((e.ColumnIndex!=0 && e.ColumnIndex!=5) || e.RowIndex<0)return;
            var peak=peaks.Rows[e.RowIndex].Tag as AnalysisPeak;
            if(e.ColumnIndex==5){
                e.PaintBackground(e.CellBounds,true);
                if(peak!=null && peak.Harmonic==0){
                    var theme=UiTheme.Current;
                    var bounds=Rectangle.Inflate(e.CellBounds,-Px(2),-Px(2));
                    Rounded.Box(e.Graphics,bounds,bounds.Height/2,theme.WarningSoft,theme.Warning);
                    Rounded.Text(e.Graphics,"陷波",UiTheme.Hint,bounds,theme.Warning);
                }
                e.Handled=true;return;
            }
            if(peak==null)return;
            var t=UiTheme.Current;Color ink=peak.Harmonic==0?t.Warning:peak.Harmonic==1?t.Primary:t.Success;
            var r=Rectangle.Inflate(e.CellBounds,-Px(2),-Px(2));
            e.PaintBackground(e.CellBounds,true);
            Rounded.Box(e.Graphics,r,Px(5),peak.Harmonic==0?t.WarningSoft:peak.Harmonic==1?t.InfoSoft:t.SuccessSoft,ink);
            Rounded.Text(e.Graphics,peak.Kind,UiTheme.Hint,r,ink);e.Handled=true;
        }
        void DrawGrip(object sender,PaintEventArgs e){
            var s=(SplitContainer)sender;var r=s.SplitterRectangle;int x=r.Left+r.Width/2,y=r.Top+r.Height/2;
            using(var brush=new SolidBrush(UiTheme.Current.TextMuted)){
                if(s.Orientation==Orientation.Horizontal)e.Graphics.FillRectangle(brush,x-Px(13),y-1,Px(26),2);
                else for(int i=-1;i<=1;i++)e.Graphics.FillEllipse(brush,x-1,y+i*Px(6),Px(3),Px(3));
            }
        }
        void Restyle(){
            UiTheme.Apply(this);var t=UiTheme.Current;page.BackColor=left.BackColor=BackColor=t.AppBack;top.BackColor=t.SurfaceBack;
            foreach(var g in new[]{peaks,matrix,stats}){g.BackgroundColor=t.SurfaceBack;g.GridColor=t.Divider;
                g.DefaultCellStyle.BackColor=t.SurfaceBack;g.DefaultCellStyle.ForeColor=t.TextPrimary;
                g.DefaultCellStyle.SelectionBackColor=t.InfoSoft;g.DefaultCellStyle.SelectionForeColor=t.Primary;
                var header=g.ColumnHeadersDefaultCellStyle;
                header.BackColor=header.SelectionBackColor=t.SubHeaderBack;
                header.ForeColor=header.SelectionForeColor=t.TextSecondary;}
            for(int i=0;i<4;i++){metric[i].ForeColor=Ink(i);detail[i].ForeColor=t.TextSecondary;}
            estimateClipNotice.ForeColor=clipNotice.ForeColor=t.Warning;comparison.ForeColor=t.TextPrimary;
            shortcuts.ForeColor=t.TextMuted;status.ForeColor=interval.ForeColor=t.TextSecondary;Invalidate(true);
        }
        void Menu(Control anchor, Action<ContextMenuStrip> fill)
        {
            // WinForms closes a dropdown before dispatching the item's Click event.
            if (activeMenu != null) activeMenu.Dispose();
            activeMenu = new ContextMenuStrip {
                Font = UiTheme.Sidebar, BackColor = UiTheme.Current.SurfaceBack, ForeColor = UiTheme.Current.TextPrimary
            };
            fill(activeMenu);
            activeMenu.Show(anchor, new Point(0, anchor.Height));
        }
        void ChannelMenu(){Menu(pick,m=>{
            foreach(var group in available.GroupBy(t=>t.Record)){var parent=new ToolStripMenuItem("第"+group.Key.CardIndex+"卡 · 第"+group.Key.RoundNumber+"轮");m.Items.Add(parent);
                foreach(var t in group){var item=new ToolStripMenuItem(t.ChannelCaption){Checked=selected.Contains(t)};parent.DropDownItems.Add(item);
                    item.Click+=delegate{if(selected.Contains(t)){if(selected.Count==1)return;selected.Remove(t);if(Primary==t)Primary=available.First(selected.Contains);}else selected.Add(t);UpdateRangeInputs();Recalculate();};}}
            m.Items.Add(new ToolStripSeparator());m.Items.Add("当前卡全CH",null,delegate{SelectChannels(available.Where(t=>t.Record==Primary.Record));});
            m.Items.Add("全卡同CH叠加",null,delegate{SelectChannels(available.Where(t=>t.Channel==Primary.Channel));});
            m.Items.Add("仅主通道",null,delegate{SelectChannels(new[]{Primary});});
        });}
        internal void SelectChannels(IEnumerable<AnalysisTrace> traces){selected.Clear();foreach(var t in traces)selected.Add(t);selected.Add(Primary);Recalculate();}
        internal void ChoosePrimary(AnalysisTrace t){if(Primary==t)return;int shift=t.Record.PreTriggerPoints-Primary.Record.PreTriggerPoints;
            int a=IndexOf(firstBox.Value)+shift,b=IndexOf(lastBox.Value)+shift;Primary=t;notch=0;UpdateRangeInputs();
            if(range.SelectedIndex==4)SelectRange(a,b);else Recalculate();}
        AnalysisOptions Options(){return new AnalysisOptions{Range=(AnalysisRange)range.SelectedIndex,Window=(AnalysisWindow)window.SelectedIndex,
            EnableDampedFit=enableDampedFit.Checked,EnableSpectrogram=SpectrumPlot.SpectrogramMode,SpectrogramWindow=stftSize.SelectedIndex<=0?0:int.Parse(stftSize.Text),PreNoiseCompare=!SpectrumPlot.SpectrogramMode && preNoiseCompare.Checked,Welch=welch,RemoveMean=removeMean,Detrend=detrend,Segment=int.Parse(segment.Text),First=IndexOf(firstBox.Value),Last=IndexOf(lastBox.Value),
            LowHz=(double)minHz.Value,HighHz=(double)maxHz.Value,Threshold=(double)threshold.Value,Filter=(AnalysisFilter)filter.SelectedIndex,
            Cut1=(double)cut1.Value,Cut2=(double)cut2.Value,Q=(double)q.Value,NotchCount=(int)topK.Value,NotchHz=notch};}
        internal async void Recalculate(){
            if(building||IsDisposed)return;
            bool supportsPreNoise=Math.Min(Primary.Record.PreTriggerPoints,Primary.Data.Length)>=64;
            preNoiseCompare.Enabled=supportsPreNoise && !SpectrumPlot.SpectrogramMode;
            preNoiseCompare.Text=supportsPreNoise?"前段底噪谱":"前段底噪谱（需64点）";
            if(!supportsPreNoise)preNoiseCompare.Checked=false;
            SpectrumPlot.PreNoiseVisible=preNoiseCompare.Checked && SpectrumPlot.Main!=null && SpectrumPlot.Main.Trace==Primary;
            recommendFilter.Enabled=applyBandPass.Enabled=false;clearNotch.Enabled=notch>0;
            if(running!=null)running.Cancel();var owner=new CancellationTokenSource();running=owner;
            var options=Options();var list=available.Where(selected.Contains).ToArray();var reference=Primary;
            if(list.Length<2){
                overlayTime.Enabled=overlayTime.Checked=TimePlot.OverlayChannels=false;
                timetools.Controls["showRaw"].Enabled=true;
            }
            pick.Text="选通道 / 叠加 ("+list.Length+") ▾";tabButtons[1].Text="多通道汇总 "+list.Length;
            foreach(Control c in chips.Controls.Cast<Control>().ToArray())c.Dispose();
            for(int i=0;i<list.Length;i++){var trace=list[i];var chip=new ChannelChip{Name="primary"+i,Text=(trace==Primary?"★ ":"")+trace.Name,
                Checked=trace==Primary,ColorIndex=i,Font=UiTheme.ToolSmall,Height=Px(25)};
                chip.Width=TextRenderer.MeasureText(chip.Text,chip.Font).Width+Px(26);chip.Click+=delegate{ChoosePrimary(trace);};chips.Controls.Add(chip);}
            chips.MaximumSize=new Size(Math.Max(Px(200),left.Width-Px(20)),0);
            export.Enabled=false;status.Text="正在计算…";var watch=Stopwatch.StartNew();
            AnalysisResult[] data=null;
            string error=null;
            try{
                data=await Task.Run(()=>SignalAnalysis.Run(list,reference,options,owner.Token),owner.Token).ConfigureAwait(false);
            }catch(OperationCanceledException){}
            catch(Exception ex){error=ex.GetBaseException().Message;}
            Action finish=delegate{
                if(IsDisposed || Disposing || owner!=running)return;
                try{
                    if(owner.IsCancellationRequested)return;
                    Results=data??new AnalysisResult[0];
                    Publish();
                    status.Text=error??(Main==null?"":list.Length+" 路  ·  #"+Main.First+" – #"+Main.Last+"  ·  Δf "+Hz(Main.Spectrum.Df)+"  ·  "+watch.ElapsedMilliseconds+" ms");
                    export.Enabled=data!=null;
                }finally{if(owner==running){running=null;UpdateBandEstimate();}}
            };
            try{
                if(!IsDisposed && !Disposing && IsHandleCreated){
                    if(InvokeRequired)Invoke(finish);else finish();
                }
            }catch(InvalidOperationException){if(!IsDisposed && !Disposing)throw;}
            finally{owner.Dispose();}
        }
        void Publish(){
            var selectedRow=matrix.CurrentRow==null?null:matrix.CurrentRow.Tag as AnalysisResult;
            var r=Main;
            overlayTime.Enabled=Results.Length>=2;
            if(!overlayTime.Enabled){overlayTime.Checked=TimePlot.OverlayChannels=false;timetools.Controls["showRaw"].Enabled=true;}
            var fit=r==null?null:r.Fit;
            showDampedFit.Enabled=showFitResidual.Enabled=copyFit.Enabled=fit!=null;
            if(fit==null){TimePlot.ShowFit=showDampedFit.Checked=TimePlot.ShowFitResidual=showFitResidual.Checked=false;}
            fitSummary.Text=fit==null?(enableDampedFit.Checked?"所选区间无法拟合。":""):
                !fit.IsReliable?UnreliableFit(fit):"fd "+Hz(fit.FdHz)+" · f0 "+Hz(fit.F0Hz)+" · T "+T(fit.PeriodSec)
                +"\nα "+F(fit.AlphaPerSec*1e-6)+" µs⁻¹ · τ "+T(fit.DecayTimeSec)+" · ζ "+F(fit.DampingRatio)
                +"\nR² "+F(fit.RSquared)+" · RMSE "+F(fit.RmseMv)+" mV"
                +"\n首负峰 "+F(fit.NegativePeak)+" mV @ "+T(fit.NegativeTime)
                +"\n首正峰 "+F(fit.PositivePeak)+" mV @ "+T(fit.PositiveTime);
            fitSummary.Visible=enableDampedFit.Checked;
            clipNotice.Text=r!=null && r.Stats.Clipped?"⚠ 疑似量程削顶/饱和（极值连续 "+r.Stats.ClippedRun+" 点平顶），请核对量程与首峰":"";
            estimateClipNotice.Text=clipNotice.Text;
            estimateClipNotice.Visible=clipNotice.Visible=clipNotice.Text.Length>0;
            recommendFilter.Enabled=r!=null;SpectrumPlot.PreNoiseVisible=preNoiseCompare.Checked;SpectrumPlot.Bind(Results,r);TimePlot.Bind(Results,r);peaks.Rows.Clear();matrix.Rows.Clear();stats.Rows.Clear();estimate=comparison.Text="";
            if(r==null){foreach(var l in metric.Concat(detail))l.Text="—";interval.Text="";return;}
            var s=r.Spectrum;var p=s.Main;var noise=s.Noise;
            metric[0].Text=p==null?"—":Hz(p.Hz);detail[0].Text=p==null?"无显著主峰":F(p.Amplitude)+" mVpk · "+T(1/p.Hz);
            metric[1].Text=noise==null?"宽带为主":Hz(noise.Hz);detail[1].Text=noise==null?"未检出窄带峰":F(noise.Dbc)+" dBc · +"+F(noise.AboveFloor)+" dB";
            metric[2].Text=F(s.Snr)+" dB";detail[2].Text="SINAD "+F(s.Sinad)+" dB · THD "+F(s.Thd)+"%\n底噪 "+F(s.BroadbandRms)+" mVrms";
            if(r.Preview!=null)detail[2].Text+=" · 滤后 SNR "+F(r.Preview.Snr)+" dB";
            metric[3].Text=F(r.Stats.Vpp)+" mV";detail[3].Text="AC "+F(r.Stats.AcRms)+" mVrms\nDC "+F(r.Stats.Mean)+" mV";
            int count=r.Last-r.First+1;interval.Text=Primary.Name+"   /   "+count+" 点  ·  "+T(count/(double)Primary.Record.SampleRateHertz)+"  ·  Δf "+Hz(s.Df)+"  ·  ENBW "+Hz(s.Enbw)+"  ·  "+s.Windows+" 窗 / 已用 "+s.UsedPoints+" 点";
            foreach(var peak in s.Peaks){int i=peaks.Rows.Add(peak.Kind,Hz(peak.Hz),F(peak.Amplitude),F(peak.Dbc),F(peak.AboveFloor),peak.Harmonic==0?"陷波":"");
                peaks.Rows[i].Tag=peak;peaks.Rows[i].Cells[0].Style.ForeColor=peak.Harmonic==1?UiTheme.Current.Primary:peak.Harmonic>1?UiTheme.Current.Success:UiTheme.Current.Warning;}
            foreach(var a in Results){var v=a.Spectrum;int i=matrix.Rows.Add(a.Trace.Name,v.Main==null?"—":Hz(v.Main.Hz),v.Noise==null?"—":Hz(v.Noise.Hz),F(v.Snr),F(a.Stats.Vpp),F(a.Lag),
                T(a.Lag/a.Trace.Record.SampleRateHertz),F(a.Correlation),F(a.Phase),F(a.Ratio),a.Ratio>0?F(SignalAnalysis.Db(a.Ratio)):"—");matrix.Rows[i].Tag=a;}
            var match=matrix.Rows.Cast<DataGridViewRow>().FirstOrDefault(row=>selectedRow!=null && ((AnalysisResult)row.Tag).Trace==selectedRow.Trace);
            if(match!=null && match!=matrix.CurrentRow)matrix.CurrentCell=match.Cells[0];
            FitMatrixColumns();
            UpdateCompareDetail();
            AddStat("Mean mV",v=>F(v.Mean));AddStat("AC RMS mV",v=>F(v.AcRms));AddStat("Total RMS mV",v=>F(v.Rms));AddStat("Std mV",v=>F(v.AcRms));
            AddStat("Min mV",v=>F(v.Min));AddStat("Max mV",v=>F(v.Max));AddStat("Vpp mV",v=>F(v.Vpp));AddStat("波峰因数",v=>F(v.Crest));
            AddStat("上升 10–90%",v=>T(v.Rise));AddStat("下降 90–10%",v=>T(v.Fall));AddStat("脉宽 50%",v=>T(v.Width));AddStat("占空比 %",v=>double.IsNaN(v.Duty)?"不适用":F(v.Duty));AddStat("过冲 %",v=>double.IsNaN(v.Overshoot)?"不适用":F(v.Overshoot));
            AddStat("|峰值| mV",v=>F(v.AbsPeak));
            AddStat("峰值时刻",v=>T((v.AbsPeakIndex-Primary.Record.PreTriggerPoints)/(double)Primary.Record.SampleRateHertz));
            AddStat("去偏积分 mV·µs",v=>F(v.SignedIntegralMvUs));
            AddStat("绝对面积 mV·µs",v=>F(v.AbsAreaMvUs));
            AddStat("脉冲能量 mV²·µs",v=>F(v.EnergyMv2Us));
            estimate="信号 "+F(s.SignalRms)+" mVrms · 宽带底噪 "+F(s.BroadbandRms)+" mVrms\n噪声功率：窄带 "+F(100*s.NarrowFraction)+"% / 宽带 "+F(100*(1-s.NarrowFraction))+"%\nTHD "+F(s.Thd)+"% / "+(s.Thd>0?F(SignalAnalysis.Db(s.Thd/100)):"—")+" dB";
            if(r.Preview!=null){
                if(filter.SelectedIndex==(int)AnalysisFilter.Notch && notch>0)estimate+="\n指定陷波 "+Hz(notch);
                estimate+="\nSNR "+F(s.Snr)+" → "+F(r.Preview.Snr)+" dB\n噪声 "+F(s.NoiseRms)+" → "+F(r.Preview.NoiseRms)+" mVrms";
            }
            fitFrequencyPage();
            foreach(string name in new[]{"showFiltered","showResidual"})timetools.Controls[name].Enabled=r.Filtered!=null;
            Arrange();
        }
        void AddStat(string label,Func<WaveStatistics,string> value){var r=Main;stats.Rows.Add(label,value(r.Stats),r.FilterStats==null?"—":value(r.FilterStats),r.ResidualStats==null?"—":value(r.ResidualStats));}
        protected override void Dispose(bool disposing)
        {
            if (disposing) {
                SavePreferences();
                UiTheme.ThemeChanged -= Restyle;
                if (running != null) running.Cancel();
                if (activeMenu != null) activeMenu.Dispose();
                big.Dispose();
            }
            base.Dispose(disposing);
        }
        static string UnreliableFit(DampedFitResult f){return "拟合不可用（R² "+F(f.RSquared)+" < 0.90 · RMSE "+F(f.RmseMv)+" mV）";}
        void Copy(){if(Main!=null)Clipboard.SetText(Summary("\t"));}
        string Summary(string separator){return Summary(Results,separator);}
        static string Summary(AnalysisResult[] results,string separator){
            var sb=new StringBuilder("通道,主频_Hz,主噪声_Hz,SNR_dB,SINAD_dB,THD_pct,Vpp_mV,RMS_mV,延迟_点,延迟_s,相关系数,相位_deg,幅比".Replace(",",separator));
            bool fits=results.Any(r=>r.Fit!=null);
            if(fits)sb.Append(separator+"拟合fd_Hz,拟合f0_Hz,衰减时间_s,阻尼比,拟合R2,首负峰_mV,首正峰_mV".Replace(",",separator));
            foreach(var r in results){var s=r.Spectrum;sb.AppendLine();sb.Append(r.Trace.Name);foreach(double v in new[]{s.Main==null?double.NaN:s.Main.Hz,s.Noise==null?double.NaN:s.Noise.Hz,s.Snr,s.Sinad,s.Thd,r.Stats.Vpp,r.Stats.Rms,r.Lag,r.Lag/r.Trace.Record.SampleRateHertz,r.Correlation,r.Phase,r.Ratio})sb.Append(separator+Csv(v));
                if(fits){
                    var f=r.Fit;
                    if(f==null)for(int i=0;i<7;i++)sb.Append(separator);
                    else if(!f.IsReliable)sb.Append(string.Join(separator,new[]{"","","","","",Csv(f.RSquared),"",""}));
                    else foreach(double value in new[]{f.FdHz,f.F0Hz,f.DecayTimeSec,f.DampingRatio,f.RSquared,f.NegativePeak,f.PositivePeak})
                        sb.Append(separator+Csv(value));
                }
            }
            return sb.ToString();
        }
        static string Csv(double v){return double.IsNaN(v)||double.IsInfinity(v)?"":v.ToString("G17",CultureInfo.InvariantCulture);}
        bool exporting;
        void ExportMenu(){Menu(export,FillExportMenu);}
        void FillExportMenu(ContextMenuStrip m){m.Items.Add("复制多通道摘要",null,delegate{Copy();});
            foreach(string kind in new[]{"叠加频谱","多通道汇总","分析图","滤波波形","拟合曲线","时频数据"}){var item=m.Items.Add(kind,null,async delegate{
                if(exporting)return;
                using(var dlg=new SaveFileDialog{
                FileName=Primary.Name+(kind=="滤波波形"?"_filtered":kind=="拟合曲线"?"_fit":kind=="时频数据"?"_stft":kind),Filter=kind=="分析图"?"PNG|*.png":"CSV|*.csv"}){
                if(dlg.ShowDialog(this)!=DialogResult.OK)return;
                var mainSnap=Main;var resultsSnap=Results;
                if(mainSnap==null){MessageBox.Show(this,"尚无可导出的结果。","分析导出");return;}
                string target=dlg.FileName;
                Bitmap captured=kind=="分析图"?CaptureAnalysisImage():null;
                bool specMode=SpectrumPlot.SpectrogramMode,includePreNoise=preNoiseCompare.Checked;
                exporting=true;status.Text="正在导出"+kind+"…";Arrange();
                try{await Task.Run(()=>WriteExportCore(kind,target,captured,specMode,includePreNoise,mainSnap,resultsSnap));
                    if(!IsDisposed){status.Text="已导出"+kind+"："+target;Arrange();}}
                catch(Exception ex){if(!IsDisposed)MessageBox.Show(this,ex.Message,"分析导出");}
                finally{if(captured!=null)captured.Dispose();exporting=false;}}});
                item.Enabled=!exporting && Main!=null && (kind!="滤波波形" || Main.Filtered!=null) && (kind!="拟合曲线" || Main.Fit!=null) && (kind!="时频数据" || Main.Spectrogram!=null);}
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("导出分析包…",null,delegate{ExportBundleDialog();}).Enabled=!exporting && Main!=null;
        }
        async void ExportBundleDialog(){
            if(exporting)return;
            using(var dlg=new FolderBrowserDialog{Description="选择保存分析包的父目录（将自动新建时间戳子目录）"}){
                if(dlg.ShowDialog(this)!=DialogResult.OK)return;
                var mainSnap=Main;var resultsSnap=Results;
                if(mainSnap==null){MessageBox.Show(this,"尚无可导出的结果。","分析导出");return;}
                if(running!=null){MessageBox.Show(this,"分析正在计算，请在完成后导出。","分析导出");return;}
                string parentDir=dlg.SelectedPath;
                var now=DateTime.Now;
                string safeName=SafePrimaryName();
                bool specMode=SpectrumPlot.SpectrogramMode,includePreNoise=preNoiseCompare.Checked;
                var files=BuildBundleFileList(safeName,specMode,mainSnap);
                var report=new StringWriter();
                WriteBundleReport(report,now,files);
                string reportText=report.ToString();
                Bitmap captured=CaptureAnalysisImage();
                exporting=true;status.Text="正在导出分析包…";Arrange();
                try{
                    string path=await Task.Run(()=>WriteAnalysisBundleCore(parentDir,now,safeName,captured,specMode,includePreNoise,reportText,mainSnap,resultsSnap));
                    if(!IsDisposed){
                        status.Text="已导出分析包（"+Directory.GetFiles(path).Length+" 个文件）："+path;
                        Arrange();
                    }
                }catch(Exception ex){if(!IsDisposed)MessageBox.Show(this,ex.Message,"分析导出");}
                finally{if(captured!=null)captured.Dispose();exporting=false;}
            }
        }

        string SafePrimaryName(){
            var invalid=Path.GetInvalidFileNameChars();
            return new string(Primary.Name.Select(c=>Array.IndexOf(invalid,c)<0?c:'_').ToArray());
        }

        static List<string> BuildBundleFileList(string safeName,bool specMode,AnalysisResult main){
            var files=new List<string>{"analysis.png","spectrum.csv","summary.csv"};
            if(main.Filtered!=null)files.Add(safeName+"_filtered.csv");
            if(main.Fit!=null)files.Add(safeName+"_fit.csv");
            if(specMode && main.Spectrogram!=null)files.Add(safeName+"_stft.csv");
            files.Add("report.txt");
            return files;
        }

        Bitmap CaptureAnalysisImage(){
            int w=Math.Max(1,left.Width),h=Math.Max(1,left.Height),header=Px(40);
            var image=new Bitmap(w,h+header);
            using(var g=Graphics.FromImage(image)){
                g.Clear(UiTheme.Current.SurfaceBack);
                using(var b=new SolidBrush(UiTheme.Current.TextPrimary))g.DrawString("信号分析   /   "+interval.Text,UiTheme.CardTitle,b,6,6);
                if(left.Width>0 && left.Height>0){
                    using(var body=new Bitmap(left.Width,left.Height)){left.DrawToBitmap(body,left.ClientRectangle);g.DrawImageUnscaled(body,0,header);}
                }
            }
            return image;
        }

        internal string WriteAnalysisBundle(string parentDirectory){
            if(Main==null)throw new InvalidOperationException("尚无可导出的结果。");
            if(string.IsNullOrWhiteSpace(parentDirectory))throw new ArgumentException("请选择有效的导出目录。");
            if(running!=null)throw new InvalidOperationException("分析正在计算，请在完成后导出。");
            var now=DateTime.Now;
            var mainSnap=Main;var resultsSnap=Results;
            string safeName=SafePrimaryName();
            bool specMode=SpectrumPlot.SpectrogramMode,includePreNoise=preNoiseCompare.Checked;
            var files=BuildBundleFileList(safeName,specMode,mainSnap);
            var report=new StringWriter();
            WriteBundleReport(report,now,files);
            using(var captured=CaptureAnalysisImage())
                return WriteAnalysisBundleCore(parentDirectory,now,safeName,captured,specMode,includePreNoise,report.ToString(),mainSnap,resultsSnap);
        }

        static string WriteAnalysisBundleCore(string parentDirectory,DateTime now,string safeName,Bitmap captured,bool specMode,bool includePreNoise,string reportText,AnalysisResult main,AnalysisResult[] results){
            var parent=Directory.CreateDirectory(parentDirectory).FullName;
            var basePath=Path.Combine(parent,"Analysis_"+safeName+"_"+now.ToString("yyyyMMdd_HHmmss",CultureInfo.InvariantCulture));
            return PublishBundle(basePath,1000,staging=>{
                WriteExportCore("分析图",Path.Combine(staging,"analysis.png"),captured,specMode,includePreNoise,main,results);
                WriteExportCore("叠加频谱",Path.Combine(staging,"spectrum.csv"),null,specMode,includePreNoise,main,results);
                WriteExportCore("多通道汇总",Path.Combine(staging,"summary.csv"),null,specMode,includePreNoise,main,results);
                if(main.Filtered!=null)WriteExportCore("滤波波形",Path.Combine(staging,safeName+"_filtered.csv"),null,specMode,includePreNoise,main,results);
                if(main.Fit!=null)WriteExportCore("拟合曲线",Path.Combine(staging,safeName+"_fit.csv"),null,specMode,includePreNoise,main,results);
                if(specMode && main.Spectrogram!=null)WriteExportCore("时频数据",Path.Combine(staging,safeName+"_stft.csv"),null,specMode,includePreNoise,main,results);
                using(var fs=new FileStream(Path.Combine(staging,"report.txt"),FileMode.CreateNew,FileAccess.Write))
                using(var writer=new StreamWriter(fs,new UTF8Encoding(true)))
                    writer.Write(reportText);
            });
        }

        internal static string PublishBundle(string basePath,int maxAttempts,Action<string> writeFiles){
            string staging=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(basePath),".artcapture-"+Guid.NewGuid().ToString("N"))).FullName;
            try{
                writeFiles(staging);
                // Publish only a complete bundle. A concurrent export may claim the same second.
                for(int n=1;n<=maxAttempts;n++){
                    string target=n==1?basePath:basePath+"_"+n.ToString(CultureInfo.InvariantCulture);
                    try{Directory.Move(staging,target);return target;}
                    catch(IOException ex){
                        int code=ex.HResult & 0xffff;
                        if((code!=183 && code!=80) || (!Directory.Exists(target) && !File.Exists(target)))throw;
                    }
                }
                throw new IOException("分析包目录连续 "+maxAttempts+" 次重名，请更换父目录或稍后重试。");
            }finally{
                if(Directory.Exists(staging))Directory.Delete(staging,true);
            }
        }

        void WriteBundleReport(TextWriter w,DateTime now,List<string> files){
            var r=Main;var record=r.Trace.Record;var s=r.Spectrum;var o=Options();
            Func<int,string> time=i=>T((i-record.PreTriggerPoints)/(double)record.SampleRateHertz);
            string version=FileVersionInfo.GetVersionInfo(typeof(AnalysisView).Assembly.Location).FileVersion;
            w.WriteLine("ArtCapture "+version+" 信号分析报告");
            w.WriteLine("导出时间  "+now.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture));
            w.WriteLine("\n【采集与选段】");
            w.WriteLine("主参考通道  "+r.Trace.Name);
            w.WriteLine("已选通道（"+Results.Length+" 路）  "+string.Join("、",Results.Select(a=>a.Trace.Name)));
            w.WriteLine("采样率  "+record.SampleRateHertz+" Hz    预触发 P = "+record.PreTriggerPoints+" 点");
            int count=r.Last-r.First+1;
            w.WriteLine("公共选段  #"+r.First+" – #"+r.Last+"（"+count+" 点）    时长 "+T(count/(double)record.SampleRateHertz));
            w.WriteLine("相对触发时间  "+time(r.First)+" 至 "+time(r.Last));
            w.WriteLine("\n【分析与滤波设置】");
            w.WriteLine("估计方式  "+(o.Welch?"Welch 降噪谱（设置窗长 "+o.Segment+" 点）":"单窗 FFT")+"    窗函数 "+window.Text);
            w.WriteLine("去直流 "+(o.RemoveMean?"开":"关")+"    去趋势 "+(o.Detrend?"开":"关")+"    Δf "+Hz(s.Df)+"    ENBW "+Hz(s.Enbw));
            string settings=filter.Text;
            switch(o.Filter){
                case AnalysisFilter.LowPass: case AnalysisFilter.HighPass: settings+="    截止 "+Hz(o.Cut1);break;
                case AnalysisFilter.BandPass: settings+="    截止 "+Hz(o.Cut1)+" 至 "+Hz(o.Cut2);break;
                case AnalysisFilter.Notch: settings+="    Q "+F(o.Q)+"    "+(o.NotchHz>0?"指定 "+Hz(o.NotchHz):"自动 Top "+o.NotchCount);break;
            }
            w.WriteLine("指标口径  谐波仅统计 2–5 次（计入失真 THD），其余非主频窄带峰与宽带能量均计入总噪声/底噪。");
            w.WriteLine("预览滤波  "+settings);
            w.WriteLine("前段底噪谱 "+(r.PreNoise!=null && preNoiseCompare.Checked?"开":"关")+"    时频图 "+(SpectrumPlot.SpectrogramMode?"开":"关")+"    时域多路叠加 "+(TimePlot.OverlayChannels?"开":"关"));
            w.WriteLine("\n【核心指标】");
            w.WriteLine("主信号频率  "+metric[0].Text+"    "+detail[0].Text);
            w.WriteLine("主要噪声频率  "+metric[1].Text+"    "+detail[1].Text);
            w.WriteLine("SNR "+metric[2].Text+"    "+detail[2].Text.Replace("\n","    "));
            w.WriteLine("选段 Vpp "+metric[3].Text+"    "+detail[3].Text.Replace("\n","    "));
            int lo=SpectrumPlot.BandFirst,hi=SpectrumPlot.BandLast;
            if(lo>=0 && hi>lo && hi<s.Db.Length){
                double low=lo*s.Df,high=hi*s.Df;
                var band=SignalAnalysis.MeasureBand(s,low,high);
                w.WriteLine("\n【频带积分】");
                w.WriteLine(Hz(low)+" 至 "+Hz(high)+"    带内 RMS "+F(band.BandRms)+" mVrms    占总 AC "+F(band.PowerFraction)+"%");
                w.WriteLine("带内峰值  "+Hz(band.PeakHz)+"    "+F(band.PeakAmplitude)+" mVpk");
            }
            if(r.Stats.Clipped){w.WriteLine("\n【削顶告警】");w.WriteLine(clipNotice.Text);}
            w.WriteLine("\n【主通道脉冲与积分特征】");
            w.WriteLine("曲线 | |峰值| mV | 峰值时刻 | 去偏基准 V₀ (mV) | 去偏积分 (mV·µs) | 绝对面积 (mV·µs) | 脉冲能量 (mV²·µs)");
            Action<string,WaveStatistics> pulse=(name,v)=>{
                if(v!=null)w.WriteLine(name+" | "+F(v.AbsPeak)+" | "+time(v.AbsPeakIndex)+" | "+F(v.BaselineOffset)+" | "+F(v.SignedIntegralMvUs)+" | "+F(v.AbsAreaMvUs)+" | "+F(v.EnergyMv2Us));
            };
            pulse("原始",r.Stats);pulse("滤波后",r.FilterStats);pulse("残差",r.ResidualStats);
            if(Results.Any(a=>a.Fit!=null)){
                w.WriteLine("\n【多通道欠阻尼拟合摘要】");
                w.WriteLine("通道名 | fd | f0 | τ | ζ | R² | RMSE (mV) | 首负峰 (mV) | 首正峰 (mV)");
                foreach(var a in Results){
                    var f=a.Fit;
                    if(f==null){w.WriteLine(a.Trace.Name+" | 无有效拟合");continue;}
                    if(!f.IsReliable){w.WriteLine(a.Trace.Name+" | "+UnreliableFit(f));continue;}
                    w.WriteLine(a.Trace.Name+" | "+Hz(f.FdHz)+" | "+Hz(f.F0Hz)+" | "+T(f.DecayTimeSec)+" | "+F(f.DampingRatio)+" | "+F(f.RSquared)+" | "+F(f.RmseMv)+" | "+F(f.NegativePeak)+" | "+F(f.PositivePeak));
                }
            }
            var heat=r.Spectrogram;
            if(SpectrumPlot.SpectrogramMode && heat!=null){
                w.WriteLine("\n【时频图摘要】");
                w.WriteLine("数据源 "+heat.SourceName+"    窗长 "+heat.WindowLength+" 点    "+heat.Frames+" 帧 × "+heat.Bins+" 频点    Δf "+Hz(heat.Df));
                w.WriteLine("全局非 DC 峰值  #"+heat.PeakSample+"（"+time(heat.PeakSample)+"）    "+Hz(heat.PeakHz)+"    "+F(heat.PeakDb)+" dBmV");
                w.WriteLine("可视时间 "+time(heat.FrameCenters[SpectrumPlot.SpecFrameFirst])+" 至 "+time(heat.FrameCenters[SpectrumPlot.SpecFrameLast])+
                    "    可视频率 "+Hz(heat.Df*SpectrumPlot.SpecBinFirst)+" 至 "+Hz(heat.Df*SpectrumPlot.SpecBinLast));
            }
            w.WriteLine("\n【导出文件清单】");
            foreach(var file in files)w.WriteLine(file);
        }
        internal void WriteExport(string kind,string path){
            using(var captured=kind=="分析图"?CaptureAnalysisImage():null)
                WriteExportCore(kind,path,captured,SpectrumPlot.SpectrogramMode,preNoiseCompare.Checked,Main,Results);
        }

        static void WriteExportCore(string kind,string path,Bitmap captured,bool specMode,bool preNoiseChecked,AnalysisResult r,AnalysisResult[] results){
            if(r==null)throw new InvalidOperationException("尚无可导出的结果。");
            if(kind=="分析图"){captured.Save(path,ImageFormat.Png);return;}
            if(kind=="滤波波形" && !Path.GetFileNameWithoutExtension(path).EndsWith("_filtered",StringComparison.OrdinalIgnoreCase))throw new IOException("请使用 _filtered.csv 后缀另存滤波预览。");
            bool stftExport=kind=="时频数据";
            if(stftExport && (!specMode || r.Spectrogram==null || !Path.GetFileName(path).EndsWith("_stft.csv",StringComparison.OrdinalIgnoreCase)))
                throw new IOException("导出时频数据需要有效时频图，请使用 _stft.csv 后缀另存。");
            bool fitExport=kind=="拟合曲线";
            if(fitExport && (r.Fit==null || !Path.GetFileName(path).EndsWith("_fit.csv",StringComparison.OrdinalIgnoreCase)))
                throw new IOException("拟合曲线需要有效的拟合结果，请使用 _fit.csv 后缀另存。");
            using(var fs=new FileStream(path,stftExport || fitExport || kind=="滤波波形"?FileMode.CreateNew:FileMode.Create,FileAccess.Write))
            using(var w=new StreamWriter(fs,new UTF8Encoding(true),65536)){
                if(stftExport){
                    var heat=r.Spectrogram;
                    w.Write("Frequency_Hz");
                    foreach(int center in heat.FrameCenters)w.Write(","+Csv((center-r.Trace.Record.PreTriggerPoints)/(double)r.Trace.Record.SampleRateHertz));
                    w.WriteLine();
                    for(int bin=0;bin<heat.Bins;bin++){
                        w.Write(Csv(bin*heat.Df));
                        for(int frame=0;frame<heat.Frames;frame++)w.Write(","+Csv(heat.Db[frame*heat.Bins+bin]));
                        w.WriteLine();
                    }
                    return;
                }
                if(fitExport){
                    var source=r.Filtered??r.Trace.Data;
                    w.WriteLine("Sample,Time_s,Source_mV,Fit_mV,Baseline_mV,FitResidual_mV");
                    for(int i=0;i<source.Length;i++)
                        w.WriteLine(i+","+Csv((i-r.Trace.Record.PreTriggerPoints)/(double)r.Trace.Record.SampleRateHertz)+","+Csv(source[i])
                            +","+Csv(r.Fit.FitCurve[i])+","+Csv(r.Fit.BaselineCurve[i])+","+Csv(r.Fit.FitResidual[i]));
                    return;
                }
                if(kind=="多通道汇总"){w.Write(Summary(results,","));return;}
                if(kind=="滤波波形"){w.WriteLine("Sample,Time_s,Filtered_mV,Residual_mV");for(int i=0;i<r.Filtered.Length;i++)w.WriteLine(i+","+Csv((i-r.Trace.Record.PreTriggerPoints)/(double)r.Trace.Record.SampleRateHertz)+","+Csv(r.Filtered[i])+","+Csv(r.Residual[i]));return;}
                bool includePreNoise=preNoiseChecked && r.PreNoise!=null;
                w.WriteLine("Frequency_Hz,"+string.Join(",",results.Select(a=>a.Trace.Name+"_mVpk,"+a.Trace.Name+"_dBmV"))+",Floor_dBmV,Class"+(includePreNoise?",PreNoise_mVpk,PreNoise_dBmV":""));
                var categories=r.Spectrum.Peaks.ToDictionary(p=>p.Bin,p=>p.Kind);
                for(int i=0;i<r.Spectrum.Db.Length;i++){w.Write(Csv(i*r.Spectrum.Df));foreach(var a in results)w.Write(","+Csv(a.Spectrum.Amplitude[i])+","+Csv(a.Spectrum.Db[i]));
                    string name;categories.TryGetValue(i,out name);w.Write(","+Csv(r.Spectrum.Floor[i])+","+name);
                    if(includePreNoise)w.Write(","+Csv(r.PreNoise.Amplitude[i])+","+Csv(r.PreNoise.Db[i]));
                    w.WriteLine();}
            }
        }
    }
}

