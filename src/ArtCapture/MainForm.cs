using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed partial class MainForm : Form
    {
        readonly AppSession session;
        readonly RoundController rounds;
        readonly List<CardRow> rows = new List<CardRow>();
        readonly List<CardRow> targetRows = new List<CardRow>();
        bool propagatingCardEdit;
        enum CardField { Range, Source, Channel, Edge, Threshold }
        static readonly Dictionary<CardField, string> TriggerFieldNames = new Dictionary<CardField, string>
        {
            { CardField.Source, "触发方式" }, { CardField.Channel, "通道" },
            { CardField.Edge, "边沿" }, { CardField.Threshold, "阈值" }
        };
        readonly List<CheckBox> channelBoxes = new List<CheckBox>();
        readonly bool[] dragInitial = new bool[8];
        int dragStart = -1, dragEnd = -1;
        bool dragTarget, applyingChannelBrush;

        Label modeLabel, sourceBadge;
        FlowLayoutPanel toolbarActions;
        ComboBox modeCombo;
        Label targetCaption;
        ComboBox targetCombo;
        Label modeHint;
        Label actionNote;
        Button startButton, syncCards;
        ModernButton linkCardEdits;
        readonly ToolTip toolbarTips = new ToolTip();
        Button endButton;
        Button saveButton;
        NumericUpDown sampleRate;
        NumericUpDown totalPoints;
        NumericUpDown preTrigger;
        NumericUpDown triggerWait;
        Label limitLabel;
        Label bannerTitle;
        Label bannerBody;
        Label controlBoardLabel;
        Label emptyHint;
        TextBox resourceBox;
        Button openButton;
        bool detectingCards;
        string detectionDetail = "";
        string detectionSummary = "";
        readonly Dictionary<string,string> detectionIssues = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        string[] elevationResources = new string[0];
        Func<string[],bool,string> refreshHardware = DmcHardwareRefresh.Refresh;
        Label orderLogLabel;
        Label recordSummaryLabel;
        Label statsLabel;
        Label historyLabel;
        Label lateLogLabel;
        Label plotFooter;
        Panel workScroll;
        Panel workBody;
        Control commonPanel;
        SectionCard cardsPanel;
        Panel plotHost;
        Panel plotScroll;
        Panel workspace;
        Control banner;
        FlowLayoutPanel channels, numbers;
        Button settingsButton;
        bool? showSidebar;
        bool arranging;
        WaveFrame expanded;
        readonly System.Collections.Generic.Dictionary<string, WaveFrame> waveFrames = new System.Collections.Generic.Dictionary<string, WaveFrame>();
        FlowLayoutPanel cardFlow;
        string exerciseTrace = "";
        bool automationStarted;

        public MainForm(AppSession session)
        {
            this.session = session;
            Font uiFont = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular, GraphicsUnit.Point);
            if (!string.Equals(uiFont.FontFamily.Name, "Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase))
            {
                uiFont.Dispose();
                uiFont = new Font("Microsoft YaHei", 10f, FontStyle.Regular, GraphicsUnit.Point);
            }
            Font = uiFont;
            AutoScaleMode = AutoScaleMode.Font;
            Text = session.WindowTitle;
            BackColor = Color.FromArgb(243, 244, 246);
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(Px(540), Px(420));
            DoubleBuffered = true;
            rounds = new RoundController(this, session);
            rounds.Changed += OnRoundChanged;
            LoadViewPreferences();
            BuildUi();
            Size area = Screen.FromControl(this).WorkingArea.Size;
            Size = new Size(Math.Min(Px(1320), area.Width), Math.Min(Px(850), area.Height));
        }

        void BuildUi()
        {
            workspace = new Panel{Name="workspace"};
            Control toolbar = BuildToolbar();
            Controls.Add(toolbar);
            Controls.Add(workspace);
            EventHandler resize = delegate
            {
                int row1H = modeCombo.Height;
                int row2H = Px(24);
                int height = NeedsStackedToolbar(ClientSize.Width) ? row1H * 2 + row2H + Px(14) : row1H + row2H + Px(12);
                toolbar.SetBounds(0, 0, ClientSize.Width, height);
                workspace.SetBounds(0, height, ClientSize.Width, Math.Max(1, ClientSize.Height - height));
            };
            ClientSizeChanged += resize;
            resize(this, EventArgs.Empty);
            workScroll = new Panel { Name = "workScroll", AccessibleName = "设置区", Font = UiTheme.Sidebar, AutoScroll = true };
            workBody = new Panel { Name = "workBody" };
            commonPanel = BuildCommon();
            cardsPanel = BuildCards();
            cardFlow.AutoScroll = false;
            banner = BuildBanner();
            workBody.Controls.AddRange(new Control[] { banner, modeHint, commonPanel, cardsPanel });
            workScroll.Controls.Add(workBody);
            plotScroll = new Panel { AccessibleName = "工作区", AutoScroll = true };
            plotHost = new Panel { Name = "plotHost" };
            plotHost.Paint += delegate(object sender, PaintEventArgs e) {
                using (var pen=new Pen(UiTheme.Current.Border))
                    foreach(Control frame in plotHost.Controls)
                        if(frame.Visible) e.Graphics.DrawRectangle(pen,frame.Left-1,Math.Max(0,frame.Top-1),frame.Width+1,frame.Height+1);
            };
            plotScroll.Controls.Add(plotHost);
            workspace.Controls.AddRange(new Control[] { workScroll, plotScroll });
            InstallSidebarDivider();
            BuildCompare();
            Recolor();
            workspace.SizeChanged += delegate { LayoutWorkBody(); };
            RebuildTargetCombo(null);
            if (session.Request.InitialPoints > 0)
            {
                totalPoints.Value = session.Request.InitialPoints;
            }
            if (session.Request.InitialPoints > 0)
            {
                preTrigger.Value = session.Request.InitialPreTrigger;
            }
            OnLimitsChanged(this, EventArgs.Empty);
            UpdateActionButtons();
            ShowRoundTexts();
            LayoutWorkBody();
        }

        Control BuildBanner()
        {
            Panel banner = new SectionCard();
            banner.Paint += delegate(object sender,PaintEventArgs e){using(var brush=new SolidBrush(UiTheme.Current.Primary)) e.Graphics.FillRectangle(brush,1,Px(4),Px(4),Math.Max(0,banner.Height-Px(8)));};
            banner.Dock = DockStyle.None;
            banner.Padding = new Padding(Px(10), Px(6), Px(10), Px(6));
            if (session.Simulated)
            {
                banner.BackColor = Color.FromArgb(219, 234, 254);
            }
            else
            {
                banner.BackColor = Color.FromArgb(255, 237, 213);
            }

            bannerTitle = new Label();
            bannerTitle.AutoSize = true;
            bannerTitle.Font = UiTheme.Heading;
            bannerTitle.Text = session.BannerTitle;
            bannerTitle.ForeColor = session.Simulated
                ? Color.FromArgb(30, 58, 138)
                : Color.FromArgb(154, 52, 18);

            bannerBody = new Label();
            bannerBody.AutoSize = false;
            bannerBody.Text = session.Probe!=null && session.Probe.DeviceDetected?WindowsCardSummary():session.BannerBody;
            bannerBody.ForeColor = Color.FromArgb(51, 65, 85);

            controlBoardLabel = new Label();
            controlBoardLabel.AutoSize = false;
            controlBoardLabel.Text = session.ControlBoard;
            controlBoardLabel.ForeColor = Color.FromArgb(71, 85, 105);

            if(!session.Simulated){
                var more=Command("查看设备详情",ShowDeviceTable);
                more.Name="deviceMore";banner.Controls.Add(more);
            }
            banner.Controls.Add(bannerTitle);
            banner.Controls.Add(bannerBody);
            banner.Controls.Add(controlBoardLabel);
            return banner;
        }

        bool NeedsStackedToolbar(int width)
        {
            int gaps = 6 * Px(8) + Px(7);
            int left = settingsButton.Width + sourceBadge.Width + modeLabel.PreferredWidth +
                modeCombo.Width + targetCaption.PreferredWidth + Px(140);
            int actions = toolbarActions.Controls.Cast<Control>().Sum(c =>
                Px(c == saveButton ? 106 : 86) + c.Margin.Horizontal);
            return width < left + gaps + actions;
        }

        Control BuildToolbar()
        {
            Panel bar = new Panel{Name="toolbar",Font=UiTheme.Toolbar};
            bar.Paint += delegate(object sender,PaintEventArgs e){using(var p=new Pen(UiTheme.Current.Divider)) e.Graphics.DrawLine(p,0,bar.Height-1,bar.Width,bar.Height-1);};
            bar.Dock = DockStyle.None;
            bar.BackColor = Color.White;

            modeLabel = new FieldLabel();
            modeLabel.Text = "模式";
            modeLabel.AutoSize = true;
            modeLabel.Location = new Point(12, 16);

            modeCombo = new ThemedComboBox();
            modeCombo.Name = "modeCombo";
            modeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            modeCombo.Location = new Point(52, 12);
            modeCombo.Width = 240;
            modeCombo.Items.Add("全部开始，各卡独立触发");
            modeCombo.Items.Add("单卡采集");
            modeCombo.Items.Add("主卡外触发同步");
            modeCombo.SelectedIndex = 0;
            modeCombo.SelectedIndexChanged += OnModeChanged;

            targetCaption = new FieldLabel();
            targetCaption.Name = "targetCaption";
            targetCaption.Text = "目标卡";
            targetCaption.AutoSize = true;
            targetCaption.Location = new Point(308, 16);

            targetCombo = new ThemedComboBox();
            targetCombo.Name = "targetCombo";
            targetCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            targetCombo.Location = new Point(368, 12);
            targetCombo.Width = 230;
            targetCombo.SelectedIndexChanged += OnModeChanged;
            UiTheme.BindField(modeCombo, modeLabel);
            UiTheme.BindField(targetCombo, targetCaption);

            FlowLayoutPanel actions = toolbarActions = new FlowLayoutPanel();
            actions.FlowDirection = FlowDirection.LeftToRight;
            actions.WrapContents = false;
            actions.Dock = DockStyle.None;
            actions.Width = 360;
            actions.Padding = new Padding(0, 8, 8, 0);
            startButton = MakeActionButton("开始采集");
            startButton.Font=UiTheme.CardTitle;
            startButton.UseVisualStyleBackColor = false;
            startButton.BackColor = Color.FromArgb(30, 78, 123);
            startButton.ForeColor = Color.White;
            startButton.FlatStyle = FlatStyle.Flat;
            startButton.FlatAppearance.BorderSize = 0;
            endButton = MakeActionButton("结束等待");
            saveButton = MakeActionButton("保存全部");
            ((ModernButton)startButton).Role=ButtonRole.Primary;
            ((ModernButton)endButton).Role=ButtonRole.Danger;
            actions.Controls.Add(startButton);
            actions.Controls.Add(endButton);
            actions.Controls.Add(saveButton);

            startButton.Click += OnStartClick;
            endButton.Click += OnEndWaitClick;
            saveButton.Click += OnSaveClick;
            ToolTip tips = toolbarTips;
            Disposed += delegate { toolbarTips.Dispose(); };
            tips.SetToolTip(startButton, "按当前模式开始一轮采集，采集设置将锁定至本轮结束并释放板卡。");
            tips.SetToolTip(endButton, "立即发布已经读完的卡，并取消仍在等待的卡。");
            tips.SetToolTip(saveButton, "将本轮已完成的采集卡分别保存为 CSV。");

            modeHint = new Label();
            modeHint.UseCompatibleTextRendering = false;
            modeHint.Name = "modeHint";
            modeHint.AutoSize = false;
            modeHint.Location = new Point(12, 46);
            modeHint.Size = new Size(760, 36);
            modeHint.ForeColor = Color.FromArgb(71, 85, 105);

            actionNote = new Label();
            actionNote.Name = "actionNote";
            actionNote.AutoSize = false;
            actionNote.Location = new Point(12, 84);
            actionNote.Size = new Size(760, 22);
            actionNote.ForeColor = Color.FromArgb(100, 116, 139);
            if (session.Simulated && session.Cards.Count > 0)
            {
                actionNote.Text = "可以开始采集。结束等待在仍有卡等待时可用。尚无完成记录时，保存全部保持禁用。";
            }
            else
            {
                actionNote.Text = session.Scope!=null && !session.Scope.LibraryLoaded?"采集运行库未就绪":session.BannerTitle;
            }

            bar.Controls.Add(actions);
            bar.Controls.Add(modeLabel);
            bar.Controls.Add(modeCombo);
            bar.Controls.Add(targetCaption);
            bar.Controls.Add(targetCombo);
            settingsButton = new ModernButton { Text = "采集设置", Name = "settingsView", Enabled = false };
            settingsButton.Click += delegate {
                if (analysis != null) CloseAnalysis();
                if (offlineRecords != null) ReturnToCapture();
                else { showSidebar = !workScroll.Visible; LayoutWorkBody(); }
            };
            bar.Controls.Add(settingsButton);
            Label source = sourceBadge = new StatusPill { Name="sourceBadge", Text = session.Simulated ? "模拟采集" : "硬件采集",
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(30, 64, 112) };
            bar.Controls.Add(source);
            fullscreenButton = new ModernButton { Text = "全屏 F11", FlatStyle = FlatStyle.Flat };
            fullscreenButton.FlatAppearance.BorderSize = 0;
            fullscreenButton.Click += delegate { ToggleFullscreen(); };
            actions.Controls.Add(themeButton=Command("深色主题",delegate
            {
                UiTheme.Select(UiTheme.Current.IsDark ? ThemeMode.Light : ThemeMode.Dark);
                SavePreference("DarkTheme", UiTheme.Current.IsDark ? 1 : 0);
            }));
            actions.Controls.Add(fullscreenButton);
            detailsButton=Command("运行明细 ▾",delegate{detailsOpen=!detailsOpen;detailsButton.Text=detailsOpen?"收起明细":"运行明细 ▾";LayoutWorkBody();});
            openDirectory=Command("打开目录",delegate{if(System.IO.Directory.Exists(lastExportDirectory))System.Diagnostics.Process.Start("explorer.exe","\""+lastExportDirectory+"\"");});
            openDirectory.Visible=false;bar.Controls.Add(openDirectory);bar.Controls.Add(detailsButton);
            BuildWorkflowButtons(bar);
            bar.Controls.Add(actionNote);
            settingsButton.Width = Px(82);
            source.Width = Px(74);
            modeCombo.Width = Px(190);
            foreach (Control item in actions.Controls)
            {
                item.Margin = new Padding(Px(4), 0, 0, 0);
                item.Size = new Size(Px(item == saveButton ? 98 : 80), modeCombo.Height);
            }
            bar.SizeChanged += delegate
            {
                int w = bar.ClientSize.Width;
                int gap = Px(8);
                int row1H = modeCombo.Height;
                int row1Y = Px(4);
                bool stacked = NeedsStackedToolbar(w);
                int actionY = stacked ? row1Y + row1H + Px(4) : row1Y;
                bool narrow=w<Px(650);
                foreach (Control item in actions.Controls)
                    item.Size = new Size(Px(item == saveButton ? (narrow ? 88 : 98) : (narrow ? 70 : 80)), row1H);
                int actionWidth = actions.Controls.Cast<Control>().Sum(c => c.Width + c.Margin.Horizontal);
                actions.Padding=Padding.Empty;actions.SetBounds(w-gap-actionWidth,actionY,actionWidth,row1H);
                int statusY=actionY+row1H+Px(4);
                settingsButton.SetBounds(gap,narrow?actionY:row1Y,Px(82),row1H);
                source.SetBounds(narrow?w-gap-Px(74):settingsButton.Right+gap,row1Y,Px(74),row1H);
                int labelY = row1Y + Math.Max(0, (row1H - modeLabel.PreferredHeight) / 2);
                modeLabel.Location=new Point(narrow?gap:source.Right+gap,labelY);
                modeCombo.SetBounds(modeLabel.Right+Px(4),row1Y + Math.Max(0, (row1H - modeCombo.Height) / 2),Px(190),modeCombo.Height);
                targetCaption.Location=new Point(modeCombo.Right+gap,labelY);
                int right=narrow?source.Left-gap:stacked?w-gap:actions.Left-gap;
                targetCombo.SetBounds(targetCaption.Right+Px(4),row1Y + Math.Max(0, (row1H - targetCombo.Height) / 2),Math.Max(Px(65),Math.Min(Px(188),right-targetCaption.Right-Px(4))),targetCombo.Height);
                detailsButton.SetBounds(w-gap-Px(96),statusY,Px(96),Px(24));
                openDirectory.SetBounds(detailsButton.Left-Px(90),statusY,Px(86),Px(24));
                LayoutStatusButtons(gap, statusY);
            };
            bar.Width = 800;
            return bar;
        }

        Button MakeActionButton(string text)
        {
            Button button = new ModernButton();
            button.Text = text;
            button.Enabled = false;
            button.AutoSize = false;
            button.Size = new Size(82, 30);
            button.Margin = new Padding(6, 0, 0, 0);
            button.UseVisualStyleBackColor = true;
            button.Name = text;
            return button;
        }

        Control BuildCommon()
        {
            SectionCard box = new SectionCard();
            box.Text = "公共设置";
            box.Dock = DockStyle.Fill;
            box.BackColor = Color.White;
            box.Padding = new Padding(10, 8, 10, 8);

            channels = new FlowLayoutPanel();
            channels.Location = new Point(12, 24);
            channels.Size = new Size(1040, 30);
            channels.FlowDirection = FlowDirection.LeftToRight;
            channels.WrapContents = true;
            const string brushHint = "单击切换单个通道，按住左键拖拽可连续刷选多个通道";
            toolbarTips.SetToolTip(channels, brushHint);
            for (int i = 0; i < 8; i++)
            {
                var boxChannel = new ChannelPillCheckBox { ColorIndex = i, DragSelectEnabled = true };
                boxChannel.Text = "CH" + i.ToString();
                boxChannel.AutoSize = true;
                boxChannel.Margin = new Padding(Px(2), Px(2), Px(2), 0);
                boxChannel.Checked = i == 0;
                boxChannel.Name = "channel" + i.ToString(CultureInfo.InvariantCulture);
                channelBoxes.Add(boxChannel);
                boxChannel.CheckedChanged += delegate { if (!applyingChannelBrush) UpdateActionButtons(); };
                boxChannel.MouseDown += ChannelBrushDown;
                boxChannel.MouseMove += ChannelBrushMove;
                boxChannel.MouseUp += delegate(object sender, MouseEventArgs e) {
                    if (e.Button == MouseButtons.Left) EndChannelBrush();
                };
                boxChannel.MouseCaptureChanged += delegate {
                    if (dragStart == boxChannel.ColorIndex && !boxChannel.Capture) EndChannelBrush();
                };
                toolbarTips.SetToolTip(boxChannel, brushHint);
                channels.Controls.Add(boxChannel);
            }

            numbers = new FlowLayoutPanel();
            numbers.Location = new Point(12, 58);
            numbers.Size = new Size(1040, 34);
            numbers.FlowDirection = FlowDirection.LeftToRight;
            numbers.WrapContents = true;
            sampleRate = AddNumber(numbers, "采样频率", 0.001m, 100m, 100m, 1m, 3);
            totalPoints = AddNumber(numbers, "每通道总点数 N", 1m, 100000000m, 10000m, 100m, 0);
            preTrigger = AddNumber(numbers, "预触发点数 P", 0m, 100000000m, 1000m, 100m, 0);
            triggerWait = AddNumber(numbers, "触发等待时长（秒）", 1m, 3600m, 60m, 1m, 0);
            sampleRate.Name = "sampleRate";
            totalPoints.Name = "totalPoints";
            preTrigger.Name = "preTrigger";
            triggerWait.Name = "triggerWait";
            sampleRate.AccessibleName = "采样频率";
            totalPoints.AccessibleName = "每通道总点数";
            preTrigger.AccessibleName = "预触发点数";
            triggerWait.AccessibleName = "触发等待时长";
            BuildSamplingFields();
            totalPoints.ValueChanged += OnLimitsChanged;
            preTrigger.ValueChanged += OnLimitsChanged;

            limitLabel = new Label();
            limitLabel.Name = "limitLabel";
            limitLabel.AutoSize = false;
            limitLabel.Location = new Point(12, 100);
            limitLabel.Size = new Size(1040, 40);
            limitLabel.Text = "公共参数应用于本轮所有参与卡。量程用 V，触发阈值用 mV。";
            limitLabel.ForeColor = Color.FromArgb(100, 116, 139);

            var all=Command("全选",delegate{foreach(var ch in channelBoxes)ch.Checked=true;});
            var one=Command("仅CH0",delegate{for(int j=0;j<channelBoxes.Count;j++)channelBoxes[j].Checked=j==0;});
            box.Controls.Add(all);box.Controls.Add(one);
            InstallPresetMenu(box);
            box.SizeChanged += delegate {
                int h = Px(24);
                int oneW = TextRenderer.MeasureText(one.Text, one.Font).Width + Px(14);
                int allW = TextRenderer.MeasureText(all.Text, all.Font).Width + Px(14);
                int preW = TextRenderer.MeasureText(presetButton.Text, presetButton.Font).Width + Px(14);
                one.SetBounds(box.Width - Px(8) - oneW, Px(2), oneW, h);
                all.SetBounds(one.Left - Px(5) - allW, Px(2), allW, h);
                presetButton.SetBounds(all.Left - Px(5) - preW, Px(2), preW, h);
            };
            box.Controls.Add(channels);
            box.Controls.Add(numbers);
            box.Controls.Add(limitLabel);
            return box;
        }

        void ChannelBrushDown(object sender, MouseEventArgs e)
        {
            var box = (ChannelPillCheckBox)sender;
            if (e.Button != MouseButtons.Left || !box.Enabled || !box.DragSelectEnabled) return;
            dragStart = box.ColorIndex;
            dragEnd = -1;
            dragTarget = !box.Checked;
            for (int i = 0; i < dragInitial.Length; i++) dragInitial[i] = channelBoxes[i].Checked;
            box.SuppressNextClick = true;
            box.Capture = true;
            box.Cursor = Cursors.Hand;
            ApplyChannelBrush(dragStart);
        }

        void ChannelBrushMove(object sender, MouseEventArgs e)
        {
            if (dragStart < 0 || sender != channelBoxes[dragStart]) return;
            Point at = channels.PointToClient(channelBoxes[dragStart].PointToScreen(e.Location));
            int nearest = dragStart;
            long best = long.MaxValue;
            for (int i = 0; i < channelBoxes.Count; i++)
            {
                Rectangle r = channelBoxes[i].Bounds;
                long dx = Math.Max(0, Math.Max(r.Left - at.X, at.X - (r.Right - 1)));
                long dy = Math.Max(0, Math.Max(r.Top - at.Y, at.Y - (r.Bottom - 1)));
                long distance = dx * dx + dy * dy;
                if (distance < best) { best = distance; nearest = i; }
            }
            ApplyChannelBrush(nearest);
        }

        void ApplyChannelBrush(int end)
        {
            if (dragEnd == end) return;
            dragEnd = end;
            int low = Math.Min(dragStart, end), high = Math.Max(dragStart, end);
            bool changed = false;
            applyingChannelBrush = true;
            try
            {
                for (int i = 0; i < channelBoxes.Count; i++)
                {
                    CheckBox box = channelBoxes[i];
                    bool value = i >= low && i <= high ? dragTarget : dragInitial[i];
                    if (!box.Enabled || box.Checked == value) continue;
                    box.Checked = value;
                    changed = true;
                }
            }
            finally { applyingChannelBrush = false; }
            if (changed) UpdateActionButtons();
        }

        void EndChannelBrush()
        {
            if (dragStart < 0) return;
            var box = (ChannelPillCheckBox)channelBoxes[dragStart];
            dragStart = dragEnd = -1;
            box.SuppressNextClick = false;
            if (box.Capture) box.Capture = false;
            box.Cursor = Cursors.Default;
        }

        NumericUpDown AddNumber(FlowLayoutPanel parent, string caption, decimal minimum, decimal maximum, decimal value, decimal increment, int decimals)
        {
            Label label = new FieldLabel();
            label.Text = caption;
            label.AutoSize = true;
            label.Margin = new Padding(0, 6, 6, 0);


            NumericUpDown input = new ThemedNumericUpDown();
            input.Minimum = minimum;
            input.Maximum = maximum;
            input.DecimalPlaces = decimals;
            input.Increment = increment;
            input.Value = value;
            input.Width = maximum <= 3600m ? Px(84) : Px(126);
            input.Margin = new Padding(0, 2, 16, 0);
            input.ThousandsSeparator = false;
            AddField(parent, label, input);
            UiTheme.BindField(input, label);
            return input;
        }

        SectionCard BuildCards()
        {
            SectionCard box = new SectionCard();
            box.Text = "采集卡";
            box.Dock = DockStyle.Fill;
            box.BackColor = Color.White;

            Panel footer = detailsPanel = new Panel {Name="detailsPanel"};
            footer.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var pen = new Pen(UiTheme.Current.Divider))
                    e.Graphics.DrawLine(pen, 0, 0, footer.ClientSize.Width, 0);
            };
            footer.Dock = DockStyle.Bottom;
            footer.Height = 134;
            orderLogLabel = new Label();
            orderLogLabel.Name = "orderLog";
            orderLogLabel.AutoSize = false;
            orderLogLabel.Location = new Point(10, 2);
            orderLogLabel.Size = new Size(1040, 20);
            orderLogLabel.Text = "顺序：尚未开始";
            recordSummaryLabel = new Label();
            recordSummaryLabel.Name = "recordSummary";
            recordSummaryLabel.AutoSize = false;
            recordSummaryLabel.Location = new Point(10, 22);
            recordSummaryLabel.Size = new Size(1040, 20);
            recordSummaryLabel.Text = "记录摘要：尚无完成记录";
            statsLabel = new Label();
            statsLabel.Name = "deviceStats";
            statsLabel.AutoSize = false;
            statsLabel.Location = new Point(10, 42);
            statsLabel.Size = new Size(1040, 18);
            statsLabel.Text = "资源：无";
            historyLabel = new Label();
            historyLabel.Name = "historyDetail";
            historyLabel.AutoSize = false;
            historyLabel.Location = new Point(10, 60);
            historyLabel.Size = new Size(1040, 34);
            historyLabel.Text = "历史明细：无";
            lateLogLabel = new Label();
            lateLogLabel.Name = "lateLog";
            lateLogLabel.AutoSize = false;
            lateLogLabel.Location = new Point(10, 94);
            lateLogLabel.Size = new Size(1040, 18);
            lateLogLabel.Text = "迟到：无";
            plotFooter = new Label();
            plotFooter.Name = "plotFooter";
            plotFooter.AutoSize = false;
            plotFooter.Location = new Point(10, 112);
            plotFooter.Size = new Size(1040, 18);
            plotFooter.Text = "当前没有波形图框。";
            Color footerColor = Color.FromArgb(100, 116, 139);
            orderLogLabel.ForeColor = footerColor;
            recordSummaryLabel.ForeColor = footerColor;
            statsLabel.ForeColor = footerColor;
            historyLabel.ForeColor = footerColor;
            lateLogLabel.ForeColor = footerColor;
            plotFooter.ForeColor = footerColor;
            footer.Controls.Add(orderLogLabel);
            footer.Controls.Add(recordSummaryLabel);
            footer.Controls.Add(statsLabel);
            footer.Controls.Add(historyLabel);
            footer.Controls.Add(lateLogLabel);
            footer.Controls.Add(plotFooter);
            foreach (Label label in footer.Controls)
                label.AutoEllipsis = true;
            BuildDetailsActions(footer);

            cardFlow = new FlowLayoutPanel();
            cardFlow.Name = "cardFlow";
            cardFlow.Dock = DockStyle.Fill;
            cardFlow.FlowDirection = FlowDirection.TopDown;
            cardFlow.WrapContents = false;
            cardFlow.AutoScroll = true;
            cardFlow.Padding = new Padding(Px(3), Px(3), Px(3), 0);
            cardFlow.BackColor = Color.White;

            if (session.Cards.Count == 0)
            {
                emptyHint = new Label();
                emptyHint.Name = "emptyHint";
                emptyHint.AutoSize = false;
                emptyHint.Size = new Size(980, 38);
                emptyHint.Margin = new Padding(4, 8, 4, 4);
                emptyHint.Text = session.Scope != null && session.Scope.LibraryLoaded
                    ? "正在检查 DMC 资源。也可在下方输入资源名称，点击“打开核对”。"
                    : "请先通过现场验收菜单 1 检查采集运行库。";
                emptyHint.ForeColor = Color.FromArgb(51, 65, 85);
                cardFlow.Controls.Add(emptyHint);
                if (!session.Simulated)
                {
                    resourceBox = new TextBox();
                    resourceBox.Name = "dmcResource";
                    resourceBox.AccessibleName = "DMC资源名";
                    resourceBox.Text = "Dev1";
                    resourceBox.BorderStyle = BorderStyle.None;
                    var resourceBorder = new Panel { Name = "dmcResourceBorder", Size = new Size(Px(84), Px(30)) };
                    resourceBorder.Controls.Add(resourceBox);
                    resourceBorder.Layout += delegate {
                        resourceBox.SetBounds(Px(6), (resourceBorder.Height-resourceBox.PreferredHeight)/2,
                            resourceBorder.Width-Px(12), resourceBox.PreferredHeight);
                    };
                    resourceBorder.Paint += delegate(object sender, PaintEventArgs e) {
                        e.Graphics.Clear(UiTheme.Current.CanvasBack);
                        using (var pen = new Pen(resourceBox.Focused ? UiTheme.Current.Primary : UiTheme.Current.Border))
                            e.Graphics.DrawRectangle(pen, 0, 0, resourceBorder.Width-1, resourceBorder.Height-1);
                    };
                    resourceBorder.MouseDown += delegate { resourceBox.Focus(); };
                    resourceBox.GotFocus += delegate { resourceBorder.Invalidate(); };
                    resourceBox.LostFocus += delegate { resourceBorder.Invalidate(); };
                    openButton = new ModernButton();
                    openButton.Text = "打开核对";
                    openButton.AutoSize = false;
                    openButton.Click += async delegate { await RegisterDevice(resourceBox.Text); };
                    var bar=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=new Padding(emptyHint.Margin.Left,2,0,4)};
                    batchButton=Command("核对 Dev1~Dev5",async delegate{
                        if (elevationResources.Length == 0) await DetectCards(true);
                        else await DetectCards(false,null,true);
                    });
                    foreach (Control item in new Control[] {resourceBorder, openButton, batchButton}) {
                        if (item is Button) item.Width = TextRenderer.MeasureText(item.Text, UiTheme.Sidebar).Width + Px(12);
                        item.Height = Px(30);
                        item.Margin = new Padding(0, 0, item == batchButton ? 0 : Px(4), 0);
                        bar.Controls.Add(item);
                    }
                    resourceBorder.PerformLayout();
                    cardFlow.Controls.Add(bar);
                }
            }
            else
            {
                for (int i = 0; i < session.Cards.Count; i++)
                {
                    CardRow row = new CardRow(session.Cards[i], UiTheme.Sidebar, this);
                    rows.Add(row);
                    cardFlow.Controls.Add(row);
                }
            }


            box.Controls.Add(cardFlow);
            var sync=syncCards=Command("同步第1卡参数到全部", SyncFirstCardSettings);
            sync.Name="syncCards";box.Controls.Add(sync);
            linkCardEdits = Command("联动同改", ToggleLinkedCardEdits);
            linkCardEdits.Name = "linkCardEdits";
            linkCardEdits.Role = ButtonRole.Toggle;
            linkCardEdits.DimWhenOff = true;
            linkCardEdits.Checked = linkCardEditsPreference;
            box.AccentBorder = linkCardEdits.Checked;
            box.Controls.Add(linkCardEdits);
            toolbarTips.SetToolTip(linkCardEdits, "开启后，修改任意一张卡的量程或触发设置时，自动实时同步到其余兼容板卡 (Ctrl+Shift+L)");
            toolbarTips.SetToolTip(sync, "同步第1卡参数到全部兼容板卡 (Ctrl+Shift+Y)");
            // Leave the one-pixel outline visible beside the fill-docked card list.
            box.Padding = new Padding(1, Px(29), 1, 2);
            EventHandler fitHeader = delegate
            {
                sync.Text = box.Width < Px(420) ? "同步到全部" : "同步第1卡参数到全部";
                int syncWidth = TextRenderer.MeasureText(sync.Text, sync.Font).Width + Px(16);
                int linkWidth = TextRenderer.MeasureText(linkCardEdits.Text, linkCardEdits.Font).Width + Px(16);
                sync.SetBounds(box.ClientSize.Width - Px(8) - syncWidth, Px(2), syncWidth, Px(24));
                linkCardEdits.SetBounds(sync.Left - Px(5) - linkWidth, sync.Top, linkWidth, sync.Height);
            };
            box.SizeChanged += fitHeader;
            box.FontChanged += fitHeader;
            fitHeader(box, EventArgs.Empty);
            workspace.Controls.Add(footer);
            return box;
        }

        void ToggleLinkedCardEdits()
        {
            if (!linkCardEdits.Enabled) return;
            linkCardEdits.Checked = !linkCardEdits.Checked;
            linkCardEditsPreference = linkCardEdits.Checked;
            cardsPanel.AccentBorder = linkCardEdits.Checked;
            cardsPanel.Invalidate();
            SavePreference("LinkCardEdits", linkCardEdits.Checked ? 1 : 0);
            linkCardEdits.Invalidate();
            actionNote.Text = linkCardEdits.Checked
                ? "已开启全部 " + rows.Count + " 张卡联动同改：修改任一卡的量程或触发设置将实时同步。"
                : "已关闭联动同改，各卡恢复独立设置。";
        }

        void SyncFirstCardSettings()
        {
            if (rows.Count < 2 || AcquisitionSettingsLocked || propagatingCardEdit) return;
            int skipped = 0;
            propagatingCardEdit = true;
            try
            {
                foreach (var row in rows.Skip(1))
                    if (!row.CopyFrom(rows[0])) skipped++;
            }
            finally { propagatingCardEdit = false; }
            actionNote.Text = "已同步 " + (rows.Count - 1 - skipped) + " 张卡的量程与触发设置。"
                + (skipped > 0 ? skipped + " 张卡不支持该量程，已跳过。" : "");
        }

        void OnCardEdit(CardRow origin, CardField field)
        {
            if (propagatingCardEdit || linkCardEdits == null || !linkCardEdits.Checked ||
                rows.Count < 2 || AcquisitionSettingsLocked) return;
            var source = origin.Editor(field);
            if (!source.Enabled) return;
            var choice = source as ComboBox;
            if (choice != null && choice.SelectedItem == null) return;
            int synced = 0, skipped = 0;
            propagatingCardEdit = true;
            try
            {
                foreach (var row in rows)
                {
                    if (row == origin) continue;
                    var target = row.Editor(field);
                    if (!target.Enabled) continue;
                    if (choice != null)
                    {
                        var combo = (ComboBox)target;
                        if (!combo.Items.Contains(choice.SelectedItem)) { skipped++; continue; }
                        combo.SelectedItem = choice.SelectedItem;
                    }
                    else ((NumericUpDown)target).Value = ((NumericUpDown)source).Value;
                    synced++;
                }
            }
            finally { propagatingCardEdit = false; }
            if (field == CardField.Range)
                actionNote.Text = "已同步 " + synced + " 张卡的量程。" +
                    (skipped == 0 ? "" : skipped + " 张卡不支持该量程，已跳过。");
            else if (synced > 0)
                actionNote.Text = "已联动同步 " + synced + " 张卡的" + TriggerFieldNames[field] + "。";
        }

        void ResizeCardRows()
        {
            LayoutWorkBody();
        }

        void OnModeChanged(object sender, EventArgs e)
        {
            ApplyMode();
        }

        void ApplyMode()
        {
            if (modeCombo == null)
            {
                return;
            }
            int mode = modeCombo.SelectedIndex;
            if (mode == 2)
            {
                targetCaption.Text = "主卡";
                modeHint.Text = "从卡接收主卡转发的同一触发。主卡可选 CH0～CH7 的阈值（mV）和边沿，或数字 PFI。";
            }
            else if (mode == 1)
            {
                targetCaption.Text = "目标卡";
                modeHint.Text = "只对所选目标卡保留本轮设置。其余卡本轮不采集。";
            }
            else
            {
                targetCaption.Text = "目标卡";
                modeHint.Text = "一次开始后，全部在用卡分别按各自的触发条件等待。";
            }

            int selected = SelectedTargetRowIndex;
            for (int i = 0; i < rows.Count; i++)
            {
                rows[i].ApplyMode(mode, selected);
            }
            UpdateActionButtons();
        }

        CardRow SelectedTargetRow()
        {
            int selected = targetCombo.SelectedIndex;
            return selected >= 0 && selected < targetRows.Count ? targetRows[selected] : null;
        }

        int SelectedTargetRowIndex
        {
            get { return rows.IndexOf(SelectedTargetRow()); }
        }

        string SelectedDeviceId()
        {
            CardRow row = SelectedTargetRow();
            return row == null ? null : row.DeviceId;
        }

        void DragCard(CardRow row, Point screenPoint)
        {
            if (rows.Count < 2 || AcquisitionSettingsLocked)
            {
                return;
            }
            int from = rows.IndexOf(row);
            if (from < 0)
            {
                return;
            }
            Point local = cardFlow.PointToClient(screenPoint);
            int to = IndexUnderPointer(local.Y);
            if (to == from)
            {
                return;
            }
            string keepId = SelectedDeviceId();
            rows.RemoveAt(from);
            rows.Insert(to, row);
            cardFlow.Controls.SetChildIndex(row, to);
            session.Cards.Clear();
            for (int i = 0; i < rows.Count; i++)
            {
                rows[i].SetIndex(i + 1);
                session.Cards.Add(rows[i].Source);
            }
            RebuildTargetCombo(keepId);
            ResizeCardRows();
            if (!session.Simulated) RefreshDeviceSummary();
        }

        int IndexUnderPointer(int y)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                int mid = rows[i].Top + (rows[i].Height / 2);
                if (y < mid)
                {
                    return i;
                }
            }
            return rows.Count - 1;
        }

        async System.Threading.Tasks.Task RegisterDevice(string resource)
        {
            resource = resource == null ? "" : resource.Trim();
            if (resource.Length == 0 || resource.Contains(",")) { actionNote.Text = "请输入一个 ArtDMC 资源名。"; return; }
            await DetectCards(false, resource);
        }

        void AddVerifiedCard(string resource, string model)
        {
            if (string.IsNullOrEmpty(model)) model = "待现场核对";
            CardInfo card = new CardInfo();
            card.Index = session.Cards.Count + 1;
            card.ResourceName = resource;
            card.DeviceId = resource;
            card.Model = model;
            card.SlotLabel = resource;
            session.Cards.Add(card);
            if (emptyHint != null)
            {
                cardFlow.Controls.Remove(emptyHint);
                emptyHint = null;
            }
            CardRow row = new CardRow(card, UiTheme.Sidebar, this);
            rows.Add(row);
            cardFlow.Controls.Add(row);UiTheme.Apply(row);
            RebuildTargetCombo(SelectedDeviceId() ?? card.DeviceId);
        }

        string WindowsCardSummary(){
            var p=session.Probe;
            return p!=null && p.DeviceDetected?"Windows 设备列表 · 8586 系列 "+(p.StandardCandidates+p.WideCandidates)+" 张（含 D 系列 "+p.WideCandidates+" 张）。":session.BannerBody;
        }

        string ModelHint()
        {
            if (detectionIssues.Count > 0) return "已核实可采 " + session.Cards.Count(c => c.DiscoveryIssue == null && c.Model != "待现场核对") + " 张。";
            int pending = session.Cards.FindAll(delegate(CardInfo c) { return c.Model == "待现场核对"; }).Count;
            string source = stationMatches.Count == 0 ? "" : "现场配置已核对 " + string.Join("、", stationMatches.OrderBy(s => s)) + "。";
            return source + (pending == 0 ? "可设置本轮采集参数。" : pending + " 张卡需按 ArtDMC 核对型号，再选择量程。");
        }

        readonly Dictionary<string, string> driverVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> stationMatches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void RefreshDeviceSummary()
        {
            int count = session.Cards.Count;
            int ready = session.Cards.Count(c => c.DiscoveryIssue == null);
            bannerTitle.Text = count == 0 ? "尚未登记可用的采集卡" : "已登记 " + count + " 张采集卡" + (ready == count ? "" : "，" + ready + " 张就绪");
            bannerBody.Text = count == 0 ? WindowsCardSummary() : "SDK 已打开并关闭登记的资源。" + ModelHint();
            if (count > 0)
            {
                int standard=session.Cards.FindAll(c=>c.Model=="PXIe8586").Count,wide=session.Cards.FindAll(c=>c.Model=="PXIe8586-D0").Count;
                var native = session.Scope as NativeArtScope;
                string sdkPath = native == null ? null : native.LoadedPath;
                if (string.IsNullOrWhiteSpace(sdkPath))
                    sdkPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ART_SCOPE.dll");
                string sdk = DriverVersions.LibraryFile(sdkPath);
                bannerBody.Text="PXIe8586 ×"+standard+"   ·   D0 ×"+wide+"   ·   SDK "+sdk+"   ·   "+ModelHint();
                var versions = new List<string>();
                foreach (CardInfo card in session.Cards)
                {
                    string version;
                    driverVersions.TryGetValue(card.ResourceName, out version);
                    versions.Add(card.ResourceName + " " + (version ?? "版本未报告"));
                }
                controlBoardLabel.Text = session.ControlBoard + " 最近核对的驱动/固件：" + string.Join("；", versions.ToArray());
            }
            else controlBoardLabel.Text = session.ControlBoard;
            banner.BackColor = detectionIssues.Count > 0 || ready < count ? UiTheme.Current.WarningSoft :
                count > 0 ? UiTheme.Current.SuccessSoft : UiTheme.Current.InfoSoft;
            if (detectionSummary.Length > 0) bannerBody.Text += " " + detectionSummary;
            if (detectionDetail.Length > 0) controlBoardLabel.Text += "\n" + detectionDetail;
            if (!session.Simulated && rows.Count > 0)
            {
                controlBoardLabel.Text += "\n接线对照（按槽号排列）\n" + string.Join("\n", rows
                    .OrderBy(r => r.Source.PhysicalSlot == 0 ? int.MaxValue : r.Source.PhysicalSlot)
                    .ThenBy(r => r.Source.Index).Select(r => r.SlotDescription()));
            }
            ShowRoundTexts();
            LayoutWorkBody();
            UpdateActionButtons();
        }

        async System.Threading.Tasks.Task DetectCards(bool defaultsOnly=false, string single=null, bool authorize=false)
        {
            if (AcquisitionSettingsLocked || detectingCards) return;
            detectingCards = true;
            foreach (var row in rows.Where(r => single == null || string.Equals(r.DeviceId, single, StringComparison.OrdinalIgnoreCase)))
                row.ResetSlotCheck();
            RefreshDeviceSummary();
            actionNote.Text = "正在核对资源及板载驱动、固件版本…";
            UpdateActionButtons();
            string[] authorized = authorize ? elevationResources : new string[0];
            try
            {
                string requested = authorize ? string.Join(",",authorized) :
                    single ?? (defaultsOnly ? null : Environment.GetEnvironmentVariable("ARTCAPTURE_VERIFIED_RESOURCES"));
                string[] existing = session.Cards.Select(c => c.ResourceName).Where(n => single == null ||
                    string.Equals(n, single, StringComparison.OrdinalIgnoreCase)).Concat(authorized).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var scan = await System.Threading.Tasks.Task.Run(() => DeviceDiscovery.Scan(session.Scope, requested, existing,
                    DeviceProbe.Probe,DmcResources.ReadModelsWithTimeout,names => {
                        if (!authorize) return refreshHardware(names,false);
                        var selected = names.Intersect(authorized,StringComparer.OrdinalIgnoreCase).ToArray();
                        return selected.Length == 0 ? DmcHardwareRefresh.ElevationRequired + "，新发现的别名需另行授权。" : refreshHardware(selected,true);
                    }));
                if (closingAfterCleanup) return;
                session.Probe = scan.Inventory;
                if (single == null && !authorize) detectionIssues.Clear();
                foreach (var check in scan.Cards)
                {
                    string name = check.Resource;
                    var row = rows.Find(r => string.Equals(r.Source.ResourceName,name,StringComparison.OrdinalIgnoreCase));
                    if (!check.Ready)
                    {
                        driverVersions.Remove(name);
                        stationMatches.Remove(name);
                        if (row != null) { row.ResetSlotCheck(); row.Source.DiscoveryIssue = check.Error; row.SetRunText("硬件 · " + check.Error); }
                        if (check.Expected) detectionIssues[name] = check.Error;
                        continue;
                    }
                    detectionIssues.Remove(name);
                    if (row == null && rows.Count >= 5) { detectionIssues[name] = "已达到五卡登记上限"; continue; }
                    string identity = "Driver " + check.Driver + " / Firmware " + check.Firmware;
                    string previous;
                    driverVersions.TryGetValue(name,out previous);
                    if (row == null) AddVerifiedCard(name, check.Model);
                    else
                    {
                        if (row.Source.DiscoveryIssue != null) row.SetRunText("硬件 · 已恢复就绪");
                        row.Source.DiscoveryIssue = null;
                        if (check.Model != null) row.ConfirmModel(check.Model);
                        else if (previous != identity || stationMatches.Contains(name)) row.ConfirmModel("待现场核对");
                    }
                    driverVersions[name] = identity;
                    rows.First(r => string.Equals(r.DeviceId, name, StringComparison.OrdinalIgnoreCase))
                        .CheckSavedSlot(scan.Inventory.SlotDevices);
                    if (check.FromStation) stationMatches.Add(name); else stationMatches.Remove(name);
                }
                var conflicting = rows.Where(r => r.Source.PhysicalSlot > 0)
                    .GroupBy(r => r.Source.PhysicalSlot).Where(g => g.Count() > 1).SelectMany(g => g).ToArray();
                foreach (var row in conflicting) row.RequireSlotCheck("槽号与其他卡冲突");
                elevationResources = scan.Refresh != null && scan.Refresh.StartsWith(DmcHardwareRefresh.ElevationRequired,StringComparison.Ordinal) ?
                    scan.Cards.Where(c => !c.Ready && scan.RefreshTargets.Contains(c.Resource,StringComparer.OrdinalIgnoreCase)).Select(c=>c.Resource).ToArray() : new string[0];
                if (batchButton != null) batchButton.Text = elevationResources.Length > 0 ? "授权刷新硬件" : "核对 Dev1~Dev5";
                detectionSummary = detectionIssues.Count > 0 ? string.Join("；",detectionIssues.Select(p=>p.Key + " " + p.Value)) :
                    scan.Passes > 1 && scan.Cards.Any(c => c.Ready && c.Model != null && c.Model != "待现场核对") ? "经重查已就绪。" : "";
                if (elevationResources.Length > 0) detectionSummary += " 可点“授权刷新硬件”重试。";
                detectionDetail = (scan.Refresh ?? "本次未调用 ArtDMC 刷新。") + "\n检测报告：" + (scan.Report ?? "目录不可写");
                RefreshDeviceSummary();
                actionNote.Text = bannerTitle.Text + "。" + (detectionSummary.Length > 0 ? detectionSummary :
                    session.Cards.Count == 0 ? "可输入 ArtDMC 资源名后点“打开核对”。" : ModelHint());
            }
            catch (Exception ex)
            {
                foreach (var row in rows.Where(r=>single==null || string.Equals(r.Source.ResourceName,single,StringComparison.OrdinalIgnoreCase)))
                {
                    row.ResetSlotCheck();
                    row.Source.DiscoveryIssue = "设备核对中断";
                    driverVersions.Remove(row.Source.ResourceName);
                    row.SetRunText("硬件 · 设备核对中断");
                }
                RefreshDeviceSummary();
                bannerTitle.Text = "自动检测未完成";
                actionNote.Text = "请手动打开核对 DMC 资源。 " + ex.Message;
            }
            finally
            {
                detectingCards = false;
                if (!closingAfterCleanup) ApplyPendingCards();
                if (emptyHint != null) emptyHint.Text = "请输入 ArtDMC 中的设备名称，再点“打开核对”。";
                UpdateActionButtons();
                FinishDeferredClose();
            }
        }

        void RebuildTargetCombo(string keepDeviceId)
        {
            targetCombo.SelectedIndexChanged -= OnModeChanged;
            targetCombo.Items.Clear();
            targetRows.Clear();
            int select = 0;
            foreach (CardRow row in rows)
            {
                if (!row.Participating) continue;
                if (row.DeviceId == keepDeviceId) select = targetRows.Count;
                targetRows.Add(row);
                targetCombo.Items.Add("第" + row.Index.ToString() + "张卡  " + row.ModelName);
            }
            if (targetCombo.Items.Count > 0)
            {
                targetCombo.SelectedIndex = select;
            }
            targetCombo.SelectedIndexChanged += OnModeChanged;
            ApplyMode();
        }

        void OnLimitsChanged(object sender, EventArgs e)
        {
            UpdateActionButtons();
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            CheckReleaseOnStartup();
            ResizeCardRows();
            RestoreLastPreset();
            if (!session.Simulated && session.Cards.Count == 0 && session.Scope != null && session.Scope.LibraryLoaded && openButton != null)
            {
                await DetectCards();
                if (closingAfterCleanup || IsDisposed) return;
            }
            if (session.Request.ReproEarlyRestart)
            {
                BeginInvoke(new MethodInvoker(RunEarlyRestart));
            }
            if (automationStarted)
            {
                return;
            }
            if (session.Request.ReportPath == null && session.Request.ScreenshotPath == null && !session.Request.CloseAfterReport)
            {
                return;
            }
            BeginInvoke(new MethodInvoker(RunAutomation));
        }

        void RunAutomation()
        {
            if (automationStarted)
            {
                return;
            }
            automationStarted = true;
            try
            {
                if (session.Request.ReportPath != null)
                {
                    exerciseTrace = ExerciseModes();
                }
                PerformLayout();
                ResizeCardRows();
                Refresh();
                if (session.Request.ScreenshotPath != null)
                {
                    SaveScreenshot(session.Request.ScreenshotPath);
                }
                if (session.Request.ReportPath != null)
                {
                    SaveReport(session.Request.ReportPath);
                }
                session.ExitCode = 0;
            }
            catch (Exception ex)
            {
                session.ExitCode = 4;
                try
                {
                    if (session.Request.ReportPath != null)
                    {
                        string directory = Path.GetDirectoryName(session.Request.ReportPath);
                        if (!string.IsNullOrEmpty(directory))
                        {
                            Directory.CreateDirectory(directory);
                        }
                        File.WriteAllText(session.Request.ReportPath, "ok=false\r\nerror=" + OneLine(ex.ToString()) + "\r\n", new UTF8Encoding(true));
                    }
                }
                catch
                {
                }
            }
            if (session.Request.CloseAfterReport)
            {
                Close();
            }
        }

        string ExerciseModes()
        {
            int originalMode = modeCombo.SelectedIndex;
            int originalTarget = targetCombo.SelectedIndex;
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < modeCombo.Items.Count; i++)
            {
                modeCombo.SelectedIndex = i;
                builder.Append(modeCombo.Items[i].ToString());
                builder.Append("=>");
                builder.Append(targetCaption.Text);
                builder.Append(targetCombo.Enabled ? "(enabled)" : "(disabled)");
                if (rows.Count > 0)
                {
                    builder.Append("{");
                    builder.Append(rows[0].StatusText);
                    if (rows.Count > 1)
                    {
                        builder.Append("|");
                        builder.Append(rows[1].StatusText);
                    }
                    builder.Append("}");
                }
                builder.Append(";");
            }

            decimal saved = preTrigger.Value;
            decimal tooBig = totalPoints.Value + 1m;
            if (tooBig <= preTrigger.Maximum)
            {
                preTrigger.Value = tooBig;
            }
            string warning = limitLabel.Text;
            preTrigger.Value = saved;

            modeCombo.SelectedIndex = originalMode;
            if (originalTarget >= 0 && originalTarget < targetCombo.Items.Count)
            {
                targetCombo.SelectedIndex = originalTarget;
            }
            ApplyMode();
            OnLimitsChanged(this, EventArgs.Empty);

            builder.Append("warn=");
            builder.Append(warning);
            return builder.ToString();
        }

        void SaveScreenshot(string path)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            using (Bitmap bitmap = new Bitmap(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height)))
            {
                DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        void SaveReport(string path)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            StringBuilder builder = new StringBuilder();
            Add(builder, "ok", "true");
            Add(builder, "simulated", session.Simulated ? "true" : "false");
            Add(builder, "cardCount", session.Cards.Count.ToString(CultureInfo.InvariantCulture));
            Add(builder, "title", Text);
            Add(builder, "bannerTitle", bannerTitle.Text);
            Add(builder, "bannerBody", bannerBody.Text);
            Add(builder, "controlBoard", controlBoardLabel.Text);
            Add(builder, "plotFrameCount", CountPlotFrames(this).ToString(CultureInfo.InvariantCulture));
            Add(builder, "startEnabled", startButton.Enabled ? "true" : "false");
            Add(builder, "endWaitEnabled", endButton.Enabled ? "true" : "false");
            Add(builder, "saveAllEnabled", saveButton.Enabled ? "true" : "false");
            Add(builder, "actionNote", actionNote.Text);
            Add(builder, "modes", JoinItems(modeCombo));
            Add(builder, "targetLabel", targetCaption.Text);
            Add(builder, "targetEnabled", targetCombo.Enabled ? "true" : "false");
            Add(builder, "sampleRate", CurrentSampleRateHertz().ToString(CultureInfo.InvariantCulture));
            Add(builder, "totalPoints", totalPoints.Value.ToString(CultureInfo.InvariantCulture));
            Add(builder, "preTriggerPoints", preTrigger.Value.ToString(CultureInfo.InvariantCulture));
            Add(builder, "channelOptions", JoinChannels());
            Add(builder, "checkedChannels", JoinCheckedChannels());
            Add(builder, "limitLabel", limitLabel.Text);
            Add(builder, "emptyHint", emptyHint == null ? "" : emptyHint.Text);
            Add(builder, "cards", JoinCards());
            Add(builder, "dragHandleCount", CountNamed(this, "dragHandle").ToString(CultureInfo.InvariantCulture));
            Add(builder, "exercise", exerciseTrace);
            if (session.Probe != null)
            {
                Add(builder, "driverDetected", session.Probe.DriverDetected ? "true" : "false");
                Add(builder, "deviceDetected", session.Probe.DeviceDetected ? "true" : "false");
                Add(builder, "probeNotes", session.Probe.Notes);
            }
            else
            {
                Add(builder, "driverDetected", "");
                Add(builder, "deviceDetected", "");
                Add(builder, "probeNotes", "");
            }
            File.WriteAllText(path, builder.ToString(), new UTF8Encoding(true));
        }

        static void Add(StringBuilder builder, string key, string value)
        {
            builder.Append(key);
            builder.Append("=");
            builder.Append(OneLine(value));
            builder.Append("\r\n");
        }

        static string OneLine(string text)
        {
            if (text == null)
            {
                return "";
            }
            return text.Replace("\r", " ").Replace("\n", " ");
        }

        string JoinItems(ComboBox combo)
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append("|");
                }
                builder.Append(combo.Items[i].ToString());
            }
            return builder.ToString();
        }

        string JoinChannels()
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < channelBoxes.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append("|");
                }
                builder.Append(channelBoxes[i].Text);
            }
            return builder.ToString();
        }

        string JoinCheckedChannels()
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < channelBoxes.Count; i++)
            {
                if (!channelBoxes[i].Checked)
                {
                    continue;
                }
                if (builder.Length > 0)
                {
                    builder.Append("|");
                }
                builder.Append(channelBoxes[i].Text);
            }
            return builder.ToString();
        }

        string JoinCards()
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < rows.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(";");
                }
                builder.Append(rows[i].ReportText());
            }
            return builder.ToString();
        }

        static int CountNamed(Control root, string name)
        {
            int count = 0;
            foreach (Control child in root.Controls)
            {
                if (child.Name == name)
                {
                    count++;
                }
                count += CountNamed(child, name);
            }
            return count;
        }

        static int CountPlotFrames(Control root)
        {
            int count = 0;
            foreach (Control child in root.Controls)
            {
                string name = child.Name ?? "";
                string accessible = child.AccessibleName ?? "";
                if (name.StartsWith("plotFrame") || accessible.StartsWith("图框"))
                {
                    count++;
                }
                count += CountPlotFrames(child);
            }
            return count;
        }

        sealed partial class CardRow : SectionCard
        {
            readonly MainForm host;
            readonly Font bold;
            readonly CardInfo source;
            readonly string deviceId;
            readonly string slotLabel;
            readonly string resourceName;
            string modelName;
            readonly FlowLayoutPanel top = new FlowLayoutPanel(), bottom = new FlowLayoutPanel();
            readonly Label titleLabel;
            readonly CheckBox participation;
            readonly Label badge;
            readonly Label slotInfo;
            readonly StatusPill status;
            readonly Button dragButton;
            readonly ComboBox rangeBox;
            readonly ComboBox modelBox;
            readonly ComboBox sourceBox;
            readonly ComboBox channelBox;
            readonly NumericUpDown thresholdBox;
            readonly ComboBox edgeBox;
            readonly Label unitLabel;
            int index;
            string baseStatus;
            string runText;
            bool participating = true;
            bool dragArmed;
            bool dragging;
            Point dragOrigin;

            public string StatusText
            {
                get { return status.Text; }
            }

            public string DeviceId
            {
                get { return deviceId; }
            }

            public string ModelName
            {
                get { return modelName; }
            }

            public int Index
            {
                get { return index; }
            }

            public bool Participating
            {
                get { return participating; }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && IsDisposed) return;
                if (disposing && !host.Disposing && !host.IsDisposed)
                {
                    host.toolbarTips.SetToolTip(dragButton, null);
                    host.toolbarTips.SetToolTip(participation, null);
                    host.toolbarTips.SetToolTip(slotInfo, null);
                    host.toolbarTips.SetToolTip(status, null);
                }
                base.Dispose(disposing);
                if (disposing) bold.Dispose();
            }

            public void SetParticipationEditable(bool editable)
            {
                if (participation.Enabled != editable)
                {
                    participation.Enabled = editable;
                    UpdateIdentityInk();
                }
            }

            void SetRowBackground(Color color)
            {
                BackColor = color;
                foreach (var band in new[] { top, bottom })
                {
                    band.BackColor = color;
                    // Theme application also colors the layout panels around individual fields.
                    foreach (Control field in band.Controls)
                        if (field is FlowLayoutPanel) field.BackColor = Color.Empty;
                }
            }

            public void UpdateIdentityInk()
            {
                var t = UiTheme.Current;
                Color identity = Participating ? t.TextPrimary : t.TextInactive;
                titleLabel.ForeColor = slotInfo.ForeColor = identity;
                SetRowBackground(Participating ? t.SurfaceBack : t.SubHeaderBack);
                Invalidate();
                participation.ForeColor = participation.Enabled ? identity : t.TextDisabled;
            }

            public CardInfo Source
            {
                get { return source; }
            }

            public CardRow(CardInfo card, Font font, MainForm host)
            {
                this.host = host;
                source = card;
                index = card.Index;
                modelName = card.Model;
                deviceId = card.DeviceId;
                slotLabel = card.SlotLabel;
                resourceName = string.IsNullOrEmpty(card.ResourceName) ? card.DeviceId : card.ResourceName;
                Font = font;
                Height = 76;
                Width = 980;
                Name = "cardRow" + card.Index.ToString();
                AccessibleName = "卡设置第" + card.Index.ToString() + "张卡";
                BackColor = Color.White;
                MouseEnter += delegate {
                    if (!Participating) return;
                    SetRowBackground(UiTheme.Current.SubHeaderBack);
                };
                MouseLeave += delegate { UpdateIdentityInk(); };
                BorderStyle = BorderStyle.None;
                Padding = new Padding(host.Px(3));
                Margin = new Padding(0, 0, 0, host.Px(5));

                bold = (Font)UiTheme.CardTitle.Clone();

                top.FlowDirection = FlowDirection.LeftToRight;
                top.WrapContents = true;
                dragButton = new ModernButton();
                dragButton.Name = "dragHandle";
                dragButton.Text = "⋮⋮";
                dragButton.Size = new Size(host.Px(24), host.Px(24));
                dragButton.Margin = new Padding(0, 2, 3, 0);
                dragButton.Cursor = Cursors.SizeNS;
                dragButton.TabStop = false;
                host.toolbarTips.SetToolTip(dragButton, "按住并上下拖动，调整这张采集卡的排列位置。");
                dragButton.MouseDown += OnDragMouseDown;
                dragButton.MouseMove += OnDragMouseMove;
                dragButton.MouseUp += OnDragMouseUp;
                top.Controls.Add(dragButton);
                titleLabel = MakeText("第" + index.ToString() + "张卡", bold, Color.FromArgb(15, 23, 42));
                top.Controls.Add(titleLabel);
                participation = new ChannelPillCheckBox
                {
                    Name = "participateCard" + index, Text = "参与采集", AccessibleName = titleLabel.Text + "参与采集",
                    AutoSize = true, Checked = true, Margin = new Padding(0, host.Px(1), host.Px(3), 0)
                };
                host.toolbarTips.SetToolTip(participation, "单击切换本轮是否采集这张卡。关闭后保留卡号和已有波形。");
                participation.CheckedChanged += OnParticipationChanged;
                top.Controls.Add(participation);
                badge = MakeText(host.session.Simulated ? "模拟" : "硬件", bold, Color.FromArgb(29, 78, 216));
                badge.Visible = false;
                top.Controls.Add(badge);
                modelBox = new ThemedComboBox();
                modelBox.DropDownStyle = ComboBoxStyle.DropDownList;
                modelBox.Width = host.Px(116);
                modelBox.Margin = new Padding(0, 2, 3, 0);
                modelBox.Name = "model" + card.Index.ToString();
                modelBox.Items.Add("待现场核对");
                modelBox.Items.Add("PXIe8586");
                modelBox.Items.Add("PXIe8586-D0");
                int modelIndex = modelBox.Items.IndexOf(modelName);
                modelBox.SelectedIndex = modelIndex >= 0 ? modelIndex : 0;
                modelBox.SelectedIndexChanged += OnModelChanged;
                AddField(top, MakeText("型号", font, Color.FromArgb(51, 65, 85)), modelBox);
                UiTheme.BindField(modelBox, modelBox.Parent.Controls[0]);
                if(slotLabel!=deviceId && !host.session.Simulated)top.Controls.Add(MakeText(deviceId, font, Color.FromArgb(51, 65, 85)));
                slotInfo = host.session.Simulated ? MakeText(slotLabel == deviceId ? "资源 " + deviceId : slotLabel, font, Color.FromArgb(51, 65, 85)) : new StatusPill { Text = "待核槽 · " + resourceName, Cursor = Cursors.Hand };
                if (!host.session.Simulated) slotInfo.Click += delegate { EditPanelSlot(); };
                slotInfo.AutoSize = false;
                slotInfo.AutoEllipsis = true;
                host.toolbarTips.SetToolTip(slotInfo, slotInfo.Text);
                top.Controls.Add(slotInfo);
                status = new StatusPill { Text = host.session.Simulated ? "模拟" : "待采集", Margin = Padding.Empty };
                status.TextChanged += delegate {
                    string compact = status.Text.Replace("模拟 · ", "").Replace("硬件 · ", "")
                        .Replace("从卡，接收主卡转发触发", "从卡").Replace(" · 数字 PFI（端子待核实）", " · PFI");
                    int reason = compact.IndexOf("失败：", StringComparison.Ordinal);
                    status.CompactText = reason < 0 ? compact : compact.Substring(0, reason + 2);
                    host.toolbarTips.SetToolTip(status, status.Text);
                    int oldHeight = Height;
                    FitWidth(Width);
                    if (Height != oldHeight && host.cardsPanel != null) host.LayoutWorkBody();
                };
                top.Controls.Add(status);


                bottom.FlowDirection = FlowDirection.LeftToRight;
                bottom.WrapContents = true;
                rangeBox = new ThemedComboBox();
                rangeBox.DropDownStyle = ComboBoxStyle.DropDownList;
                rangeBox.Width = host.Px(63);
                rangeBox.Margin = new Padding(0, 1, 2, 0);
                for (int i = 0; i < card.Ranges.Length; i++)
                {
                    rangeBox.Items.Add(card.Ranges[i]);
                }
                if (rangeBox.Items.Count > 0)
                {
                    rangeBox.SelectedIndex = 0;
                }

                sourceBox = new ThemedComboBox();
                sourceBox.DropDownStyle = ComboBoxStyle.DropDownList;
                sourceBox.Width = host.Px(82);
                sourceBox.Margin = new Padding(0, 1, 2, 0);
                sourceBox.Items.Add("模拟边沿");
                sourceBox.Items.Add("数字 PFI");
                sourceBox.SelectedIndex = 0;

                channelBox = new ThemedComboBox();
                channelBox.DropDownStyle = ComboBoxStyle.DropDownList;
                channelBox.Width = host.Px(52);
                channelBox.Margin = new Padding(0, 1, 2, 0);
                for (int i = 0; i < 8; i++)
                {
                    channelBox.Items.Add("CH" + i.ToString());
                }
                channelBox.SelectedIndex = 0;

                thresholdBox = new ThemedNumericUpDown();
                thresholdBox.Minimum = -1000000m;
                thresholdBox.Maximum = 1000000m;
                thresholdBox.DecimalPlaces = 1;
                thresholdBox.Increment = 100m;
                thresholdBox.Value = 0m;
                thresholdBox.Width = host.Px(75);
                thresholdBox.Margin = new Padding(0, 2, 4, 0);
                unitLabel = MakeText("mV", font, Color.FromArgb(15, 23, 42));

                edgeBox = new ThemedComboBox();
                edgeBox.DropDownStyle = ComboBoxStyle.DropDownList;
                edgeBox.Width = host.Px(64);
                edgeBox.Margin = new Padding(0, 2, 0, 0);
                edgeBox.Items.Add("上升沿");
                edgeBox.Items.Add("下降沿");
                edgeBox.SelectedIndex = 0;

                AddField(bottom, MakeText("量程", font, Color.FromArgb(51, 65, 85)), rangeBox);
                AddField(bottom, MakeText("通道", font, Color.FromArgb(51, 65, 85)), channelBox);
                AddField(bottom, MakeText("边沿", font, Color.FromArgb(51, 65, 85)), edgeBox);
                AddField(bottom, MakeText("触发", font, Color.FromArgb(51, 65, 85)), sourceBox);
                AddField(bottom, MakeText("阈值", font, Color.FromArgb(51, 65, 85)), thresholdBox, unitLabel);
                foreach (Control item in top.Controls)
                {
                    item.Anchor = AnchorStyles.Left;
                    item.Margin = new Padding(0, 0, item.Margin.Right, 0);
                }
                foreach (Control item in modelBox.Parent.Controls)
                {
                    item.Margin = new Padding(0, 0, item.Margin.Right, 0);
                }
                foreach (FlowLayoutPanel pair in bottom.Controls)
                {
                    pair.Anchor = AnchorStyles.Left;
                    pair.Margin = new Padding(0, 0, host.Px(1), 0);
                    Control caption = pair.Controls[0];
                    Control editor = pair.Controls[1];
                    foreach (Control item in pair.Controls)
                    {
                        item.Margin = new Padding(0, 0, item == caption ? host.Px(1) : 0, 0);
                    }
                    UiTheme.BindField(editor, caption);
                }
                UiTheme.BindField(thresholdBox, unitLabel);

                Controls.Add(bottom);
                Controls.Add(top);
                rangeBox.SelectedIndexChanged += delegate
                {
                    // Rebuilding this card's range list after a model change sets a local default.
                    if (modelName == modelBox.Text) host.OnCardEdit(this, CardField.Range);
                };
                sourceBox.SelectedIndexChanged += delegate
                {
                    RefreshTriggerEditors();
                    host.OnCardEdit(this, CardField.Source);
                };
                channelBox.SelectedIndexChanged += delegate { host.OnCardEdit(this, CardField.Channel); };
                edgeBox.SelectedIndexChanged += delegate { host.OnCardEdit(this, CardField.Edge); };
                thresholdBox.ValueChanged += delegate { host.OnCardEdit(this, CardField.Threshold); };
                InstallCardMenu();
            }

            public Control Editor(CardField field)
            {
                switch (field)
                {
                    case CardField.Range: return rangeBox;
                    case CardField.Source: return sourceBox;
                    case CardField.Channel: return channelBox;
                    case CardField.Edge: return edgeBox;
                    case CardField.Threshold: return thresholdBox;
                    default: throw new ArgumentOutOfRangeException("field");
                }
            }

            public void ConfirmModel(string model){if(modelBox.Items.Contains(model))modelBox.SelectedItem=model;}
            public bool CopyFrom(CardRow first)
            {
                bool compatible=rangeBox.Items.Contains(first.rangeBox.Text);
                if(!compatible)return false;
                rangeBox.SelectedItem=first.rangeBox.Text;
                sourceBox.SelectedIndex=first.sourceBox.SelectedIndex;channelBox.SelectedIndex=first.channelBox.SelectedIndex;
                thresholdBox.Value=first.thresholdBox.Value;edgeBox.SelectedIndex=first.edgeBox.SelectedIndex;
                return compatible;
            }
            public void FitWidth(int width)
            {
                // Native DropDownList windows dictate their own height. Give each caption
                // that same line box so FlowLayout never centers a fictitious smaller editor.
                Font = width >= host.Px(960) ? UiTheme.Body : UiTheme.Sidebar;
                SizeEditorCaption((Label)modelBox.Parent.Controls[0]);
                foreach (Control pair in bottom.Controls) SizeEditorCaption((Label)pair.Controls[0]);
                SizeEditorCaption(unitLabel);
                bool single = width >= host.Px(960);
                int spareWidth = Math.Max(0, width - host.Px(960));
                int inset = Math.Min(host.Px(5), spareWidth / 30);
                int groupGap = host.Px(8) + Math.Min(host.Px(20), spareWidth / 10);
                int inner = Math.Max(1, width - Padding.Horizontal - 2 * inset);
                participation.Text = single && width < host.Px(1080) ? "参与" : "参与采集";
                // On a full settings page distribute the spare space between field groups.
                // All cards use the same columns, irrespective of their current status.
                int fieldGap = single ? Math.Min(host.Px(22), host.Px(1) + spareWidth / 10) : host.Px(1);
                foreach (Control pair in bottom.Controls)
                {
                    int right = pair == bottom.Controls[bottom.Controls.Count - 1] ? 0 : fieldGap;
                    if (pair.Margin.Right != right) pair.Margin = new Padding(0, 0, right, 0);
                }
                thresholdBox.Width = host.Px(75) + Math.Min(host.Px(30), spareWidth / 6);
                int editorWidth = single ? bottom.GetPreferredSize(Size.Empty).Width : inner;
                int infoWidth = single ? Math.Max(1, inner - editorWidth - groupGap) : inner;
                // Identity and settings keep their tab/drag controls in both layouts.
                // Reserve a single line for the state, including unusually long driver errors.
                int slotOrder = single ? top.Controls.Count - 2 : top.Controls.GetChildIndex(participation) + 1;
                if (top.Controls.GetChildIndex(slotInfo) != slotOrder) top.Controls.SetChildIndex(slotInfo, slotOrder);
                if (top.GetFlowBreak(slotInfo) == single) top.SetFlowBreak(slotInfo, !single);
                int fixedWidth = 0, beforeSlot = 0;
                for (int i = 0; i < top.Controls.Count; i++)
                {
                    Control item = top.Controls[i];
                    if (item == badge || item == status || item == slotInfo) continue;
                    int extent = item.Width + item.Margin.Horizontal;
                    fixedWidth += extent;
                    if (i < slotOrder) beforeSlot += extent;
                }
                int maxSlot = infoWidth - slotInfo.Margin.Horizontal - (single ? fixedWidth + host.Px(62) : beforeSlot);
                Size slotSize = slotInfo.PreferredSize;
                slotInfo.Size = new Size(Math.Max(1, Math.Min(maxSlot, slotSize.Width)), slotSize.Height);
                int remaining = single ? infoWidth - fixedWidth - slotInfo.Width - slotInfo.Margin.Horizontal :
                    infoWidth - (fixedWidth - beforeSlot);
                Size preferred = status.GetPreferredSize(Size.Empty);
                status.Size = new Size(Math.Max(1, Math.Min(remaining, preferred.Width)), preferred.Height);
                int topHeight = FlowHeight(top, infoWidth);
                int bottomHeight = FlowHeight(bottom, editorWidth);
                int bandHeight = Math.Max(topHeight, bottomHeight);
                top.SetBounds(Padding.Left + inset, Padding.Top + (single ? (bandHeight - topHeight) / 2 : 0), infoWidth, topHeight);
                bottom.SetBounds(single ? top.Right + groupGap : Padding.Left,
                    single ? Padding.Top + (bandHeight - bottomHeight) / 2 : top.Bottom, editorWidth, bottomHeight);
                Size = new Size(width, Math.Max(top.Bottom, bottom.Bottom) + Padding.Bottom);
            }

            void SizeEditorCaption(Label label)
            {
                label.AutoSize = false;
                label.TextAlign = ContentAlignment.MiddleLeft;
                label.Size = new Size(label.PreferredWidth, modelBox.Height);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (bottom.Left <= top.Right) return;
                int x = top.Right + (bottom.Left - top.Right) / 2;
                int inset = host.Px(6);
                using (var pen = new Pen(UiTheme.Current.Divider))
                    e.Graphics.DrawLine(pen, x, inset, x, ClientSize.Height - inset - 1);
            }

            public void SetIndex(int value)
            {
                index = value;
                titleLabel.Text = "第" + value.ToString() + "张卡";
                participation.Name = "participateCard" + value;
                participation.AccessibleName = titleLabel.Text + "参与采集";
                source.Index = value;
            }

            public string SlotDescription()
            {
                string slot = source.PhysicalSlot == 0 ? "槽位待核对" : "第" + source.PhysicalSlot + "槽"
                    + (source.ManualSlot ? "（人工核对）" : "（总线上报）");
                return slot + "  ·  第" + source.Index + "张卡  ·  " + resourceName + "  ·  " + modelName +
                    (slotNotice.Length == 0 ? "" : "  ·  " + slotNotice);
            }

            int previousSlot;
            string slotNotice = "";
            string SlotBinding = "";

            public void ResetSlotCheck()
            {
                previousSlot = 0;
                slotNotice = SlotBinding = "";
                ShowPhysicalSlot(0, false);
            }

            public void RequireSlotCheck(string reason)
            {
                slotNotice = reason + (previousSlot > 0 ? "（上次登记：第" + previousSlot + "槽）" : "");
                ShowPhysicalSlot(0, false);
            }

            void RefreshSlotBinding(List<SlotEvidence> devices)
            {
                string versions;
                host.driverVersions.TryGetValue(resourceName, out versions);
                SlotBinding = devices == null ? "" : SlotEvidence.Fingerprint(devices, resourceName, modelName, versions);
            }

            public void CheckSavedSlot(List<SlotEvidence> devices)
            {
                ResetSlotCheck();
                RefreshSlotBinding(devices);
                string legacy = SlotEvidence.Binding(devices, resourceName);
                string saved = "";
                if (host.RememberAcquisition)
                {
                    try { previousSlot = host.panelSlots.Read(resourceName, out saved); }
                    catch (System.IO.IOException) { RequireSlotCheck("无法读取槽位登记"); return; }
                    catch (System.IO.InvalidDataException) { RequireSlotCheck("槽位登记损坏"); return; }
                    catch (UnauthorizedAccessException) { RequireSlotCheck("无权读取槽位登记"); return; }
                }
                if (previousSlot == 0) { ShowPhysicalSlot(SlotEvidence.Resolve(devices, resourceName), false); return; }
                if (saved.Length == 0 || SlotBinding.Length == 0) { RequireSlotCheck("身份或安装位置未能验证"); return; }
                if (SlotBinding != saved && (legacy.Length == 0 || saved != legacy)) { RequireSlotCheck("板卡、机箱拓扑或驱动/固件已变化"); return; }
                if (saved == legacy && legacy.Length != 0)
                {
                    try { host.panelSlots.Save(resourceName, previousSlot, SlotBinding); }
                    catch (System.IO.IOException)
                    { RequireSlotCheck("无法升级旧登记"); return; }
                    catch (UnauthorizedAccessException) { RequireSlotCheck("无权升级旧登记"); return; }
                }
                slotNotice = SlotBinding.StartsWith("topo:", StringComparison.Ordinal) ? "已校验同机箱拓扑与固件，恢复上次登记（不证明板卡序列身份）" : "已核对同卡同位置，恢复上次登记";
                ShowPhysicalSlot(previousSlot, true);
            }

            public void ShowPhysicalSlot(int number, bool manual)
            {
                source.PhysicalSlot = number;
                source.ManualSlot = manual;
                slotInfo.Text = (number > 0 ? "槽" + number : "待核槽") + " · " + resourceName;
                host.toolbarTips.SetToolTip(slotInfo, SlotDescription() + "\n点击核对、修改或清除面板槽号。");
                FitWidth(Width);
            }

            void OnParticipationChanged(object sender, EventArgs e)
            {
                if (participation.Checked == participating) return;
                if (host.AcquisitionSettingsLocked || host.detectingCards)
                {
                    participation.Checked = participating;
                    return;
                }
                participating = participation.Checked;
                UpdateIdentityInk();
                if (!host.batchingParticipation) host.RebuildTargetCombo(host.SelectedDeviceId());
            }

            void OnDragMouseDown(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left)
                {
                    return;
                }
                dragArmed = true;
                dragging = false;
                dragOrigin = dragButton.PointToScreen(e.Location);
                dragButton.Capture = true;
            }

            void OnDragMouseMove(object sender, MouseEventArgs e)
            {
                if (!dragArmed)
                {
                    return;
                }
                Point now = dragButton.PointToScreen(e.Location);
                if (!dragging && Math.Abs(now.Y - dragOrigin.Y) < 4)
                {
                    return;
                }
                dragging = true;
                dragButton.BackColor = Color.FromArgb(191, 219, 254);
                host.DragCard(this, now);
            }

            void OnDragMouseUp(object sender, MouseEventArgs e)
            {
                dragArmed = false;
                dragging = false;
                dragButton.Capture = false;
                dragButton.BackColor = SystemColors.Control;
                dragButton.UseVisualStyleBackColor = true;
            }

            public void ApplyMode(int mode, int selectedIndex)
            {
                string prefix = host.session.Simulated ? "模拟 · " : "硬件 · ";
                bool selected = (index - 1) == selectedIndex;
                if (!Participating)
                {
                    SetEditors(false, false);
                    baseStatus = prefix + "本轮不采集";
                }
                else if (mode == 1)
                {
                    SetEditors(selected, selected);
                    baseStatus = selected ? prefix + "本轮目标卡" : prefix + "本轮不采集";
                }
                else if (mode == 2)
                {
                    if (selected)
                    {
                        SetEditors(true, true);
                        baseStatus = prefix + "主卡";
                    }
                    else
                    {
                        SetEditors(true, false);
                        baseStatus = prefix + "从卡，接收主卡转发触发";
                    }
                }
                else
                {
                    SetEditors(true, true);
                    baseStatus = prefix + "独立触发";
                }
                RefreshTriggerEditors();
            }

            void SetEditors(bool rangeOn, bool triggerOn)
            {
                bool editable = !host.AcquisitionSettingsLocked;
                modelBox.Enabled = dragButton.Enabled = editable;
                rangeBox.Enabled = editable && rangeOn;
                sourceBox.Enabled = editable && triggerOn;
            }

            void OnModelChanged(object sender, EventArgs e)
            {
                string chosen = modelBox.Text;
                if (string.IsNullOrEmpty(chosen) || chosen == modelName)
                {
                    return;
                }
                source.Model = chosen;
                host.stationMatches.Remove(source.ResourceName);
                rangeBox.Items.Clear();
                string[] ranges = source.Ranges;
                for (int i = 0; i < ranges.Length; i++)
                {
                    rangeBox.Items.Add(ranges[i]);
                }
                if (rangeBox.Items.Count > 0)
                {
                    rangeBox.SelectedIndex = 0;
                }
                modelName = chosen;
                host.RebuildTargetCombo(host.SelectedDeviceId());
                host.ApplyPendingCards();
                if (!host.session.Simulated)
                {
                    // Discovery checks all rows after assigning the new driver/firmware values.
                    if (!host.detectingCards && source.DiscoveryIssue == null)
                    {
                        var devices = host.session.Probe == null ? null : host.session.Probe.SlotDevices;
                        if (source.PhysicalSlot > 0 || devices == null)
                            RefreshSlotBinding(devices);
                        else
                        {
                            CheckSavedSlot(devices);
                            if (source.PhysicalSlot > 0 && host.rows.Any(r => r != this && r.Source.PhysicalSlot == source.PhysicalSlot))
                                RequireSlotCheck("槽号与其他卡冲突");
                        }
                    }
                    host.RefreshDeviceSummary();
                    host.actionNote.Text = source.ResourceName + " 型号：" + chosen + "。" + host.ModelHint();
                }
                host.UpdateActionButtons();
            }

            void RefreshTriggerEditors()
            {
                bool digital = sourceBox.SelectedIndex == 1;
                bool on = sourceBox.Enabled;
                channelBox.Enabled = on && !digital;
                thresholdBox.Enabled = on && !digital;
                unitLabel.Enabled = on && !digital;
                edgeBox.Enabled = on;
                if (baseStatus == null)
                {
                    baseStatus = host.session.Simulated ? "模拟" : "硬件";
                }
                if (runText != null && Participating)
                {
                    status.Text = runText;
                    return;
                }
                if (on && digital)
                {
                    status.Text = baseStatus + " · 数字 PFI（端子待核实）";
                }
                else
                {
                    status.Text = baseStatus;
                }
            }

            public void SetRunText(string text)
            {
                runText = text;
                status.Text = Participating ? text : baseStatus;
            }

            public FrozenCard CaptureCard()
            {
                FrozenCard card = new FrozenCard();
                card.Index = index;
                card.DeviceId = deviceId;
                card.Model = modelName;
                card.SlotLabel = !host.session.Simulated && source.PhysicalSlot > 0 ? "槽" + source.PhysicalSlot + " · " + resourceName : slotLabel;
                card.ResourceName = resourceName;
                card.Range = rangeBox.Text;
                card.Trigger = sourceBox.Text;
                card.Channel = channelBox.SelectedIndex;
                card.ThresholdMillivolts = (double)thresholdBox.Value;
                card.Edge = edgeBox.Text;
                return card;
            }

            public string ReportText()
            {
                return index.ToString(CultureInfo.InvariantCulture)
                    + "|" + modelName
                    + "|" + deviceId
                    + "|" + slotLabel
                    + "|" + badge.Text
                    + "|" + status.Text
                    + "|" + JoinCombo(rangeBox)
                    + "|" + JoinCombo(sourceBox)
                    + "|" + unitLabel.Text;
            }

            static string JoinCombo(ComboBox combo)
            {
                StringBuilder builder = new StringBuilder();
                for (int i = 0; i < combo.Items.Count; i++)
                {
                    if (i > 0)
                    {
                        builder.Append("/");
                    }
                    builder.Append(combo.Items[i].ToString());
                }
                return builder.ToString();
            }

            static Label MakeText(string text, Font font, Color color)
            {
                Label label = new FieldLabel();
                label.Text = text;
                label.Font = font;
                label.ForeColor = color;
                label.AutoSize = true;
                label.Margin = new Padding(0, 3, 2, 0);
                return label;
            }
        }
    }
}
