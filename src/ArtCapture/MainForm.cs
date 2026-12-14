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
        readonly List<ModernButton> channelModes = new List<ModernButton>();
        bool settingChannelMode;

        Label modeLabel, sourceBadge;
        FlowLayoutPanel toolbarActions;
        ComboBox modeCombo;
        Label targetCaption;
        ComboBox targetCombo;
        Label modeHint;
        Label actionNote;
        Button startButton, softTriggerButton, syncCards;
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
        ModernButton editSettingsButton, returnToWavesButton;
        bool editingSettingsFull;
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
            try
            {
                Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (appIcon != null) Icon = appIcon;
            }
            catch { }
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
                if (ClientSize.Width < Px(650)) height += row1H + Px(4);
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
            returnToWavesButton = Command("← 返回波形", ReturnToWaveSettings);
            returnToWavesButton.Name = "returnToWavesButton";
            returnToWavesButton.Visible = false;
            banner.Controls.Add(returnToWavesButton);
            banner.Controls.Add(bannerTitle);
            banner.Controls.Add(bannerBody);
            banner.Controls.Add(controlBoardLabel);
            return banner;
        }

        int ToolbarActionWidth(Control item, bool narrow)
        {
            return Px(item == saveButton ? (narrow ? 84 : 98) : (narrow ? 62 : 80));
        }

        bool NeedsStackedToolbar(int width)
        {
            int gaps = 6 * Px(8) + 2 * Px(4);
            int left = settingsButton.Width + sourceBadge.Width + modeLabel.PreferredWidth +
                modeCombo.Width + targetCaption.PreferredWidth + Px(112);
            int actions = toolbarActions.Controls.Cast<Control>().Sum(c =>
                ToolbarActionWidth(c, false) + c.Margin.Horizontal);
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
            softTriggerButton = MakeActionButton("软件触发");
            softTriggerButton.AccessibleName = "发送软件触发";
            ((ModernButton)softTriggerButton).Role = ButtonRole.Primary;
            softTriggerButton.Font = startButton.Font;
            endButton = MakeActionButton("结束等待");
            saveButton = MakeActionButton("保存全部");
            ((ModernButton)startButton).Role=ButtonRole.Primary;
            ((ModernButton)endButton).Role=ButtonRole.Danger;
            actions.Controls.Add(startButton);
            actions.Controls.Add(softTriggerButton);
            actions.Controls.Add(endButton);
            actions.Controls.Add(saveButton);

            startButton.Click += OnStartClick;
            softTriggerButton.Click += OnSoftwareTriggerClick;
            endButton.Click += OnEndWaitClick;
            saveButton.Click += OnSaveClick;
            ToolTip tips = toolbarTips;
            Disposed += delegate { toolbarTips.Dispose(); };
            tips.SetToolTip(startButton, "按当前模式开始一轮采集，采集设置将锁定至本轮结束并释放板卡。");
            tips.SetToolTip(softTriggerButton, "向当前等待中的软件触发卡发送触发信号 (F6)");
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
                else if (editingSettingsFull) ReturnToWaveSettings();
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
                item.Size = new Size(ToolbarActionWidth(item, false), modeCombo.Height);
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
                softTriggerButton.Text = narrow ? "软触发" : "软件触发";
                foreach (Control item in actions.Controls)
                    item.Size = new Size(ToolbarActionWidth(item, narrow), row1H);
                int actionWidth = actions.Controls.Cast<Control>().Sum(c => c.Width + c.Margin.Horizontal);
                actions.Padding=Padding.Empty;actions.SetBounds(w-gap-actionWidth,actionY,actionWidth,row1H);
                int statusY = actionY + (narrow ? 2 : 1) * (row1H + Px(4));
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
            const string brushHint = AcquisitionChannels.Requirement;
            toolbarTips.SetToolTip(channels, brushHint);
            for (int i = 0; i < 8; i++)
            {
                var boxChannel = new ChannelPillCheckBox { ColorIndex = i, DragSelectEnabled = false };
                boxChannel.Text = "CH" + i.ToString();
                boxChannel.AutoSize = true;
                boxChannel.Margin = new Padding(Px(2), Px(2), Px(2), 0);
                boxChannel.Checked = i == 0;
                boxChannel.Name = "channel" + i.ToString(CultureInfo.InvariantCulture);
                channelBoxes.Add(boxChannel);
                boxChannel.CheckedChanged += delegate {
                    if (!settingChannelMode)
                        SetChannelMode(AcquisitionChannels.NormalizeChannelMask(1 << boxChannel.ColorIndex));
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

            foreach (int count in new[] { 1, 4, 8 })
            {
                int mask = (1 << count) - 1;
                var button = Command(count + "通道", delegate { SetChannelMode(mask); });
                button.Name = "channelMode" + count;
                button.Role = ButtonRole.Toggle;
                button.Checked = count == 1;
                channelModes.Add(button);
                toolbarTips.SetToolTip(button, AcquisitionChannels.Requirement);
                box.Controls.Add(button);
            }
            InstallPresetMenu(box);
            box.SizeChanged += delegate {
                int right = box.Width - Px(8);
                foreach (var button in channelModes.AsEnumerable().Reverse().Concat(new[] { presetButton }))
                {
                    int width = Rounded.TextWidth(button) + Px(10);
                    button.SetBounds(right - width, Px(2), width, Px(24));
                    right = button.Left - Px(4);
                }
            };
            box.Controls.Add(channels);
            box.Controls.Add(numbers);
            box.Controls.Add(limitLabel);
            return box;
        }

        int CheckedChannelMask()
        {
            int mask = 0;
            for (int i = 0; i < channelBoxes.Count; i++)
                if (channelBoxes[i].Checked) mask |= 1 << i;
            return mask;
        }

        void SetChannelMode(int mask)
        {
            settingChannelMode = true;
            try
            {
                for (int i = 0; i < channelBoxes.Count; i++)
                    channelBoxes[i].Checked = (mask & (1 << i)) != 0;
                for (int i = 0; i < channelModes.Count; i++)
                {
                    var button = channelModes[i];
                    button.Checked = mask == (i == 0 ? 1 : i == 1 ? 15 : 255);
                    button.Invalidate();
                }
            }
            finally { settingChannelMode = false; }
            UpdateActionButtons();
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
                modeHint.Text = "从卡接收主卡转发的同一触发。主卡可选模拟边沿、数字 PFI 或软件触发。";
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
            Add(builder, "softTriggerEnabled", softTriggerButton.Enabled ? "true" : "false");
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

    }
}
