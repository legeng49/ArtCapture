using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ArtCapture
{
    sealed class WaveTrace
    {
        public StoredRecord Record;
        public int Channel, ColorIndex;
        public int ChannelStyle;
        public double[] Data;
        public string Label;
        public bool Inverted;
        public double Multiplier = 1.0;
        public double Sign { get { return Inverted ? -1.0 : 1.0; } }
        public double Scale { get { return (Inverted ? -1.0 : 1.0) * SanitizeMultiplier(Multiplier); } }

        internal static double SanitizeMultiplier(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) || value <= 0 ? 1.0 : value;
        }

        internal static bool IsScaled(double multiplier)
        {
            return Math.Abs(SanitizeMultiplier(multiplier) - 1.0) > 1e-12;
        }

        internal static string FormatMultiplier(double multiplier)
        {
            return "×" + SanitizeMultiplier(multiplier).ToString("0.######", CultureInfo.InvariantCulture);
        }

        internal static string ChannelCaption(int channel, bool inverted)
        {
            return ChannelCaption(channel, inverted, 1.0);
        }

        internal static string ChannelCaption(int channel, bool inverted, double multiplier)
        {
            bool scaled = IsScaled(multiplier);
            if (!inverted && !scaled) return "CH" + channel;
            if (inverted && !scaled) return "CH" + channel + "(反)";
            if (!inverted) return "CH" + channel + "(" + FormatMultiplier(multiplier) + ")";
            return "CH" + channel + "(反" + FormatMultiplier(multiplier) + ")";
        }

        internal static void ApplyPolarity(bool inverted, ref double low, ref double high)
        {
            if (!inverted) return;
            double rawLow = low;
            low = -high;
            high = -rawLow;
        }

        internal static void ApplyTransform(bool inverted, double multiplier, ref double low, ref double high)
        {
            double factor = SanitizeMultiplier(multiplier);
            low *= factor;
            high *= factor;
            ApplyPolarity(inverted, ref low, ref high);
        }

        // The card supplies the color. In a multi-channel overlay the channel supplies the stroke.
        static readonly float[][] channelDashes =
        {
            null, new float[] { 5, 3 }, new float[] { 1, 2 }, new float[] { 6, 2, 1, 2 },
            new float[] { 6, 2, 1, 2, 1, 2 }, new float[] { 11, 3 },
            new float[] { 9, 2, 3, 2 }, new float[] { 2, 2, 2, 5 }
        };

        public Pen CreatePen(UiTheme theme, float width)
        {
            var pen = new Pen(theme.Channels[ColorIndex % theme.Channels.Length], width);
            if (ChannelStyle > 0 && ChannelStyle < channelDashes.Length)
                pen.DashPattern = channelDashes[ChannelStyle];
            return pen;
        }
    }

    // X coordinates use the reference record's sample grid. Time plots convert each
    // trace through its own trigger and sample clock, including historical records.
    sealed class PlotView
    {
        public StoredRecord Reference;
        public readonly List<WaveTrace> Traces = new List<WaveTrace>();
        public int First, Last;
        public int? ReferenceIndex;
        public bool TimeAxis, TriggerLines;
        public double? FixedMin, FixedMax;
        public UiTheme Theme = UiTheme.Current;
        // Span is the difference between inclusive endpoints. Keep 10% of the
        // reference record in view, with at least four samples when available.
        public static int TriggerSpan(StoredRecord record)
        {
            return Math.Min(record.TotalPoints - 1, Math.Max(4, (int)Math.Ceiling(record.TotalPoints / 10.0)) - 1);
        }

        public double ToSample(StoredRecord r, double x)
        {
            if (!TimeAxis || Reference == r || r.SampleRateHertz <= 0 || Reference.SampleRateHertz <= 0)
                return x;
            return (x - Reference.PreTriggerPoints) * r.SampleRateHertz / Reference.SampleRateHertz + r.PreTriggerPoints;
        }

        public double ToAxis(StoredRecord r, double sample)
        {
            if (!TimeAxis || Reference == r || r.SampleRateHertz <= 0 || Reference.SampleRateHertz <= 0)
                return sample;
            return (sample - r.PreTriggerPoints) * Reference.SampleRateHertz / r.SampleRateHertz + Reference.PreTriggerPoints;
        }

        public static string F(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        public static string Time(double seconds)
        {
            double a = Math.Abs(seconds);
            if (seconds == 0)
                return "0 s";
            if (a < 1e-6)
                return F(seconds * 1e9) + " ns";
            if (a < 1e-3)
                return F(seconds * 1e6) + " µs";
            if (a < 1)
                return F(seconds * 1e3) + " ms";
            return F(seconds) + " s";
        }

        public string XLabel(int i)
        {
            return TimeAxis && Reference.SampleRateHertz > 0 ? Time((i - (double)Reference.PreTriggerPoints) / Reference.SampleRateHertz) : i.ToString();
        }

        // Select ticks in the displayed physical unit; convert their positions back
        // to the reference sample grid only when drawing.
        public IEnumerable<KeyValuePair<double, string>> XTicks(bool focus)
        {
            if (Last <= First)
            {
                yield return new KeyValuePair<double, string>(First, XLabel(First));
                yield break;
            }
            bool time = TimeAxis && Reference.SampleRateHertz > 0;
            double rate = time ? Reference.SampleRateHertz : 1;
            int origin = time ? Reference.PreTriggerPoints : 0;
            double low = (First - (double)origin) / rate, high = (Last - (double)origin) / rate;
            int target = focus ? 7 : 5;
            double rough = (high - low) / (target - 1);
            double decade = Math.Pow(10, Math.Floor(Math.Log10(rough)));
            double step = 1, best = double.MaxValue;
            foreach (double factor in new[] { 1d, 2, 2.5, 5, 10 })
            {
                double candidate = decade * factor;
                if (!time) candidate = Math.Max(1, Math.Round(candidate));
                else if (candidate < 1e-6) candidate = Math.Max(1, Math.Round(candidate * 1e9)) * 1e-9;
                int count = (int)(Math.Floor(high / candidate + 1e-9) - Math.Ceiling(low / candidate - 1e-9) + 1);
                double score = Math.Abs(count - target) + Math.Abs(Math.Log(candidate / rough)) * 0.1;
                if (count < 4 || count > 8) score += 10;
                if (score < best) { best = score; step = candidate; }
            }

            double unit = 1;
            string suffix = " s";
            if (time)
            {
                foreach (var pair in new[] { new KeyValuePair<double,string>(1, " s"),
                    new KeyValuePair<double,string>(1e-3, " ms"), new KeyValuePair<double,string>(1e-6, " µs"),
                    new KeyValuePair<double,string>(1e-9, " ns") })
                {
                    unit = pair.Key;
                    suffix = pair.Value;
                    double scaledStep = step / unit;
                    if (scaledStep >= 0.99999999 && Math.Abs(scaledStep - Math.Round(scaledStep)) < 1e-8) break;
                }
            }
            long lastTick = (long)Math.Floor(high / step + 1e-9);
            for (long k = (long)Math.Ceiling(low / step - 1e-9); k <= lastTick; k++)
            {
                double value = k * step;
                string label = !time ? F(value) : k == 0 ? "0 s" : F(value / unit) + suffix;
                yield return new KeyValuePair<double,string>(origin + value * rate, label);
            }
        }

        public static double Range(StoredRecord r)
        {
            return CardRanges.FullScaleMillivolts(r.Range);
        }

        public bool Limits(WaveTrace line, out int from, out int to, out double low, out double high)
        {
            from = (int)Math.Max(0, Math.Min(line.Data.Length, Math.Ceiling(ToSample(line.Record, First) - 1e-7)));
            to = (int)Math.Min(line.Data.Length - 1, Math.Max(-1, Math.Floor(ToSample(line.Record, Last) + 1e-7)));
            low = double.PositiveInfinity;
            high = double.NegativeInfinity;
            if (from > to) return false;
            int firstValue = from;
            while (firstValue <= to && double.IsNaN(line.Data[firstValue])) firstValue++;
            if (firstValue > to) return true;
            int lowIndex, highIndex;
            SampleExtrema.For(line.Data).Find(firstValue, to, out lowIndex, out highIndex);
            low = line.Data[lowIndex];
            high = line.Data[highIndex];
            WaveTrace.ApplyTransform(line.Inverted, line.Multiplier, ref low, ref high);
            return true;
        }

        public bool Extents(out double min, out double max)
        {
            min = double.PositiveInfinity;
            max = double.NegativeInfinity;
            foreach (var line in Traces)
            {
                int a, b;
                double l, h;
                if (Limits(line, out a, out b, out l, out h))
                {
                    min = Math.Min(min, l);
                    max = Math.Max(max, h);
                }
            }

            return min <= max;
        }

        public float X(Rectangle a, double sample)
        {
            return Last <= First ? a.Left + a.Width / 2f : a.Left + (float)((sample - First) * a.Width / (Last - (double)First));
        }

        public int Index(Rectangle a, int px)
        {
            return SampleIndex(First, Last, a, px);
        }

        internal static int SampleIndex(int first, int last, Rectangle a, int px)
        {
            return first + (int)Math.Round((last - (double)first) * Math.Max(0, Math.Min(1, (px - a.Left) / (double)Math.Max(1, a.Width))));
        }

        // Spans are inclusive endpoint differences; the zoom ratio acts on the number of samples.
        public static int WheelSpan(int span, int fullSpan, int delta)
        {
            if (delta == 0) return span;
            double samples = (span + 1.0) * Math.Pow(0.65, delta / 120.0);
            return (int)(Math.Min(fullSpan + 1.0, Math.Max(4, Math.Round(samples))) - 1);
        }

        public static float Y(Rectangle a, double v, double min, double max)
        {
            double span = max - min;
            if (span <= 0 || double.IsNaN(v) || double.IsInfinity(v))
                return a.Bottom - a.Height * 0.5f;
            double fraction = Math.Max(-2, Math.Min(3, (v - min) / span));
            return a.Bottom - (float)(fraction * a.Height);
        }

        static double Tick(double rough)
        {
            double unit = Math.Pow(10, Math.Floor(Math.Log10(rough)));
            double n = rough / unit;
            return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 2.5 ? 2.5 : n <= 5 ? 5 : 10) * unit;
        }

        public void Draw(Graphics g, Rectangle area, Font font, bool focus, out double min, out double max)
        {
            DrawMeasured(g, area, font, focus, out min, out max);
        }

        public Rectangle DrawMeasured(Graphics g, Rectangle area, Font font, bool focus, out double min, out double max)
        {
            var previousHint = g.TextRenderingHint;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (previousHint != TextRenderingHint.AntiAliasGridFit)
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var t = Theme;
            if (FixedMin.HasValue && FixedMax.HasValue)
            {
                min = FixedMin.Value;
                max = FixedMax.Value;
            }
            else if (!Extents(out min, out max))
            {
                min = -1;
                max = 1;
            }

            if (min == max)
            {
                double pad = Math.Max(1, Math.Abs(min) * 0.2);
                min -= pad;
                max += pad;
            }

            using (var grid = new Pen(t.GridMajor)
            {
                DashStyle = DashStyle.Dash
            }

            )
            using (var zero = new Pen(t.GridZero))
            using (var ink = new SolidBrush(t.TextSecondary))
            using (var unitFormat = StringFormat.GenericTypographic)
            using (var right = new StringFormat
            {
                Alignment = StringAlignment.Far,
                LineAlignment = StringAlignment.Center
            }

            )
            using (var center = new StringFormat
            {
                Alignment = StringAlignment.Center
            }

            )
            {
                int count = Math.Max(2, Math.Min(focus ? 7 : 5, area.Height / (font.Height + 3)));
                double step = Tick((max - min) / count);
                double intervals = Math.Floor(max / step) - Math.Ceiling(min / step);
                double halfStepPixels = area.Height * (step / (max - min)) / 2;
                if (intervals < 1 || (intervals < 2 && halfStepPixels >= font.Height + 2))
                    step /= 2;
                var ticks = new List<KeyValuePair<double, SizeF>>();
                float widest = 0;
                for (double tick = Math.Ceiling(min / step) * step; tick <= max + step * 1e-9; tick += step)
                {
                    SizeF size = g.MeasureString(F(tick), font);
                    ticks.Add(new KeyValuePair<double, SizeF>(tick, size));
                    widest = Math.Max(widest, size.Width);
                    if (tick + step == tick) break;
                }
                int left = Math.Min(area.Right - 1, Math.Max(area.Left, (int)Math.Ceiling(widest) + 7));
                area = Rectangle.FromLTRB(left, area.Top, area.Right, area.Bottom);
                foreach (var tick in ticks)
                {
                    float y = Y(area, tick.Key, min, max);
                    g.DrawLine(Math.Abs(tick.Key) < step * 1e-9 ? zero : grid, area.Left, y, area.Right, y);
                    float half = tick.Value.Height / 2;
                    float labelY = Math.Max(half, Math.Min(y, area.Bottom - half));
                    g.DrawString(F(tick.Key), font, ink, new PointF(area.Left - 6, labelY), right);
                }

                float unitRight = area.Left - 6;
                foreach (var tick in XTicks(focus))
                {
                    float x = X(area, tick.Key);
                    g.DrawLine(grid, x, area.Top, x, area.Bottom);
                    string label = tick.Value;
                    float width = g.MeasureString(label, font).Width;
                    x = Math.Min(g.VisibleClipBounds.Right - width / 2, Math.Max(area.Left + 4 + width / 2, x));
                    g.DrawString(label, font, ink, new PointF(x, area.Bottom + 1), center);
                    unitRight = Math.Min(unitRight, x - width / 2 - 4);
                }

                unitFormat.Alignment = StringAlignment.Far;
                float unitWidth = g.MeasureString("mV", font, PointF.Empty, unitFormat).Width;
                g.DrawString("mV", font, ink, new PointF(Math.Max(unitWidth, unitRight), area.Bottom + 1), unitFormat);
            }

            var state = g.Save();
            g.SetClip(Rectangle.Inflate(area, 2, 2));
            var triggerPositions = new HashSet<int>();
            if (TriggerLines)
            {
                using (var p = new Pen(t.TriggerLine)
                {
                    DashStyle = DashStyle.Dash
                }

                )
                {
                    foreach (var r in Traces.Select(z => z.Record).Distinct())
                    {
                        float x = X(area, ToAxis(r, r.PreTriggerPoints));
                        if (x >= area.Left && x <= area.Right && triggerPositions.Add((int)x))
                        {
                            g.DrawLine(p, x, area.Top, x, area.Bottom);
                        }

                        if (r.TriggerSource != "从卡同步" && r.Trigger == "模拟边沿" && r.ThresholdMillivolts >= min && r.ThresholdMillivolts <= max)
                        {
                            float y = Y(area, r.ThresholdMillivolts, min, max);
                            using (var threshold = new Pen(Color.FromArgb(120, t.TriggerLine))
                            {
                                DashStyle = DashStyle.Dot
                            }

                            )
                                g.DrawLine(threshold, area.Left, y, area.Right, y);
                        }
                    }
                }
            }

            foreach (var line in Traces)
                DrawLine(g, area, line, min, max, focus ? 2f : 1.6f);
            var triggerLabels = new List<RectangleF>();
            foreach (int x in triggerPositions)
            {
                var box = MarkerBox(g, area, font, x, "T=0 (P)");
                triggerLabels.Add(box);
                DrawMarkerLabel(g, box, font, "T=0 (P)", t.TriggerLine);
            }
            if (ReferenceIndex.HasValue && ReferenceIndex >= First && ReferenceIndex <= Last)
            {
                float x = X(area, ReferenceIndex.Value);
                using (var pen = new Pen(t.Warning) { DashStyle = DashStyle.DashDot })
                    g.DrawLine(pen, x, area.Top, x, area.Bottom);
                var box = MarkerBox(g, area, font, x, "A");
                foreach (var trigger in triggerLabels)
                {
                    if (!box.IntersectsWith(trigger)) continue;
                    if (trigger.Left - box.Width - 2 >= area.Left) box.X = trigger.Left - box.Width - 2;
                    else if (trigger.Right + box.Width + 2 <= area.Right) box.X = trigger.Right + 2;
                    else box.Y = Math.Min(area.Bottom - box.Height, trigger.Bottom + 1);
                }
                DrawMarkerLabel(g, box, font, "A", t.Warning);
            }
            g.Restore(state);
            g.TextRenderingHint = previousHint;
            return area;
        }

        static RectangleF MarkerBox(Graphics g, Rectangle area, Font font, float x, string label)
        {
            SizeF size = g.MeasureString(label, font);
            float width = size.Width + 4;
            return new RectangleF(Math.Max(area.Left, Math.Min(x + 2, area.Right - width)), area.Top, width, size.Height);
        }

        void DrawMarkerLabel(Graphics g, RectangleF box, Font font, string label, Color color)
        {
            using (var back = new SolidBrush(Color.FromArgb(205, Theme.CanvasBack)))
            using (var ink = new SolidBrush(color))
            {
                g.FillRectangle(back, box);
                g.DrawString(label, font, ink, box.Left + 2, box.Top);
            }
        }

        void DrawLine(Graphics g, Rectangle a, WaveTrace line, double min, double max, float weight)
        {
            int first = (int)Math.Max(0, Math.Min(line.Data.Length, Math.Floor(ToSample(line.Record, First))));
            int last = (int)Math.Min(line.Data.Length - 1, Math.Max(-1, Math.Ceiling(ToSample(line.Record, Last))));
            if (last < first)
                return;
            int capacity = Math.Min(last - first + 1, Math.Max(16, a.Width * 4));
            var pts = new List<PointF>(capacity);
            using (var pen = line.CreatePen(Theme, weight))
            {
                Action flush = delegate
                {
                    if (pts.Count > 1)
                        g.DrawLines(pen, pts.ToArray());
                    else if (pts.Count == 1)
                        using (var b = new SolidBrush(pen.Color))
                            g.FillEllipse(b, pts[0].X - 3, pts[0].Y - 3, 6, 6);
                    pts.Clear();
                };
                Action<int> add = delegate (int i)
                {
                    double val = line.Scale * line.Data[i];
                    if (double.IsNaN(val) || double.IsInfinity(val))
                    {
                        flush();
                        return;
                    }
                    pts.Add(new PointF(X(a, ToAxis(line.Record, i)), Y(a, val, min, max)));
                };
                int bucket = Math.Max(1, (int)Math.Ceiling((last - first + 1.0) / Math.Max(1, a.Width)));
                var extrema = SampleExtrema.For(line.Data);
                for (int i = first; i <= last; i += bucket)
                {
                    int end = Math.Min(last, i + bucket - 1), lo = i, hi = i;
                    if (end > i) extrema.Find(i, end, out lo, out hi);

                    add(i);
                    int u = Math.Min(lo, hi), v = Math.Max(lo, hi);
                    if (u > i && u < end)
                        add(u);
                    if (v > i && v < end && v != u)
                        add(v);
                    if (end > i)
                        add(end);
                }
                flush();
            }
        }

        public static void Hud(Graphics g, Rectangle bounds, int x, int y, string text, UiTheme t)
        {
            var font = UiTheme.MonoLarge;
            const int gap = 3, paddingX = 9;
            if (bounds.Width <= 2 * paddingX || bounds.Height <= 6) return;
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            var heights = new int[lines.Length];
            int width = 0, height = gap * (lines.Length - 1);
            for (int i = 0; i < lines.Length; i++)
            {
                Size size = Size.Ceiling(g.MeasureString(lines[i], font, bounds.Width - 2 * paddingX));
                width = Math.Max(width, size.Width);
                heights[i] = Math.Max(size.Height, (int)Math.Ceiling(font.GetHeight(g)));
                height += heights[i];
            }
            int w = Math.Min(bounds.Width, width + 2 * paddingX), h = Math.Min(bounds.Height, height + 6);
            int left = x + 12 + w <= bounds.Right ? x + 12 : x - 12 - w;
            var rect = new Rectangle(Math.Max(bounds.Left, Math.Min(bounds.Right - w, left)), Math.Max(bounds.Top, Math.Min(bounds.Bottom - h, y)), w, h);
            Rounded.Box(g, rect, 5, t.HudBack, t.HudBorder);
            using (var ink = new SolidBrush(t.TextPrimary))
            {
                var state = g.Save();
                var inner = Rectangle.Inflate(rect, -paddingX, -3);
                g.SetClip(inner, System.Drawing.Drawing2D.CombineMode.Intersect);
                int top = inner.Top;
                for (int i = 0; i < lines.Length; i++)
                {
                    g.DrawString(lines[i], font, ink, new Rectangle(inner.Left, top, inner.Width, heights[i]));
                    top += heights[i] + gap;
                }
                g.Restore(state);
            }
        }
    }

    static class WavePngExport
    {
        const int HeaderHeight = 88;
        const int PlotPadding = 40;

        sealed class LegendItem
        {
            public WaveTrace Trace;
            public string Text;
            public int X, Y;
        }

        static List<LegendItem> MeasureLegend(Graphics g, PlotView view, Font body, int width, bool multiChannel)
        {
            var items = new List<LegendItem>();
            int x = 30, y = 0, entriesOnRow = 0;
            foreach (var trace in view.Traces)
            {
                int first, last;
                double lo, hi;
                bool any = view.Limits(trace, out first, out last, out lo, out hi);
                string stats = any ? "  min " + PlotView.F(lo) + "  max " + PlotView.F(hi) + "  Vpp " + PlotView.F(hi - lo) + " mV" : "  无采样点";
                string text = trace.Label + stats;
                int itemWidth = (int)Math.Ceiling(g.MeasureString(text, body).Width) + (multiChannel ? 54 : 14) + 14;
                if (entriesOnRow > 0 && (x + itemWidth > width - 30 || (multiChannel && entriesOnRow == 5)))
                {
                    x = 30;
                    y += 27;
                    entriesOnRow = 0;
                }
                items.Add(new LegendItem { Trace = trace, Text = text, X = x, Y = y });
                x += itemWidth;
                entriesOnRow++;
            }
            if (view.ReferenceIndex.HasValue)
            {
                string text = "A #" + view.ReferenceIndex.Value.ToString(CultureInfo.InvariantCulture);
                if (x + g.MeasureString(text, body).Width > width - 30) { x = 30; y += 27; }
                items.Add(new LegendItem { Text = text, X = x, Y = y });
            }
            return items;
        }

        static int PlotOffset(List<LegendItem> items)
        {
            return (items.Count == 0 ? 0 : items[items.Count - 1].Y) + PlotPadding;
        }

        static void DrawLegend(Graphics g, IEnumerable<LegendItem> items, int top, Font font, Brush ink, UiTheme theme, bool multiChannel)
        {
            foreach (var item in items)
            {
                int x = item.X, y = top + item.Y;
                if (item.Trace == null)
                {
                    using (var amber = new SolidBrush(theme.Warning))
                        g.DrawString(item.Text, font, amber, x, y);
                    continue;
                }
                if (multiChannel)
                {
                    using (var pen = item.Trace.CreatePen(theme, 2f))
                        g.DrawLine(pen, x, y + 11, x + 48, y + 11);
                }
                else
                {
                    using (var swatch = new SolidBrush(theme.Channels[item.Trace.ColorIndex % theme.Channels.Length]))
                        g.FillEllipse(swatch, x, y + 6, 9, 9);
                }
                g.DrawString(item.Text, font, ink, x + (multiChannel ? 54 : 14), y);
            }
        }

        public static void Write(string path, List<PlotView> views, bool single, bool overlay, string mode, string axis)
        {
            int width = single ? 1600 : 1800, height = single ? 540 : overlay ? 960 : 110 + views.Count * 300;
            var theme = views[0].Theme;
            int[] channels = overlay ? views[0].Traces.Select(trace => trace.Channel).Distinct().OrderBy(ch => ch).ToArray() : new int[0];
            bool multiChannel = channels.Length > 1;
            string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var body = new Font("Microsoft YaHei UI", 11))
                {
                    List<List<LegendItem>> legends;
                    // Use the same bitmap DPI and GDI+ text metrics for measuring and rendering.
                    using (var measureSurface = new Bitmap(1, 1))
                    using (var measure = Graphics.FromImage(measureSurface))
                    {
                        measure.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        legends = views.Select(v => MeasureLegend(measure, v, body, width, multiChannel)).ToList();
                    }
                    if (overlay) height = Math.Max(height, HeaderHeight + PlotOffset(legends[0]) + 640 + PlotPadding);
                    using (var bmp = new Bitmap(width, height))
                    using (var g = Graphics.FromImage(bmp))
                    using (var heading = new Font("Microsoft YaHei UI", 17, FontStyle.Bold))
                    using (var axisFont = new Font("Consolas", 11))
                    using (var ink = new SolidBrush(theme.TextPrimary))
                    {
                        g.Clear(theme.CanvasBack);
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        var r = views[0].Reference;
                        string title = single ? Caption(r) : "多卡纵向对比";
                        if (overlay)
                            title = (multiChannel ? "多通道叠加对比 · " : "同通道叠加对比 · ") + string.Join(" / ", channels.Select(ch => "CH" + ch));
                        g.DrawString(title, heading, ink, 28, 14);
                        g.DrawString(mode + "   /   " + axis + "   /   " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "   /   " + Meta(r), body, ink, 28, 53);
                        int row = (height - HeaderHeight) / views.Count;
                        for (int i = 0; i < views.Count; i++)
                        {
                            var v = views[i];
                            int top = HeaderHeight + i * row;
                            if (!single && !overlay)
                                g.DrawString(Caption(v.Reference) + "    " + Meta(v.Reference), body, ink, 28, top);
                            int legendTop = top + (single || overlay ? 0 : 24);
                            DrawLegend(g, legends[i], legendTop, body, ink, theme, multiChannel);
                            int plotTop = legendTop + PlotOffset(legends[i]);
                            var area = new Rectangle(94, plotTop, width - 150, Math.Max(20, top + row - PlotPadding - plotTop));
                            double mn, mx;
                            v.Draw(g, area, axisFont, true, out mn, out mx);
                        }
                        bmp.Save(temp, ImageFormat.Png);
                    }
                }

                if (File.Exists(path))
                    File.Replace(temp, path, null);
                else
                    File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
        }

        internal static string Caption(StoredRecord r)
        {
            return "第" + r.CardIndex + "张卡 · 第" + r.RoundNumber + "轮 · " + r.Model + " · " + r.SlotLabel;
        }

        static string Meta(StoredRecord r)
        {
            string trigger = r.TriggerSource;
            if (trigger != "从卡同步" && r.Trigger == "软件触发")
                trigger = "软件触发";
            else if (trigger != "从卡同步")
            {
                trigger += " " + r.Trigger + " " + r.Edge;
                if (r.Trigger == "模拟边沿")
                    trigger += " " + PlotView.F(r.ThresholdMillivolts) + " mV";
            }
            return r.SampleRateHertz + " Hz   N " + r.TotalPoints + "   P " + r.PreTriggerPoints + "   " + r.Range + "   " + trigger;
        }
    }
}
