using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed partial class MainForm
    {
        ThemedComboBox sampleRateUnit;
        TextBox totalDurationBox;
        int displayedRateUnit = 2;
        bool changingRateUnit;
        static readonly decimal[] RateFactors = { 1m, 1000m, 1000000m };
        static readonly string[] DurationUnits = { "ns", "µs", "ms", "s", "ks" };

        int CurrentSampleRateHertz()
        {
            decimal hz = decimal.Round(sampleRate.Value * RateFactors[displayedRateUnit], 0, MidpointRounding.AwayFromZero);
            return (int)Math.Max(RoundController.MinimumRateHz, Math.Min(RoundController.MaximumRateHz, hz));
        }

        void SetSampleRateHertz(int hz)
        {
            sampleRate.Value = Math.Max(RoundController.MinimumRateHz, Math.Min(RoundController.MaximumRateHz, hz)) / RateFactors[displayedRateUnit];
        }

        void ChangeRateUnit(object sender, EventArgs e)
        {
            int next = sampleRateUnit.SelectedIndex;
            if (changingRateUnit || next < 0 || next == displayedRateUnit) return;
            int hz = CurrentSampleRateHertz();
            changingRateUnit = true;
            try
            {
                displayedRateUnit = next;
                decimal factor = RateFactors[next];
                sampleRate.Minimum = RoundController.MinimumRateHz / factor;
                sampleRate.Maximum = RoundController.MaximumRateHz / factor;
                sampleRate.DecimalPlaces = next == 0 ? 0 : 3;
                sampleRate.Increment = next == 0 ? 1000m : next == 1 ? 10m : 1m;
                SetSampleRateHertz(hz);
            }
            finally { changingRateUnit = false; }
            OnLimitsChanged(this, EventArgs.Empty);
        }

        internal static string FormatTotalDuration(long points, int sampleRateHz)
        {
            double value = points / (double)sampleRateHz * 1e9;
            int unit = 0;
            while (value >= 10000.0 && unit < DurationUnits.Length - 1)
            {
                value /= 1000.0;
                unit++;
            }
            return value.ToString("0.000", CultureInfo.InvariantCulture) + " " + DurationUnits[unit];
        }

        void BuildSamplingFields()
        {
            sampleRateUnit = new ThemedComboBox {
                Name = "sampleRateUnit", AccessibleName = "采样频率单位", DropDownStyle = ComboBoxStyle.DropDownList,
                Width = Px(58), Margin = Padding.Empty
            };
            sampleRateUnit.Items.AddRange(new object[] { "Hz", "kHz", "MHz" });
            sampleRateUnit.SelectedIndex = displayedRateUnit;
            sampleRate.Parent.Controls.Add(sampleRateUnit);
            sampleRateUnit.SelectedIndexChanged += ChangeRateUnit;
            sampleRate.ValueChanged += delegate { if (!changingRateUnit) OnLimitsChanged(this, EventArgs.Empty); };

            totalDurationBox = new TextBox {
                Name = "totalDuration", AccessibleName = "总采样时间", ReadOnly = true, TabStop = false,
                BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Right, Font = UiTheme.Mono
            };
            var border = new Panel { Name = "durationBorder", Size = new Size(Px(126), sampleRate.Height), Margin = new Padding(0, 2, 0, 0) };
            border.Controls.Add(totalDurationBox);
            border.Layout += delegate {
                totalDurationBox.SetBounds(Px(4), Math.Max(1, (border.ClientSize.Height - totalDurationBox.PreferredHeight) / 2),
                    Math.Max(1, border.ClientSize.Width - 2 * Px(4)), totalDurationBox.PreferredHeight);
            };
            border.Paint += delegate(object sender, PaintEventArgs e) {
                ControlPaint.DrawBorder(e.Graphics, border.ClientRectangle, UiTheme.Current.Border, ButtonBorderStyle.Solid);
            };
            var label = new FieldLabel { Text = "总采样时间", AutoSize = true, Margin = new Padding(0, 6, 6, 0) };
            AddField(numbers, label, border);
            InstallSamplingMenus();
        }

        void RefreshSamplingSummary()
        {
            if (totalDurationBox == null || limitLabel == null || modeCombo == null) return;
            int hz = CurrentSampleRateHertz();
            long n = (long)totalPoints.Value;
            int cards = RoundParticipants().Count();
            int channelsUsed = CheckedChannelCount();
            long cells = cards * (long)channelsUsed * n;
            var theme = UiTheme.Current;
            totalDurationBox.Parent.BackColor = totalDurationBox.BackColor = theme.SubHeaderBack;
            totalDurationBox.ForeColor = AcquisitionSettingsLocked ? theme.TextDisabled : theme.TextSecondary;
            totalDurationBox.Text = FormatTotalDuration(n, hz);
            string tip = string.Format(CultureInfo.InvariantCulture, "预触发时间 {0}\n本轮总点数 {1} 张卡 × {2} 通道 × {3} 点 = {4}",
                FormatTotalDuration((long)preTrigger.Value, hz), cards, channelsUsed, n, cells);
            if (toolbarTips.GetToolTip(totalDurationBox) != tip) toolbarTips.SetToolTip(totalDurationBox, tip);

            string message = "";
            Color ink = theme.TextSecondary;
            if (n > RoundController.MaximumChannelPoints)
            {
                message = "每通道点数 N 超过上限 " + RoundController.MaximumChannelPoints + "。";
                ink = theme.Danger;
            }
            else if (preTrigger.Value > n) { message = "预触发点数 P 不能大于每通道总点数 N。"; ink = theme.Danger; }
            else if (cells >= RoundController.MaximumRoundCells * 8 / 10)
            {
                string level = cells > RoundController.MaximumRoundCells ? "超过上限" :
                    cells == RoundController.MaximumRoundCells ? "已达上限" : "已用 ≥80%";
                message = "本轮 " + cells.ToString(CultureInfo.InvariantCulture) + " 点（" + level + "，上限 20000000）。";
                ink = cells >= RoundController.MaximumRoundCells ? theme.Danger : theme.Warning;
            }
            else message = rounds.CanEndWait ? "等待触发时，点「结束等待」后可修改通道与参数。" : "公共参数应用于本轮所有参与卡。";
            string summary = message + "量程用 V，触发阈值用 mV。";
            if (limitLabel.Text != summary)
            {
                limitLabel.Text = summary;
                if (commonPanel != null && limitLabel.Width > 0 &&
                    limitLabel.GetPreferredSize(new Size(limitLabel.Width, 0)).Height + 2 != limitLabel.Height)
                    LayoutWorkBody();
            }
            limitLabel.ForeColor = AcquisitionSettingsLocked ? theme.TextDisabled : ink;
        }

        void InstallSamplingMenus()
        {
            var rates = new ContextMenuStrip();
            foreach (int hz in new[] { 100000, 1000000, 10000000, 50000000, 100000000 })
            {
                bool khz = hz < 1000000;
                string caption = khz ? "100 kHz" : (hz / 1000000) + " MHz";
                rates.Items.Add(caption, null, delegate {
                    if (AcquisitionSettingsLocked) return;
                    sampleRateUnit.SelectedIndex = khz ? 1 : 2;
                    SetSampleRateHertz(hz);
                });
            }
            var points = new ContextMenuStrip();
            foreach (int n in new[] { 1000, 6400, 10000, 100000, 1000000 })
                points.Items.Add(n.ToString("N0", CultureInfo.InvariantCulture), null,
                    delegate { if (!AcquisitionSettingsLocked) totalPoints.Value = n; });
            var percentages = new ContextMenuStrip();
            foreach (int percent in new[] { 0, 10, 20, 25, 50 })
                percentages.Items.Add(percent == 0 ? "0 (0%)" : percent + "%", null, delegate {
                    if (!AcquisitionSettingsLocked) preTrigger.Value = decimal.Round(totalPoints.Value * percent / 100m, 0, MidpointRounding.AwayFromZero);
                });
            AttachSamplingMenu(sampleRate, rates);
            AttachSamplingMenu(totalPoints, points);
            AttachSamplingMenu(preTrigger, percentages);
        }

        void AttachSamplingMenu(NumericUpDown input, ContextMenuStrip menu)
        {
            input.ContextMenuStrip = menu;
            foreach (Control child in input.Controls) child.ContextMenuStrip = menu;
            menu.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs e) { e.Cancel = AcquisitionSettingsLocked; };
            input.Disposed += delegate { menu.Dispose(); };
        }
    }
}
