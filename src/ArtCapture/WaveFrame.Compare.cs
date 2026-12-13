using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed partial class WaveFrame
    {
        public bool EnhancedOverlay, TimeAxis, TriggerLines = true;
        public int? ReferenceA;
        public double ReferenceVoltage, ReferenceSeconds;
        public double CursorVoltage(int sample){return SampleAt(SelectedChannel(),sample);}
        public double CursorSeconds(int sample){return (sample-(double)record.PreTriggerPoints)/Math.Max(1,record.SampleRateHertz);}
        public void SetReferenceSample(int? index)
        {
            int? previous = ReferenceA;
            ReferenceA = index.HasValue && record != null && record.TotalPoints > 0
                ? (int?)Math.Max(0, Math.Min(index.Value, record.TotalPoints - 1)) : null;
            if (ReferenceA.HasValue)
            {
                ReferenceSeconds = CursorSeconds(ReferenceA.Value);
                ReferenceVoltage = CursorVoltage(ReferenceA.Value);
            }
            if (cursorLive && EnhancedOverlay && ReadChannels().Length > 1) WriteCursorReadout();
            if (ReferenceA != previous) ResetImage();
            else canvas.Invalidate();
        }
        public double? AxisMin, AxisMax;
        public event Action<WaveFrame, int, int> ViewRangeChanged;
        public event Action<WaveFrame, int?> CursorSynced, ReferenceChanged;
        public event Action<WaveFrame> LegendChanged, PngRequested;
        public int First
        {
            get
            {
                return viewFirst;
            }
        }

        public int Last
        {
            get
            {
                return viewLast;
            }
        }

        bool focused, selecting, dragged, middlePanning;
        int pressX, pressFirst, pressLast, pressSample, dragX;
        double localMin, localMax;
        string stats = "";
        public void Redraw()
        {
            ResetImage();
        }

        public bool LocalBounds(out double min, out double max)
        {
            min = localMin;
            max = localMax;
            return stats.Length > 0;
        }

        int IndexAt(int x)
        {
            return PlotView.SampleIndex(viewFirst, viewLast, PlotArea(), x);
        }

        public bool WheelAt(Point screen, int delta)
        {
            return HandleWheel(canvas.PointToClient(screen), delta);
        }

        bool HandleWheel(Point local, int delta)
        {
            if (!HasView()) return false;
            if (!EnhancedOverlay)
            {
                if (!InsidePlot(local)) return false;
                ZoomAt(IndexAt(local.X), delta > 0 ? 0.65 : 1.5);
                return true;
            }
            if (!canvas.ClientRectangle.Contains(local)) return false;
            int span = viewLast - viewFirst;
            int next = PlotView.WheelSpan(span, record.TotalPoints - 1, delta);
            if (next != span)
            {
                ZoomToPoints(IndexAt(local.X), next + 1);
                if (middlePanning)
                {
                    pressX = local.X;
                    pressFirst = viewFirst;
                    pressLast = viewLast;
                }
            }
            return true;
        }

        void InstallGestures()
        {
            heading.Paint += delegate (object s, PaintEventArgs e)
            {
                using (var p = new Pen(UiTheme.Current.Primary, 3))
                    e.Graphics.DrawLine(p, 1, 4, 1, heading.Height - 4);
            };
            canvas.MouseWheel += delegate (object s, MouseEventArgs e)
            {
                if (!HandleWheel(e.Location, e.Delta)) return;
                var wheel = e as HandledMouseEventArgs;
                if (wheel != null)
                    wheel.Handled = true;
            };
            canvas.MouseCaptureChanged += delegate
            {
                if (middlePanning && !canvas.Capture) EndMiddlePan();
            };
            canvas.MouseDoubleClick += delegate (object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && !middlePanning)
                {
                    cursorArmed = false;
                    canvas.Capture = false;
                    ShowAll(s, e);
                }
            };
        }

        void AddMenu(ContextMenuStrip menu)
        {
            menu.Items.Add("导出该框波形PNG", null, delegate
            {
                if (PngRequested != null)
                    PngRequested(this);
            });
            menu.Items.Add("设为A参考标尺", null, delegate
            {
                if (ReferenceChanged != null)
                    ReferenceChanged(this, pressSample);
            });
            menu.Items.Add("清除A/B标尺", null, delegate
            {
                if (ReferenceChanged != null)
                    ReferenceChanged(this, null);
            });
            var hint = menu.Items.Add("滚轮缩放 · 中键/左键拖拽平移 · Shift+左键框选 · 双击复位 · ←/→步进");
            hint.Enabled = false;
            menu.Opening += delegate { hint.Available = EnhancedOverlay; };
        }

        void EndMiddlePan()
        {
            middlePanning = false;
            canvas.Cursor = Cursors.Default;
            if (canvas.Capture) canvas.Capture = false;
        }

        void PanTo(int x)
        {
            int span = pressLast - pressFirst;
            int start = pressFirst - (int)Math.Round((x - pressX) * (double)span / Math.Max(1, PlotArea().Width));
            start = Math.Max(0, Math.Min(record.TotalPoints - 1 - span, start));
            if (start != viewFirst || start + span != viewLast)
                ChangeRange(start, start + span, true);
        }

        bool HandleDrag(MouseEventArgs e)
        {
            if (!cursorArmed || !EnhancedOverlay || (!dragged && Math.Abs(e.X - pressX) <= Px(5)))
                return false;
            dragged = true;
            dragX = e.X;
            if (selecting)
                canvas.Invalidate();
            else
                PanTo(e.X);

            return true;
        }

        void ZoomAt(int anchor, double factor)
        {
            if (!HasView())
                return;
            int span = viewLast - viewFirst + 1;
            int next = Math.Min(record.TotalPoints, Math.Max(4, (int)Math.Round(span * factor)));
            ZoomToPoints(anchor, next);
        }

        void ZoomToPoints(int anchor, int next)
        {
            int span = viewLast - viewFirst + 1;
            int start = span <= 1 ? anchor : anchor - (int)Math.Round((anchor - viewFirst) * (next - 1.0) / (span - 1));
            start = Math.Max(0, Math.Min(record.TotalPoints - next, start));
            ChangeRange(start, start + next - 1, true);
        }

        public void ChangeRange(int first, int last, bool notify)
        {
            if (record == null)
                return;
            viewFirst = Math.Max(0, Math.Min(record.TotalPoints - 1, first));
            viewLast = Math.Max(viewFirst, Math.Min(record.TotalPoints - 1, last));
            CloseCursor();
            PublishScale();
            ResetImage();
            if (notify && ViewRangeChanged != null)
                ViewRangeChanged(this, viewFirst, viewLast);
        }

        public void SetLinkedCursor(int? index)
        {
            cursorLive = index.HasValue && readBox.Items.Count > 0 && index >= viewFirst && index <= viewLast;
            cursorSample = cursorLive ? index.Value : -1;
            linkedCursor = cursorLive;
            cursorChannel = SelectedChannel();
            WriteCursorReadout();
            canvas.Invalidate();
        }

        public string Difference(int a, int b)
        {
            return "ΔN " + (b - a) + " Δt " + PlotView.Time(CursorSeconds(b)-ReferenceSeconds) + " ΔV " + FormatMv(CursorVoltage(b)-ReferenceVoltage) + " mV";
        }

        string CursorHudText(bool compact)
        {
            if (EnhancedOverlay)
            {
                int[] channels = ReadChannels();
                if (channels.Length > 1)
                {
                    string header = "#" + cursorSample + "  " + PlotView.Time(CursorSeconds(cursorSample));
                    if (ReferenceA.HasValue)
                        header += "  ΔN " + (cursorSample - ReferenceA.Value) + "  Δt "
                            + PlotView.Time(CursorSeconds(cursorSample) - ReferenceSeconds);
                    var lines = new List<string> { header };
                    foreach (int ch in channels)
                    {
                        double value = SampleAt(ch, cursorSample);
                        string line = ChannelCaption(ch) + "  " + FormatMv(value) + " mV";
                        if (ReferenceA.HasValue)
                            line += "  ΔV " + FormatMv(value - SampleAt(ch, ReferenceA.Value)) + " mV";
                        lines.Add(line);
                    }
                    return string.Join("\n", lines);
                }
            }
            double mv = SampleAt(cursorChannel, cursorSample);
            if (linkedCursor)
                return (IsInverted(cursorChannel) || WaveTrace.IsScaled(ChannelMultiplier(cursorChannel)) ? ChannelCaption(cursorChannel) + "  " : "") + (ReferenceA.HasValue ? "ΔV " + FormatMv(mv - ReferenceVoltage) : FormatMv(mv)) + " mV";

            string separator = compact ? " · " : "\n";
            string info = ChannelCaption(cursorChannel) + "  #" + cursorSample + "  " + FormatMv(mv) + " mV";
            if (record.SampleRateHertz > 0) info += separator + PlotView.Time(CursorSeconds(cursorSample));
            if (ReferenceA.HasValue) info += " · " + Difference(ReferenceA.Value, cursorSample);
            return info;
        }

        string VisibleCursorHud(Graphics g, Rectangle area)
        {
            var font = UiTheme.Mono;
            int[] channels = ReadChannels();
            if (channels.Length <= 1)
                return CursorHudText(area.Height < Math.Ceiling(font.GetHeight(g) * 2) + 18);

            SizeF lineSize = g.MeasureString("CH0 0.000 mV", font);
            int lineHeight = (int)Math.Ceiling(lineSize.Height);
            int linesAvailable = Math.Max(0, (area.Height - 6 + 3) / (lineHeight + 3));
            int x = MarkerBounds().X + 5;
            // Keep the HUD on one side of the crosshair so every selected marker stays visible.
            int width = Math.Min(area.Width, Math.Max(x - area.Left, area.Right - x) - 12) - 18;
            if (!linkedCursor && channels.Length + 1 <= linesAvailable)
            {
                string full = CursorHudText(false);
                if (Array.TrueForAll(full.Split('\n'), line => g.MeasureString(line, font).Width <= width))
                    return full;
            }

            // The fixed strip retains time and per-channel differences on a short canvas.
            string summary = "#" + cursorSample + " · " + channels.Length + " 路";
            var lines = new List<string>();
            string row = "#" + cursorSample + " mV";
            foreach (int ch in channels)
            {
                string cell = ChannelCaption(ch) + " " + FormatMv(SampleAt(ch, cursorSample));
                string combined = row + "  " + cell;
                if (g.MeasureString(combined, font).Width <= width) row = combined;
                else
                {
                    lines.Add(row);
                    row = cell;
                }
                if (lines.Count >= linesAvailable || g.MeasureString(row, font).Width > width) return summary;
            }
            lines.Add(row);
            return string.Join("\n", lines);
        }

        void DrawCursor(Graphics g, Rectangle bounds)
        {
            if (record == null)
                return;
            var area = PlotArea();
            var t = UiTheme.Current;
            if (dragged && selecting)
                using (var brush = new SolidBrush(Color.FromArgb(48, t.Primary)))
                    g.FillRectangle(brush, Math.Min(pressX, dragX), area.Top, Math.Abs(dragX - pressX), area.Height);
            if (bounds.IsEmpty)
                return;
            var previousClip = g.Save();
            g.SetClip(area, CombineMode.Intersect);
            int x = bounds.X + 5, y = bounds.Y + 5;
            using (var p = new Pen(t.Crosshair)
            {
                DashStyle = DashStyle.Dot
            }

            )
                g.DrawLine(p, x, area.Top, x, area.Bottom);
            foreach (int ch in ReadChannels())
            {
                int markerY = (int)Math.Round(ScaleY(area, SampleAt(ch, cursorSample), scaleMin, scaleMax));
                using (var p = new Pen(t.Channels[Math.Max(0, ch) % t.Channels.Length], 2))
                {
                    g.FillEllipse(Brushes.White, x - 3, markerY - 3, 6, 6);
                    g.DrawEllipse(p, x - 3, markerY - 3, 6, 6);
                }
            }

            PlotView.Hud(g, area, x, linkedCursor ? y : area.Top, VisibleCursorHud(g, area), t);
            g.Restore(previousClip);
        }

        public PlotView Snapshot()
        {
            var v = new PlotView
            {
                Reference = record,
                ReferenceIndex = EnhancedOverlay ? ReferenceA : null,
                First = viewFirst,
                Last = viewLast,
                TimeAxis = TimeAxis,
                TriggerLines = EnhancedOverlay && TriggerLines,
                FixedMin = AxisMin,
                FixedMax = AxisMax
            };
            if (record != null && record.Samples != null)
                for (int i = 0; i < record.Samples.Length; i++)
                    if (ChannelDrawn(i))
                    {
                        int ch = record.Channels[i];
                        v.Traces.Add(new WaveTrace { Record = record, Data = record.Samples[i], Channel = ch, ColorIndex = ch, Inverted = IsInverted(ch), Multiplier = ChannelMultiplier(ch), Label = ChannelCaption(ch) });
                    }

            return v;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Rounded.Box(e.Graphics, ClientRectangle, 5, UiTheme.Current.SurfaceBack, UiTheme.Current.Border);
        }
    }
}
