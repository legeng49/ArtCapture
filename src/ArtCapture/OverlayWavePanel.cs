using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed class OverlayWavePanel : Panel
    {
        readonly FlowLayoutPanel strip = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        readonly ToolTip pillTips = new ToolTip();
        readonly ModernButton channelPicker = new ModernButton
        {
            Name = "overlayChannelPicker", Text = "选通道 ▾", AccessibleName = "选择各卡显示通道"
        };
        readonly ContextMenuStrip channelMenu = new ContextMenuStrip { ShowImageMargin = false, Renderer = new ChannelMenuRenderer() };
        readonly HashSet<string> hidden = new HashSet<string>();
        Dictionary<StoredRecord, int[]> visibleChannels = new Dictionary<StoredRecord, int[]>();
        readonly Dictionary<double[], double> peakToPeak = new Dictionary<double[], double>();
        bool visibilityChanged;
        readonly ContextMenuStrip baselineMenu = new ContextMenuStrip();
        readonly ToolStripMenuItem chooseBaseline = new ToolStripMenuItem("设为基准卡");
        string baselineId;
        int? menuReference;
        public event Action<int?> ReferenceChanged;
        public event Action<StoredRecord, int, bool> ChannelVisibilityRequested;
        public event Action<StoredRecord, int, WaveFrame.ChannelVisibility> BulkVisibilityRequested;
        int? keyboardIndex, referenceIndex, lockedChannel;
        int[] distinctChannels = new int[0];
        List<StoredRecord> records = new List<StoredRecord>();
        PlotView view;
        Bitmap image;
        int measuredAxisLeft;
        int channel = -1, first, last, fullFirst, fullLast, downX, oldFirst, oldLast, mouseX, mouseY;
        double plotMin, plotMax;
        bool down, drag, shift, hover, time, lines, middlePanning;
        int axis;
        double? globalMin, globalMax;
        public OverlayWavePanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            SetStyle(ControlStyles.Selectable, true);
            channelPicker.ContextMenuStrip = channelMenu;
            channelPicker.Click += delegate { channelMenu.Show(channelPicker, new Point(0, channelPicker.Height)); };
            channelMenu.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                BuildChannelMenu();
                e.Cancel = channelMenu.Items.Count == 0;
            };
            channelMenu.Closing += KeepChannelMenuOpen;
            baselineMenu.Items.Add(chooseBaseline);
            var setReference = baselineMenu.Items.Add("设为A参考标尺", null, delegate {
                if (menuReference.HasValue && ReferenceChanged != null) ReferenceChanged(menuReference);
            });
            setReference.Name = "setReference";
            var clearReference = baselineMenu.Items.Add("清除A/B标尺", null, delegate {
                if (ReferenceChanged != null) ReferenceChanged(null);
            });
            clearReference.Name = "clearReference";
            baselineMenu.Items.Add(new ToolStripSeparator());
            baselineMenu.Items.Add(new ToolStripMenuItem("滚轮缩放 · 中键/左键拖拽平移 · Shift+左键框选 · 双击复位 · ←/→步进") { Enabled = false });
            baselineMenu.Opening += delegate
            {
                ApplyMenuTheme(baselineMenu);
                ApplyMenuTheme(chooseBaseline.DropDown);
                setReference.Enabled = view != null && menuReference.HasValue;
                clearReference.Enabled = referenceIndex.HasValue;
                while (chooseBaseline.DropDownItems.Count != 0)
                    chooseBaseline.DropDownItems[0].Dispose();
                chooseBaseline.Enabled = view != null;
                if (view == null) return;
                foreach (var trace in view.Traces.GroupBy(t => t.Record).Select(group => group.First()))
                {
                    string id = trace.Record.DeviceId;
                    var option = new ToolStripMenuItem("第" + trace.Record.CardIndex + "卡")
                    {
                        Checked = trace == Baseline
                    };
                    option.Click += delegate { baselineId = id; Invalidate(); };
                    chooseBaseline.DropDownItems.Add(option);
                }
                chooseBaseline.Enabled = chooseBaseline.DropDownItems.Count != 0;
            };
            ContextMenuStrip = baselineMenu;
            Controls.Add(strip);
            DpiChangedAfterParent += delegate { SizeStripItems(); ClearImage(); };
            SizeChanged += delegate
            {
                ClearImage();
            };
            strip.SizeChanged += delegate
            {
                ClearImage();
            };
        }

        Rectangle Area
        {
            get
            {
                int left = Math.Max(Px(58), measuredAxisLeft), top = strip.Bottom + Px(18);
                return new Rectangle(left, top, Math.Max(4, ClientSize.Width - left - Px(16)),
                    Math.Max(8, ClientSize.Height - top - Px(24)));
            }
        }

        int Px(int value) { return (value * DeviceDpi + 48) / 96; }

        public PlotView Snapshot()
        {
            return view;
        }

        public bool AllVisibleChannels { get { return channel < 0; } }

        // Called just before SetRecords so a round and its visibility change together.
        public void SetVisibleChannels(Dictionary<StoredRecord, int[]> channels)
        {
            if (channels.Count == visibleChannels.Count && channels.All(pair =>
            {
                int[] old;
                return visibleChannels.TryGetValue(pair.Key, out old) && old.SequenceEqual(pair.Value);
            })) return;
            visibleChannels = channels;
            visibilityChanged = true;
        }

        bool ChannelDisplayed(StoredRecord record, int ch)
        {
            int[] shown;
            return !visibleChannels.TryGetValue(record, out shown) || Array.IndexOf(shown, ch) >= 0;
        }

        IEnumerable<int> ShownChannels(StoredRecord record)
        {
            return record.Channels.Where(ch => (AllVisibleChannels || ch == channel) &&
                ChannelDisplayed(record, ch));
        }

        static void KeepChannelMenuOpen(object sender, ToolStripDropDownClosingEventArgs e)
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true;
        }

        sealed class ChannelMenuRenderer : ToolStripSystemRenderer
        {
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                using (var pen = new Pen(UiTheme.Current.Border))
                    e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                using (var pen = new Pen(UiTheme.Current.Divider))
                {
                    int w = e.Item.Width, h = e.Item.Height;
                    if (e.Vertical) e.Graphics.DrawLine(pen, w / 2, 1, w / 2, h - 2);
                    else e.Graphics.DrawLine(pen, 1, h / 2, w - 2, h / 2);
                }
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                using (var brush = new SolidBrush(e.Item.Selected && e.Item.Enabled ? UiTheme.Current.InfoSoft : UiTheme.Current.SurfaceBack))
                    e.Graphics.FillRectangle(brush, new Rectangle(Point.Empty, e.Item.Size));
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = e.Item.Enabled ? UiTheme.Current.TextPrimary : UiTheme.Current.TextDisabled;
                base.OnRenderArrow(e);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                Color ink = e.Item.Enabled ? UiTheme.Current.TextPrimary : UiTheme.Current.TextDisabled;
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, ink, e.TextFormat);
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                ControlPaint.DrawMenuGlyph(e.Graphics, e.ImageRectangle, MenuGlyph.Checkmark,
                    UiTheme.Current.Info, Color.Transparent);
            }
        }

        void ClearChannelMenu()
        {
            while (channelMenu.Items.Count > 0) channelMenu.Items[0].Dispose();
        }

        void ApplyMenuTheme(ToolStripDropDown menu)
        {
            menu.Renderer = channelMenu.Renderer;
            menu.Font = channelPicker.Font;
            menu.BackColor = UiTheme.Current.SurfaceBack;
            menu.ForeColor = UiTheme.Current.TextPrimary;
        }

        void AddBulkOption(ToolStripItemCollection items, string name, string text, StoredRecord record, WaveFrame.ChannelVisibility action)
        {
            items.Add(text, null, delegate
            {
                if (BulkVisibilityRequested != null) BulkVisibilityRequested(record, channel, action);
            }).Name = name;
        }

        void RefreshChannelMenu()
        {
            foreach (var record in records)
            {
                var card = (ToolStripMenuItem)channelMenu.Items["overlayChannelCard" + record.CardIndex];
                if (card == null) continue;
                int count = 0;
                foreach (int ch in record.Channels)
                {
                    var option = (ToolStripMenuItem)card.DropDownItems["overlayCard" + record.CardIndex + "CH" + ch];
                    double mult = MultiplierOf(record, ch);
                    option.Text = WaveTrace.ChannelCaption(ch, IsInverted(record, ch), mult);
                    var inversion = (ToolStripMenuItem)card.DropDownItems["overlayInvertMenu" + record.CardIndex];
                    ((ToolStripMenuItem)inversion.DropDownItems["overlayInvert" + record.CardIndex + "CH" + ch]).Checked = IsInverted(record, ch);
                    var scaleMenu = (ToolStripMenuItem)card.DropDownItems["overlayScaleMenu" + record.CardIndex];
                    if (scaleMenu != null)
                    {
                        var chScale = (ToolStripMenuItem)scaleMenu.DropDownItems["overlayScale" + record.CardIndex + "CH" + ch];
                        if (chScale != null)
                        {
                            chScale.Text = "CH" + ch + "（" + WaveTrace.FormatMultiplier(mult) + "）";
                            bool matched = false;
                            foreach (ToolStripItem sub in chScale.DropDownItems)
                            {
                                var mi = sub as ToolStripMenuItem;
                                if (mi == null) continue;
                                if (mi.Tag is double)
                                {
                                    bool eq = Math.Abs(mult - (double)mi.Tag) <= 1e-12;
                                    mi.Checked = eq;
                                    if (eq) matched = true;
                                }
                                else if (mi.Name != null && mi.Name.EndsWith("_custom", StringComparison.Ordinal))
                                {
                                    mi.Checked = !matched;
                                }
                            }
                        }
                    }
                    option.Checked = ChannelDisplayed(record, ch);
                    if (option.Checked) count++;
                }
                var cardScaleMenu = (ToolStripMenuItem)card.DropDownItems["overlayScaleMenu" + record.CardIndex];
                if (cardScaleMenu != null)
                {
                    var resetScale = cardScaleMenu.DropDownItems["overlayScaleReset" + record.CardIndex];
                    if (resetScale != null)
                        resetScale.Enabled = record.Channels.Any(ch => WaveTrace.IsScaled(MultiplierOf(record, ch)));
                }
                card.Text = "第" + record.CardIndex + "卡 (" + (count == 0 ? "已隐藏" : count + "/" + record.Channels.Count) + ")";
            }
        }

        internal Func<StoredRecord, int> ResolveInversions;
        internal event Action<StoredRecord, int, bool> InversionRequested;
        internal Func<StoredRecord, double[]> ResolveMultipliers;
        internal event Action<StoredRecord, int, double> MultiplierRequested;

        bool IsInverted(StoredRecord record, int ch)
        {
            return ResolveInversions != null && (ResolveInversions(record) & (1 << ch)) != 0;
        }

        double MultiplierOf(StoredRecord record, int ch)
        {
            double[] values = ResolveMultipliers != null ? ResolveMultipliers(record) : null;
            return values != null && ch >= 0 && ch < values.Length ? WaveTrace.SanitizeMultiplier(values[ch]) : 1.0;
        }

        void BuildChannelMenu()
        {
            ClearChannelMenu();
            ApplyMenuTheme(channelMenu);
            foreach (var record in records)
            {
                var card = new ToolStripMenuItem("第" + record.CardIndex + "卡")
                {
                    Name = "overlayChannelCard" + record.CardIndex
                };
                channelMenu.Items.Add(card);
                var drop = (ToolStripDropDownMenu)card.DropDown;
                ApplyMenuTheme(drop);
                drop.ShowImageMargin = false;
                drop.ShowCheckMargin = true;
                drop.Closing += KeepChannelMenuOpen;
                var inversions = new ToolStripMenuItem("通道反转（×-1）") { Name = "overlayInvertMenu" + record.CardIndex };
                ApplyMenuTheme(inversions.DropDown);
                var scales = new ToolStripMenuItem("信号倍率") { Name = "overlayScaleMenu" + record.CardIndex };
                ApplyMenuTheme(scales.DropDown);
                foreach (int channelNumber in record.Channels)
                {
                    int ch = channelNumber;
                    var option = new ToolStripMenuItem("CH" + ch)
                    {
                        Name = "overlayCard" + record.CardIndex + "CH" + ch
                    };
                    option.Click += delegate
                    {
                        if (ChannelVisibilityRequested != null)
                            ChannelVisibilityRequested(record, ch, !ChannelDisplayed(record, ch));
                    };
                    card.DropDownItems.Add(option);
                    var invert = new ToolStripMenuItem("反转 CH" + ch + " 曲线（×-1）") {
                        Name = "overlayInvert" + record.CardIndex + "CH" + ch
                    };
                    invert.Click += delegate {
                        if (InversionRequested != null) InversionRequested(record, ch, !IsInverted(record, ch));
                    };
                    inversions.DropDownItems.Add(invert);
                    var chScale = new ToolStripMenuItem("CH" + ch) { Name = "overlayScale" + record.CardIndex + "CH" + ch };
                    ApplyMenuTheme(chScale.DropDown);
                    foreach (double factor in WaveFrame.MultiplierPresets)
                    {
                        double preset = factor;
                        var presetItem = new ToolStripMenuItem(WaveTrace.FormatMultiplier(preset) + (preset == 1.0 ? "（默认）" : ""))
                        {
                            Name = "overlayScale" + record.CardIndex + "CH" + ch + "_" + preset.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                            Tag = preset
                        };
                        presetItem.Click += delegate
                        {
                            if (MultiplierRequested != null) MultiplierRequested(record, ch, preset);
                        };
                        chScale.DropDownItems.Add(presetItem);
                    }
                    chScale.DropDownItems.Add(new ToolStripSeparator());
                    var customItem = new ToolStripMenuItem("自定义倍率…")
                    {
                        Name = "overlayScale" + record.CardIndex + "CH" + ch + "_custom"
                    };
                    customItem.Click += delegate
                    {
                        channelMenu.Close(ToolStripDropDownCloseReason.CloseCalled);
                        double next;
                        if (WaveFrame.PromptCustomMultiplier(FindForm(), "第" + record.CardIndex + "卡 CH" + ch, MultiplierOf(record, ch), out next) &&
                            MultiplierRequested != null)
                            MultiplierRequested(record, ch, next);
                    };
                    chScale.DropDownItems.Add(customItem);
                    scales.DropDownItems.Add(chScale);
                }
                scales.DropDownItems.Add(new ToolStripSeparator());
                var resetScale = new ToolStripMenuItem("重置该卡倍率（×1）") { Name = "overlayScaleReset" + record.CardIndex };
                resetScale.Click += delegate
                {
                    if (MultiplierRequested != null) MultiplierRequested(record, -1, 1.0);
                };
                scales.DropDownItems.Add(resetScale);
                card.DropDownItems.Add(new ToolStripSeparator());
                card.DropDownItems.Add(inversions);
                card.DropDownItems.Add(scales);
                AddBulkOption(card.DropDownItems, "overlayCard" + record.CardIndex + "ShowAll", "全选该卡", record, WaveFrame.ChannelVisibility.All);
                AddBulkOption(card.DropDownItems, "overlayCard" + record.CardIndex + "HideAll", "隐藏该卡", record, WaveFrame.ChannelVisibility.None);
            }
            if (records.Count == 0) return;
            channelMenu.Items.Add(new ToolStripSeparator());
            AddBulkOption(channelMenu.Items, "overlayShowAllChannels", "全部卡显示所有通道", null, WaveFrame.ChannelVisibility.All);
            if (!AllVisibleChannels)
                AddBulkOption(channelMenu.Items, "overlayOnlyChannel", "全部卡仅显示 CH" + channel, null, WaveFrame.ChannelVisibility.Only);
            RefreshChannelMenu();
        }

        internal void InvalidateInversion() { visibilityChanged = true; }

        public void SetRecords(IEnumerable<StoredRecord> items, bool seconds, bool trigger, int axisMode, double? low, double? high, int? ruler)
        {
            var next = items.ToList();
            bool replace = !records.SequenceEqual(next), reset = replace || seconds != time;
            bool changed = reset || trigger != lines || axis != axisMode || globalMin != low || globalMax != high || ruler != referenceIndex || (view != null && view.Theme != UiTheme.Current);
            if (!changed && !visibilityChanged)
                return;
            records = next;
            time = seconds;
            lines = trigger;
            axis = axisMode;
            globalMin = low;
            globalMax = high;
            referenceIndex = ruler;
            if (replace)
            {
                channelMenu.Close();
                ClearChannelMenu();
                peakToPeak.Clear();
            }
            if (replace || visibilityChanged)
                BuildStrip();
            if (visibilityChanged && channelMenu.Visible) RefreshChannelMenu();
            visibilityChanged = false;
            UpdateView(reset);
        }

        public void ReleaseRecords()
        {
            hidden.Clear();
            ReleaseWaveData();
        }

        public void ReleaseWaveData()
        {
            channelMenu.Close();
            ClearChannelMenu();
            visibleChannels = new Dictionary<StoredRecord, int[]>();
            visibilityChanged = false;
            peakToPeak.Clear();
            if (records.Count == 0) return;
            records.Clear();
            menuReference = null;
            view = null;
            ClearStrip();
            ClearImage();
        }

        void ClearStrip(bool keepPicker = false)
        {
            pillTips.RemoveAll();
            for (int i = strip.Controls.Count - 1; i >= 0; i--)
            {
                var child = strip.Controls[i];
                if (child != channelPicker) child.Dispose();
                else if (!keepPicker) strip.Controls.Remove(child);
            }
        }

        string Vpp(double[] data)
        {
            return Vpp(data, 1.0);
        }

        string Vpp(double[] data, double multiplier)
        {
            if (data == null || data.Length == 0) return PlotView.F(double.NaN);
            double rawVpp;
            if (!peakToPeak.TryGetValue(data, out rawVpp))
            {
                double min = data[0], max = min;
                foreach (double value in data)
                {
                    if (value < min) min = value;
                    if (value > max) max = value;
                    if (double.IsNaN(value)) { min = double.NaN; break; }
                }
                rawVpp = max - min;
                peakToPeak.Add(data, rawVpp);
            }
            return PlotView.F(WaveTrace.IsScaled(multiplier) ? rawVpp * WaveTrace.SanitizeMultiplier(multiplier) : rawVpp);
        }

        void BuildStrip()
        {
            strip.SuspendLayout();
            try
            {
                // Keep the menu's anchor alive when changing a checkbox rebuilds the legend.
                ClearStrip(records.Count > 0);
                if (records.Count == 0) return;
                if (channelPicker.Parent == null) strip.Controls.Add(channelPicker);
                pillTips.SetToolTip(channelPicker, "按卡勾选要显示的已采通道，修改同步到该卡的波形图例。");
                var channels = records.SelectMany(r => r.Channels).Distinct().OrderBy(i => i).ToArray();
                if (!channels.Contains(channel)) channel = -1;
                foreach (int c in new[] { -1 }.Concat(channels))
                {
                    int ch = c;
                    var option = new ModernButton
                    {
                        Name = ch < 0 ? "overlayVisibleChannels" : "overlayChannel" + ch,
                        AccessibleName = ch < 0 ? "叠加各卡当前显示的通道" : "仅叠加 CH" + ch,
                        Text = ch < 0 ? "已显示CH" : "CH" + ch,
                        Role = ButtonRole.Toggle,
                        Checked = channel == ch
                    };
                    option.Click += delegate
                    {
                        if (channel == ch) return;
                        channel = ch;
                        BuildStrip();
                        UpdateView(true);
                    };
                    pillTips.SetToolTip(option, ch < 0 ? "叠加各卡已勾选的通道。悬停读取最近曲线的通道，Ctrl+C 复制所有通道读数。" :
                        "仅叠加所选卡已经显示的 CH" + ch + " 曲线。");
                    strip.Controls.Add(option);
                }

                strip.Controls.Add(new Label { Name = "overlayCardsLabel", Text = "叠加卡", TextAlign = ContentAlignment.MiddleRight });
                bool compact = records.Count >= 4;
                foreach (var item in records)
                {
                    var r = item;
                    var shown = ShownChannels(r).ToArray();
                    bool available = shown.Length > 0;
                    string name = "第" + r.CardIndex + "张卡";
                    string detail = name + " · 第" + r.RoundNumber + "轮 · " + r.Model;
                    string shortName = "卡" + r.CardIndex + "·R" + r.RoundNumber;
                    string caption;
                    if (AllVisibleChannels && available)
                    {
                        string channelList = string.Join("、", shown.Select(ch => WaveTrace.ChannelCaption(ch, IsInverted(r, ch), MultiplierOf(r, ch))).ToArray());
                        detail += " · " + channelList + "。卡色区分板卡，线型区分通道。点击切换是否叠加。";
                        caption = shortName + " " + (shown.Length <= 2 ? "CH" + string.Join("/", shown) : shown.Length + "路");
                    }
                    else if (available)
                    {
                        double mult = MultiplierOf(r, channel);
                        string vpp = Vpp(r.Samples[r.Channels.IndexOf(channel)], mult);
                        detail += " · " + WaveTrace.ChannelCaption(channel, IsInverted(r, channel), mult) + " · Vpp " + vpp + " mV。点击切换是否叠加。";
                        caption = compact && channels.Length > 4 ? shortName : compact ? shortName + " " + vpp + "mV" :
                            "第" + r.CardIndex + "卡 · R" + r.RoundNumber + "   Vpp " + vpp + " mV";
                    }
                    else
                    {
                        string reason = AllVisibleChannels || r.Channels.Contains(channel) ? "已隐藏" : "未采集";
                        caption = compact ? shortName + " " + reason : name + " · " + reason;
                        detail += (AllVisibleChannels ? " · 所有通道" : " · CH" + channel) + reason;
                    }
                    bool anyInv = shown.Any(ch => IsInverted(r, ch));
                    bool anyScaled = shown.Any(ch => WaveTrace.IsScaled(MultiplierOf(r, ch)));
                    if (anyInv && anyScaled)
                        caption += shown.Length == 1 ? "(反" + WaveTrace.FormatMultiplier(MultiplierOf(r, shown[0])) + ")" : "(反·倍率)";
                    else if (anyInv) caption += "(反)";
                    else if (anyScaled)
                        caption += shown.Length == 1 ? "(" + WaveTrace.FormatMultiplier(MultiplierOf(r, shown[0])) + ")" : "(倍率)";
                    var pill = new ChannelPillCheckBox
                    {
                        Name = "overlayCard" + r.CardIndex,
                        AccessibleName = "叠加" + name,
                        AutoSize = false,
                        ColorIndex = r.CardIndex - 1,
                        AccessibleDescription = detail,
                        Text = caption,
                        Enabled = available,
                        Checked = available && !hidden.Contains(r.DeviceId)
                    };
                    pill.CheckedChanged += delegate
                    {
                        if (pill.Checked)
                            hidden.Remove(r.DeviceId);
                        else
                            hidden.Add(r.DeviceId);
                        UpdateView(false);
                    };
                    pillTips.SetToolTip(pill, detail);
                    strip.Controls.Add(pill);
                }
                SizeStripItems();
            }
            finally
            {
                strip.ResumeLayout(true);
            }
        }

        void SizeStripItems()
        {
            int height = Math.Max(Px(24), Font.Height + Px(4));
            foreach (Control item in strip.Controls)
            {
                var pill = item as ChannelPillCheckBox;
                int width = pill == null ? Math.Max(Px(46), Rounded.TextWidth(item) + Px(12)) :
                    pill.GetPreferredSize(Size.Empty).Width;
                item.Size = new Size(width, height);
                item.Margin = new Padding(Px(2));
            }
        }

        void UpdateView(bool reset)
        {
            if (reset) EndMiddlePan();
            var selected = records.Where(r => !hidden.Contains(r.DeviceId) && ShownChannels(r).Any()).ToArray();
            var reference = selected.OrderBy(r => time ? r.SampleRateHertz : 0).FirstOrDefault();
            if (reference == null)
            {
                EndMiddlePan();
                down = drag = hover = false;
                if (Capture) Capture = false;
                baselineId = null;
                keyboardIndex = lockedChannel = menuReference = null;
                view = null;
                ClearImage();
                return;
            }

            var v = new PlotView
            {
                Reference = reference,
                ReferenceIndex = referenceIndex,
                TimeAxis = time,
                TriggerLines = lines
            };
            bool wasFull = first == fullFirst && last == fullLast;
            bool newGrid = time && view != null && (view.Reference.SampleRateHertz != reference.SampleRateHertz ||
                view.Reference.PreTriggerPoints != reference.PreTriggerPoints);
            fullFirst = 0;
            fullLast = reference.TotalPoints - 1;
            foreach (var r in selected)
            {
                fullFirst = Math.Min(fullFirst, (int)Math.Floor(v.ToAxis(r, 0)));
                fullLast = Math.Max(fullLast, (int)Math.Ceiling(v.ToAxis(r, r.TotalPoints - 1)));
                foreach (int ch in ShownChannels(r))
                {
                    double mult = MultiplierOf(r, ch);
                    v.Traces.Add(new WaveTrace { Record = r, Data = r.Samples[r.Channels.IndexOf(ch)], Channel = ch,
                        ColorIndex = r.CardIndex - 1, Inverted = IsInverted(r, ch), Multiplier = mult,
                        Label = "第" + r.CardIndex + "卡 · R" + r.RoundNumber + " · " + WaveTrace.ChannelCaption(ch, IsInverted(r, ch), mult) });
                }
            }

            distinctChannels = v.Traces.Select(t => t.Channel).Distinct().OrderBy(ch => ch).ToArray();
            bool multiChannel = distinctChannels.Length > 1;
            foreach (var trace in v.Traces) trace.ChannelStyle = multiChannel ? trace.Channel : 0;
            if (lockedChannel.HasValue && !distinctChannels.Contains(lockedChannel.Value))
                keyboardIndex = lockedChannel = null;

            if (reset || wasFull || view == null || newGrid)
            {
                first = fullFirst;
                last = fullLast;
                keyboardIndex = lockedChannel = null;
            }
            else if (first < fullFirst || last > fullLast)
            {
                int span = Math.Min(last - first, fullLast - fullFirst);
                first = Math.Max(fullFirst, Math.Min(fullLast - span, first));
                last = first + span;
                keyboardIndex = lockedChannel = null;
            }

            v.First = first;
            v.Last = last;
            if (axis == 1)
            {
                v.FixedMin = globalMin;
                v.FixedMax = globalMax;
            }

            if (axis == 2 && v.Traces.Count > 0)
            {
                double max = v.Traces.Max(z => PlotView.Range(z.Record));
                if (max > 0)
                {
                    v.FixedMin = -max;
                    v.FixedMax = max;
                }
            }

            view = v;
            if (baselineId != null && !v.Traces.Any(t => t.Record.DeviceId == baselineId))
                baselineId = null;
            ClearImage();
        }

        void ClearImage()
        {
            if (image != null)
            {
                image.Dispose();
                image = null;
            }

            Invalidate();
        }

        public void ResetView()
        {
            UpdateView(true);
        }

        public void FocusTrigger()
        {
            if (view == null) return;
            int span = PlotView.TriggerSpan(view.Reference);
            Window(view.Reference.PreTriggerPoints - span / 2, span);
        }

        void Window(int start, int span)
        {
            span = Math.Min(fullLast - fullFirst, Math.Max(0, span));
            start = Math.Max(fullFirst, Math.Min(fullLast - span, start));
            if (start == first && start + span == last) return;
            keyboardIndex = lockedChannel = null;
            first = start;
            last = first + span;
            UpdateView(false);
        }

        bool InCanvas(Point local)
        {
            return view != null && ClientRectangle.Contains(local) && local.Y >= strip.Bottom;
        }

        public bool WheelAt(Point screen,int delta)
        {
            Point local=PointToClient(screen);
            if(!InCanvas(local))return false;
            OnMouseWheel(new MouseEventArgs(MouseButtons.None,0,local.X,local.Y,delta));
            return true;
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!InCanvas(e.Location))
                return;
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
            int span = last - first;
            int next = PlotView.WheelSpan(span, fullLast - fullFirst, e.Delta);
            if (next == span) return;
            int anchor = view.Index(Area, e.X);
            Window(anchor - (int)Math.Round((anchor - first) * (double)next / Math.Max(1, span)), next);
            if (middlePanning)
            {
                downX = e.X;
                oldFirst = first;
                oldLast = last;
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (middlePanning) return;
            if (e.Button == MouseButtons.Right)
            {
                menuReference = view != null && Area.Contains(e.Location) ? (int?)view.Index(Area, e.X) : null;
                return;
            }
            if (e.Button == MouseButtons.Middle && InCanvas(e.Location) && !down)
            {
                middlePanning = true;
                downX = e.X;
                oldFirst = first;
                oldLast = last;
                keyboardIndex = lockedChannel = null;
                Capture = true;
                Cursor = Cursors.SizeWE;
                if (hover) { hover = false; Invalidate(); }
                return;
            }
            if (e.Button != MouseButtons.Left || view == null || !Area.Contains(e.Location))
                return;
            Focus();
            hover = true;
            keyboardIndex = lockedChannel = null;
            Capture = true;
            down = true;
            drag = false;
            shift = (ModifierKeys & Keys.Shift) != 0;
            downX = mouseX = e.X;
            mouseY = e.Y;
            oldFirst = first;
            oldLast = last;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (view == null)
                return;
            if (middlePanning)
            {
                int span = oldLast - oldFirst;
                Window(oldFirst - (int)Math.Round((e.X - downX) * (double)span / Area.Width), span);
                return;
            }
            keyboardIndex = lockedChannel = null;
            mouseX = e.X;
            mouseY = e.Y;
            hover = Area.Contains(e.Location);
            if (down && Math.Abs(mouseX - downX) > 5)
                drag = true;
            if (down && drag && !shift)
            {
                int span = oldLast - oldFirst;
                Window(oldFirst - (int)Math.Round((mouseX - downX) * (double)span / Area.Width), span);
            }

            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Middle) { EndMiddlePan(); return; }
            if (e.Button != MouseButtons.Left || middlePanning) return;
            if (down && view != null && shift)
            {
                int a = view.Index(Area, downX), b = view.Index(Area, e.X);
                if (drag) Window(Math.Min(a, b), Math.Abs(a - b));
                else if (Area.Contains(e.Location) && ReferenceChanged != null) ReferenceChanged(a);
            }

            Capture = false;
            down = drag = false;
            Invalidate();
        }

        void EndMiddlePan()
        {
            if (!middlePanning) return;
            middlePanning = false;
            Cursor = Cursors.Default;
            if (Capture) Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) EndMiddlePan();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left)
                ResetView();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (middlePanning) return;
            hover = false;
            keyboardIndex = lockedChannel = null;
            Invalidate();
        }

        internal string ReadValues(int index)
        {
            return FormatReadValues(index, "   ");
        }

        int CurrentIndex { get { return keyboardIndex ?? view.Index(Area, mouseX); } }
        WaveTrace Baseline
        {
            get { return view.Traces.FirstOrDefault(t => t.Record.DeviceId == baselineId) ?? view.Traces.FirstOrDefault(); }
        }

        public bool StepReadout(int step)
        {
            if (!hover || drag || view == null || view.Traces.Count == 0) return false;
            if (!keyboardIndex.HasValue) lockedChannel = NearestChannel(CurrentIndex);
            keyboardIndex = Math.Max(first, Math.Min(last, CurrentIndex + step));
            Invalidate();
            return true;
        }

        public string CopyReadout()
        {
            return hover && !drag && view != null && view.Traces.Count > 0 ? FormatReadValues(CurrentIndex, "\t") : null;
        }

        double? ValueAt(WaveTrace trace, int index)
        {
            double position = view.ToSample(trace.Record, index);
            if (position < 0 || position > trace.Data.Length - 1) return null;
            return trace.Scale * trace.Data[(int)Math.Round(position)];
        }

        string FormatReadValues(int index, string separator)
        {
            return FormatGroups(index, separator, null);
        }

        string FormatGroups(int index, string separator, int? onlyChannel)
        {
            if (view == null) return string.Empty;
            var groups = view.Traces.GroupBy(t => t.Channel).OrderBy(g => g.Key).ToArray();
            bool multiple = groups.Length > 1;
            var lines = new List<string>();
            string heading = "#" + index + separator + view.XLabel(index);
            if (multiple) lines.Add(heading);
            foreach (var group in groups)
            {
                if (onlyChannel.HasValue && onlyChannel.Value != group.Key) continue;
                var baseline = group.FirstOrDefault(t => t.Record.DeviceId == baselineId) ?? group.First();
                double? reference = ValueAt(baseline, index);
                lines.Add((multiple ? "CH" + group.Key : heading) + separator + "基准 卡" + baseline.Record.CardIndex);
                var values = new List<double>();
                bool comparePolarity = view.ReferenceIndex.HasValue && group.Any(trace => trace.Inverted || WaveTrace.IsScaled(trace.Multiplier));
                foreach (var line in group)
                {
                    double? value = ValueAt(line, index);
                    if (!value.HasValue)
                    {
                        lines.Add(line.Label + separator + "—" + separator + "(—)");
                        continue;
                    }
                    double v = value.Value;
                    values.Add(v);
                    string difference = reference.HasValue ? (v - reference.Value).ToString("+0.###;-0.###;0", System.Globalization.CultureInfo.InvariantCulture) : "—";
                    string comparison = "";
                    if (comparePolarity)
                    {
                        double? atA = ValueAt(line, view.ReferenceIndex.Value);
                        comparison = separator + (atA.HasValue ? "A→B ΔV " + PlotView.F(v - atA.Value) + " mV" : "A→B —");
                    }
                    lines.Add(line.Label + separator + PlotView.F(v) + " mV" + comparison + separator + "(" + difference + ")");
                }
                lines.Add("ΔMax-Min" + separator + (values.Count >= 2 ? PlotView.F(values.Max() - values.Min()) + " mV" : "—"));
            }
            return string.Join(separator == "\t" ? Environment.NewLine : "\n", lines.ToArray());
        }

        // For a 40-trace overlay the floating readout follows the nearest channel;
        // copying still includes every selected trace, grouped by channel.
        int? NearestChannel(int index)
        {
            if (!AllVisibleChannels) return null;
            int channelAtMouse = view.Traces[0].Channel;
            double best = double.PositiveInfinity;
            var area = Area;
            foreach (var trace in view.Traces)
            {
                double? value = ValueAt(trace, index);
                if (!value.HasValue) continue;
                double distance = Math.Abs(PlotView.Y(area, value.Value, plotMin, plotMax) - mouseY);
                if (distance < best) { best = distance; channelAtMouse = trace.Channel; }
            }
            return channelAtMouse;
        }

        int? HudChannel(int index)
        {
            return keyboardIndex.HasValue ? lockedChannel : NearestChannel(index);
        }

        Rectangle DrawChannelLegend(Graphics g, Rectangle area, int markerBottom)
        {
            if (distinctChannels.Length < 2) return Rectangle.Empty;
            int pad = Px(5), sampleWidth = Px(32);
            var font = UiTheme.Mono;
            var labelSize = Size.Ceiling(g.MeasureString("CH7", font));
            int cellWidth = sampleWidth + pad + labelSize.Width + pad;
            int rowHeight = labelSize.Height + Px(2);
            // Leave space on the left for a full readout, even when all eight channels are shown.
            int columns = Math.Min(distinctChannels.Length, Math.Max(1, Math.Min(4, (area.Width / 3) / cellWidth)));
            int rows = (distinctChannels.Length + columns - 1) / columns;
            int width = columns * cellWidth + pad, height = rows * rowHeight + 2 * pad;
            var box = new Rectangle(area.Right - pad - width, markerBottom, width, height);
            if (!area.Contains(box)) return Rectangle.Empty;
            var theme = view.Theme;
            Rounded.Box(g, box, Px(4), Color.FromArgb(218, theme.CanvasBack), theme.HudBorder);
            using (var ink = new SolidBrush(theme.TextPrimary))
                for (int i = 0; i < distinctChannels.Length; i++)
                {
                    int ch = distinctChannels[i];
                    int x = box.Left + pad + (i % columns) * cellWidth;
                    int y = box.Top + pad + (i / columns) * rowHeight;
                    var trace = view.Traces.First(t => t.Channel == ch);
                    using (var pen = trace.CreatePen(theme, Px(2)))
                    {
                        pen.Color = theme.TextPrimary;
                        g.DrawLine(pen, x, y + rowHeight / 2, x + sampleWidth, y + rowHeight / 2);
                    }
                    g.DrawString("CH" + ch, font, ink, x + sampleWidth + pad, y);
                }
            return box;
        }

        void DrawCursorMarkers(Graphics g, Rectangle area, int x, int index, int? activeChannel)
        {
            var points = new List<KeyValuePair<float, WaveTrace>>();
            foreach (var trace in view.Traces)
            {
                if (activeChannel.HasValue && trace.Channel != activeChannel.Value) continue;
                var value = ValueAt(trace, index);
                if (!value.HasValue || !(value >= plotMin && value <= plotMax)) continue;
                points.Add(new KeyValuePair<float, WaveTrace>(PlotView.Y(area, value.Value, plotMin, plotMax), trace));
            }
            var state = g.Save();
            g.SetClip(area, System.Drawing.Drawing2D.CombineMode.Intersect);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var outline = new Pen(view.Theme.CanvasBack, Px(1)))
                for (int i = 0; i < points.Count; i++)
                {
                    float y = points[i].Key;
                    int radius = Px(4);
                    // Coincident samples get concentric rims so a later card cannot hide the others.
                    for (int j = i + 1; j < points.Count; j++)
                        if (Math.Abs(points[j].Key - y) < Px(2)) radius += Px(2);
                    var dot = new RectangleF(x - radius, y - radius, radius * 2, radius * 2);
                    using (var ink = new SolidBrush(view.Theme.Channels[points[i].Value.ColorIndex]))
                        g.FillEllipse(ink, dot);
                    g.DrawEllipse(outline, dot);
                }
            g.Restore(state);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width < 2 || ClientSize.Height < 2)
                return;
            if (view == null)
            {
                e.Graphics.Clear(UiTheme.Current.CanvasBack);
                if (records.Count > 0)
                {
                    string message = records.Any(r => ShownChannels(r).Any()) ? "请在上方选择要叠加的卡。" :
                        AllVisibleChannels ? "点击「选通道」勾选要叠加的 CH 通道。" :
                        "当前没有可叠加的 CH" + channel + " 曲线。可在「选通道」中勾选该通道，或切换到其他通道。";
                    TextRenderer.DrawText(e.Graphics, message, Font, Area, UiTheme.Current.TextSecondary,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                }
                return;
            }
            if (image == null)
            {
                image = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(image))
                {
                    g.Clear(view.Theme.CanvasBack);
                    measuredAxisLeft = 0;
                    measuredAxisLeft = view.DrawMeasured(g, Area, UiTheme.Hint, true, out plotMin, out plotMax).Left;
                }
            }

            e.Graphics.DrawImageUnscaled(image, 0, 0);
            var area = Area;
            int hudTop = area.Top + (int)Math.Ceiling(UiTheme.Mono.GetHeight(e.Graphics)) + Px(6);
            var legend = DrawChannelLegend(e.Graphics, area, hudTop);
            if (down && drag && shift)
            {
                using (var b = new SolidBrush(Color.FromArgb(42, view.Theme.Primary)))
                    e.Graphics.FillRectangle(b, Math.Min(downX, mouseX), Area.Top, Math.Abs(mouseX - downX), Area.Height);
            }

            if (!hover || drag)
                return;
            int idx = CurrentIndex;
            int cursorX = (int)Math.Round(view.X(Area, idx));
            using (var pen = new Pen(view.Theme.Crosshair)
            {
                DashStyle = System.Drawing.Drawing2D.DashStyle.Dot
            }

            )
                e.Graphics.DrawLine(pen, cursorX, Area.Top, cursorX, Area.Bottom);
            int? activeChannel = HudChannel(idx);
            DrawCursorMarkers(e.Graphics, area, cursorX, idx, activeChannel);
            var hudBounds = legend.IsEmpty ? area : Rectangle.FromLTRB(area.Left, area.Top, legend.Left - Px(4), area.Bottom);
            PlotView.Hud(e.Graphics, hudBounds, cursorX, hudTop, FormatGroups(idx, "   ", activeChannel), view.Theme);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { pillTips.Dispose(); baselineMenu.Dispose(); channelMenu.Dispose(); channelPicker.Dispose(); }
            if (disposing && image != null)
                image.Dispose();
            base.Dispose(disposing);
        }
    }
}
