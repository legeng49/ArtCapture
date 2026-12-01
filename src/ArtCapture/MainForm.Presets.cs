using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed partial class MainForm
    {
        PresetStore presetStore;
        readonly PanelSlotStore panelSlots = new PanelSlotStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArtCapture", "PanelSlots"));
        ModernButton presetButton;
        bool batchingParticipation;
        readonly Dictionary<string, CardPreset> pendingCards = new Dictionary<string, CardPreset>(StringComparer.OrdinalIgnoreCase);
        string pendingTarget;
        string[] presetCardOrder = new string[0];

        bool RememberAcquisition { get { return !session.Simulated && PreferencesEnabled; } }
        bool CanChangePreset { get { return !detectingCards && !AcquisitionSettingsLocked && offlineRecords == null; } }

        void InstallPresetMenu(SectionCard panel)
        {
            presetStore = new PresetStore(RememberAcquisition ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArtCapture", "presets.json") : null);
            presetButton = Command("方案 ▾", ShowPresetMenu);
            presetButton.Name = "presetMenu";
            presetButton.AccessibleName = "参数方案";
            panel.Controls.Add(presetButton);
        }

        void PresetCommand(Action action)
        {
            if (!CanChangePreset) return;
            try { action(); }
            catch (Exception ex) { actionNote.Text = "参数方案操作失败。" + ex.Message; }
        }

        void ShowPresetMenu()
        {
            PresetCommand(delegate {
                string[] names = presetStore.Names();
                var menu = new ContextMenuStrip { Font = Font };
                menu.Items.Add("保存当前为方案…", null, delegate { PresetCommand(SaveNamedPreset); });
                if (names.Length > 0)
                {
                    menu.Items.Add(new ToolStripSeparator());
                    var remove = new ToolStripMenuItem("删除方案");
                    foreach (string item in names)
                    {
                        string name = item;
                        menu.Items.Add(name.Replace("&","&&"), null, delegate {
                            PresetCommand(delegate { ApplyPreset(presetStore.Load(name)); actionNote.Text = "已加载方案 " + name + PendingSummary(); });
                        });
                        remove.DropDownItems.Add(name.Replace("&","&&"), null, delegate {
                            PresetCommand(delegate {
                                if (MessageBox.Show(this,"删除参数方案“" + name + "”？","删除方案",MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                                presetStore.Delete(name);
                                actionNote.Text = "已删除方案 " + name;
                            });
                        });
                    }
                    menu.Items.Add(new ToolStripSeparator());
                    menu.Items.Add(remove);
                }
                menu.Closed += delegate { BeginInvoke((Action)menu.Dispose); };
                menu.Show(presetButton, new Point(0, presetButton.Height));
            });
        }

        void SaveNamedPreset()
        {
            using (var dialog = new ExportDialog(this, "保存参数方案", 338, 112))
            {
                var label = new Label { Text = "方案名称", AutoSize = true, Location = new Point(dialog.Px(12), dialog.Px(10)) };
                var name = new TextBox { MaxLength = 64, Left = dialog.Px(12), Top = dialog.Px(35), Width = dialog.Px(314) };
                var ok = new ModernButton { Text = "保存", DialogResult = DialogResult.OK, Enabled = false };
                var cancel = new ModernButton { Text = "取消", DialogResult = DialogResult.Cancel };
                ok.SetBounds(dialog.Px(174), dialog.Px(72), dialog.Px(72), dialog.Px(28));
                cancel.SetBounds(dialog.Px(254), dialog.Px(72), dialog.Px(72), dialog.Px(28));
                name.TextChanged += delegate { ok.Enabled = name.Text.Trim().Length > 0; };
                dialog.Controls.AddRange(new Control[] { label, name, ok, cancel });
                dialog.AcceptButton = ok;
                dialog.CancelButton = cancel;
                dialog.ActiveControl = name;
                UiTheme.Apply(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string key = name.Text.Trim();
                if (presetStore.Names().Contains(key, StringComparer.OrdinalIgnoreCase) &&
                    MessageBox.Show(this,"覆盖已有方案“" + key + "”？","保存参数方案",MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                presetStore.Save(key, CapturePreset());
                actionNote.Text = "已保存方案 " + key + (RememberAcquisition ? "" : "（仅本次会话）");
            }
        }

        AcquisitionPreset CapturePreset()
        {
            int mask = CheckedChannelMask();
            return new AcquisitionPreset {
                Mode = modeCombo.SelectedIndex, Target = SelectedDeviceId(), Channels = mask,
                Hertz = CurrentSampleRateHertz(), Unit = sampleRateUnit.Text, Points = (int)totalPoints.Value,
                PreTrigger = (int)preTrigger.Value, WaitSeconds = (int)triggerWait.Value,
                Cards = rows.Select(row => row.GetPreset()).ToArray()
            };
        }

        void ApplyPreset(AcquisitionPreset preset)
        {
            if (!CanChangePreset) return;
            CancelCardDrag();
            StopCardAnimation();
            preset.Validate();
            sampleRateUnit.SelectedItem = preset.Unit;
            SetSampleRateHertz(preset.Hertz);
            totalPoints.Value = preset.Points;
            preTrigger.Value = preset.PreTrigger;
            triggerWait.Value = preset.WaitSeconds;
            SetChannelMode(preset.Channels);
            modeCombo.SelectedIndex = preset.Mode;
            presetCardOrder = preset.Cards.Select(card => card.DeviceId).ToArray();
            pendingCards.Clear();
            foreach (var card in preset.Cards) pendingCards.Add(card.DeviceId, card);
            pendingTarget = preset.Target;
            ApplyPendingCards();
        }

        string PendingSummary()
        {
            return pendingCards.Count == 0 ? "。" : "；" + pendingCards.Count + " 张卡待核对资源名、型号与量程。";
        }

        void ApplyPendingCards()
        {
            if (!CanChangePreset || (pendingCards.Count == 0 && pendingTarget == null)) return;
            string target = SelectedDeviceId();
            WithIndependentRows(delegate {
                foreach (var row in rows)
                {
                    CardPreset card;
                    if (!pendingCards.TryGetValue(row.DeviceId, out card) ||
                        row.Source.DiscoveryIssue != null || !row.SetPreset(card)) continue;
                    pendingCards.Remove(row.DeviceId);
                    deviceInversions[row.DeviceId] = card.InvertedChannels;
                    WaveFrame frame;
                    if (waveFrames.TryGetValue(row.DeviceId, out frame) && !frame.OfflineReview)
                        frame.SetInvertedChannels(card.InvertedChannels);
                    if (string.Equals(row.DeviceId, pendingTarget, StringComparison.OrdinalIgnoreCase) && row.Participating)
                    {
                        target = row.DeviceId;
                        pendingTarget = null;
                    }
                }
            });
            var ordered = rows.OrderBy(row => {
                int index = Array.FindIndex(presetCardOrder, id => string.Equals(id, row.DeviceId, StringComparison.OrdinalIgnoreCase));
                return index < 0 ? int.MaxValue : index;
            }).ToArray();
            if (!rows.SequenceEqual(ordered))
            {
                cardFlow.SuspendLayout();
                try
                {
                    rows.Clear();
                    rows.AddRange(ordered);
                    for (int i = 0; i < rows.Count; i++) cardFlow.Controls.SetChildIndex(rows[i], i);
                    RefreshCardOrder(target);
                }
                finally { cardFlow.ResumeLayout(); }
            }
            else RebuildTargetCombo(target);
            if (waveFrames.Count != 0) { overlay.InvalidateInversion(); UpdateComparison(); }
        }

        void RestoreLastPreset()
        {
            if (!RememberAcquisition) return;
            targetCombo.SelectionChangeCommitted += delegate { pendingTarget = null; };
            PresetCommand(delegate {
                var saved = presetStore.LoadLast();
                if (saved == null) return;
                ApplyPreset(saved);
                actionNote.Text = "已恢复上次采集参数" + PendingSummary();
            });
        }

        void SaveLastPresetNow()
        {
            if (!RememberAcquisition || presetStore == null) return;
            var snapshot = CapturePreset();
            if (pendingTarget != null) snapshot.Target = pendingTarget;
            if (pendingCards.Count != 0)
            {
                var cards = snapshot.Cards.Concat(pendingCards.Values
                    .Where(card => !snapshot.Cards.Any(current => string.Equals(current.DeviceId, card.DeviceId, StringComparison.OrdinalIgnoreCase))));
                snapshot.Cards = cards.OrderBy(card => {
                    int index = Array.FindIndex(presetCardOrder, id => string.Equals(id, card.DeviceId, StringComparison.OrdinalIgnoreCase));
                    return index < 0 ? int.MaxValue : index;
                }).Take(5).ToArray();
            }
            presetStore.SaveLast(snapshot);
            if (analysis != null) analysis.SavePreferences();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try { SaveLastPresetNow(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "上次采集参数保存失败", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            base.OnFormClosed(e);
        }

        void WithIndependentRows(Action edit)
        {
            bool wasLinked = propagatingCardEdit, wasBatching = batchingParticipation;
            propagatingCardEdit = batchingParticipation = true;
            try { edit(); }
            finally { propagatingCardEdit = wasLinked; batchingParticipation = wasBatching; }
        }

        void ChangeParticipation(CardRow only)
        {
            if (!CanChangePreset) return;
            string target = only == null ? SelectedDeviceId() : only.DeviceId;
            WithIndependentRows(delegate { foreach (var row in rows) row.SetParticipation(only == null || row == only); });
            RebuildTargetCombo(target);
        }

        void SetAllSoftwareTriggers()
        {
            if (!CanChangePreset || rows.Count == 0) return;
            WithIndependentRows(delegate { foreach (CardRow row in rows) row.UseSoftwareTrigger(); });
            actionNote.Text = "已将全部 " + rows.Count + " 张卡的触发源设为软件触发。";
        }

        void CopyCardSettings(CardRow origin)
        {
            if (!CanChangePreset || rows.Count < 2) return;
            int count = 0;
            WithIndependentRows(delegate {
                foreach (var row in rows) if (row != origin && row.CopyFrom(origin)) count++;
            });
            actionNote.Text = "已将第" + origin.Index + "张卡的设置复制到 " + count + " 张兼容卡。";
        }

        sealed partial class CardRow
        {
            public CardPreset GetPreset()
            {
                return new CardPreset { DeviceId = DeviceId, Model = ModelName, Participating = Participating,
                    Range = rangeBox.Text, Source = sourceBox.Text, Channel = channelBox.SelectedIndex,
                    Edge = edgeBox.Text, Threshold = thresholdBox.Value, InvertedChannels = host.DeviceInversions(DeviceId) };
            }

            public bool SetPreset(CardPreset saved)
            {
                if (!string.Equals(ModelName, saved.Model, StringComparison.OrdinalIgnoreCase) ||
                    !rangeBox.Items.Contains(saved.Range)) return false;
                rangeBox.SelectedItem = saved.Range;
                sourceBox.SelectedItem = saved.Source;
                channelBox.SelectedIndex = saved.Channel;
                edgeBox.SelectedItem = saved.Edge;
                thresholdBox.Value = saved.Threshold;
                SetParticipation(saved.Participating);
                return true;
            }

            public void SetParticipation(bool included) { participation.Checked = included; }

            public void UseSoftwareTrigger() { sourceBox.SelectedItem = "软件触发"; }

            void InstallCardMenu()
            {
                var menu = new ContextMenuStrip();
                menu.Items.Add("仅采集此卡", null, delegate { host.ChangeParticipation(this); }).Name = "onlyThisCard";
                menu.Items.Add("全部卡参与采集", null, delegate { host.ChangeParticipation(null); }).Name = "participateAll";
                menu.Items.Add("将本卡设置复制到其余兼容卡", null, delegate { host.CopyCardSettings(this); }).Name = "copyCardSettings";
                menu.Items.Add("全部卡设为软件触发", null, delegate { host.SetAllSoftwareTriggers(); }).Name = "allSoftwareTrigger";
                if (!host.session.Simulated)
                    menu.Items.Add("核对并登记面板槽号…", null, delegate { EditPanelSlot(); }).Name = "physicalSlot";
                menu.Opening += delegate {
                    foreach (ToolStripItem item in menu.Items) item.Enabled = host.CanChangePreset;
                    menu.Items["copyCardSettings"].Enabled = host.CanChangePreset && host.rows.Count > 1;
                    if (menu.Items["physicalSlot"] != null)
                        menu.Items["physicalSlot"].Enabled = host.CanChangePreset && source.DiscoveryIssue == null;
                };
                ContextMenuStrip = menu;
                participation.ContextMenuStrip = menu;
                slotInfo.ContextMenuStrip = menu;
                Disposed += delegate { menu.Dispose(); };
            }

            public void EditPanelSlot()
            {
                if (!host.CanChangePreset || source.DiscoveryIssue != null) return;
                RefreshSlotBinding(host.session.Probe == null ? null : host.session.Probe.SlotDevices);
                using (var dialog = new Form { Text = "核对面板槽号 · " + resourceName,
                    StartPosition = FormStartPosition.CenterParent, Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog,
                    MinimizeBox = false, MaximizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink })
                using (var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true,
                    WrapContents = false, FlowDirection = FlowDirection.TopDown, Padding = new Padding(host.Px(12)) })
                {
                    var note = new Label { AutoSize = true, Text = "请先核对面板插槽。填 0 可清除登记。\n" +
                        (!host.RememberAcquisition ? "当前仅在本次会话中登记。" : SlotBinding.Length > 0 ?
                        (SlotBinding.StartsWith("topo:") ? "按机箱拓扑与固件恢复；更换同型同固件板卡后请人工复核。" : "下次检测到同卡同位置时自动恢复。") : "本机尚不能验证板卡身份和位置，下次将提示上次登记值。") };
                    note.MaximumSize = new Size(host.Px(340), 0);
                    int bus = host.session.Probe == null ? 0 : SlotEvidence.Resolve(host.session.Probe.SlotDevices, resourceName);
                    note.Text += "\n总线上报：" + (bus == 0 ? "无" : bus.ToString()) + "　上次登记：" + (previousSlot == 0 ? "无" : previousSlot.ToString());
                    var cancel = new ModernButton { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
                    var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
                    var number = new ThemedNumericUpDown { Minimum = 0, Maximum = 255,
                        Value = source.PhysicalSlot > 0 ? source.PhysicalSlot : previousSlot };
                    var ok = new ModernButton { Text = "确认", AutoSize = true };
                    layout.Controls.Add(note); layout.Controls.Add(number); buttons.Controls.AddRange(new Control[] {ok, cancel}); layout.Controls.Add(buttons); dialog.CancelButton = cancel;
                    dialog.Controls.Add(layout);
                    ok.Click += delegate {
                        int n = (int)number.Value;
                        if (n > 0 && host.rows.Any(r => r != this && r.Source.PhysicalSlot == n))
                        { MessageBox.Show(dialog, "该槽号已对应其他卡，请重新核对。"); return; }
                        if (host.RememberAcquisition)
                        {
                            try { host.panelSlots.Save(resourceName, n, SlotBinding); }
                            catch (IOException ex) { MessageBox.Show(dialog, "保存槽位失败：" + ex.Message); return; }
                            catch (UnauthorizedAccessException ex) { MessageBox.Show(dialog, "无法写入槽位登记：" + ex.Message); return; }
                        }
                        previousSlot = n;
                        slotNotice = "";
                        ShowPhysicalSlot(n, n > 0);
                        host.RefreshDeviceSummary();
                        dialog.DialogResult = DialogResult.OK;
                    };
                    dialog.AcceptButton = ok;
                    UiTheme.Apply(dialog);
                    dialog.ShowDialog(host);
                }
            }
        }
    }
}
