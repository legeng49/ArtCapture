using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ArtCapture
{
    sealed partial class MainForm : IMessageFilter
    {
        readonly FlowLayoutPanel compareBar = new FlowLayoutPanel
        {
            Name = "compareBar",
            WrapContents = true
        };
        readonly OverlayWavePanel overlay = new OverlayWavePanel();
        readonly Panel multiReadPanel = new Panel { Name = "multiReadPanel", AutoScroll = true, Visible = false };
        readonly Label multiReadValues = new Label { Name = "multiReadValues", AutoSize = true, UseMnemonic = false, Font = UiTheme.Mono };
        readonly ModernButton copyMultiRead = new ModernButton { Name = "copyMultiRead", Text = "复制", Enabled = false };
        WaveFrame lastReadFrame;
        StoredRecord lastReadRecord;
        int lastReadIndex;
        int multiReadColumns = 1;
        readonly Label delta = new Label
        {
            AutoSize = false,
            AutoEllipsis = true,
            Height = 22,
            Visible = false,
            Font = UiTheme.Mono,
            Margin = new Padding(5, 4, 3, 0)
        };
        ModernButton themeButton, openDirectory, detailsButton, batchButton;
        Panel detailsPanel;
        bool detailsOpen, overlayMode, timeAxis;
        bool linkZoom = true, linkCursor = true, triggerLines = true;
        bool linkCardEditsPreference;
        int axisMode;
        int? referenceA;
        static readonly string[] Axes =
        {
            "自适应",
            "五卡统一",
            "板卡量程"
        };
        string lastExportDirectory = "";
        const string SettingsKey = @"Software\ArtCapture";
        bool PreferencesEnabled
        {
            get
            {
                return string.IsNullOrEmpty(session.Request.ReportPath) &&
                    Environment.GetEnvironmentVariable("ARTCAPTURE_NO_PREFS") != "1" &&
                    Environment.GetEnvironmentVariable("ARTCAPTURE_SHELL_REPORT") == null &&
                    Environment.GetEnvironmentVariable("ARTCAPTURE_EXPORT_DIR") == null &&
                    Environment.GetEnvironmentVariable("ARTCAPTURE_PNG_EXPORT_PATH") == null;
            }
        }

        static int ReadOption(RegistryKey key, string name, int fallback, int maximum)
        {
            var value = key.GetValue(name);
            return value is int && (int)value >= 0 && (int)value <= maximum ? (int)value : fallback;
        }

        void LoadViewPreferences()
        {
            var theme = ThemeMode.Light;
            if (PreferencesEnabled)
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(SettingsKey))
                        if (key != null)
                        {
                            theme = ReadOption(key, "DarkTheme", 0, 1) == 1 ? ThemeMode.Dark : ThemeMode.Light;
                            axisMode = ReadOption(key, "VerticalAxis", 0, Axes.Length - 1);
                            timeAxis = ReadOption(key, "RelativeTime", 0, 1) == 1;
                            triggerLines = ReadOption(key, "TriggerLines", 1, 1) == 1;
                            linkCardEditsPreference = ReadOption(key, "LinkCardEdits", 0, 1) == 1;
                            int sidebarWidth = ReadOption(key, "SidebarWidth", 0, 440);
                            if (sidebarWidth >= 316) manualSidebarWidth = sidebarWidth;
                            lastExportDirectory = key.GetValue("ExportDirectory") as string ?? "";
                        }
                }
                catch (System.Security.SecurityException) { }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            if (UiTheme.Current.IsDark != (theme == ThemeMode.Dark)) UiTheme.Select(theme);
        }

        void SavePreference(string name, object value)
        {
            if (!PreferencesEnabled) return;
            try
            {
                if (value == null)
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(SettingsKey, true))
                        if (key != null) key.DeleteValue(name, false);
                }
                else Registry.SetValue(@"HKEY_CURRENT_USER\" + SettingsKey, name, value);
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }

        void AddCompareDivider()
        {
            compareBar.Controls.Add(new Panel {
                Name = "compareDivider" + compareBar.Controls.Count,
                Width = 1, Height = Px(18), Margin = new Padding(Px(2), Px(6), Px(2), 0)
            });
        }
        ModernButton Command(string text, Action action)
        {
            var b = new ModernButton
            {
                Text = text,
                AutoSize = false,
                Width = TextRenderer.MeasureText(text, Font).Width + Px(18),
                Height = Px(30),
                Margin = new Padding(2, 2, 2, 2)
            };
            b.Click += delegate
            {
                action();
            };
            return b;
        }

        void CompareAction(string name, Func<string> caption, Func<bool> state, Action click)
        {
            var b = new ModernButton
            {
                Name = name,
                Text = caption(),
                Font = compareBar.Font,
                Height = Px(26),
                Margin = new Padding(2, 2, 2, 2),
                Role = state == null ? ButtonRole.Secondary : ButtonRole.Toggle,
                DimWhenOff = name == "linkZoom" || name == "linkCursor" || name == "triggerLines",
                Checked = state != null && state()
            };
            b.Width = TextRenderer.MeasureText(b.Text, b.Font, Size.Empty, TextFormatFlags.NoPadding).Width + Px(10);
            b.Click += delegate
            {
                click();
                b.Text = caption();
                b.Checked = state != null && state();
                b.Width = TextRenderer.MeasureText(b.Text, b.Font, Size.Empty, TextFormatFlags.NoPadding).Width + Px(10);
                b.Invalidate();
                LayoutWorkBody();
            };
            compareBar.Controls.Add(b);
        }

        // Route the wheel under the pointer even when a settings editor still owns keyboard focus.
        public bool PreFilterMessage(ref Message message)
        {
            return RouteWheel(ref message, false);
        }

        internal bool RouteWheel(ref Message message, bool forwardScroll)
        {
            const int MouseWheel = 0x020A;
            if (message.Msg != MouseWheel || Form.ActiveForm != this || !Enabled || ThemedComboBox.HasOpenList(this)) return false;
            var destination = Control.FromChildHandle(message.HWnd);
            if (destination == null || destination.FindForm() != this) return false;
            int wheel = (short)(message.WParam.ToInt64() >> 16);
            long xy = message.LParam.ToInt64();
            var screen = new Point((short)xy, (short)(xy >> 16));
            if (!ClientRectangle.Contains(PointToClient(screen))) return false;
            Control hit = this;
            for (;;)
            {
                var child = hit.GetChildAtPoint(hit.PointToClient(screen), GetChildAtPointSkip.Invisible);
                if (child == null || child == hit) break;
                hit = child;
            }
            var combo = hit as ThemedComboBox;
            var analysisPlot = hit as AnalysisPlot;
            if (analysisPlot != null) { analysisPlot.WheelAt(screen, wheel); return true; }
            if (combo != null)
            {
                combo.AdjustByWheel(wheel);
                return true;
            }
            if (overlay.Visible && overlay.WheelAt(screen, wheel)) return true;
            if (plotScroll.Visible && plotScroll.RectangleToScreen(plotScroll.ClientRectangle).Contains(screen))
                foreach (var frame in waveFrames.Values)
                    if (frame.Visible && frame.WheelAt(screen, wheel)) return true;

            if (forwardScroll)
                for (Control c = hit; c != null; c = c.Parent)
                {
                    var panel = c as ScrollableControl;
                    if (panel == null || !panel.AutoScroll || !panel.VerticalScroll.Visible) continue;
                    SendMessage(panel.Handle, MouseWheel, message.WParam, message.LParam);
                    return true;
                }
            return false;
        }

        readonly Dictionary<string, int> deviceInversions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        sealed class PreviewPolarity { internal int Mask; }
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<StoredRecord, PreviewPolarity> offlineInversions =
            new System.Runtime.CompilerServices.ConditionalWeakTable<StoredRecord, PreviewPolarity>();

        // Signal multipliers are intentionally kept in memory only so every launch starts at 1x.
        readonly Dictionary<string, double[]> deviceMultipliers = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
        sealed class PreviewMultipliers { internal readonly double[] Values = WaveFrame.CreateDefaultMultipliers(); }
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<StoredRecord, PreviewMultipliers> offlineMultipliers =
            new System.Runtime.CompilerServices.ConditionalWeakTable<StoredRecord, PreviewMultipliers>();

        int DeviceInversions(string deviceId)
        {
            int mask;
            return deviceId != null && deviceInversions.TryGetValue(deviceId, out mask) ? mask : 0;
        }

        int RecordInversions(StoredRecord record)
        {
            PreviewPolarity value;
            if (offlineRecords == null) return DeviceInversions(record.DeviceId);
            return offlineInversions.TryGetValue(record, out value) ? value.Mask : 0;
        }

        double[] DeviceMultipliers(string deviceId)
        {
            double[] values;
            return deviceId != null && deviceMultipliers.TryGetValue(deviceId, out values) ? values : null;
        }

        double[] RecordMultipliers(StoredRecord record)
        {
            PreviewMultipliers value;
            if (record == null) return null;
            if (offlineRecords == null) return DeviceMultipliers(record.DeviceId);
            return offlineMultipliers.TryGetValue(record, out value) ? value.Values : null;
        }

        double RecordMultiplier(StoredRecord record, int channel)
        {
            double[] values = RecordMultipliers(record);
            return values != null && channel >= 0 && channel < values.Length ? WaveTrace.SanitizeMultiplier(values[channel]) : 1.0;
        }

        void SetRecordInversions(WaveFrame frame, int mask)
        {
            var record = frame.ShownRecord;
            if (record == null) return;
            if (offlineRecords == null) deviceInversions[record.DeviceId] = mask;
            else offlineInversions.GetValue(record, item => new PreviewPolarity()).Mask = mask;
            frame.SetInvertedChannels(mask);
            overlay.InvalidateInversion();
            UpdateComparison();
            if (referenceA.HasValue && frame.IsReadoutSource)
                SetDeltaText("卡" + record.CardIndex + " A→B  " + frame.Difference(referenceA.Value, frame.ReadoutIndex));
            if (frame.IsReadoutSource) ShowMultiReadValues(frame, frame.ReadoutIndex);
        }

        void SetRecordMultipliers(WaveFrame frame, double[] multipliers)
        {
            var record = frame.ShownRecord;
            if (record == null) return;
            double[] target;
            if (offlineRecords == null)
            {
                if (string.IsNullOrEmpty(record.DeviceId))
                {
                    frame.SetChannelMultipliers(multipliers);
                    return;
                }
                if (!deviceMultipliers.TryGetValue(record.DeviceId, out target))
                    deviceMultipliers[record.DeviceId] = target = WaveFrame.CreateDefaultMultipliers();
            }
            else
            {
                target = offlineMultipliers.GetValue(record, item => new PreviewMultipliers()).Values;
            }
            for (int i = 0; i < target.Length; i++)
                target[i] = multipliers != null && i < multipliers.Length ? WaveTrace.SanitizeMultiplier(multipliers[i]) : 1.0;
            frame.SetChannelMultipliers(target);
            overlay.InvalidateInversion();
            UpdateComparison();
            if (referenceA.HasValue && frame.IsReadoutSource)
                SetDeltaText("卡" + record.CardIndex + " A→B  " + frame.Difference(referenceA.Value, frame.ReadoutIndex));
            if (frame.IsReadoutSource) ShowMultiReadValues(frame, frame.ReadoutIndex);
        }

        void BuildCompare()
        {
            compareBar.Font=UiTheme.ToolSmall;
            compareBar.Paint+=delegate(object sender,PaintEventArgs e){using(var p=new Pen(UiTheme.Current.Divider))e.Graphics.DrawLine(p,0,compareBar.Height-1,compareBar.Width,compareBar.Height-1);};
            overlay.ResolveInversions = RecordInversions;
            overlay.InversionRequested += delegate(StoredRecord record, int channel, bool inverted)
            {
                WaveFrame frame;
                if (!waveFrames.TryGetValue(record.DeviceId, out frame) || frame.ShownRecord != record) return;
                int mask = inverted ? frame.InvertedMask | (1 << channel) : frame.InvertedMask & ~(1 << channel);
                SetRecordInversions(frame, mask);
            };
            overlay.ResolveMultipliers = RecordMultipliers;
            overlay.MultiplierRequested += delegate(StoredRecord record, int channel, double multiplier)
            {
                WaveFrame frame;
                if (!waveFrames.TryGetValue(record.DeviceId, out frame) || frame.ShownRecord != record) return;
                if (channel < 0)
                {
                    SetRecordMultipliers(frame, null);
                    return;
                }
                double[] next = frame.CopyMultipliers();
                if (channel < next.Length) next[channel] = WaveTrace.SanitizeMultiplier(multiplier);
                SetRecordMultipliers(frame, next);
            };
            overlay.ReferenceChanged += delegate(int? index) { SetReference(index); };
            overlay.ChannelVisibilityRequested += delegate(StoredRecord record, int channel, bool visible)
            {
                WaveFrame frame;
                if (!waveFrames.TryGetValue(record.DeviceId, out frame) || frame.ShownRecord != record) return;
                frame.ApplyVisibility(channel, WaveFrame.ChannelVisibility.Match, visible);
                UpdateComparison();
            };
            overlay.BulkVisibilityRequested += delegate(StoredRecord record, int channel, WaveFrame.ChannelVisibility action)
            {
                foreach (var frame in OrderedFrames())
                    if (record == null || frame.ShownRecord == record)
                        frame.ApplyVisibility(channel, action, true);
                UpdateComparison();
            };
            CompareAction("compareView", () => overlayMode ? "纵向对照" : "叠加对比", () => overlayMode, delegate
            {
                overlayMode = !overlayMode;
                toolbarTips.SetToolTip(compareBar, overlayMode ? "联动缩放、联动光标仅在纵向对照模式生效" : "");
                foreach (string id in new[] { "linkZoom", "linkCursor" })
                {
                    var button = compareBar.Controls[id];
                    button.Enabled = !overlayMode;
                    toolbarTips.SetToolTip(button, overlayMode ? "仅在纵向对照模式生效" : "");
                }
                UpdateComparison();
            });
            AddCompareDivider();
            CompareAction("linkZoom", () => "联动缩放", () => linkZoom, delegate
            {
                linkZoom = !linkZoom;
            });
            CompareAction("linkCursor", () => "联动光标", () => linkCursor, delegate
            {
                linkCursor = !linkCursor;
                foreach (var f in waveFrames.Values)
                    f.SetLinkedCursor(null);
            });
            AddCompareDivider();
            CompareAction("verticalAxis", () => "纵轴:" + Axes[axisMode], null, delegate
            {
                axisMode = (axisMode + 1) % 3;
                SavePreference("VerticalAxis", axisMode);
                UpdateComparison();
            });
            CompareAction("triggerLines", () => "触发线", () => triggerLines, delegate
            {
                triggerLines = !triggerLines;
                SavePreference("TriggerLines", triggerLines ? 1 : 0);
                UpdateComparison();
            });
            CompareAction("xAxis", () => timeAxis ? "X:时间" : "X:采样点", () => timeAxis, delegate
            {
                timeAxis = !timeAxis;
                SavePreference("RelativeTime", timeAxis ? 1 : 0);
                UpdateComparison();
            });
            AddCompareDivider();
            CompareAction("focusTrigger", () => "聚焦触发", null, FocusTrigger);
            toolbarTips.SetToolTip(compareBar.Controls["focusTrigger"], "在每张卡的触发点附近放大波形 (Ctrl+T)");
            CompareAction("resetViews", () => "全部复位", null, ResetViews);
            CompareAction("exportPng", () => "导出PNG", null, delegate
            {
                ExportPng(null);
            });
            compareBar.Controls.Add(delta);
            CompareAction("openAnalysis", () => "数据分析", null, delegate { OpenAnalysis(null); });
            workspace.Controls.Add(compareBar);
            workspace.Controls.Add(overlay);
            multiReadPanel.Controls.Add(multiReadValues);
            multiReadPanel.Controls.Add(copyMultiRead);
            copyMultiRead.BringToFront();
            copyMultiRead.Click += delegate { CopyPanelReadout(Clipboard.SetText); };
            multiReadValues.Location = new Point(Px(5), Px(2));
            multiReadValues.Text = "单击波形，在同一采样点读取各通道。";
            workspace.Controls.Add(multiReadPanel);
            Application.AddMessageFilter(this);
            UiTheme.ThemeChanged += Recolor;
            Disposed += delegate
            {
                Application.RemoveMessageFilter(this);
                UiTheme.ThemeChanged -= Recolor;
            };
        }

        void Recolor()
        {
            UiTheme.Apply(this);
            RefreshSamplingSummary();
            foreach (CardRow row in rows) row.UpdateIdentityInk();
            var t = UiTheme.Current;
            themeButton.Text = t.IsDark ? "浅色主题" : "深色主题";
            if (banner != null)
            {
                banner.BackColor = session.Simulated ? t.InfoSoft : detectionIssues.Count > 0 || session.Cards.Any(c=>c.DiscoveryIssue != null) ? t.WarningSoft :
                    session.Cards.Count > 0 ? t.SuccessSoft : session.Scope != null && session.Scope.LibraryLoaded ? t.InfoSoft : t.WarningSoft;
                bannerTitle.ForeColor = t.TextPrimary;
            }

            foreach (var f in waveFrames.Values)
                f.Redraw();
            UpdateComparison();
        }

        void BindFrame(WaveFrame frame)
        {
            frame.ResolveInversions = RecordInversions;
            frame.InversionsChanged += SetRecordInversions;
            frame.ResolveMultipliers = RecordMultipliers;
            frame.MultipliersChanged += SetRecordMultipliers;
            frame.AnalysisRequested += OpenAnalysis;
            frame.EnhancedOverlay = true;
            frame.ViewRangeChanged += delegate (WaveFrame source, int a, int b)
            {
                if (linkZoom)
                    foreach (var f in waveFrames.Values)
                        if (f != source)
                            f.ChangeRange(a, b, false);
                UpdateComparison();
            };
            frame.ReferenceChanged += delegate (WaveFrame source, int? a)
            {
                SetReference(a,source);
            };
            frame.CursorSynced += delegate (WaveFrame source, int? index)
            {
                if (multiReadPanel.Visible) ShowMultiReadValues(source, index);
                if (linkCursor)
                    foreach (var f in waveFrames.Values)
                        if (f != source)
                            f.SetLinkedCursor(index);
                int? localA = source.ReferenceA;
                if (localA.HasValue && index.HasValue)
                    SetDeltaText("卡" + source.ShownRecord.CardIndex + " A→B  " + source.Difference(localA.Value, index.Value));
                else
                    SetDeltaText(referenceA.HasValue ? "A  #" + referenceA : "");
            };
            frame.LegendChanged += delegate
            {
                UpdateComparison();
            };
            frame.PngRequested += ExportPng;
            frame.ReadChannelsChanged += delegate { LayoutWorkBody(); };
            frame.VisibilityRequested += delegate(int channel, WaveFrame.ChannelVisibility action, bool visible)
            {
                foreach (var target in OrderedFrames())
                    target.ApplyVisibility(channel, action, visible);
                UpdateComparison();
            };
        }

        AnalysisView analysis;
        void OpenAnalysis(WaveFrame source)
        {
            if (analysis != null || AcquisitionSettingsLocked) return;
            var tracks = new System.Collections.Generic.List<AnalysisTrace>();
            AnalysisTrace initial = null;
            foreach (var f in waveFrames.Values.Where(v => v.ShownRecord != null).OrderBy(v => v.ShownRecord.CardIndex))
                foreach (int ch in f.ShownRecord.Channels)
                {
                    var t = new AnalysisTrace { Record = f.ShownRecord, Channel = ch, ViewFirst = f.First, ViewLast = f.Last };
                    t.ApplyTransformForAnalysis(f.IsInverted(ch), f.ChannelMultiplier(ch));
                    tracks.Add(t);
                    if (f == source && ch == f.AnalysisChannel) initial = t;
                }
            if (tracks.Count == 0) return;
            analysis = new AnalysisView(tracks, initial ?? tracks.FirstOrDefault(t => source != null && t.Record == source.ShownRecord) ?? tracks[0], RememberAcquisition);
            analysis.CloseRequested += CloseAnalysis;
            workspace.Controls.Add(analysis);
            analysis.BringToFront();
            LayoutWorkBody();
            analysis.Recalculate();
        }

        void CloseAnalysis()
        {
            if (analysis == null) return;
            var previous = analysis;
            analysis = null;
            previous.Dispose();
            LayoutWorkBody();
        }

        int LayoutMultiRead(int x, int width, int bottom, bool show)
        {
            int count = show ? waveFrames.Values.Where(f => expanded == null || expanded == f)
                .Select(f => f.ReadChannels().Length).DefaultIfEmpty(0).Max() : 0;
            multiReadPanel.Visible = count > 1;
            if (count < 2)
            {
                lastReadFrame = null;
                lastReadRecord = null;
                copyMultiRead.Enabled = false;
                return 0;
            }
            string longest = referenceA.HasValue ? "CH7 -10000.000 mV  ΔV -20000.000 mV" : "CH7 -10000.000 mV";
            Size cell = TextRenderer.MeasureText(longest + "    ", multiReadValues.Font);
            multiReadColumns = count > 4 ? 2 : Math.Max(1, width / Math.Max(1, cell.Width + Px(4)));
            int height = Math.Max(Px(22), cell.Height + Px(2)) + ((count + multiReadColumns - 1) / multiReadColumns) * cell.Height + Px(6);
            multiReadPanel.SetBounds(x, bottom - height, width, height);
            copyMultiRead.SetBounds(width - Px(54), 0, Px(50), Math.Max(Px(22), cell.Height));
            var source = waveFrames.Values.FirstOrDefault(f => (expanded == null || expanded == f) && f.IsReadoutSource);
            ShowMultiReadValues(source, source == null ? (int?)null : source.ReadoutIndex);
            return height;
        }

        void ShowMultiReadValues(WaveFrame source, int? sample)
        {
            if (source == null || !sample.HasValue || source.ShownRecord == null)
            {
                bool valid = lastReadFrame != null && !lastReadFrame.IsDisposed && lastReadFrame.ShownRecord == lastReadRecord;
                copyMultiRead.Enabled = valid;
                if (!valid) { lastReadFrame = null; lastReadRecord = null; }
                multiReadValues.Text = valid ? "上次读点  卡" + lastReadRecord.CardIndex + "  #" + lastReadIndex + "，可复制。"
                    : "单击波形，在同一采样点读取各通道。";
                return;
            }
            int index = sample.Value;
            lastReadFrame = source;
            lastReadRecord = source.ShownRecord;
            lastReadIndex = index;
            copyMultiRead.Enabled = true;
            var text = new System.Text.StringBuilder();
            text.Append("卡").Append(source.ShownRecord.CardIndex).Append(" · 第").Append(source.ShownRecord.RoundNumber)
                .Append("轮  #").Append(index).Append("  ").Append(PlotView.Time(source.CursorSeconds(index)));
            var channels = source.ReadChannels();
            bool compact = channels.Length > 4;
            if (compact) text.Append("  (mV)");
            var entries = new List<string>(channels.Length);
            int? reference = source.ReferenceA;
            foreach (int channel in channels)
            {
                double value = source.SampleAt(channel, index);
                string units = compact ? "" : " mV";
                string entry = source.ChannelCaption(channel) + " " + WaveFrame.FormatMv(value) + units;
                if (reference.HasValue)
                    entry += "  ΔV " + WaveFrame.FormatMv(value - source.SampleAt(channel, reference.Value)) + units;
                entries.Add(entry);
            }
            if (compact)
            {
                int rowsPerColumn = (entries.Count + 1) / 2;
                int columnWidth = entries.Take(rowsPerColumn).Max(value => value.Length) + 3;
                for (int row = 0; row < rowsPerColumn; row++)
                {
                    text.AppendLine();
                    if (row + rowsPerColumn < entries.Count)
                        text.Append(entries[row].PadRight(columnWidth)).Append(entries[row + rowsPerColumn]);
                    else text.Append(entries[row]);
                }
            }
            else
            {
                for (int i = 0; i < entries.Count; i++)
                    text.Append(i % multiReadColumns == 0 ? Environment.NewLine : "    ").Append(entries[i]);
            }
            multiReadValues.Text = text.ToString();
        }

        int CompareBarHeight(int width)
        {
            return Math.Max(Px(30), compareBar.GetPreferredSize(new Size(width, 0)).Height);
        }

        void FitCompareDividers(int width)
        {
            int available = width - compareBar.Padding.Horizontal;
            int used = 0;
            Control divider = null;
            compareBar.SuspendLayout();
            try
            {
                foreach (Control item in compareBar.Controls)
                {
                    if (item.Name.StartsWith("compareDivider", StringComparison.Ordinal))
                    {
                        divider = item;
                        continue;
                    }
                    if (!item.Visible) continue;
                    int itemWidth = item.Width + item.Margin.Horizontal;
                    if (divider != null)
                    {
                        int lineWidth = divider.Width + divider.Margin.Horizontal;
                        // Keep a rule only when the preceding button, rule and next button fit together.
                        bool sameRow = used > 0 && used + lineWidth + itemWidth <= available;
                        divider.Visible = sameRow;
                        if (sameRow) used += lineWidth;
                        divider = null;
                    }
                    if (used + itemWidth > available) used = 0;
                    used += itemWidth;
                }
                if (divider != null) divider.Visible = false;
            }
            finally { compareBar.ResumeLayout(); }
        }

        bool FitDeltaWidth(int width)
        {
            if (!delta.Visible) return false;
            int desired = Math.Max(1, Math.Min(width - delta.Margin.Horizontal,
                TextRenderer.MeasureText(delta.Text, delta.Font).Width + Px(4)));
            if (delta.Width == desired) return false;
            delta.Width = desired;
            return true;
        }

        void SetDeltaText(string text)
        {
            if (delta.Text == text) return;
            delta.Text = text;
            int width = compareBar.ClientSize.Width;
            if (FitDeltaWidth(width) && compareBar.Height != CompareBarHeight(width)) LayoutWorkBody();
        }

        void SetReference(int? a, WaveFrame source=null)
        {
            if (a.HasValue && source == null)
            {
                source = OrderedFrames().FirstOrDefault();
                if (source == null) a = null;
            }
            referenceA = a;
            delta.Visible = a.HasValue;
            delta.Text = a.HasValue ? "A  #" + a : "";
            foreach (var f in waveFrames.Values)
            {
                f.SetReferenceSample(a);
            }

            if (overlayMode) UpdateComparison();
            LayoutWorkBody();
        }

        void ResetViews()
        {
            SetReference(null);
            foreach (var f in waveFrames.Values)
            {
                var record = f.ShownRecord;
                if (record == null) continue;
                f.ChangeRange(0, record.TotalPoints - 1, false);
                f.SetLinkedCursor(null);
            }

            overlay.ResetView();
            UpdateComparison();
        }

        void FocusTrigger()
        {
            foreach (var frame in OrderedFrames())
            {
                var record = frame.ShownRecord;
                if (record == null || record.TotalPoints <= 0) continue;
                int span = PlotView.TriggerSpan(record);
                int first = Math.Max(0, Math.Min(record.TotalPoints - 1 - span, record.PreTriggerPoints - span / 2));
                frame.ChangeRange(first, first + span, false);
            }
            if (overlayMode) overlay.FocusTrigger();
            UpdateComparison();
        }

        string VerticalReadoutTsv(int index)
        {
            var rows = OrderedFrames().Where(f => f.ShownRecord != null).SelectMany(f => f.ReadoutRows(index));
            return "卡号\t轮次\t采样点序号\t通道\t电压(mV)" + Environment.NewLine + string.Join(Environment.NewLine, rows);
        }

        void CopyPanelReadout(Action<string> writeClipboard)
        {
            if (!copyMultiRead.Enabled || lastReadFrame == null || lastReadFrame.IsDisposed || lastReadFrame.ShownRecord != lastReadRecord) return;
            WriteReadout(VerticalReadoutTsv(lastReadIndex), writeClipboard);
        }

        void WriteReadout(string text, Action<string> writeClipboard)
        {
            try { writeClipboard(text); }
            catch (System.Runtime.InteropServices.ExternalException) { actionNote.Text = "剪贴板忙，请再试一次。"; }
        }

        List<WaveFrame> OrderedFrames()
        {
            if (offlineRecords != null) return offlineRecords.Where(r => waveFrames.ContainsKey(r.DeviceId)).Select(r => waveFrames[r.DeviceId]).ToList();
            return session.Cards.Where(c => waveFrames.ContainsKey(c.DeviceId)).Select(c => waveFrames[c.DeviceId]).ToList();
        }

        bool HandleReadoutKey(Keys key, Action<string> writeClipboard)
        {
            bool copy = key == (Keys.Control | Keys.C);
            bool left = key == Keys.Left || key == (Keys.Shift | Keys.Left);
            bool right = key == Keys.Right || key == (Keys.Shift | Keys.Right);
            if (!copy && !left && !right) return false;
            for (Control focus = ActiveControl; focus != null; )
            {
                if (focus is TextBoxBase || focus is ComboBox || focus is UpDownBase) return false;
                var container = focus as ContainerControl;
                focus = container == null ? null : container.ActiveControl;
            }
            int step = (left ? -1 : 1) * ((key & Keys.Shift) != 0 ? 10 : 1);
            string text;
            if (overlayMode)
            {
                if (!copy) return overlay.StepReadout(step);
                text = overlay.CopyReadout();
                if (text == null) return false;
            }
            else
            {
                var frames = OrderedFrames();
                var source = frames.FirstOrDefault(f => f.Visible && f.IsReadoutSource);
                if (source == null) return false;
                if (!copy) { source.StepReadout(step); return true; }
                text = VerticalReadoutTsv(source.ReadoutIndex);
            }
            WriteReadout(text, writeClipboard);
            return true;
        }

        void UpdateComparison()
        {
            double? low = null, high = null;
            var frames = OrderedFrames();
            foreach (var f in frames)
            {
                double l, h;
                if (f.LocalBounds(out l, out h))
                {
                    low = low.HasValue ? Math.Min(low.Value, l) : l;
                    high = high.HasValue ? Math.Max(high.Value, h) : h;
                }
            }

            foreach (var f in frames)
            {
                var r = f.ShownRecord;
                if (r == null)
                    continue;
                double range = PlotView.Range(r);
                double? min = axisMode == 2 && range > 0 ? (double? )-range : axisMode == 1 ? low : null;
                double? max = axisMode == 2 && range > 0 ? (double? )range : axisMode == 1 ? high : null;
                if (f.TimeAxis == timeAxis && f.TriggerLines == triggerLines && f.AxisMin == min && f.AxisMax == max)
                    continue;
                f.TimeAxis = timeAxis;
                f.TriggerLines = triggerLines;
                f.AxisMin = min;
                f.AxisMax = max;
                f.Redraw();
            }

            if (!overlayMode && plotHost.Visible) SetStatsDensity(frames.Where(f => f.Visible).ToList());
            if (overlayMode)
            {
                var withRecords = frames.Where(f => f.ShownRecord != null).ToList();
                overlay.SetVisibleChannels(withRecords.ToDictionary(f => f.ShownRecord, f => f.DisplayedChannels()));
                overlay.SetRecords(withRecords.Select(f => f.ShownRecord), timeAxis, triggerLines, axisMode, low, high, referenceA);
            }
        }

        void RememberDirectory(string dir)
        {
            SetExportDirectory(dir, true);
        }

        void SetExportDirectory(string dir, bool remember)
        {
            lastExportDirectory = Path.GetFullPath(dir);
            sessionExportDirectoryChosen = true;
            openDirectory.Visible = true;
            openDirectory.BringToFront();
            LayoutStatusButtons(Px(8), detailsButton.Top);
            if (remember) SavePreference("ExportDirectory", lastExportDirectory);
        }

        void ExportPng(WaveFrame single)
        {
            if (IsDisposed || Disposing || closingAfterCleanup || System.Threading.Volatile.Read(ref activeExports) > 0 || waveFrames.Count == 0)
                return;
            bool combined = single == null && overlayMode;
            var views = single != null ? new List<PlotView>
            {
                single.Snapshot()
            }

            : combined ? new List<PlotView>
            {
                overlay.Snapshot()
            }

            : OrderedFrames().Select(f => f.Snapshot()).ToList();
            if (views.Any(v => v == null) || !views.Any(v => v.Traces.Count > 0))
            {
                actionNote.Text = "请选择要导出的波形。";
                return;
            }

            int round = views.SelectMany(v => v.Traces).Max(z => z.Record.RoundNumber);
            string caption = "多卡纵向对比";
            if (combined)
            {
                int[] channels = views[0].Traces.Select(trace => trace.Channel).Distinct().ToArray();
                caption = channels.Length == 1 ? "同通道CH" + channels[0] + "叠加" : "多通道叠加";
            }
            string name = single != null ? FramePrefix(single.ShownRecord) + "_波形" : caption + "_第" + round + "轮_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string path = Environment.GetEnvironmentVariable("ARTCAPTURE_PNG_EXPORT_PATH");
            if (string.IsNullOrWhiteSpace(path))
            {
                using (var dialog = new SaveFileDialog
                {
                    Filter = "PNG 图像 (*.png)|*.png",
                    DefaultExt = "png",
                    FileName = name + ".png",
                    InitialDirectory = Directory.Exists(lastExportDirectory) ? lastExportDirectory : string.Empty
                }

                )
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                        return;
                    path = dialog.FileName;
                }
            }

            string mode = string.Join(" / ", views.SelectMany(v => v.Traces).Select(z => z.Record.ModeName).Distinct().ToArray());
            string axis = "纵轴 " + Axes[axisMode] + " · " + (timeAxis ? "相对时间" : "采样点");
            System.Threading.Interlocked.Increment(ref activeExports);
            UpdateActionButtons();
            Task.Run(delegate
            {
                string error = null;
                try
                {
                    WavePngExport.Write(path, views, single != null, combined, mode, axis);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }

                bool cleaned = false;
                bool dispatched = DispatchToForm(delegate
                {
                    try
                    {
                        if (IsDisposed || Disposing || closingAfterCleanup) return;
                        if (error != null)
                            actionNote.Text = "PNG 导出失败：" + error;
                        else
                        {
                            RememberDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                            actionNote.Text = "已导出 " + path;
                        }
                    }
                    finally
                    {
                        cleaned = true;
                        System.Threading.Interlocked.Decrement(ref activeExports);
                        if (!IsDisposed && !Disposing)
                        {
                            if (!closingAfterCleanup) UpdateActionButtons();
                            FinishDeferredClose();
                        }
                    }
                });
                if (!dispatched && !cleaned) System.Threading.Interlocked.Decrement(ref activeExports);
            });
        }
    }
}
