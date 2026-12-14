using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed class TutorialStep
    {
        public string Title;
        public string Body;
        public string Hint;
        public Func<MainForm, Rectangle> ResolveTarget;
        public Action<MainForm> Prepare;
    }

    sealed class SpotlightOverlayForm : Form
    {
        Rectangle holeRect;
        Region currentRegion;

        public SpotlightOverlayForm()
        {
            Name = "TutorialSpotlightOverlay";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(12, 18, 32);
            Opacity = 0.62;
            DoubleBuffered = true;
        }

        int Px(int value) { return (value * DeviceDpi + 48) / 96; }

        public void UpdateSpotlight(Rectangle overlayBounds, Rectangle targetScreenRect)
        {
            if (IsDisposed) return;
            if (Bounds != overlayBounds) Bounds = overlayBounds;

            Rectangle local = Rectangle.Empty;
            if (!targetScreenRect.IsEmpty && targetScreenRect.Width > 0 && targetScreenRect.Height > 0)
            {
                local = new Rectangle(
                    targetScreenRect.X - overlayBounds.X,
                    targetScreenRect.Y - overlayBounds.Y,
                    targetScreenRect.Width,
                    targetScreenRect.Height);
                local.Inflate(Px(6), Px(5));
                local = Rectangle.Intersect(local, new Rectangle(Px(2), Px(2), Math.Max(1, Width - Px(4)), Math.Max(1, Height - Px(4))));
            }
            holeRect = local;

            var nextRegion = new Region(new Rectangle(0, 0, Math.Max(1, Width), Math.Max(1, Height)));
            if (!holeRect.IsEmpty && holeRect.Width > 2 && holeRect.Height > 2)
            {
                using (var holePath = CreateRoundedRect(holeRect, Px(8)))
                    nextRegion.Exclude(holePath);
            }
            Region previous = currentRegion;
            currentRegion = nextRegion;
            Region = nextRegion;
            if (previous != null) previous.Dispose();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (holeRect.IsEmpty || holeRect.Width <= 2 || holeRect.Height <= 2) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle outer = holeRect;
            outer.Inflate(Px(2), Px(2));
            using (var path = CreateRoundedRect(outer, Px(10)))
            using (var pen = new Pen(Color.FromArgb(96, 165, 250), Math.Max(2f, Px(3))))
            {
                e.Graphics.DrawPath(pen, path);
            }
        }

        static GraphicsPath CreateRoundedRect(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Max(2, Math.Min(radius * 2, Math.Min(rect.Width, rect.Height)));
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && currentRegion != null)
            {
                Region = null;
                currentRegion.Dispose();
                currentRegion = null;
            }
            base.Dispose(disposing);
        }
    }

    sealed class TutorialDialog : Form
    {
        readonly MainForm ownerForm;
        readonly SpotlightOverlayForm overlay;
        readonly TutorialStep[] steps;
        readonly Label badgeLabel = new Label { AutoSize = true, Name = "tutorialStepBadge" };
        readonly Label titleLabel = new Label { AutoSize = false, Name = "tutorialHeading" };
        readonly Label bodyLabel = new Label { AutoSize = false, Name = "tutorialBody" };
        readonly Label hintLabel = new Label { AutoSize = false, Name = "tutorialHint" };
        readonly Panel dotsPanel = new Panel { Name = "tutorialDots" };
        readonly ModernButton skipButton = new ModernButton { Name = "tutorialSkip", Text = "跳过引导" };
        readonly ModernButton prevButton = new ModernButton { Name = "tutorialPrev", Text = "上一步" };
        readonly ModernButton nextButton = new ModernButton { Name = "tutorialNext", Text = "下一步", Role = ButtonRole.Primary };
        int currentIndex;
        bool closing;

        int Px(int value) { return (value * DeviceDpi + 48) / 96; }

        public TutorialDialog(MainForm owner)
        {
            ownerForm = owner;
            steps = BuildSteps();
            overlay = new SpotlightOverlayForm();

            Name = "TutorialDialog";
            Text = "ArtCapture 新手引导";
            Font = UiTheme.Body;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            KeyPreview = true;
            DoubleBuffered = true;
            ClientSize = new Size(Px(390), Px(264));

            BuildControls();

            overlay.MouseDown += delegate
            {
                if (!IsDisposed) Activate();
            };

            UiTheme.ThemeChanged += ApplyCurrentTheme;
            if (ownerForm != null)
            {
                ownerForm.LocationChanged += OnOwnerMovedOrResized;
                ownerForm.SizeChanged += OnOwnerMovedOrResized;
            }

            ApplyCurrentTheme();
        }

        void BuildControls()
        {
            badgeLabel.Font = UiTheme.ToolSmall;
            titleLabel.Font = UiTheme.Heading;
            bodyLabel.Font = UiTheme.Body;
            hintLabel.Font = UiTheme.ToolSmall;

            skipButton.Role = ButtonRole.Ghost;
            skipButton.Click += delegate { CloseTour(); };
            prevButton.Click += delegate { if (currentIndex > 0) SelectStep(currentIndex - 1); };
            nextButton.Click += delegate
            {
                if (currentIndex < steps.Length - 1) SelectStep(currentIndex + 1);
                else CloseTour();
            };

            dotsPanel.Paint += PaintDots;
            dotsPanel.MouseClick += OnDotsClick;
            dotsPanel.Cursor = Cursors.Hand;

            Controls.AddRange(new Control[]
            {
                badgeLabel, skipButton, titleLabel, bodyLabel, hintLabel, dotsPanel, prevButton, nextButton
            });
            LayoutCard();
        }

        void LayoutCard()
        {
            int pad = Px(16), w = ClientSize.Width, inner = w - pad * 2;
            badgeLabel.Location = new Point(pad, Px(14));
            skipButton.SetBounds(w - pad - Px(76), Px(10), Px(76), Px(24));
            titleLabel.SetBounds(pad, Px(38), inner, Px(24));
            bodyLabel.SetBounds(pad, Px(66), inner, Px(102));
            hintLabel.SetBounds(pad, Px(172), inner, Px(36));

            int footerY = ClientSize.Height - Px(42);
            int nextW = Px(88), prevW = Px(74), gap = Px(8);
            nextButton.SetBounds(w - pad - nextW, footerY, nextW, Px(30));
            prevButton.SetBounds(nextButton.Left - gap - prevW, footerY, prevW, Px(30));
            dotsPanel.SetBounds(pad, footerY + Px(6), Math.Max(Px(60), prevButton.Left - pad - gap), Px(18));
        }

        int DotStepWidth()
        {
            int count = Math.Max(1, steps.Length);
            int avail = Math.Max(Px(40), dotsPanel.Width - Px(6));
            return Math.Max(Px(9), Math.Min(Px(15), avail / count));
        }

        void PaintDots(object sender, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int stepW = DotStepWidth();
            int r = stepW >= Px(13) ? Px(4) : Px(3);
            int cy = dotsPanel.Height / 2;
            int activeW = Math.Max(r * 2 + Px(2), Math.Min(Px(13), stepW - Px(2)));
            for (int i = 0; i < steps.Length; i++)
            {
                bool active = i == currentIndex;
                int x = i * stepW + Px(1);
                int w = active ? activeW : r * 2;
                Color fill = active ? UiTheme.Current.Primary : UiTheme.Current.Border;
                using (var b = new SolidBrush(fill))
                    e.Graphics.FillEllipse(b, x, cy - r, w, r * 2);
            }
        }

        void OnDotsClick(object sender, MouseEventArgs e)
        {
            int stepW = Math.Max(1, DotStepWidth());
            int idx = e.X / stepW;
            if (idx >= 0 && idx < steps.Length) SelectStep(idx);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(UiTheme.Current.Primary, Math.Max(1.5f, Px(2))))
                e.Graphics.DrawRectangle(pen, 1, 1, Width - 2, Height - 2);
        }

        internal int StepCount { get { return steps.Length; } }
        internal int CurrentStepIndex { get { return currentIndex; } }

        internal void StartTour()
        {
            if (ownerForm == null || ownerForm.IsDisposed) return;
            overlay.Show(ownerForm);
            Show(overlay);
            SelectStep(0);
        }

        internal void SelectStep(int index)
        {
            if (closing || IsDisposed || index < 0 || index >= steps.Length) return;
            currentIndex = index;
            TutorialStep step = steps[index];

            if (ownerForm != null && !ownerForm.IsDisposed && step.Prepare != null)
                step.Prepare(ownerForm);

            badgeLabel.Text = "新手引导  ·  第 " + (index + 1) + " / " + steps.Length + " 步";
            titleLabel.Text = step.Title;
            bodyLabel.Text = step.Body;
            hintLabel.Text = step.Hint ?? "";

            prevButton.Enabled = index > 0;
            nextButton.Text = index == steps.Length - 1 ? "完成引导" : "下一步";
            dotsPanel.Invalidate();

            SyncSpotlightAndCardPosition();
        }

        void OnOwnerMovedOrResized(object sender, EventArgs e)
        {
            if (!closing && !IsDisposed && Visible)
                SyncSpotlightAndCardPosition();
        }

        void SyncSpotlightAndCardPosition()
        {
            if (ownerForm == null || ownerForm.IsDisposed || overlay.IsDisposed) return;
            Rectangle clientScreen = ownerForm.RectangleToScreen(ownerForm.ClientRectangle);
            if (clientScreen.Width < 10 || clientScreen.Height < 10) return;

            TutorialStep step = steps[currentIndex];
            Rectangle target = step.ResolveTarget != null ? step.ResolveTarget(ownerForm) : Rectangle.Empty;
            overlay.UpdateSpotlight(clientScreen, target);

            Rectangle workArea = Screen.FromControl(ownerForm).WorkingArea;
            Point cardPos = ComputeCardLocation(clientScreen, target, workArea);
            Location = cardPos;
            Invalidate();
        }

        Point ComputeCardLocation(Rectangle container, Rectangle target, Rectangle workArea)
        {
            int margin = Px(14);
            int x, y;
            if (target.IsEmpty)
            {
                x = container.Left + (container.Width - Width) / 2;
                y = container.Top + (container.Height - Height) / 2;
            }
            else if (target.Bottom + margin + Height <= container.Bottom + Px(20))
            {
                // Prefer below target (ideal for top toolbar controls)
                x = target.Left + (target.Width - Width) / 2;
                y = target.Bottom + margin;
            }
            else if (target.Right + margin + Width <= container.Right)
            {
                // Right of target (ideal for left settings pane)
                x = target.Right + margin;
                y = target.Top + Math.Max(0, (target.Height - Height) / 3);
            }
            else if (target.Left - margin - Width >= container.Left)
            {
                // Left of target (ideal for right wave pane or right-edge buttons)
                x = target.Left - margin - Width;
                y = target.Top + Math.Max(0, (target.Height - Height) / 3);
            }
            else
            {
                // Fallback above target
                x = target.Left + (target.Width - Width) / 2;
                y = target.Top - margin - Height;
            }

            x = Math.Max(workArea.Left + Px(8), Math.Min(x, workArea.Right - Width - Px(8)));
            y = Math.Max(workArea.Top + Px(8), Math.Min(y, workArea.Bottom - Height - Px(8)));
            return new Point(x, y);
        }

        void ApplyCurrentTheme()
        {
            if (IsDisposed) return;
            UiTheme.Apply(this);
            BackColor = UiTheme.Current.SurfaceBack;
            badgeLabel.ForeColor = UiTheme.Current.Primary;
            titleLabel.ForeColor = UiTheme.Current.TextPrimary;
            bodyLabel.ForeColor = UiTheme.Current.TextPrimary;
            hintLabel.ForeColor = UiTheme.Current.TextSecondary;
            dotsPanel.BackColor = UiTheme.Current.SurfaceBack;
            dotsPanel.Invalidate();
            Invalidate();
        }

        internal void CloseTour()
        {
            if (closing) return;
            closing = true;
            if (!IsDisposed && !Disposing)
            {
                Owner = null;
                Close();
            }
            if (overlay != null && !overlay.IsDisposed && !overlay.Disposing)
            {
                overlay.Close();
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Left && currentIndex > 0) { SelectStep(currentIndex - 1); return true; }
            if (keyData == Keys.Right)
            {
                if (currentIndex < steps.Length - 1) SelectStep(currentIndex + 1);
                else CloseTour();
                return true;
            }
            if (keyData == Keys.Escape) { CloseTour(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                closing = true;
                UiTheme.ThemeChanged -= ApplyCurrentTheme;
                if (ownerForm != null)
                {
                    ownerForm.LocationChanged -= OnOwnerMovedOrResized;
                    ownerForm.SizeChanged -= OnOwnerMovedOrResized;
                }
                Owner = null;
                if (overlay != null && !overlay.IsDisposed && !overlay.Disposing) overlay.Dispose();
            }
            base.Dispose(disposing);
        }

        static TutorialStep[] BuildSteps()
        {
            return new[]
            {
                new TutorialStep
                {
                    Title = "选择采集模式",
                    Body = "在此切换三种工作架构：\n• 全部开始，各卡独立触发：多卡各自等触发，先到先读回；\n• 单卡采集：仅启动右侧选中的一张卡；\n• 主卡外触发同步：主卡触发后通过 PXI 背板同步其余从卡。",
                    Hint = "提示：多卡相位对齐实验请选择“主卡外触发同步”。",
                    ResolveTarget = delegate(MainForm f) { return f.GetTutorialControlBounds("mode"); }
                },
                new TutorialStep
                {
                    Title = "指定目标卡 / 主卡",
                    Body = "当选择“单卡采集”或“主卡外触发同步”时，在此指定生效的板卡或主卡。\n在“各卡独立触发”模式下，本轮将对左侧所有勾选“参与采集”的卡同时生效。",
                    Hint = "提示：可在“查看设备详情”中核对每张卡对应的物理槽位。",
                    ResolveTarget = delegate(MainForm f) { return f.GetTutorialControlBounds("target"); }
                },
                new TutorialStep
                {
                    Title = "公共设置 · 通道选择与方案预设",
                    Body = "在此勾选参与采集的通道（CH0～CH7），或点击右上角“1/4/8通道”快捷切换；“方案”按钮可保存或一键载入常用参数模板。\n这些公共通道设置对本轮所有参与卡统一生效。",
                    Hint = "提示：硬件按 1/4/8 通道规则成组采集，快捷按钮可一键合规切换。",
                    Prepare = delegate(MainForm f) { f.EnsureTutorialSettingsVisible(); },
                    ResolveTarget = delegate(MainForm f) { return f.GetTutorialControlBounds("commonChannels"); }
                },
                new TutorialStep
                {
                    Title = "公共设置 · 采样率、点数与预触发",
                    Body = "设置所有参与卡共享的时基参数：\n• 采样频率（MS/s）与每通道总点数 N 决定采集窗长；\n• 预触发点数 P 保留触发前的波形；触发等待时长控制超时秒数。",
                    Hint = "提示：采样窗长 = N / 采样频率，需保证 P < N。",
                    Prepare = delegate(MainForm f) { f.EnsureTutorialSettingsVisible(); },
                    ResolveTarget = delegate(MainForm f) { return f.GetTutorialControlBounds("commonNumbers"); }
                },
                new TutorialStep
                {
                    Title = "多卡参数联动与一键同步",
                    Body = "• 联动同改（Ctrl+Shift+L）：开启后，修改任意一张卡的量程或触发设置时，自动实时同步到其余兼容卡；\n• 同步第1卡参数到全部（Ctrl+Shift+Y）：手动将第1卡配置一键复制到所有兼容卡。",
                    Hint = "提示：需要每张卡独立触发参数时，请关闭“联动同改”。",
                    Prepare = delegate(MainForm f) { f.EnsureTutorialSettingsVisible(); },
                    ResolveTarget = delegate(MainForm f) { return f.GetTutorialControlBounds("cardSyncTools"); }
                },
                new TutorialStep
                {
                    Title = "单卡设置 · 排序、参与开关与型号",
                    Body = "每张采集卡都有独立的设置行（当前以第 1 张卡为例）：\n• 左侧“⋮⋮”手柄可上下拖动调整卡序；\n• “参与采集”勾选控制本轮是否采集该卡；右侧可核对型号、槽位与状态。",
                    Hint = "提示：取消勾选“参与采集”时，该卡的已有历史波形仍会保留。",
                    Prepare = delegate(MainForm f) { f.EnsureTutorialSettingsVisible(); },
                    ResolveTarget = delegate(MainForm f) { return f.GetTutorialControlBounds("cardIdentity"); }
                },
                new TutorialStep
                {
                    Title = "单卡设置 · 输入量程（V）",
                    Body = "为每张卡单独选择输入量程（单位 V），其余各卡的量程框位置完全一致。\n建议量程略大于被测信号峰值：过小会导致削顶饱和，过大则会降低分辨率。",
                    Hint = "提示：若各卡信号幅值不同，可关闭“联动同改”分别为每张卡设量程。",
                    Prepare = delegate(MainForm f) { f.EnsureTutorialSettingsVisible(); },
                    ResolveTarget = delegate(MainForm f) { return f.GetTutorialControlBounds("cardRange"); }
                },
                new TutorialStep
                {
                    Title = "单卡设置 · 触发通道、边沿、方式与阈值",
                    Body = "每张卡都可独立配置触发条件：\n• 触发方式：模拟边沿 / 数字 PFI / 软件触发；\n• 通道与边沿：指定触发通道及上升沿/下降沿；阈值单位为 mV。",
                    Hint = "提示：主卡外触发同步模式下，仅需设置主卡触发，从卡由背板自动同步。",
                    Prepare = delegate(MainForm f) { f.EnsureTutorialSettingsVisible(); },
                    ResolveTarget = delegate(MainForm f) { return f.GetTutorialControlBounds("cardTrigger"); }
                },
                new TutorialStep
                {
                    Title = "开始一轮采集",
                    Body = "确认参数无误后，点击“开始采集”或按 F5 启动本轮采集。\n采集运行期间参数会自动锁定，防止误触；读回完成后波形自动绘制在右侧。",
                    Hint = "提示：快捷键 F5 可直接开始采集。",
                    ResolveTarget = delegate(MainForm f) { return f.GetTutorialControlBounds("start"); }
                },
                new TutorialStep
                {
                    Title = "软件触发与结束等待",
                    Body = "• 软件触发（F6）：当板卡设为软件触发时，等待期间点此立即触发采集；\n• 结束等待：若部分卡已读完、其余卡仍在等待，点此立即发布已完成的数据并终止等待。",
                    Hint = "提示：点击“保存全部”或按 Ctrl+S 可手动导出全部卡的原始 CSV。",
                    ResolveTarget = delegate(MainForm f) { return f.GetTutorialControlBounds("triggerAndEnd"); }
                },
                new TutorialStep
                {
                    Title = "波形查看、反相、信号倍率与分析",
                    Body = "采集后波形显示在右侧工作区：滚轮缩放、左/中键平移、Shift+左键框选、双击复位、右键设 A 标尺测 ΔV/Δt。\n在通道图例（如 CH1）上右键即可设置“反转曲线（×-1）”与“信号倍率（重启默认 ×1，原始 CSV 保持硬件 mV）”，也可切叠加视图或打开 FFT/滤波/阻尼拟合分析。",
                    Hint = "提示：反相会随方案保存，采集后自动绘图与自动保存 PNG 均会直接生效。",
                    ResolveTarget = delegate(MainForm f) { return f.GetTutorialControlBounds("wave"); }
                },
                new TutorialStep
                {
                    Title = "自动保存与离线回看 CSV",
                    Body = "• 自动保存：开启后每轮采集结束自动落盘各卡 CSV 与浅色波形 PNG，右键可改目录或切换仅 CSV；\n• 打开CSV（Ctrl+O）：可随时载入 1～5 份历史 CSV 离线回看、叠图、设倍率和分析。",
                    Hint = "提示：Ctrl+Shift+S 可快速保存到当前目录，Ctrl+P 导出波形 PNG。",
                    ResolveTarget = delegate(MainForm f) { return f.GetTutorialControlBounds("workflow"); }
                },
                new TutorialStep
                {
                    Title = "随时重看新手引导",
                    Body = "点击顶栏此处的“新手教程”按钮，或随时按 F1 键，都可以再次唤出本引导。\n\n常用快捷键：F5 开始采集 · F6 软件触发 · Ctrl+O 打开 CSV · Ctrl+S 保存 · F11 全屏。",
                    Hint = "点击“完成引导”或按 Esc 即可关闭蒙层并开始使用。",
                    ResolveTarget = delegate(MainForm f) { return f.GetTutorialControlBounds("tutorial"); }
                }
            };
        }
    }

    partial class MainForm
    {
        ModernButton tutorialButton;
        TutorialDialog tutorialDialog;

        internal void ShowTutorialDialog()
        {
            if (IsDisposed || closingAfterCleanup) return;
            if (tutorialDialog != null && !tutorialDialog.IsDisposed)
            {
                tutorialDialog.Activate();
                return;
            }
            tutorialDialog = new TutorialDialog(this);
            tutorialDialog.FormClosed += delegate { tutorialDialog = null; };
            tutorialDialog.StartTour();
        }

        internal void EnsureTutorialSettingsVisible()
        {
            if (IsDisposed || closingAfterCleanup) return;
            if (analysis != null) CloseAnalysis();
            if (!workScroll.Visible)
            {
                showSidebar = true;
                LayoutWorkBody();
            }
        }

        void ScrollIntoSettingsView(Control target)
        {
            if (target == null || target.IsDisposed || workScroll == null || workScroll.IsDisposed || !workScroll.Visible)
                return;
            try
            {
                workScroll.ScrollControlIntoView(target);
                workScroll.PerformLayout();
            }
            catch { }
        }

        Rectangle ClipToSettingsViewport(Rectangle rect)
        {
            if (rect.IsEmpty) return Rectangle.Empty;
            Rectangle viewport = BoundsOnScreen(workScroll);
            if (viewport.IsEmpty) return rect;
            Rectangle clipped = Rectangle.Intersect(rect, viewport);
            return clipped.Width >= 8 && clipped.Height >= 8 ? clipped : Rectangle.Empty;
        }

        internal Rectangle GetTutorialControlBounds(string key)
        {
            if (IsDisposed) return Rectangle.Empty;
            if (key == "mode") return BoundsOnScreen(modeCombo);
            if (key == "target") return BoundsOnScreen(targetCombo);
            if (key == "commonChannels")
            {
                ScrollIntoSettingsView(commonPanel);
                Rectangle r = BoundsOnScreen(channels);
                for (int i = 0; i < channelModes.Count; i++)
                    r = UnionRects(r, BoundsOnScreen(channelModes[i]));
                if (presetButton != null) r = UnionRects(r, BoundsOnScreen(presetButton));
                return ClipToSettingsViewport(r);
            }
            if (key == "commonNumbers")
            {
                ScrollIntoSettingsView(numbers);
                return ClipToSettingsViewport(BoundsOnScreen(numbers));
            }
            if (key == "cardSyncTools")
            {
                ScrollIntoSettingsView(cardsPanel);
                return ClipToSettingsViewport(UnionBounds(linkCardEdits, syncCards));
            }
            if (key == "cardIdentity" || key == "cardRange" || key == "cardTrigger")
            {
                CardRow row = rows.Count > 0 ? rows[0] : null;
                if (row != null && !row.IsDisposed && row.Visible)
                {
                    ScrollIntoSettingsView(row);
                    string part = key == "cardIdentity" ? "identity" : (key == "cardRange" ? "range" : "trigger");
                    Rectangle r = row.GetTutorialBounds(part);
                    if (!r.IsEmpty) return ClipToSettingsViewport(r);
                }
                ScrollIntoSettingsView(cardsPanel);
                return ClipToSettingsViewport(BoundsOnScreen(cardsPanel));
            }
            if (key == "settings") return BoundsOnScreen(workScroll);
            if (key == "start") return BoundsOnScreen(startButton);
            if (key == "triggerAndEnd") return UnionBounds(softTriggerButton, endButton);
            if (key == "workflow") return UnionBounds(openCsv, autoSaveCsv);
            if (key == "tutorial") return BoundsOnScreen(tutorialButton);
            if (key == "wave")
            {
                if (plotScroll != null && plotScroll.Visible) return BoundsOnScreen(plotScroll);
                if (workspace != null && workspace.Visible) return BoundsOnScreen(workspace);
            }
            return Rectangle.Empty;
        }

        static Rectangle BoundsOnScreen(Control control)
        {
            if (control == null || control.IsDisposed || !control.Visible || control.Width <= 0 || control.Height <= 0)
                return Rectangle.Empty;
            return control.RectangleToScreen(control.ClientRectangle);
        }

        static Rectangle UnionRects(Rectangle a, Rectangle b)
        {
            if (a.IsEmpty) return b;
            if (b.IsEmpty) return a;
            return Rectangle.Union(a, b);
        }

        static Rectangle UnionBounds(Control a, Control b)
        {
            return UnionRects(BoundsOnScreen(a), BoundsOnScreen(b));
        }

        sealed partial class CardRow
        {
            internal Rectangle GetTutorialBounds(string part)
            {
                if (IsDisposed || !Visible) return Rectangle.Empty;
                if (part == "identity")
                {
                    return BoundsOnScreen(top);
                }
                if (part == "range")
                {
                    Control field = rangeBox != null && rangeBox.Parent != null ? rangeBox.Parent : (Control)rangeBox;
                    return BoundsOnScreen(field);
                }
                if (part == "trigger")
                {
                    Rectangle r = Rectangle.Empty;
                    Control[] editors = new Control[] { channelBox, edgeBox, sourceBox, thresholdBox };
                    for (int i = 0; i < editors.Length; i++)
                    {
                        Control ed = editors[i];
                        if (ed == null) continue;
                        Control field = ed.Parent != null && ed.Parent != bottom ? ed.Parent : ed;
                        r = UnionRects(r, BoundsOnScreen(field));
                    }
                    return r;
                }
                return BoundsOnScreen(this);
            }
        }
    }
}
