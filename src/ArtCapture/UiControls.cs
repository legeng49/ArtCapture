using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ArtCapture
{
    enum ButtonRole
    {
        Primary,
        Secondary,
        Danger,
        Ghost,
        Toggle
    }

    static class Rounded
    {
        public static Color ClearParent(Graphics g, Control child)
        {
            Color background = UiTheme.Current.SurfaceBack;
            for (Control parent = child.Parent; parent != null; parent = parent.Parent)
            {
                if (parent.BackColor.A != 255) continue;
                background = parent.BackColor;
                break;
            }
            g.Clear(background);
            return background;
        }

        public static void Box(Graphics g, Rectangle rect, int radius, Color fill, Color edge)
        {
            if (rect.Width < 2 || rect.Height < 2)
                return;
            rect.Width--;
            rect.Height--;
            int d = Math.Max(1, Math.Min(radius * 2, Math.Min(rect.Width, rect.Height)));
            using (var path = new GraphicsPath())
            {
                path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
                path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
                path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
                path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(fill))
                    g.FillPath(b, path);
                using (var p = new Pen(edge))
                    g.DrawPath(p, path);
            }
        }

        public static void Text(Graphics g, string text, Font font, Rectangle r, Color color)
        {
            TextRenderer.DrawText(g, text, font, r, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }

        public static int TextWidth(Control control)
        {
            // .NET Framework honours NoPadding only on the device-context overload.
            using (var g = control.IsHandleCreated ? control.CreateGraphics() : Graphics.FromHwnd(IntPtr.Zero))
                return TextRenderer.MeasureText(g, control.Text, control.Font, Size.Empty,
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
        }
    }

    sealed class FieldLabel : Label
    {
        const TextFormatFlags FieldText = TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        TextFormatFlags LayoutFlags(Graphics graphics, int width)
        {
            int singleWidth = TextRenderer.MeasureText(graphics, Text, Font, Size.Empty,
                FieldText | TextFormatFlags.SingleLine).Width;
            return Text.IndexOfAny(new[] { '\r', '\n' }) < 0 && (width == 0 || width >= singleWidth)
                ? FieldText | TextFormatFlags.SingleLine : FieldText | TextFormatFlags.WordBreak;
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            if (AutoSize || string.IsNullOrEmpty(Text)) return base.GetPreferredSize(proposedSize);
            using (var graphics = IsHandleCreated ? CreateGraphics() : Graphics.FromHwnd(IntPtr.Zero))
            {
                int width = proposedSize.Width == 0 ? 0 : Math.Max(1, proposedSize.Width - Padding.Horizontal);
                var textSize = TextRenderer.MeasureText(graphics, Text, Font, new Size(width, 0), LayoutFlags(graphics, width));
                return textSize + Padding.Size;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled && AutoSize) { base.OnPaint(e); return; }
            var area = Rectangle.FromLTRB(Padding.Left, Padding.Top, ClientSize.Width - Padding.Right,
                ClientSize.Height - Padding.Bottom);
            if (area.Width <= 0 || area.Height <= 0) return;
            var flags = LayoutFlags(e.Graphics, area.Width);
            if ((flags & TextFormatFlags.SingleLine) != 0)
                flags |= TextFormatFlags.VerticalCenter;
            else
            {
                int height = TextRenderer.MeasureText(e.Graphics, Text, Font, new Size(area.Width, 0), flags).Height;
                int offset = Math.Max(0, (area.Height - height) / 2);
                area.Y += offset;
                area.Height -= offset;
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, area, Enabled ? ForeColor : UiTheme.Current.TextDisabled, flags);
        }
    }

    sealed class ThemedNumericUpDown : NumericUpDown
    {
        // The native EDIT forces the system GrayText colour when disabled, including in dark mode.
        sealed class DisabledEditInk : NativeWindow
        {
            readonly TextBox edit;

            public DisabledEditInk(TextBox edit)
            {
                this.edit = edit;
                edit.HandleCreated += delegate { AssignHandle(edit.Handle); };
                edit.HandleDestroyed += delegate { ReleaseHandle(); };
                if (edit.IsHandleCreated) AssignHandle(edit.Handle);
            }

            protected override void WndProc(ref Message m)
            {
                const int Paint = 0x000F, Print = 0x0317, PrintClient = 0x0318;
                bool screen = m.Msg == Paint;
                bool print = (m.Msg == Print || m.Msg == PrintClient) && m.WParam != IntPtr.Zero;
                base.WndProc(ref m);
                if (edit.Enabled || (!screen && !print) || !edit.IsHandleCreated) return;
                using (var g = screen ? Graphics.FromHwnd(edit.Handle) : Graphics.FromHdc(m.WParam))
                {
                    var t = UiTheme.Current;
                    using (var bg = new SolidBrush(t.CanvasBack)) g.FillRectangle(bg, edit.ClientRectangle);
                    var flags = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
                    if (edit.TextAlign == HorizontalAlignment.Right) flags |= TextFormatFlags.Right;
                    if (edit.TextAlign == HorizontalAlignment.Center) flags |= TextFormatFlags.HorizontalCenter;
                    TextRenderer.DrawText(g, edit.Text, edit.Font, edit.ClientRectangle, t.TextDisabled, flags);
                }
            }
        }

        public ThemedNumericUpDown()
        {
            foreach (Control child in Controls)
                if (child is TextBox) new DisabledEditInk((TextBox)child);
        }
    }

    sealed class ThemedComboBox : ComboBox
    {
        const int WmPaint = 0x000F, WmPrint = 0x0317, WmPrintClient = 0x0318;
        const TextFormatFlags TextFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
            TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.NoPadding;
        bool hovered;
        readonly Stopwatch wheelHover = new Stopwatch();
        int wheelRemainder;
        long nextWheelAt;
        static ThemedComboBox openList;

        internal static bool HasOpenList(Form owner)
        {
            return openList != null && openList.FindForm() == owner && openList.DroppedDown;
        }

        void StartWheelHover()
        {
            if (wheelHover.IsRunning) return;
            wheelHover.Restart();
            nextWheelAt = 180;
            wheelRemainder = 0;
        }

        internal void AdjustByWheel(int delta)
        {
            if (!Enabled || Items.Count == 0 || delta == 0 || DroppedDown) return;
            StartWheelHover();
            long now = wheelHover.ElapsedMilliseconds;
            if (now < nextWheelAt) return;
            if (Math.Sign(wheelRemainder) != Math.Sign(delta)) wheelRemainder = 0;
            wheelRemainder += delta;
            if (Math.Abs(wheelRemainder) < SystemInformation.MouseWheelScrollDelta) return;
            wheelRemainder = 0;
            int next = Math.Max(0, Math.Min(Items.Count - 1, SelectedIndex - Math.Sign(delta)));
            if (next == SelectedIndex) return;
            nextWheelAt = now + 250;
            SelectedIndex = next;
        }

        int Scale(int value) { return (value * DeviceDpi + 48) / 96; }

        public ThemedComboBox()
        {
            FlatStyle = FlatStyle.Flat;
            DrawMode = DrawMode.OwnerDrawFixed;
            ItemHeight = Font.Height + 1;
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            // The native collapsed list adds six physical pixels to the item.
            // Match a fixed-3D NumericUpDown of the same font (Font.Height + 7).
            ItemHeight = Font.Height + 1;
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            ItemHeight = Font.Height + 1;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            StartWheelHover();
            hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            wheelHover.Reset();
            hovered = false;
            Invalidate();
        }

        protected override void OnDropDown(EventArgs e)
        {
            openList = this;
            base.OnDropDown(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            if (!Enabled && wheelHover != null) wheelHover.Reset();
            base.OnEnabledChanged(e);
        }

        protected override void OnDropDownClosed(EventArgs e)
        {
            if (openList == this) openList = null;
            wheelHover.Reset();
            base.OnDropDownClosed(e);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (openList == this) openList = null;
            base.OnHandleDestroyed(e);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            var t = UiTheme.Current;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var brush = new SolidBrush(selected ? t.InfoSoft : t.CanvasBack))
                e.Graphics.FillRectangle(brush, e.Bounds);
            if (e.Index >= 0 && e.Index < Items.Count)
                TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, e.Bounds,
                    !Enabled ? t.TextDisabled : selected ? t.Info : t.TextPrimary, TextFlags);
            base.OnDrawItem(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x020A && !DroppedDown)
            {
                // Native focus can deliver a wheel message here from over an unrelated
                // control. Let the form route it at the pointer, including scroll panels.
                var owner = FindForm() as MainForm;
                if (owner != null)
                {
                    owner.RouteWheel(ref m, true);
                    return;
                }
            }
            if ((m.Msg == WmPrint || m.Msg == WmPrintClient) && m.WParam != IntPtr.Zero)
            {
                // DrawToBitmap can request children outside their scrolled parent's viewport.
                Rectangle visible = RectangleToScreen(ClientRectangle);
                for (Control parent = Parent; parent != null; parent = parent.Parent)
                    visible.Intersect(parent.RectangleToScreen(parent.ClientRectangle));
                if (visible.Width > 0 && visible.Height > 0)
                {
                    using (Graphics g = Graphics.FromHdc(m.WParam))
                    {
                        g.SetClip(RectangleToClient(visible), CombineMode.Intersect);
                        DrawFace(g);
                    }
                }
                return;
            }
            bool paint = m.Msg == WmPaint;
            base.WndProc(ref m);
            if (paint)
                using (Graphics g = Graphics.FromHwnd(Handle)) DrawFace(g);
        }

        void DrawFace(Graphics g)
        {
            var t = UiTheme.Current;
            bool active = Enabled && (Focused || hovered || DroppedDown);
            Color ink = Enabled ? t.TextPrimary : t.TextDisabled;
            using (var fill = new SolidBrush(Enabled ? t.CanvasBack : t.SubHeaderBack))
                g.FillRectangle(fill, ClientRectangle);
            int w = ClientSize.Width, h = ClientSize.Height;
            int arrowWidth = SystemInformation.VerticalScrollBarWidth;
            using (var edge = new Pen(active ? t.Primary : t.Border))
                g.DrawRectangle(edge, 0, 0, w - 1, h - 1);
            int pad = Scale(4);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(pad, 1, Math.Max(0, w - arrowWidth - pad - 1), h - 2), ink, TextFlags);
            int x = w - arrowWidth / 2 - 1, y = h / 2, arm = Scale(4), rise = Scale(2);
            using (var arrow = new Pen(active ? t.Info : ink, Math.Max(1.5f, 1.5f * DeviceDpi / 96f)))
                g.DrawLines(arrow, new[] { new Point(x - arm, y - rise), new Point(x, y + rise), new Point(x + arm, y - rise) });
        }
    }

    class ModernButton : Button
    {
        public ButtonRole Role = ButtonRole.Secondary;
        public bool Checked;
        public bool DimWhenOff;
        public int BadgeCount;
        bool hot, down;
        public ModernButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hot = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hot = down = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            down = true;
            Invalidate();
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            down = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        int Scale(int value) { return (value * DeviceDpi + 48) / 96; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var t = UiTheme.Current;
            Color parentBack = Rounded.ClearParent(e.Graphics, this);
            Color fg = t.TextPrimary, bg = hot ? t.SubHeaderBack : t.SurfaceBack, edge = t.Border;
            if (DimWhenOff && !Checked) fg = t.TextInactive;
            if (Role == ButtonRole.Primary)
            {
                bg = hot ? t.Hover : t.Primary;
                fg = Color.White;
                edge = bg;
            }

            if (Role == ButtonRole.Toggle && !Checked && !hot)
            {
                bg = parentBack;
            }
            if (Role == ButtonRole.Toggle && Checked)
            {
                bg = t.InfoSoft;
                fg = t.Info;
                edge = t.Info;
            }

            if (Role == ButtonRole.Danger)
            {
                fg = t.Danger;
                bg = t.DangerSoft;
                edge = t.Danger;
            }

            if (Role == ButtonRole.Ghost && !hot)
                edge = bg;
            if (down)
                bg = ControlPaint.Dark(bg, 0.08f);
            if (!Enabled)
            {
                fg = t.TextDisabled;
                bg = t.SubHeaderBack;
                edge = t.Divider;
            }

            var r = ClientRectangle;
            Rounded.Box(e.Graphics, r, Scale(5), bg, edge);
            if (BadgeCount > 0)
            {
                int d = Math.Min(Scale(20), r.Height - Scale(4));
                var badge = new Rectangle(r.Right - d - Scale(4), (r.Height - d) / 2, d, d);
                Rounded.Box(e.Graphics, badge, Scale(9), t.InfoSoft, t.InfoSoft);
                Rounded.Text(e.Graphics, BadgeCount.ToString(), Font, badge, t.Info);
                r.Width = badge.Left - Scale(2);
            }

            Rounded.Text(e.Graphics, Text, Font, r, fg);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3));
        }
    }

    class ChannelPillCheckBox : CheckBox
    {
        public int ColorIndex;
        public bool CompactLegend;
        public bool DragSelectEnabled;
        internal bool SuppressNextClick;
        bool suppressMouseRelease;
        public ChannelPillCheckBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        int Scale(int value) { return (value * DeviceDpi + 48) / 96; }

        public override Size GetPreferredSize(Size available)
        {
            int inset = Scale(CompactLegend ? 13 : 20);
            int height = Math.Max(Scale(CompactLegend ? 22 : 23), Font.Height + Scale(4));
            return new Size(Rounded.TextWidth(this) + inset, height);
        }

        protected override void WndProc(ref Message m)
        {
            const int LeftButtonUp = 0x0202;
            if (m.Msg != LeftButtonUp || !DragSelectEnabled || !SuppressNextClick)
            {
                base.WndProc(ref m);
                return;
            }
            // Native click dispatch can occur on either side of the MouseUp handler.
            // Suppress only the mouse release, so keyboard and accessibility toggles still run.
            suppressMouseRelease = true;
            try { base.WndProc(ref m); }
            finally { suppressMouseRelease = false; SuppressNextClick = false; }
        }

        protected override void OnClick(EventArgs e)
        {
            if (!suppressMouseRelease) base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var t = UiTheme.Current;
            Rounded.ClearParent(e.Graphics, this);
            Color accent = t.Channels[ColorIndex % 8];
            var r = ClientRectangle;
            Color surface = t.SurfaceBack;
            Color tint = Color.FromArgb((surface.R * 7 + accent.R) / 8, (surface.G * 7 + accent.G) / 8, (surface.B * 7 + accent.B) / 8);
            Rounded.Box(e.Graphics, r, Scale(10), Enabled && Checked ? tint : surface, Enabled && Checked ? accent : t.Border);
            int dot = Scale(CompactLegend ? 5 : 6);
            using (var b = new SolidBrush(Enabled && Checked ? accent : t.TextMuted))
                e.Graphics.FillEllipse(b, Scale(CompactLegend ? 4 : 6), (r.Height - dot) / 2, dot, dot);
            int lead = Scale(CompactLegend ? 10 : 14);
            r.X += lead;
            r.Width -= lead + Scale(CompactLegend ? 2 : 3);
            Rounded.Text(e.Graphics, Text, Font, r, !Enabled ? t.TextDisabled : Checked ? t.TextPrimary : t.TextInactive);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -Scale(3), -Scale(3)));
        }
    }

    class SectionCard : Panel
    {
        public bool AccentBorder;

        public SectionCard()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        int Scale(int value) { return (value * DeviceDpi + 48) / 96; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var t = UiTheme.Current;
            Rounded.Box(e.Graphics, ClientRectangle, Scale(6), BackColor, AccentBorder ? t.Primary : t.Border);
            if (Text.Length > 0)
            {
                TextRenderer.DrawText(e.Graphics, Text, UiTheme.Heading, new Point(Scale(10), Scale(3)), t.TextPrimary);
                using (var pen = new Pen(t.Divider))
                    e.Graphics.DrawLine(pen, Scale(7), Padding.Top - 1, Width - Scale(7), Padding.Top - 1);
            }
            // Host-painted details (including the hardware banner stripe) belong above the card surface.
            base.OnPaint(e);
        }
    }

    class StatusPill : Label
    {
        public string CompactText;

        int Scale(int value) { return (value * DeviceDpi + 48) / 96; }

        public StatusPill()
        {
            DoubleBuffered = true;
            Padding = new Padding(Scale(6), Scale(2), Scale(6), Scale(2));
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Padding = new Padding(Scale(6), Scale(2), Scale(6), Scale(2));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var t = UiTheme.Current;
            Rounded.ClearParent(e.Graphics, this);
            Color bg = t.InfoSoft, fg = t.Info;
            if (Text.Contains("失败"))
            {
                bg = t.DangerSoft;
                fg = t.Danger;
            }
            else if (Text.Contains("等待") || Text.StartsWith("待核槽"))
            {
                bg = t.WarningSoft;
                fg = t.TextPrimary;
            }
            else if (Text.Contains("完成") || Text == "硬件采集")
            {
                bg = t.SuccessSoft;
                fg = t.TextPrimary;
            }
            else if (Text.Contains("不采集"))
            {
                bg = t.SubHeaderBack;
                fg = t.TextInactive;
            }

            Rounded.Box(e.Graphics, ClientRectangle, Scale(8), bg, bg);
            string caption = Text;
            if (!string.IsNullOrEmpty(CompactText) && PreferredSize.Width > Width)
                caption = CompactText;
            if (Name=="sourceBadge")
            {
                var box=ClientRectangle;
                using(var fill=new SolidBrush(fg))e.Graphics.FillEllipse(fill,Scale(3),(Height-Scale(5))/2,Scale(5),Scale(5));
                box.X+=Scale(7);box.Width-=Scale(7);Rounded.Text(e.Graphics,caption,Font,box,fg);
            }
            else Rounded.Text(e.Graphics, caption, Font, ClientRectangle, fg);
        }
    }
}
