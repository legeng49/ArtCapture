using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed partial class MainForm
    {
        Button fullscreenButton;
        Rectangle previousBounds;
        FormWindowState previousState;
        readonly Panel sidebarDivider = new Panel { Name = "sidebarDivider", Cursor = Cursors.VSplit, AccessibleName = "调整设置栏宽度" };
        int? manualSidebarWidth;
        int dividerGrab;
        bool draggingDivider, hoveringDivider;

        int ClampSidebarWidth(int requested, int workspaceWidth)
        {
            int maximum = Math.Min(Px(440), workspaceWidth - Px(5) - Px(460));
            return Math.Max(Px(316), Math.Min(requested, maximum));
        }

        void InstallSidebarDivider()
        {
            workspace.Controls.Add(sidebarDivider);
            toolbarTips.SetToolTip(sidebarDivider, "拖动调整设置栏宽度，双击恢复默认");
            sidebarDivider.Paint += delegate(object sender, PaintEventArgs e)
            {
                bool active = hoveringDivider || draggingDivider;
                int center = sidebarDivider.Width / 2;
                Color ink = active ? UiTheme.Current.Primary : UiTheme.Current.Divider;
                using (var pen = new Pen(ink))
                    e.Graphics.DrawLine(pen, center, 0, center, sidebarDivider.Height);
                if (active)
                {
                    int size = Px(4);
                    using (var brush = new SolidBrush(ink))
                        for (int dot = -1; dot <= 1; dot++)
                            e.Graphics.FillEllipse(brush, center - size / 2,
                                sidebarDivider.Height / 2 + dot * Px(7) - size / 2, size, size);
                }
            };
            sidebarDivider.MouseEnter += delegate { hoveringDivider = true; sidebarDivider.Invalidate(); };
            sidebarDivider.MouseLeave += delegate { hoveringDivider = false; sidebarDivider.Invalidate(); };
            sidebarDivider.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || e.Clicks > 1) return;
                dividerGrab = e.X;
                draggingDivider = true;
                sidebarDivider.Capture = true;
                sidebarDivider.BringToFront();
                sidebarDivider.Invalidate();
            };
            sidebarDivider.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (!draggingDivider) return;
                int width = sidebarDivider.Left + e.X - dividerGrab - workScroll.Left;
                sidebarDivider.Left = workScroll.Left + ClampSidebarWidth(width, workspace.ClientSize.Width - 2 * workScroll.Left);
            };
            sidebarDivider.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                if (!draggingDivider || e.Button != MouseButtons.Left) return;
                int width = sidebarDivider.Left - workScroll.Left;
                if (width != workScroll.Width)
                {
                    manualSidebarWidth = (int)Math.Round(width * 96.0 / DeviceDpi);
                    SavePreference("SidebarWidth", manualSidebarWidth.Value);
                }
                sidebarDivider.Capture = false;
            };
            sidebarDivider.MouseCaptureChanged += delegate
            {
                if (sidebarDivider.Capture) return;
                draggingDivider = false;
                sidebarDivider.Invalidate();
                LayoutWorkBody();
            };
            sidebarDivider.MouseDoubleClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                manualSidebarWidth = null;
                SavePreference("SidebarWidth", null);
                LayoutWorkBody();
            };
        }

        void ToggleFullscreen()
        {
            if (FormBorderStyle == FormBorderStyle.None)
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                Bounds = previousBounds;
                WindowState = previousState;
                fullscreenButton.Text = "全屏 F11";
            }
            else
            {
                Rectangle screen = Screen.FromControl(this).Bounds;
                previousState = WindowState;
                previousBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                WindowState = FormWindowState.Normal;
                FormBorderStyle = FormBorderStyle.None;
                Bounds = screen;
                fullscreenButton.Text = "退出全屏";
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F1) { ShowTutorialDialog(); return true; }
            if (keyData == Keys.F6 && softTriggerButton.Enabled) { softTriggerButton.PerformClick(); return true; }
            if (keyData == Keys.Escape && draggedCard != null) { CancelCardDrag(); return true; }
            if (analysis != null)
            {
                if ((keyData == Keys.Left || keyData == Keys.Right) && analysis.TimePlot.ContainsFocus &&
                    analysis.TimePlot.Step(keyData == Keys.Left ? -1 : 1)) return true;
                if (keyData == Keys.Escape) { CloseAnalysis(); return true; }
                if (keyData == (Keys.Control | Keys.O)) { OpenCsv(); return true; }
                if (keyData == Keys.F5 && startButton.Enabled) { startButton.PerformClick(); return true; }
                if (keyData == Keys.F11) { ToggleFullscreen(); return true; }
                return base.ProcessCmdKey(ref msg,keyData);
            }
            if (keyData == (Keys.Control | Keys.T) && waveFrames.Count > 0) { FocusTrigger(); return true; }
            if (HandleReadoutKey(keyData, Clipboard.SetText)) return true;
            if (keyData == (Keys.Control | Keys.O)) { OpenCsv(); return true; }
            if (keyData == (Keys.Control | Keys.Shift | Keys.S)) { QuickSave(); return true; }
            if (keyData == (Keys.Control | Keys.Shift | Keys.L) && linkCardEdits.Enabled)
            {
                if (linkCardEdits.Visible) linkCardEdits.PerformClick();
                else ToggleLinkedCardEdits();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Shift | Keys.Y) && syncCards.Enabled)
            {
                if (syncCards.Visible) syncCards.PerformClick();
                else SyncFirstCardSettings();
                return true;
            }
            if (keyData == Keys.F11 || (keyData == Keys.Escape && FormBorderStyle == FormBorderStyle.None))
            {
                ToggleFullscreen();
                return true;
            }
            if(keyData==Keys.F5 && startButton.Enabled){startButton.PerformClick();return true;}
            if(keyData==(Keys.Control|Keys.S) && saveButton.Enabled){saveButton.PerformClick();return true;}
            if(keyData==(Keys.Control|Keys.P) && waveFrames.Count>0){ExportPng(null);return true;}
            if(keyData==(Keys.Control|Keys.D0)){ResetViews();return true;}
            if(keyData==(Keys.Control|Keys.B) && settingsButton.Enabled){settingsButton.PerformClick();return true;}
            if(keyData==Keys.Escape && expanded!=null){expanded=null;LayoutWorkBody();return true;}
            return base.ProcessCmdKey(ref msg,keyData);
        }

        protected override void OnResizeBegin(EventArgs e)
        {
            CancelCardDrag();
            StopCardAnimation();
            base.OnResizeBegin(e);
            foreach (WaveFrame frame in waveFrames.Values) frame.SetResizing(true);
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            foreach (WaveFrame frame in waveFrames.Values) frame.SetResizing(false);
        }

        int Px(int logical)
        {
            return (logical * DeviceDpi + 48) / 96;
        }

        // Keep each label attached to its editor when a row wraps in the sidebar.
        static void AddField(FlowLayoutPanel row, params Control[] controls)
        {
            FlowLayoutPanel pair = new FlowLayoutPanel {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false, Margin = new Padding(0, 0, 2, 2)
            };
            pair.Controls.AddRange(controls);
            row.Controls.Add(pair);
        }

        static int FlowHeight(FlowLayoutPanel flow, int width)
        {
            return flow.GetPreferredSize(new Size(width, 0)).Height + 2;
        }

        void EditSettingsFull()
        {
            editingSettingsFull = true;
            LayoutWorkBody();
            workScroll.AutoScrollPosition = Point.Empty;
        }

        void ReturnToWaveSettings()
        {
            editingSettingsFull = false;
            showSidebar = false;
            LayoutWorkBody();
        }

        void LayoutWorkBody()
        {
            if (arranging || workspace == null || plotHost == null || workspace.ClientSize.Width <= 12) return;
            arranging = true;
            try
            {
                int pad = Px(3);
                int width = Math.Max(1, workspace.ClientSize.Width - 2 * pad);
                int height = Math.Max(1, workspace.ClientSize.Height - 2 * pad);
                if (analysis != null)
                {
                    editSettingsButton.Visible = false;
                    LayoutStatusButtons(Px(8), detailsButton.Top);
                    foreach (Control c in new Control[]{workScroll,sidebarDivider,plotScroll,overlay,compareBar,multiReadPanel,detailsPanel})
                        if (c != null) c.Visible = false;
                    return;
                }
                if(detailsPanel!=null){
                    height -= LayoutDetails(pad, width, height);
                }
                bool results = waveFrames.Count > 0;
                bool sidebar = !results || (showSidebar ?? (width >= Px(1220) || (width >= Px(920) && height >= Px(790))));
                if (editingSettingsFull) sidebar = true;
                if (offlineRecords != null) sidebar = false;
                bool plots = !editingSettingsFull && results && (!sidebar || width >= Px(790));
                int sidebarWidth = manualSidebarWidth.HasValue ? Px(manualSidebarWidth.Value) :
                    Math.Min(Px(346), Math.Max(Px(326), width / 5));
                sidebarWidth = ClampSidebarWidth(sidebarWidth, width);
                int left = plots ? (sidebar ? sidebarWidth : 0) : width;
                sidebarDivider.Visible = sidebar && plots;
                if (sidebarDivider.Visible && !draggingDivider)
                    sidebarDivider.SetBounds(pad + left, pad, Px(5), height);
                settingsButton.Enabled = results;
                settingsButton.Text = !results ? "采集设置" : sidebar ? (plots ? "收起设置" : "查看波形") : "展开设置";
                if (offlineRecords != null) settingsButton.Text = "返回采集";
                bool editAvailable = plots && offlineRecords == null;
                editSettingsButton.Visible = editAvailable;
                editSettingsButton.Enabled = editAvailable;
                LayoutStatusButtons(Px(8), detailsButton.Top);
                returnToWavesButton.Visible = editingSettingsFull && offlineRecords == null;
                workScroll.Visible = sidebar;
                plotScroll.Visible = plots && !overlayMode;
                overlay.Visible=plots && overlayMode;compareBar.Visible=plots;
                if (!plots || overlayMode) multiReadPanel.Visible = false;
                if (sidebar)
                {
                    workScroll.SetBounds(pad, pad, left, height);
                    LayoutSettings(Math.Max(1, left - SystemInformation.VerticalScrollBarWidth - 2));
                }
                if (plots)
                {
                    int x = sidebar ? left + sidebarDivider.Width : 0;
                    int rightWidth=width-x;
                    FitDeltaWidth(rightWidth);
                    FitCompareDividers(rightWidth);
                    int barHeight = CompareBarHeight(rightWidth);
                    compareBar.SetBounds(pad+x,pad,rightWidth,barHeight);
                    int readHeight = LayoutMultiRead(pad+x, rightWidth, pad+height, !overlayMode);
                    plotScroll.SetBounds(pad+x,pad+barHeight,rightWidth,Math.Max(1,height-barHeight-readHeight));
                    overlay.Bounds=plotScroll.Bounds;
                    if(!overlayMode)LayoutPlots(rightWidth,plotScroll.Height);
                }
            }
            finally { arranging = false; }
        }

        void LayoutSettings(int width)
        {
            int gap = Px(5);
            int inner = Math.Max(1, width - 2 * gap);
            workScroll.Font = width < Px(520) ? UiTheme.Sidebar : UiTheme.Body;
            banner.Width = width;
            int inset = banner.Padding.Left;
            int textWidth = Math.Max(1, width - banner.Padding.Horizontal);
            bannerTitle.Location = new Point(inset, banner.Padding.Top);
            int titleBottom = bannerTitle.Bottom;
            Control more = banner.Controls["deviceMore"];
            if (more != null)
            {
                int buttonWidth = TextRenderer.MeasureText(more.Text, more.Font).Width + Px(12);
                more.SetBounds(width - inset - buttonWidth, bannerTitle.Top, buttonWidth, Px(24));
                // Long device names and the details button may share a narrow sidebar.
                if (more.Left < bannerTitle.Right + gap) more.Top = bannerTitle.Bottom + 1;
                titleBottom = Math.Max(titleBottom, more.Bottom);
                controlBoardLabel.Visible = false;
            }
            int boardWidth = controlBoardLabel.PreferredWidth;
            bool boardBesideTitle = session.Simulated && bannerTitle.Right + gap + boardWidth <= width - inset;
            bannerBody.SetBounds(inset, titleBottom + Px(2), textWidth, bannerBody.GetPreferredSize(new Size(textWidth, 0)).Height);
            if (boardBesideTitle)
                controlBoardLabel.SetBounds(bannerTitle.Right + gap, bannerTitle.Top + (bannerTitle.Height - controlBoardLabel.PreferredHeight) / 2,
                    boardWidth, controlBoardLabel.PreferredHeight);
            else
                controlBoardLabel.SetBounds(inset, bannerBody.Bottom + 1, textWidth, controlBoardLabel.GetPreferredSize(new Size(textWidth, 0)).Height);
            banner.Height = (boardBesideTitle || !controlBoardLabel.Visible ? bannerBody.Bottom : controlBoardLabel.Bottom) + banner.Padding.Bottom;
            if (editingSettingsFull && offlineRecords == null)
            {
                int widthNeeded = TextRenderer.MeasureText(returnToWavesButton.Text, returnToWavesButton.Font).Width + Px(16);
                returnToWavesButton.SetBounds(inset, banner.Height, widthNeeded, Px(27));
                banner.Height = returnToWavesButton.Bottom + banner.Padding.Bottom;
            }
            bool hasPlots = waveFrames.Count > 0 && !editingSettingsFull;
            banner.Top = 0;
            bool sidebar = width < Px(520);
            bool compactHint = sidebar && (plotScroll.Visible || overlay.Visible);
            modeHint.Font = UiTheme.Hint;
            limitLabel.Font=UiTheme.Hint;
            int hintWidth = compactHint ? Math.Min(width, Math.Max(inner, modeHint.PreferredWidth)) : inner;
            modeHint.SetBounds(Math.Min(gap, width - hintWidth), hasPlots ? gap : banner.Bottom + gap, hintWidth,
                modeHint.GetPreferredSize(new Size(hintWidth, 0)).Height + 2);
            commonPanel.Dock = DockStyle.None;
            commonPanel.SetBounds(0, modeHint.Bottom + gap, width, commonPanel.Height);
            channels.SetFlowBreak(channelBoxes[3], inner < Px(480));
            channels.SetBounds(gap, Math.Max(Px(28), UiTheme.Heading.Height + Px(6)), inner, FlowHeight(channels, inner));
            var fields = numbers.Controls.Cast<FlowLayoutPanel>().ToList();
            int rateWidth = Px(sidebar ? 126 : 110);
            int unitWidth = Px(58);
            int combined = rateWidth + Px(2) + unitWidth;
            sampleRateUnit.Width = unitWidth;
            totalDurationBox.Parent.Height = sampleRate.Height;
            int labelWidth = Math.Min(fields.Max(pair => pair.Controls[0].PreferredSize.Width) + Px(6),
                Math.Max(1, inner - combined - Px(4)));
            foreach (var pair in fields)
            {
                var label = (Label)pair.Controls[0];
                var input = pair.Controls[1];
                label.AutoSize = false;
                label.Anchor = AnchorStyles.Left;
                label.TextAlign = ContentAlignment.MiddleLeft;
                int captionWidth = sidebar ? labelWidth : label.GetPreferredSize(Size.Empty).Width;
                label.Size = new Size(captionWidth, Math.Max(sampleRate.Height, label.GetPreferredSize(new Size(captionWidth, 0)).Height));
                label.Margin = new Padding(0, 0, Px(3), 0);
                input.Anchor = AnchorStyles.Left;
                input.Width = input == sampleRate ? rateWidth : sidebar ? combined : input == triggerWait ? Px(60) : Px(95);
                input.Margin = new Padding(0, 0, input == sampleRate ? Px(2) : 0, 0);
                pair.Margin = new Padding(0, 0, sidebar ? 0 : Px(8), Px(2));
                numbers.SetFlowBreak(pair, sidebar && pair != fields.Last());
            }
            numbers.SetBounds(gap, channels.Bottom + 2, inner, FlowHeight(numbers, inner));
            limitLabel.SetBounds(gap, numbers.Bottom + 2, inner, limitLabel.GetPreferredSize(new Size(inner, 0)).Height + 2);
            commonPanel.Height = limitLabel.Bottom + gap;

            cardsPanel.Dock = DockStyle.None;
            cardsPanel.SetBounds(0, commonPanel.Bottom + gap, width, cardsPanel.Height);
            int rowWidth = Math.Max(1, width - cardsPanel.Padding.Horizontal - cardFlow.Padding.Horizontal);
            if (emptyHint != null) emptyHint.Width = Math.Max(1, rowWidth - emptyHint.Margin.Horizontal);
            if (openButton != null)
            {
                Control bar = openButton.Parent;
                Control resource = bar.Controls["dmcResourceBorder"];
                int remaining = rowWidth - bar.Margin.Horizontal - openButton.Width - batchButton.Width -
                    openButton.Margin.Horizontal - resource.Margin.Horizontal;
                resource.Width = Math.Max(Px(42), Math.Min(Px(84), remaining));
            }
            foreach (CardRow row in rows) row.FitWidth(rowWidth);
            int rowsHeight = cardFlow.Padding.Vertical;
            foreach (Control item in cardFlow.Controls)
                rowsHeight += item.Height + item.Margin.Vertical;
            cardsPanel.Height = rowsHeight + cardsPanel.Padding.Vertical;
            if (hasPlots) banner.Top = cardsPanel.Bottom + gap;
            workBody.Size = new Size(width, (hasPlots ? banner.Bottom : cardsPanel.Bottom) + gap);
        }

        void LayoutPlots(int width, int height)
        {
            List<WaveFrame> frames = new List<WaveFrame>();
            foreach (WaveFrame frame in OrderedFrames())
            {
                frame.Visible = expanded == null || expanded == frame;
                frame.SetExpanded(expanded == frame);
                if (expanded == null || expanded == frame) frames.Add(frame);
            }
            int count = frames.Count;
            if (count == 0) return;
            int gap = Px(4);
            int gaps = (count - 1) * gap;
            int minimumCanvas = Px(ClientSize.Width < Px(800) ? 96 : 65);
            int minRow = frames.Max(f => f.MinimumRowHeight(width - 2 * gap, minimumCanvas));
            if (count * minRow + gaps > height)
            {
                width -= SystemInformation.VerticalScrollBarWidth;
                minRow = frames.Max(f => f.MinimumRowHeight(width - 2 * gap, minimumCanvas));
            }
            int contentHeight = Math.Max(height, count * minRow + gaps);
            plotHost.Size = new Size(width, contentHeight);
            int availableHeight = contentHeight - gaps;
            for (int i = 0; i < count; i++)
            {
                int start = i * availableHeight / count;
                int end = (i + 1) * availableHeight / count;
                frames[i].SetBounds(gap, i * gap + start, width - 2 * gap, end - start);
            }
            SetStatsDensity(frames);
        }

        void SetStatsDensity(List<WaveFrame> frames)
        {
            bool multi = expanded == null && frames.Count > 1;
            bool compact = multi && frames.Any(f => !f.CanFitFullStats);
            // The narrow header moves its tools to a second row. Keep the overview
            // compact even when that move leaves enough space to spell out a title.
            bool shortTitles = multi && frames.Any(f => f.ClientSize.Width < Px(650) || !f.CanFitFullCaption);
            foreach (WaveFrame frame in frames)
            {
                frame.CompactStats = compact;
                frame.CompactCaption = shortTitles;
            }
        }
    }
}
