using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed partial class WaveFrame : UserControl
    {
        const TextFormatFlags HeaderText = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        static int HeaderTextWidth(Control control, string text, TextFormatFlags flags = HeaderText)
        {
            using (var graphics = control.IsHandleCreated ? control.CreateGraphics() : Graphics.FromHwnd(IntPtr.Zero))
                return TextRenderer.MeasureText(graphics, text, control.Font, Size.Empty, flags).Width;
        }

        sealed class WaveStats : Label
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                    HeaderText | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        // The native window caption identifies the frame even when the visible title is abbreviated.
        sealed class WaveTitle : Label
        {
            string shortText;
            public string DisplayCaption { get { return Text.Length == 0 ? "" : shortText ?? Text; } }

            public void SetCaption(string full, string abbreviated)
            {
                Text = full;
                if (shortText == abbreviated) return;
                shortText = abbreviated;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (Text.Length == 0) return;
                var content = new Rectangle(Padding.Left, Padding.Top,
                    Math.Max(0, Width - Padding.Horizontal), Math.Max(0, Height - Padding.Vertical));
                string caption=DisplayCaption;
                int split=caption.IndexOfAny(new[]{' ','·'});
                var flags = HeaderText | TextFormatFlags.VerticalCenter;
                if(split>0){string id=caption.Substring(0,split);TextRenderer.DrawText(e.Graphics,id,Font,content,ForeColor,flags);
                    int w=TextRenderer.MeasureText(e.Graphics,id,Font,Size.Empty,flags).Width;
                    content.X+=w;content.Width=Math.Max(0,content.Width-w);caption=caption.Substring(split);}
                TextRenderer.DrawText(e.Graphics, caption, UiTheme.Sidebar, content, UiTheme.Current.TextSecondary,
                    (flags & ~TextFormatFlags.NoPadding) | TextFormatFlags.EndEllipsis);
            }
        }

        readonly Panel heading = new Panel();
        readonly WaveTitle title = new WaveTitle();
        int titleSpace, headerBandsHeight;
        readonly Label statLabel = new WaveStats { Name = "waveStats", Font = UiTheme.MonoCompact, TextAlign = ContentAlignment.MiddleCenter };
        readonly Button focusButton = new ModernButton();
        public event Action<WaveFrame> FocusRequested;

        public void SetExpanded(bool expanded)
        {
            if(focused!=expanded){focused=expanded;statLabel.Font=focused?UiTheme.MonoLarge:UiTheme.MonoCompact;ResetImage();}
            focusButton.Text = expanded ? "返回总览" : "展开单图";
        }
        readonly FlowLayoutPanel tools = new FlowLayoutPanel();
        readonly FlowLayoutPanel legend = new FlowLayoutPanel();
        readonly Label readout = new Label();
        readonly Label spanLabel = new Label();
        readonly ComboBox readBox = new ThemedComboBox();
        readonly ModernButton readCaption = new ModernButton { Role = ButtonRole.Toggle, AccessibleName = "多选读取通道" };
        readonly ContextMenuStrip readMenu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
        ContextMenuStrip channelMenu;
        readonly ContextMenuStrip waveMenu;
        Font titleFont;
        bool applyingVisibility;
        public enum ChannelVisibility { Only, Match, All, None }
        public event Action<int, ChannelVisibility, bool> VisibilityRequested;
        readonly HashSet<int> requestedReads = new HashSet<int>();
        int preferredRead = -1;
        int[] effectiveReads = new int[0];
        bool rebuildingReadBox;
        readonly Dictionary<int, string> channelStats = new Dictionary<int, string>();
        readonly Dictionary<int, double> channelVpp = new Dictionary<int, double>();
        string statsTipText = "";
        readonly ToolTip statsTip = new ToolTip();
        sealed class WaveCanvas : Panel
        {
            public WaveCanvas()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
                TabStop = false;
            }
        }

        readonly Panel canvas = new WaveCanvas();
        Bitmap waveImage;
        bool resizing;
        double scaleMin, scaleMax;
        int cursorChannel = -1;
        readonly CheckBox[] boxes = new CheckBox[8];
        StoredRecord record;
        int boundRound = -1;
        int boundStamp = -1;
        int viewFirst;
        int viewLast = -1;
        bool cursorArmed;
        bool cursorLive;
        bool linkedCursor;
        int cursorSample = -1;

        public WaveFrame()
        {
            Height = 230;
            Width = 1040;
            BackColor = Color.White;
            Padding=new Padding(2); heading.Name="waveHeading";
            heading.Dock = DockStyle.Top;
            heading.BackColor = Color.FromArgb(232, 240, 248);
            focusButton.Width = FocusButtonWidth();
            focusButton.FlatStyle = FlatStyle.Flat;
            focusButton.FlatAppearance.BorderSize = 0;
            SetExpanded(false);
            focusButton.Click += delegate { if (FocusRequested != null) FocusRequested(this); };
            title.AutoEllipsis = true;

            heading.Controls.Add(title);
            heading.Controls.Add(statLabel);
            heading.Controls.Add(focusButton);
            title.Height = 22;
            title.TextAlign = ContentAlignment.MiddleLeft;
            title.Padding = new Padding(Px(6), 0, Px(6), 0);


            tools.Height = Px(28);
            tools.FlowDirection = FlowDirection.LeftToRight;
            tools.Font=legend.Font=UiTheme.ToolSmall;
            tools.WrapContents = false;

            legend.Height = 28;
            legend.FlowDirection = FlowDirection.LeftToRight;
            legend.WrapContents = true;
            Panel footer = new Panel { Dock = DockStyle.Bottom, Height = 22 };
            spanLabel.Dock = DockStyle.Right;
            spanLabel.TextAlign = ContentAlignment.MiddleRight;
            spanLabel.AutoSize = false;
            spanLabel.AutoEllipsis = true;
            readout.Dock = DockStyle.Fill;
            readout.AutoEllipsis = true;
            footer.Controls.Add(readout);
            footer.Controls.Add(spanLabel);
            readout.Height = 20;
            readout.TextAlign = ContentAlignment.MiddleLeft;
            readout.Padding = new Padding(8, 0, 0, 0);
            readout.Text = "光标关闭";
            canvas.Dock = DockStyle.Fill;
            canvas.BackColor = Color.White;
            canvas.Paint += PaintWave;
            canvas.SizeChanged += delegate { if (!resizing) ResetImage(); };
            canvas.FontChanged += delegate { ResetImage(); };
            DpiChangedAfterParent += delegate { FitTools(); };
            readBox.FontChanged += delegate { if (record != null && readBox.Parent == tools && !Disposing) FitTools(); };
            readBox.SelectedIndexChanged += ChooseSingleReadChannel;
            readBox.SelectionChangeCommitted += ChooseSingleReadChannel;
            for (int channel = 0; channel < boxes.Length; channel++)
            {
                var item = new ToolStripMenuItem("CH" + channel) { Name = "readCH" + channel, Tag = channel };
                item.Click += ToggleReadChannel;
                readMenu.Items.Add(item);
            }
            readMenu.Closing += delegate(object sender, ToolStripDropDownClosingEventArgs e)
            {
                if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true;
            };
            readCaption.Click += delegate
            {
                readMenu.BackColor = UiTheme.Current.SurfaceBack;
                readMenu.ForeColor = UiTheme.Current.TextPrimary;
                readMenu.Show(readCaption, 0, readCaption.Height);
            };
            statsTip.SetToolTip(readBox, "选择主读取通道并切换为单通道读数");
            statsTip.SetToolTip(readCaption, "勾选同时读取的通道，按 Esc 或点击菜单外关闭");
            InstallGestures();
            canvas.MouseDown += OnCanvasDown;
            canvas.MouseUp += OnCanvasUp;
            canvas.MouseMove += OnCanvasMove;
            canvas.MouseLeave += OnCanvasLeave;
            Controls.Add(canvas);
            Controls.Add(footer);
            heading.Controls.Add(legend);
            heading.Controls.Add(tools);
            Controls.Add(heading);
            ClientSizeChanged += delegate { ArrangeHeader(ClientSize.Width-Padding.Horizontal, true); };
            ContextMenuStrip menu = waveMenu = BuildWaveMenu();
            ContextMenuStrip = menu;
            title.ContextMenuStrip = menu;
            tools.ContextMenuStrip = menu;
            legend.ContextMenuStrip = menu;
            readout.ContextMenuStrip = menu;
            spanLabel.ContextMenuStrip = menu;
            canvas.ContextMenuStrip = menu;
        }

        internal event Action<WaveFrame> AnalysisRequested;
        internal int AnalysisChannel { get { return SelectedChannel(); } }
        ContextMenuStrip BuildWaveMenu()
        {
            var menu = new ContextMenuStrip();
            var saveItem = menu.Items.Add("保存该框所示轮次", null, OnSaveMenu);
            menu.Opening += delegate { saveItem.Enabled = !OfflineReview; };
            menu.Items.Add("在数据分析中打开…", null, delegate { if (AnalysisRequested != null) AnalysisRequested(this); });
            AddMenu(menu);
            return menu;
        }

        public int InvertedMask { get; private set; }
        internal Func<StoredRecord, int> ResolveInversions;
        internal event Action<WaveFrame, int> InversionsChanged;

        internal static readonly double[] MultiplierPresets = { 0.1, 0.5, 1.0, 2.0, 5.0, 10.0, 20.0, 50.0, 100.0, 1000.0 };
        readonly double[] channelMultipliers = CreateDefaultMultipliers();
        internal Func<StoredRecord, double[]> ResolveMultipliers;
        internal event Action<WaveFrame, double[]> MultipliersChanged;

        internal static double[] CreateDefaultMultipliers() { return new[] { 1d, 1d, 1d, 1d, 1d, 1d, 1d, 1d }; }
        internal double[] CopyMultipliers() { return (double[])channelMultipliers.Clone(); }
        public double ChannelMultiplier(int channel) { return channel >= 0 && channel < channelMultipliers.Length ? channelMultipliers[channel] : 1.0; }
        internal bool HasCustomMultiplier
        {
            get
            {
                for (int i = 0; i < channelMultipliers.Length; i++)
                    if (WaveTrace.IsScaled(channelMultipliers[i])) return true;
                return false;
            }
        }

        internal bool IsInverted(int channel) { return (InvertedMask & (1 << channel)) != 0; }
        internal string ChannelCaption(int channel) { return WaveTrace.ChannelCaption(channel, IsInverted(channel), ChannelMultiplier(channel)); }

        internal void SetInvertedChannels(int mask)
        {
            mask &= 255;
            if (InvertedMask == mask) return;
            InvertedMask = mask;
            RefreshDisplayTransform();
        }

        internal void SetChannelMultiplier(int channel, double multiplier)
        {
            if (channel < 0 || channel >= channelMultipliers.Length) return;
            double next = WaveTrace.SanitizeMultiplier(multiplier);
            if (Math.Abs(channelMultipliers[channel] - next) <= 1e-12) return;
            channelMultipliers[channel] = next;
            RefreshDisplayTransform();
        }

        internal void SetChannelMultipliers(double[] values)
        {
            bool changed = false;
            for (int i = 0; i < channelMultipliers.Length; i++)
            {
                double next = values != null && i < values.Length ? WaveTrace.SanitizeMultiplier(values[i]) : 1.0;
                if (Math.Abs(channelMultipliers[i] - next) > 1e-12)
                {
                    channelMultipliers[i] = next;
                    changed = true;
                }
            }
            if (changed) RefreshDisplayTransform();
        }

        void RefreshDisplayTransform()
        {
            if (record == null) return;
            RefreshInversionLegend();
            FitTools();
            SetReferenceSample(ReferenceA);
            PublishScale();
            ResetImage();
            if (cursorLive && cursorSample >= 0)
                WriteCursorReadout();
        }

        void ChangeInversions(int mask)
        {
            SetInvertedChannels(mask);
            if (InversionsChanged != null) InversionsChanged(this, InvertedMask);
        }

        void ChangeMultiplier(int channel, double multiplier)
        {
            SetChannelMultiplier(channel, multiplier);
            if (MultipliersChanged != null) MultipliersChanged(this, CopyMultipliers());
        }

        void ResetMultipliers()
        {
            SetChannelMultipliers(null);
            if (MultipliersChanged != null) MultipliersChanged(this, CopyMultipliers());
        }

        void RefreshInversionLegend()
        {
            foreach (int ch in record.Channels)
            {
                CheckBox box = boxes[ch];
                if (box == null) continue;
                box.Text = ChannelCaption(ch);
                box.Width = box.PreferredSize.Width;
                bool inv = IsInverted(ch), scaled = WaveTrace.IsScaled(ChannelMultiplier(ch));
                string tip = "";
                if (inv && scaled) tip = "CH" + ch + " 已反转并缩放显示（×-" + WaveTrace.SanitizeMultiplier(ChannelMultiplier(ch)).ToString("0.######", CultureInfo.InvariantCulture) + "），右键可调整";
                else if (inv) tip = "CH" + ch + " 已反转显示（×-1），右键可取消";
                else if (scaled) tip = "CH" + ch + " 信号倍率 " + WaveTrace.FormatMultiplier(ChannelMultiplier(ch)) + "（仅影响显示与分析，重启恢复 ×1），右键可调整";
                statsTip.SetToolTip(box, tip);
            }
        }

        internal static bool PromptCustomMultiplier(Form owner, string channelLabel, double current, out double value)
        {
            value = current;
            if (owner == null) return false;
            using (var dialog = new MainForm.ExportDialog(owner, "自定义信号倍率", 360, 162))
            {
                int w = dialog.ClientSize.Width;
                var prompt = new Label
                {
                    Text = channelLabel + " 信号倍率（正数，重启程序默认恢复 ×1）：",
                    AutoSize = false
                };
                prompt.SetBounds(dialog.Px(14), dialog.Px(14), w - dialog.Px(28), dialog.Px(24));
                var input = new TextBox
                {
                    Name = "customMultiplierInput",
                    Text = WaveTrace.SanitizeMultiplier(current).ToString("0.######", CultureInfo.InvariantCulture)
                };
                input.SetBounds(dialog.Px(14), dialog.Px(44), w - dialog.Px(28), dialog.Px(26));
                var feedback = new Label
                {
                    AutoSize = false,
                    Text = "支持小数或大倍率（如 0.1、2.5、10、1000），原始 CSV 保持硬件 mV。"
                };
                feedback.SetBounds(dialog.Px(14), dialog.Px(76), w - dialog.Px(28), dialog.Px(24));
                var ok = new ModernButton { Text = "应用", Name = "customMultiplierOk" };
                var cancel = new ModernButton { Text = "取消", DialogResult = DialogResult.Cancel };
                ok.SetBounds(w - dialog.Px(174), dialog.Px(112), dialog.Px(76), dialog.Px(30));
                cancel.SetBounds(w - dialog.Px(90), dialog.Px(112), dialog.Px(76), dialog.Px(30));
                double parsed = current;
                ok.Click += delegate
                {
                    string raw = (input.Text ?? "").Trim().TrimStart('x', 'X', '×');
                    double candidate;
                    if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out candidate) ||
                        double.IsNaN(candidate) || double.IsInfinity(candidate) || candidate <= 0 || candidate > 1e6)
                    {
                        feedback.ForeColor = UiTheme.Current.Danger;
                        feedback.Text = "请输入大于 0 且不超过 1000000 的有效数字。";
                        input.SelectAll();
                        input.Focus();
                        return;
                    }
                    parsed = candidate;
                    dialog.DialogResult = DialogResult.OK;
                };
                dialog.Controls.AddRange(new Control[] { prompt, input, feedback, ok, cancel });
                dialog.AcceptButton = ok;
                dialog.CancelButton = cancel;
                UiTheme.Apply(dialog);
                feedback.ForeColor = UiTheme.Current.TextSecondary;
                if (dialog.ShowDialog(owner) != DialogResult.OK) return false;
                value = parsed;
                return true;
            }
        }

        ContextMenuStrip ChannelMenu()
        {
            if (channelMenu != null) return channelMenu;
            channelMenu = BuildWaveMenu();
            channelMenu.Items.Add(new ToolStripSeparator());
            var only = channelMenu.Items.Add("全部卡仅显示此通道", null, delegate { RequestVisibility(ChannelVisibility.Only); });
            only.Name = "onlyChannel";
            var sync = channelMenu.Items.Add("同步此通道显隐到全部卡", null, delegate { RequestVisibility(ChannelVisibility.Match); });
            sync.Name = "syncChannel";
            channelMenu.Items.Add("全部卡显示所有通道", null, delegate { RequestVisibility(ChannelVisibility.All); }).Name = "showAllChannels";
            channelMenu.Items.Add(new ToolStripSeparator());
            var invert = new ToolStripMenuItem { Name = "invertChannel" };
            invert.Click += delegate {
                int ch = Array.IndexOf(boxes, channelMenu.SourceControl as CheckBox);
                if (ch >= 0) ChangeInversions(InvertedMask ^ (1 << ch));
            };
            channelMenu.Items.Add(invert);
            var clear = channelMenu.Items.Add("重置本卡通道反转", null, delegate { ChangeInversions(0); });
            clear.Name = "clearCardInvert";
            int menuChannel = -1;
            var scaleMenu = new ToolStripMenuItem("信号倍率") { Name = "scaleChannelMenu" };
            var presetItems = new List<KeyValuePair<double, ToolStripMenuItem>>();
            foreach (double factor in MultiplierPresets)
            {
                double preset = factor;
                var item = new ToolStripMenuItem(WaveTrace.FormatMultiplier(preset) + (preset == 1.0 ? "（默认）" : ""))
                {
                    Name = "scalePreset_" + preset.ToString("0.###", CultureInfo.InvariantCulture)
                };
                item.Click += delegate
                {
                    int ch = menuChannel >= 0 ? menuChannel : Array.IndexOf(boxes, channelMenu.SourceControl as CheckBox);
                    if (ch >= 0) ChangeMultiplier(ch, preset);
                };
                scaleMenu.DropDownItems.Add(item);
                presetItems.Add(new KeyValuePair<double, ToolStripMenuItem>(preset, item));
            }
            scaleMenu.DropDownItems.Add(new ToolStripSeparator());
            var customScale = new ToolStripMenuItem("自定义倍率…") { Name = "scaleCustom" };
            customScale.Click += delegate
            {
                int ch = menuChannel >= 0 ? menuChannel : Array.IndexOf(boxes, channelMenu.SourceControl as CheckBox);
                if (ch < 0) return;
                double next;
                if (PromptCustomMultiplier(FindForm(), "CH" + ch, ChannelMultiplier(ch), out next))
                    ChangeMultiplier(ch, next);
            };
            scaleMenu.DropDownItems.Add(customScale);
            channelMenu.Items.Add(scaleMenu);
            var clearScale = channelMenu.Items.Add("重置本卡通道倍率（×1）", null, delegate { ResetMultipliers(); });
            clearScale.Name = "clearCardScale";
            channelMenu.Opening += delegate
            {
                var box = channelMenu.SourceControl as CheckBox;
                if (box == null) return;
                int ch = Array.IndexOf(boxes, box);
                menuChannel = ch;
                invert.Visible = ch >= 0;
                invert.Text = "反转 CH" + ch + " 曲线（×-1）";
                invert.Checked = ch >= 0 && IsInverted(ch);
                clear.Enabled = InvertedMask != 0;
                scaleMenu.Visible = ch >= 0;
                if (ch >= 0)
                {
                    double current = ChannelMultiplier(ch);
                    scaleMenu.Text = "CH" + ch + " 信号倍率（当前 " + WaveTrace.FormatMultiplier(current) + "）";
                    bool matched = false;
                    foreach (var pair in presetItems)
                    {
                        bool eq = Math.Abs(current - pair.Key) <= 1e-12;
                        pair.Value.Checked = eq;
                        if (eq) matched = true;
                    }
                    customScale.Checked = !matched;
                }
                clearScale.Enabled = HasCustomMultiplier;
                only.Text = "全部卡仅显示 " + box.Text;
                sync.Text = "同步 " + box.Text + " 显隐到全部卡";
            };
            return channelMenu;
        }

        void RequestVisibility(ChannelVisibility action)
        {
            var box = channelMenu.SourceControl as CheckBox;
            int channel = Array.IndexOf(boxes, box);
            if (channel >= 0 && box != null && VisibilityRequested != null)
                VisibilityRequested(channel, action, box.Checked);
        }

        public void ApplyVisibility(int channel, ChannelVisibility action, bool visible)
        {
            bool changed = false;
            applyingVisibility = true;
            try
            {
                for (int ch = 0; ch < boxes.Length; ch++)
                {
                    var box = boxes[ch];
                    if (box == null || !box.Enabled || (action == ChannelVisibility.Match && ch != channel)) continue;
                    bool show = action == ChannelVisibility.All ||
                        (ch == channel && (action == ChannelVisibility.Only || (action == ChannelVisibility.Match && visible)));
                    if (box.Checked == show) continue;
                    box.Checked = show;
                    changed = true;
                }
            }
            finally { applyingVisibility = false; }
            if (changed) OnLegendChanged(null, EventArgs.Empty);
        }

        public StoredRecord ShownRecord
        {
            get { return record; }
        }

        public void ShowRecord(StoredRecord value)
        {
            if (middlePanning) EndMiddlePan();
            if (IsReadoutSource) CloseCursor();
            bool sameCard = record != null && value != null && (string.IsNullOrEmpty(record.DeviceId)
                ? string.IsNullOrEmpty(value.DeviceId) && record.CardIndex == value.CardIndex
                : record.DeviceId == value.DeviceId);
            bool sameShape = sameCard && record.CardIndex == value.CardIndex && SameChannels(record, value);
            if (!sameCard)
            {
                requestedReads.Clear();
                preferredRead = -1;
            }
            // Explicitly rebinding the same record also refreshes edited samples.
            if (value != null && value == record && value.Samples != null)
                foreach (var samples in value.Samples) SampleExtrema.Invalidate(samples);
            record = value;
            if (value != null && ResolveInversions != null) InvertedMask = ResolveInversions(value);
            else if (!sameCard && boundRound >= 0) InvertedMask = 0;
            if (value != null && ResolveMultipliers != null)
            {
                double[] resolved = ResolveMultipliers(value);
                for (int i = 0; i < channelMultipliers.Length; i++)
                    channelMultipliers[i] = resolved != null && i < resolved.Length ? WaveTrace.SanitizeMultiplier(resolved[i]) : 1.0;
            }
            else if (!sameCard && boundRound >= 0)
            {
                for (int i = 0; i < channelMultipliers.Length; i++) channelMultipliers[i] = 1.0;
            }
            cursorArmed = false;
            cursorLive = false;
            spanLabel.Visible = true;
            cursorSample = -1;
            if (value == null)
            {
                channelStats.Clear();
                channelVpp.Clear();
                stats = statsTipText = "";
                statLabel.Visible = false;
                boundRound = -1;
                boundStamp = -1;
                legend.Controls.Clear();
                ClearTools();
                RefreshReadList();
                title.Text = "";
                readout.Text = "光标关闭";
                canvas.AccessibleName = "纵轴mV 无";
                ResetImage();
                return;
            }
            if (titleFont == null) title.Font = titleFont = (Font)UiTheme.WaveTitle.Clone();
            canvas.Name = "axis" + value.CardIndex.ToString();
            if (!sameShape || boundRound < 0)
            {
                BuildLegend();
                BuildTools();
                RefreshInversionLegend();
                FitTools();
            }
            viewFirst = 0;
            viewLast = Math.Max(0, value.TotalPoints - 1);
            UpdateTitle();
            boundRound = value.RoundNumber;
            boundStamp = value.Stamp;
            RefreshReadList();
            PublishScale();
            ResetImage();
        }

        public bool SameSample(StoredRecord value)
        {
            return value != null && boundRound == value.RoundNumber && boundStamp == value.Stamp;
        }

        static bool SameChannels(StoredRecord left, StoredRecord right)
        {
            if (left.Channels == null || right.Channels == null || left.Channels.Count != right.Channels.Count)
            {
                return false;
            }
            for (int i = 0; i < left.Channels.Count; i++)
            {
                if (left.Channels[i] != right.Channels[i])
                {
                    return false;
                }
            }
            return true;
        }

        // Read-only helpers for automatic PNG snapshots taken before the frame rebinds.
        internal static bool SameChannelSet(StoredRecord left, StoredRecord right)
        {
            return SameChannels(left, right);
        }

        internal bool ShowsChannel(int channel)
        {
            if (record == null || record.Channels == null) return false;
            int index = record.Channels.IndexOf(channel);
            return index >= 0 && ChannelDrawn(index);
        }

        int Px(int value) { return (value * DeviceDpi + 48) / 96; }

        int FocusButtonWidth()
        {
            return Math.Max(HeaderTextWidth(focusButton, "展开单图"), HeaderTextWidth(focusButton, "返回总览")) + Px(20);
        }

        void FitTools()
        {
            if (EnhancedOverlay) Padding = new Padding(Px(2), 0, Px(2), 0);
            focusButton.Width = FocusButtonWidth();
            readout.Parent.Height = EnhancedOverlay?0:Px(22);
            // Legend widths change with channels, font or DPI, not with the viewport width.
            int height = readBox.Height;
            int gap = HeaderBandHeight - height;
            int left = Px(legend.Controls.Count >= 5 ? 1 : 2);
            foreach (Control chip in legend.Controls)
            {
                chip.Size = new Size(chip.GetPreferredSize(Size.Empty).Width, height);
                chip.Margin = new Padding(left, gap / 2, 0, gap - gap / 2);
            }
            ArrangeHeader(ClientSize.Width-Padding.Horizontal,true);
            ResetImage();
        }

        int HeaderBandHeight { get { return Math.Max(Px(27), readBox.Height + Px(2)); } }

        // Measure and arrange with the same rules so all cards get the same plotting width.
        int ArrangeHeader(int width, bool apply)
        {
            // The native drop-down list chooses its own height from its font and DPI.
            int itemH = readBox.Height;
            int band = HeaderBandHeight;
            int inset = (band - itemH) / 2;
            bool manyChannels = legend.Controls.Count >= 5;
            int buttonWidth = FocusButtonWidth() - (manyChannels ? Px(12) : 0);
            bool narrowTools = width < Px(650) || manyChannels;
            int toolsWidth = tools.Padding.Horizontal + 2;
            string readText = width < Px(1100) || manyChannels ? "多选" : "多选读数";
            foreach (Control item in tools.Controls)
            {
                int itemWidth;
                if (item == readCaption)
                {
                    itemWidth = HeaderTextWidth(item, readText) + Px(4);
                    if (apply)
                    {
                        readCaption.Text = readText;
                        readCaption.Size = new Size(itemWidth, itemH);
                    }
                }
                else if (item == readBox)
                {
                    itemWidth = Px(narrowTools ? 62 : 68);
                    if (apply)
                    {
                        readBox.Width = itemWidth;
                    }
                }
                else
                {
                    itemWidth = HeaderTextWidth(item, item.Text) + Px(manyChannels ? 6 : narrowTools ? 5 : 10);
                    if (apply) item.Size = new Size(itemWidth, itemH);
                }
                int gap = item == readBox ? 0 : Px(item == readCaption ? 3 : 2);
                int right = item == readCaption ? Px(2) : 0;
                if (apply) item.Margin = new Padding(gap, inset, right, 0);
                toolsWidth += itemWidth + gap + right;
            }
            int legendWidth = legend.GetPreferredSize(new Size(32767, 0)).Width + Px(2);
            int captionWidth = record == null ? Px(140) : CaptionWidth(FullCaption());
            int titleWidth = width - buttonWidth;
            int toolsX = 0, toolsY = band, legendX = 0, legendY = band;
            int vppWidth = !focused && stats.Length > 0 ? StatsWidth(VppText()) : 0;
            if (focused && record != null) captionWidth += StatsWidth(stats);
            else if (vppWidth > 0)
                captionWidth = CaptionWidth(ShortCaption()) + vppWidth;
            if (titleWidth >= captionWidth + toolsWidth + legendWidth)
            {
                titleWidth -= toolsWidth + legendWidth;
                toolsX = titleWidth;
                legendX = toolsX + toolsWidth;
                toolsY = legendY = 0;
            }
            else if (titleWidth >= captionWidth + legendWidth)
            {
                titleWidth-=legendWidth;
                legendX=titleWidth;
                legendY=0;
            }
            else if (titleWidth >= captionWidth + toolsWidth)
            {
                titleWidth -= toolsWidth;
                toolsX = titleWidth;
                toolsY = 0;
            }
            else if (width >= toolsWidth + legendWidth) legendX = toolsWidth;
            else if (!focused && toolsWidth + buttonWidth <= width && captionWidth + legendWidth <= width)
            {
                // Put the focus button after the tools to leave the first row for title and channels.
                titleWidth = width - legendWidth;
                legendX = titleWidth;
                legendY = 0;
            }
            else legendY += band;
            int wrapWidth = Math.Max(1, Math.Min(legendWidth, width - legendX));
            int legendHeight = Math.Max(band, legend.GetPreferredSize(new Size(wrapWidth, 0)).Height);
            int height = Math.Max(toolsY + band, legendY + legendHeight);
            if (apply)
            {
                titleSpace = Math.Max(1, titleWidth);
                title.SetBounds(0, inset, titleSpace, itemH);
                int focusY = (legendY == 0 && legendX + wrapWidth > width - buttonWidth ? band : 0) + inset;
                focusButton.SetBounds(width - buttonWidth, focusY, buttonWidth, itemH);
                tools.SetBounds(toolsX, toolsY, toolsWidth, band);
                legend.SetBounds(legendX, legendY, wrapWidth, legendHeight);
                headerBandsHeight = height;
                heading.Height = height;
                UpdateTitle();
            }
            return focused && record != null && captionWidth > titleWidth ? height + band : height;
        }

        public int MinimumRowHeight(int width, int minimumCanvasHeight)
        {
            return ArrangeHeader(width-Padding.Horizontal,false)+readout.Parent.Height+minimumCanvasHeight+Padding.Vertical+2;
        }

        void ClearTools()
        {
            tools.Controls.Remove(readBox);
            tools.Controls.Remove(readCaption);
            while(tools.Controls.Count>0)tools.Controls[0].Dispose();
        }

        void BuildTools()
        {
            ClearTools();
            tools.Controls.Add(MakeZoom("放大", "zoomIn", ZoomIn));
            tools.Controls.Add(MakeZoom("缩小", "zoomOut", ZoomOut));
            tools.Controls.Add(MakeZoom("显示全部", "zoomAll", ShowAll));
            readCaption.Name = "readChannels" + record.CardIndex;
            tools.Controls.Add(readCaption);
            readBox.DropDownStyle = ComboBoxStyle.DropDownList;
            readBox.Name = "readChannel" + record.CardIndex.ToString();
            tools.Controls.Add(readBox);
            tools.Controls.Add(MakeZoom("PNG","png",delegate {if(PngRequested!=null)PngRequested(this);}));
            var csv = MakeZoom("CSV","csv",OnSaveMenu);
            csv.Enabled = !OfflineReview;
            tools.Controls.Add(csv);
            spanLabel.Name = "axisSpan" + record.CardIndex.ToString();
        }

        Button MakeZoom(string text, string name, EventHandler click)
        {
            Button button = new ModernButton();
            button.Text = text;
            button.AutoSize = false;
            button.Name = name + record.CardIndex.ToString();
            button.Click += click;
            button.ContextMenuStrip = ContextMenuStrip;
            return button;
        }

        void BuildLegend()
        {
            legend.Controls.Clear();
            foreach(var old in boxes)if(old!=null)old.Dispose();
            bool compact = record.Channels != null && record.Channels.Count >= 5;
            for (int channel = 0; channel < boxes.Length; channel++)
            {
                bool acquired = ChannelCaptured(channel);
                CheckBox box = new ChannelPillCheckBox { ColorIndex = channel, CompactLegend = compact };
                box.Text = "CH" + channel.ToString();
                box.AutoSize = false;
                box.ForeColor = UiTheme.Current.Channels[channel];
                box.Name = "legend" + record.CardIndex.ToString() + "CH" + channel.ToString();
                box.AccessibleName = box.Name;
                box.Enabled = acquired;
                box.TabStop = acquired;
                box.AutoCheck = acquired;
                box.Checked = acquired;
                if (acquired && EnhancedOverlay) box.ContextMenuStrip = ChannelMenu();
                box.CheckedChanged += OnLegendChanged;
                boxes[channel] = box;
                if(acquired) legend.Controls.Add(box);
            }
        }

        bool ChannelCaptured(int channel)
        {
            if (record == null || record.Channels == null)
            {
                return false;
            }
            for (int i = 0; i < record.Channels.Count; i++)
            {
                if (record.Channels[i] == channel)
                {
                    return true;
                }
            }
            return false;
        }

        void OnLegendChanged(object sender, EventArgs e)
        {
            if (applyingVisibility) return;
            CheckBox box = sender as CheckBox;
            if (box != null && !box.Enabled && box.Checked)
            {
                box.Checked = false;
                return;
            }
            RefreshReadList();
            PublishScale();
            ResetImage();
            if (box != null && record != null)
            {
                if(LegendChanged!=null)LegendChanged(this);
                SaveLegendShot(box);
            }
        }

        public int[] ReadChannels() { return effectiveReads; }
        public event Action<WaveFrame> ReadChannelsChanged;

        void ChooseSingleReadChannel(object sender, EventArgs e)
        {
            if (rebuildingReadBox || readBox.SelectedIndex < 0) return;
            int channel = SelectedChannel();
            if (requestedReads.Count == 1 && requestedReads.Contains(channel)) return;
            preferredRead = channel;
            requestedReads.Clear();
            requestedReads.Add(channel);
            UpdateReadSelection();
        }

        void ToggleReadChannel(object sender, EventArgs e)
        {
            int channel = (int)((ToolStripMenuItem)sender).Tag;
            if (effectiveReads.Length == 0) return;
            int primary = effectiveReads[0];
            if (Array.IndexOf(effectiveReads, channel) >= 0)
            {
                if (effectiveReads.Length == 1) return;
                requestedReads.Remove(channel);
                if (channel == preferredRead) preferredRead = effectiveReads.First(ch => ch != channel);
            }
            else
            {
                requestedReads.Add(primary);
                requestedReads.Add(channel);
            }
            UpdateReadSelection();
        }

        void RefreshReadList()
        {
            requestedReads.RemoveWhere(ch => !ChannelCaptured(ch));
            if (preferredRead >= 0 && !requestedReads.Contains(preferredRead))
                preferredRead = requestedReads.Count > 0 ? requestedReads.Min() : -1;
            rebuildingReadBox = true;
            try
            {
                readBox.Items.Clear();
                for (int ch = 0; ch < boxes.Length; ch++)
                    if (ChannelCaptured(ch) && boxes[ch].Checked) readBox.Items.Add("CH" + ch);
            }
            finally { rebuildingReadBox = false; }
            UpdateReadSelection();
        }

        void UpdateReadSelection()
        {
            var visible = Enumerable.Range(0, boxes.Length).Where(ch => ChannelCaptured(ch) && boxes[ch].Checked).ToList();
            var selected = visible.Where(requestedReads.Contains).ToList();
            if (selected.Count == 0 && visible.Count > 0)
            {
                selected.Add(visible[0]);
                // Hiding every requested curve only borrows a visible primary until one returns.
                if (requestedReads.Count == 0) { preferredRead = visible[0]; requestedReads.Add(preferredRead); }
            }
            if (selected.Remove(preferredRead)) selected.Insert(0, preferredRead);
            bool changed = !effectiveReads.SequenceEqual(selected);
            if (changed) effectiveReads = selected.ToArray();
            bool any = selected.Count > 0;
            readBox.Enabled = any;
            readCaption.Enabled = visible.Count > 1;
            readCaption.Checked = selected.Count > 1;
            readCaption.Invalidate();
            for (int ch = 0; ch < boxes.Length; ch++)
            {
                var item = (ToolStripMenuItem)readMenu.Items[ch];
                item.Available = visible.Contains(ch);
                item.Checked = selected.Contains(ch);
                item.Enabled = item.Available && (!item.Checked || selected.Count > 1);
            }
            if (!any)
            {
                readMenu.Close();
                if (IsReadoutSource) CloseCursor();
                cursorLive = false;
                spanLabel.Visible = true;
                cursorSample = -1;
                readout.Text = "光标关闭";
                readout.AccessibleName = readout.Text;
                if (changed && ReadChannelsChanged != null) ReadChannelsChanged(this);
                return;
            }
            rebuildingReadBox = true;
            try { readBox.SelectedItem = "CH" + effectiveReads[0]; }
            finally { rebuildingReadBox = false; }
            SelectChannelStats();
            if (ReferenceA.HasValue) SetReferenceSample(ReferenceA);
            if (cursorLive) RefreshCursorReadings();
            else
            {
                readout.Text = "光标关闭";
                readout.AccessibleName = readout.Text;
            }
            if (changed && ReadChannelsChanged != null) ReadChannelsChanged(this);
        }

        bool compactStats;
        bool compactCaption;
        public bool CompactCaption
        {
            get { return compactCaption; }
            set { if (compactCaption != value) { compactCaption = value; UpdateTitle(); } }
        }
        public bool CanFitFullCaption
        {
            get
            {
                int reserve = stats.Length == 0 ? 0 : StatsWidth(VppText());
                return record == null || CaptionWidth(FullCaption()) + reserve <= titleSpace;
            }
        }
        public bool CompactStats
        {
            get { return compactStats; }
            set { if (compactStats != value) { compactStats = value; UpdateTitle(); } }
        }

        public bool CanFitFullStats
        {
            get { return stats.Length == 0 || CaptionWidth(FullCaption()) + StatsWidth(stats) <= titleSpace; }
        }

        string FullCaption() { return WavePngExport.Caption(record).Replace("张卡 · 第","张卡  第"); }
        string ShortCaption() { return "卡" + record.CardIndex + "·R" + record.RoundNumber + " · " + record.Model + " · " + record.SlotLabel; }

        int CaptionWidth(string text)
        {
            return HeaderTextWidth(title, text, HeaderText & ~TextFormatFlags.NoPadding) + title.Padding.Horizontal + Px(6);
        }

        int StatsWidth(string text)
        {
            return HeaderTextWidth(statLabel, text) + Px(12);
        }

        string VppText()
        {
            double vpp;
            return channelVpp.TryGetValue(SelectedChannel(), out vpp) ? "Vpp " + FormatMv(vpp) + " mV" : "";
        }

        void UpdateTitle()
        {
            if (record == null)
            {
                title.Text = "";statLabel.Visible=false;
                return;
            }
            string caption = FullCaption();
            int left = CaptionWidth(caption);
            string shownStats = stats;
            int width = StatsWidth(shownStats);
            bool separate = focused && stats.Length > 0 && left + width > titleSpace;
            if (!separate && (compactStats || left + width > titleSpace) && stats.Length > 0)
            {
                shownStats = VppText();
                width = StatsWidth(shownStats);
            }
            bool shorten = !focused && (compactCaption || !CanFitFullCaption);
            title.SetCaption(caption, shorten ? ShortCaption() : null);
            left = CaptionWidth(title.DisplayCaption);
            if (!separate && stats.Length > 0) left = Math.Min(left, Math.Max(1, titleSpace - width));
            statLabel.Text = shownStats;
            statLabel.AccessibleDescription = stats;
            string titleTip = caption + Environment.NewLine + statsTipText;
            if (statsTip.GetToolTip(title) != titleTip)
                statsTip.SetToolTip(title, titleTip);
            if (statsTip.GetToolTip(statLabel) != statsTipText)
                statsTip.SetToolTip(statLabel, statsTipText);
            bool fits=stats.Length>0 && (separate || left+width<=titleSpace);
            title.Width=fits && !separate?left:titleSpace;
            if (headerBandsHeight > 0)
                heading.Height = headerBandsHeight + (separate ? tools.Height : 0);
            statLabel.SetBounds(separate ? Px(6) : left, (separate ? headerBandsHeight : 0) + title.Top, width, title.Height);
            statLabel.Visible=fits;
        }

        void SaveLegendShot(CheckBox box)
        {
            string dir = Environment.GetEnvironmentVariable("ARTCAPTURE_SHOT_DIR");
            if (string.IsNullOrEmpty(dir) || record == null)
            {
                return;
            }
            string state = box.Checked ? "shown" : "hidden";
            string name = "plot-card" + record.CardIndex.ToString() + "-" + box.Text + "-" + state;
            try
            {
                System.IO.Directory.CreateDirectory(dir);
                using (Bitmap bitmap = new Bitmap(Math.Max(1, Width), Math.Max(1, Height)))
                {
                    DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                    bitmap.Save(System.IO.Path.Combine(dir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            catch
            {
            }
        }

        void OnSaveMenu(object sender, EventArgs e)
        {
            if (SaveRequested != null && record != null)
            {
                SaveRequested(record);
            }
        }

        public event Action<StoredRecord> SaveRequested;
        internal bool OfflineReview { get; set; }

        void ZoomIn(object sender, EventArgs e)
        {
            ZoomAt((viewFirst+viewLast)/2,0.5);
        }
        void ZoomOut(object sender,EventArgs e){ZoomAt((viewFirst+viewLast)/2,2);}
        void ShowAll(object sender,EventArgs e){if(record!=null)ChangeRange(0,record.TotalPoints-1,true);}

        bool HasView()
        {
            return record != null && record.TotalPoints > 0 && viewLast >= viewFirst;
        }

        void OnCanvasDown(object sender, MouseEventArgs e)
        {
            if(record==null || middlePanning)return;
            if (EnhancedOverlay && e.Button == MouseButtons.Middle)
            {
                if (!canvas.ClientRectangle.Contains(e.Location)) return;
                cursorArmed = selecting = dragged = false;
                CloseCursor();
                pressX = e.X;
                pressFirst = viewFirst;
                pressLast = viewLast;
                middlePanning = true;
                canvas.Cursor = Cursors.SizeWE;
                canvas.Capture = true;
                return;
            }
            pressSample=IndexAt(e.X);pressX=dragX=e.X;pressFirst=viewFirst;pressLast=viewLast;
            dragged=false;selecting=(ModifierKeys & Keys.Shift)!=0;
            cursorArmed = e.Button == MouseButtons.Left && InsidePlot(e.Location);
            if(cursorArmed && EnhancedOverlay) { canvas.Focus(); canvas.Capture=true; }
        }

        void OnCanvasUp(object sender, MouseEventArgs e)
        {
            if (middlePanning)
            {
                if (e.Button == MouseButtons.Middle) EndMiddlePan();
                return;
            }
            if (!cursorArmed || e.Button != MouseButtons.Left)
            {
                cursorArmed = false;
                return;
            }
            cursorArmed = false;
            if(EnhancedOverlay)canvas.Capture=false;
            if(dragged){
                if(selecting)ChangeRange(Math.Min(pressSample,IndexAt(e.X)),Math.Max(pressSample,IndexAt(e.X)),true);
                dragged=false;canvas.Invalidate();return;
            }
            if(selecting && readBox.Items.Count>0 && ReferenceChanged!=null)ReferenceChanged(this,pressSample);
            if (!InsidePlot(e.Location) || readBox.Items.Count == 0)
            {
                CloseCursor();
                return;
            }
            cursorLive = true;
            spanLabel.Visible = false;
            MoveCursor(e.X);
        }

        void OnCanvasMove(object sender, MouseEventArgs e)
        {
            if (middlePanning) { PanTo(e.X); return; }
            if(HandleDrag(e))return;
            if (!cursorLive)
            {
                return;
            }
            if (!InsidePlot(e.Location))
            {
                CloseCursor();
                return;
            }
            MoveCursor(e.X);
        }

        void OnCanvasLeave(object sender, EventArgs e)
        {
            if(canvas.Capture && (cursorArmed || middlePanning))return;
            cursorArmed = false;
            CloseCursor();
        }

        void CloseCursor()
        {
            if (!cursorLive) return;
            bool source = !linkedCursor;
            InvalidateMarker();
            cursorLive = false;
            spanLabel.Visible = true;
            cursorSample = -1;
            readout.Text = "光标关闭";
            readout.AccessibleName = readout.Text;
            if (source && CursorSynced != null) CursorSynced(this, null);
        }

        void MoveCursor(int x)
        {
            Rectangle area = PlotArea();
            int span = Math.Max(0, viewLast - viewFirst);
            double ratio = area.Width <= 1 ? 0 : (x - area.Left) / (double)area.Width;
            if (ratio < 0)
            {
                ratio = 0;
            }
            if (ratio > 1)
            {
                ratio = 1;
            }
            SetCursorSample(viewFirst + (int)Math.Round(ratio * span));
        }

        public bool IsReadoutSource { get { return EnhancedOverlay && cursorLive && !linkedCursor; } }
        public int ReadoutIndex { get { return cursorSample; } }

        public void StepReadout(int step)
        {
            if (!IsReadoutSource) return;
            int next = Math.Max(viewFirst, Math.Min(viewLast, cursorSample + step));
            SetCursorSample(next);
        }

        public IEnumerable<string> ReadoutRows(int index)
        {
            string prefix = record.CardIndex + "\t" + record.RoundNumber + "\t" + index + "\t";
            var channels = ReadChannels();
            if (channels.Length == 0) yield return prefix + "—\t—";
            foreach (int channel in channels)
            {
                string voltage = index >= 0 && index < record.TotalPoints
                    ? CsvExport.FormatMillivolt(SampleAt(channel, index)) : "—";
                yield return prefix + ChannelCaption(channel) + "\t" + voltage;
            }
        }

        void SetCursorSample(int next)
        {
            int channel = SelectedChannel();
            bool takingOver = linkedCursor;
            linkedCursor = false;
            if (next == cursorSample && channel == cursorChannel && !takingOver) return;
            InvalidateMarker();
            cursorSample = next;
            cursorChannel = channel;
            if(CursorSynced!=null)CursorSynced(this,next);
            WriteCursorReadout();
            InvalidateMarker();
        }

        void WriteCursorReadout()
        {
            if (!cursorLive)
                readout.Text = "光标关闭";
            else if (EnhancedOverlay && ReadChannels().Length > 1)
                readout.Text = CursorHudText(false);
            else
                readout.Text = "光标 " + ChannelCaption(cursorChannel)
                    + " 序号" + cursorSample.ToString(CultureInfo.InvariantCulture)
                    + " " + CsvExport.FormatMillivolt(SampleAt(cursorChannel, cursorSample)) + " mV";
            readout.AccessibleName = readout.Text;
            readout.Name = "cursorRead" + (record == null ? "0" : record.CardIndex.ToString());
        }

        void RefreshCursorReadings()
        {
            if (!cursorLive) return;
            InvalidateMarker();
            cursorChannel = SelectedChannel();
            WriteCursorReadout();
            if (!linkedCursor && CursorSynced != null) CursorSynced(this, cursorSample);
            InvalidateMarker();
        }

        int SelectedChannel()
        {
            string text = readBox.Text;
            if (text != null && text.StartsWith("CH", StringComparison.Ordinal) && text.Length > 2)
            {
                int channel;
                if (int.TryParse(text.Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out channel))
                {
                    return channel;
                }
            }
            return record != null && record.Channels.Count > 0 ? record.Channels[0] : 0;
        }

        internal double SampleAt(int channel, int index)
        {
            if (record == null || record.Samples == null || record.Channels == null)
            {
                return 0;
            }
            for (int i = 0; i < record.Channels.Count; i++)
            {
                if (record.Channels[i] != channel || record.Samples[i] == null)
                {
                    continue;
                }
                if (index < 0 || index >= record.Samples[i].Length)
                {
                    return 0;
                }
                double scale = (IsInverted(channel) ? -1.0 : 1.0) * ChannelMultiplier(channel);
                return scale * record.Samples[i][index];
            }
            return 0;
        }

        void PublishScale()
        {
            double min;
            double max;
            if (!VisibleRange(out min, out max) || record == null)
            {
                SelectChannelStats();canvas.AccessibleName = "纵轴mV 无";
                return;
            }
            localMin=min;localMax=max;
            SelectChannelStats();
            canvas.AccessibleName = "纵轴mV 第" + record.CardIndex.ToString() + "张卡 " + FormatMv(min) + " " + FormatMv(max);
            spanLabel.Text = "采样点序号  " + viewFirst.ToString(CultureInfo.InvariantCulture) + "-" + viewLast.ToString(CultureInfo.InvariantCulture);
            spanLabel.AccessibleName = spanLabel.Text;
            spanLabel.Width = spanLabel.PreferredWidth + 8;
        }

        void SelectChannelStats()
        {
            string text;
            stats = channelStats.TryGetValue(SelectedChannel(), out text) ? text : "";
            UpdateTitle();
        }

        bool VisibleRange(out double min, out double max)
        {
            min = 0;
            max = 0;
            bool any = false;
            channelStats.Clear();
            channelVpp.Clear();
            statsTipText = "";
            var lines = new List<string>();
            if (record == null || record.Samples == null)
            {
                return false;
            }
            for (int c = 0; c < record.Samples.Length; c++)
            {
                if (!ChannelDrawn(c) || record.Samples[c] == null)
                {
                    continue;
                }
                int start = Math.Max(0, viewFirst);
                int end = Math.Min(record.Samples[c].Length - 1, viewLast);
                if (start > end) continue;
                double[] samples = record.Samples[c];
                int lowIndex, highIndex;
                SampleExtrema.For(samples).Find(start, end, out lowIndex, out highIndex);
                double low = samples[lowIndex], high = samples[highIndex];
                int channel = record.Channels[c];
                WaveTrace.ApplyTransform(IsInverted(channel), ChannelMultiplier(channel), ref low, ref high);
                string text = "Min " + FormatMv(low) + "   Max " + FormatMv(high) + "   Vpp " + FormatMv(high - low) + " mV";
                channelStats[channel] = text;
                channelVpp[channel] = high-low;
                lines.Add(ChannelCaption(channel) + ": " + text);
                min = any ? Math.Min(min, low) : low;
                max = any ? Math.Max(max, high) : high;
                any = true;
            }
            statsTipText = string.Join(Environment.NewLine, lines);
            return any;
        }

        bool InsidePlot(Point point)
        {
            Rectangle area = PlotArea();
            return point.X >= area.Left && point.X <= area.Right && point.Y >= area.Top && point.Y <= area.Bottom;
        }

        int measuredAxisLeft;

        Rectangle PlotArea()
        {
            // Use one gutter for the normal digitizer ranges so stacked traces align.
            int left = Math.Max(Px(62), measuredAxisLeft);
            int top = Px(7);
            return new Rectangle(left, top, Math.Max(1, canvas.ClientSize.Width - left - Px(14)),
                Math.Max(8, canvas.ClientSize.Height - top - UiTheme.Mono.Height - Px(2)));
        }

        public void SetResizing(bool value)
        {
            resizing = value;
            if (!resizing && waveImage != null && waveImage.Size != canvas.ClientSize)
                ResetImage();
        }

        void ResetImage()
        {
            if (waveImage != null) waveImage.Dispose();
            waveImage = null;
            canvas.Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && IsDisposed) return;
            if (disposing) waveMenu.Dispose();
            if (disposing && readBox.Parent == null) readBox.Dispose();
            if (disposing && readCaption.Parent == null) readCaption.Dispose();
            if (disposing && channelMenu != null) channelMenu.Dispose();
            if (disposing) readMenu.Dispose();
            if (disposing) statsTip.Dispose();
            if(disposing)foreach(var box in boxes)if(box!=null && box.Parent==null)box.Dispose();
            if (disposing && waveImage != null) waveImage.Dispose();
            waveImage = null;
            base.Dispose(disposing);
            if (disposing && titleFont != null) titleFont.Dispose();
        }

        Rectangle MarkerBounds()
        {
            if (!cursorLive || waveImage == null || scaleMax <= scaleMin ||
                cursorSample < viewFirst || cursorSample > viewLast) return Rectangle.Empty;
            Rectangle area = PlotArea();
            double fraction = viewFirst == viewLast ? 0.5 : (cursorSample - viewFirst) / (double)(viewLast - viewFirst);
            int x = area.Left + (int)Math.Round(area.Width * fraction);
            int y = (int)Math.Round(ScaleY(area, SampleAt(cursorChannel, cursorSample), scaleMin, scaleMax));
            return new Rectangle(x - 5, y - 5, 11, 11);
        }

        void InvalidateMarker()
        {
            if(EnhancedOverlay){canvas.Invalidate();return;}
            Rectangle bounds = MarkerBounds();
            if (!bounds.IsEmpty) canvas.Invalidate(bounds);
        }

        void PaintWave(object sender, PaintEventArgs e)
        {
            Size size = canvas.ClientSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            if (resizing && waveImage != null && waveImage.Size != size)
            {
                e.Graphics.DrawImage(waveImage, canvas.ClientRectangle);
                return;
            }
            if (waveImage == null)
            {
                waveImage = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (Graphics graphics = Graphics.FromImage(waveImage))
                using (PaintEventArgs layer = new PaintEventArgs(graphics, canvas.ClientRectangle))
                    RenderWave(layer);
            }
            e.Graphics.DrawImageUnscaled(waveImage, 0, 0);
            Rectangle bounds = MarkerBounds();
            if(EnhancedOverlay)DrawCursor(e.Graphics,bounds);
            else if(!bounds.IsEmpty)e.Graphics.FillEllipse(Brushes.Black,bounds.X+1,bounds.Y+1,8,8);
        }
        void RenderWave(PaintEventArgs e)
        {
            e.Graphics.Clear(UiTheme.Current.CanvasBack);
            measuredAxisLeft = 0;
            if(!HasView() || PlotArea().Width<10)return;
            var view = Snapshot();
            double low, high;
            // PublishScale already measured every visible channel for this exact window.
            if (!view.FixedMin.HasValue && !view.FixedMax.HasValue && LocalBounds(out low, out high)
                && low <= high && !double.IsInfinity(low) && !double.IsInfinity(high))
            {
                view.FixedMin = low;
                view.FixedMax = high;
            }
            measuredAxisLeft = view.DrawMeasured(e.Graphics, PlotArea(), UiTheme.Hint, focused, out scaleMin, out scaleMax).Left;
        }
        static float ScaleY(Rectangle a,double v,double min,double max){return PlotView.Y(a,v,min,max);}

        internal static string FormatMv(double value)
        {
            double rounded = Math.Round(value);
            if (value == rounded)
            {
                return rounded.ToString("0", CultureInfo.InvariantCulture);
            }
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        public int[] DisplayedChannels()
        {
            return record == null ? new int[0] : Enumerable.Range(0, record.Channels.Count)
                .Where(ChannelDrawn).Select(i => record.Channels[i]).ToArray();
        }

        bool ChannelDrawn(int sampleIndex)
        {
            if (record == null || record.Channels == null || sampleIndex < 0 || sampleIndex >= record.Channels.Count)
            {
                return false;
            }
            int channel = record.Channels[sampleIndex];
            if (channel < 0 || channel >= boxes.Length || boxes[channel] == null)
            {
                return false;
            }
            return boxes[channel].Enabled && boxes[channel].Checked;
        }
    }
}
