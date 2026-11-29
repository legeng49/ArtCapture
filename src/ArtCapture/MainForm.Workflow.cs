using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed partial class MainForm
    {
        ModernButton autoSaveCsv, openCsv, openLogs, copyDetails;
        string autoSaveDirectory;
        bool sessionExportDirectoryChosen;
        int lastAutoSavedAttempt;
        bool loadingCsv, writingAutomaticCsv;
        List<StoredRecord> offlineRecords;

        void BuildWorkflowButtons(Panel bar)
        {
            autoSaveCsv = Command("自动保存", ToggleAutoSave);
            autoSaveCsv.Name = "autoSaveCsv";
            autoSaveCsv.Role = ButtonRole.Toggle;
            var directoryMenu = new ContextMenuStrip();
            directoryMenu.Items.Add("更改自动保存目录…", null, delegate
            {
                string chosen = PickDirectory(this, autoSaveDirectory ?? lastExportDirectory, "选择自动保存 CSV 的目录");
                if (!SetAutoSaveDirectory(chosen)) return;
                actionNote.Text = "自动保存目录：" + autoSaveDirectory;
            });
            autoSaveCsv.ContextMenuStrip = directoryMenu;
            autoSaveCsv.Disposed += delegate { directoryMenu.Dispose(); };
            UpdateAutoSaveTip();
            openCsv = Command("打开CSV", OpenCsv);
            openCsv.Name = "openCsv";
            toolbarTips.SetToolTip(openCsv, "离线回看 1～5 张卡的波形 (Ctrl+O)");
            checkUpdate=Command("检查更新",ShowUpdateDialog); checkUpdate.Name="checkUpdate";
            bar.Controls.AddRange(new Control[] { autoSaveCsv, openCsv, checkUpdate });
        }

        void LayoutStatusButtons(int gap, int y)
        {
            int right = openDirectory.Visible ? openDirectory.Left : detailsButton.Left;
            autoSaveCsv.SetBounds(right - Px(83), y, Px(80), Px(24));
            openCsv.SetBounds(autoSaveCsv.Left - Px(79), y, Px(76), Px(24));
            checkUpdate.SetBounds(openCsv.Left-Px(92),y,Px(89),Px(24));
            actionNote.AutoEllipsis = true;
            actionNote.SetBounds(gap, y, Math.Max(1, checkUpdate.Left - 2 * gap), Px(24));
        }

        void ToggleAutoSave()
        {
            if (!autoSaveCsv.Checked)
            {
                bool reuse = (!session.Simulated || sessionExportDirectoryChosen) && Directory.Exists(lastExportDirectory);
                string directory = Directory.Exists(autoSaveDirectory) ? autoSaveDirectory :
                    reuse ? lastExportDirectory : BrowseDirectory(this);
                if (!SetAutoSaveDirectory(directory)) return;
                lastAutoSavedAttempt = rounds.CanEndWait ? rounds.TotalAcquisitions - 1 : rounds.TotalAcquisitions;
            }
            autoSaveCsv.Checked = !autoSaveCsv.Checked;
            UpdateAutoSaveTip();
            autoSaveCsv.Invalidate();
            actionNote.Text = autoSaveCsv.Checked ? "自动保存目录：" + autoSaveDirectory : "已关闭自动保存。";
        }

        void UpdateAutoSaveTip()
        {
            toolbarTips.SetToolTip(autoSaveCsv, autoSaveCsv.Checked ? "自动保存目录：" + autoSaveDirectory + "。右键可更改。" :
                "每轮结束时自动保存已读完的卡。右键可选择目录。");
        }

        bool SetAutoSaveDirectory(string directory)
        {
            if (!Directory.Exists(directory)) return false;
            autoSaveDirectory = directory;
            UpdateAutoSaveTip();
            return true;
        }

        void AutoSavePublishedRound()
        {
            if (!autoSaveCsv.Checked || rounds.CanEndWait || !rounds.CanSave || rounds.TotalAcquisitions <= lastAutoSavedAttempt) return;
            lastAutoSavedAttempt = rounds.TotalAcquisitions;
            ExportRecords(rounds.LastPublished(), autoSaveDirectory, "自动保存", lastAutoSavedAttempt);
        }

        void QuickSave()
        {
            if (!saveButton.Enabled) return;
            if (Directory.Exists(lastExportDirectory))
                ExportRecords(rounds.LastPublished(), lastExportDirectory, "本轮", rounds.TotalAcquisitions);
            else OnSaveClick(this, EventArgs.Empty);
        }

        void BuildDetailsActions(Panel panel)
        {
            openLogs = Command("打开日志目录", delegate
            {
                string dir = LogDirectory();
                if (dir != null) Process.Start("explorer.exe", "\"" + dir + "\"");
                else actionNote.Text = "本机尚未生成采集或设备检测日志。";
            });
            openLogs.Name = "openLogDirectory";
            copyDetails = Command("复制明细", delegate
            {
                try { Clipboard.SetText(string.Join(Environment.NewLine, panel.Controls.OfType<Label>().Select(c => c.Text))); }
                catch (System.Runtime.InteropServices.ExternalException) { actionNote.Text = "剪贴板忙，请重试。"; }
            });
            copyDetails.Name = "copyDetails";
            panel.Controls.AddRange(new Control[] { openLogs, copyDetails });
        }

        static string LogDirectory()
        {
            return new[] { AcquisitionTrace.LastDirectory,
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AcquisitionLogs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArtCapture", "AcquisitionLogs")
            }.FirstOrDefault(Directory.Exists);
        }

        int LayoutDetails(int pad, int width, int height)
        {
            var labels = detailsPanel.Controls.OfType<Label>().ToList();
            int line = Math.Max(Font.Height + 5, Px(24));
            int dh = detailsOpen ? Math.Min(height, labels.Count * line + Px(10)) : 0;
            detailsPanel.SetBounds(pad, height + pad - dh, width, dh);
            copyDetails.SetBounds(width - pad - Px(83), Px(4), Px(83), line);
            openLogs.SetBounds(copyDetails.Left - Px(118), Px(4), Px(115), line);
            if (detailsOpen) openLogs.Enabled = LogDirectory() != null;
            for (int i = 0; i < labels.Count; i++)
                labels[i].SetBounds(pad, Px(6) + i * line, i == 0 ? openLogs.Left - 2 * pad : width - 2 * pad, line);
            return dh;
        }

        async void OpenCsv()
        {
            CloseAnalysis();
            if (loadingCsv || AcquisitionSettingsLocked || detectingCards || closingAfterCleanup) return;
            string[] paths;
            using (var picker = new OpenFileDialog { Multiselect = true, Filter = "ArtCapture CSV (*.csv)|*.csv",
                Title = "选择 1～5 张卡的离线 CSV" })
            {
                if (Directory.Exists(lastExportDirectory)) picker.InitialDirectory = lastExportDirectory;
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                paths = picker.FileNames;
            }
            await LoadCsvFiles(paths);
        }

        async Task LoadCsvFiles(string[] paths)
        {
            CloseAnalysis();
            if (IsDisposed || Disposing || AcquisitionSettingsLocked || detectingCards || closingAfterCleanup) return;
            loadingCsv = true;
            activeExports++;
            UpdateActionButtons();
            actionNote.Text = "正在读取离线 CSV…";
            List<StoredRecord> records = null;
            string error = null;
            try { records = await Task.Run(() => CsvImport.Read(paths)).ConfigureAwait(false); }
            catch (Exception ex) { error = ex.Message; }

            bool dispatched = DispatchToForm(delegate
            {
                try
                {
                    if (IsDisposed || Disposing || closingAfterCleanup) return;
                    if (error != null) { actionNote.Text = "载入 CSV 失败：" + error; return; }
                    var missingTiming = records.Where(r => r.SampleRateHertz == 0).ToList();
                    if (missingTiming.Count == 0 || ConfirmCsvTiming(missingTiming)) ShowOfflineRecords(records);
                    else actionNote.Text = "已取消载入 CSV。";
                }
                catch (Exception ex)
                {
                    if (!IsDisposed && !Disposing && !closingAfterCleanup) actionNote.Text = "载入 CSV 失败：" + ex.Message;
                }
                finally
                {
                    loadingCsv = false;
                    activeExports--;
                    if (!IsDisposed && !Disposing)
                    {
                        if (!closingAfterCleanup) UpdateActionButtons();
                        FinishDeferredClose();
                    }
                }
            });
            if (!dispatched)
            {
                loadingCsv = false;
                System.Threading.Interlocked.Decrement(ref activeExports);
            }
        }

        // Use the form's dispatcher even when the caller supplies a different synchronization context.
        bool DispatchToForm(Action action)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return false;
            try
            {
                if (InvokeRequired) Invoke(action);
                else action();
                return true;
            }
            catch (InvalidOperationException)
            {
                if (!IsDisposed && !Disposing && IsHandleCreated) throw;
                return false;
            }
        }

        bool ConfirmCsvTiming(List<StoredRecord> records)
        {
            using (var dialog = new ExportDialog(this, "确认离线波形时间轴", 548, 50 + (records.Count + 1) * 32 + 40))
            {
                int w = dialog.ClientSize.Width, line = dialog.Px(32), y = dialog.Px(50);
                var hint = new Label { Text = "以下 CSV 缺少匹配的时间参数。请按原采集设置核对采样频率和预触发点 P，再载入波形。", AutoSize = false };
                hint.SetBounds(dialog.Px(12), dialog.Px(8), w - dialog.Px(24), dialog.Px(39)); dialog.Controls.Add(hint);
                int[] x = { dialog.Px(12), dialog.Px(184), dialog.Px(365) };
                string[] headings = { "记录", "采样频率 (Hz)", "预触发点数 P" };
                for (int i = 0; i < x.Length; i++)
                    dialog.Controls.Add(new Label { Text = headings[i], Location = new Point(x[i], y), AutoSize = true });
                var rates = new List<NumericUpDown>(); var offsets = new List<NumericUpDown>();
                foreach (var r in records)
                {
                    y += line;
                    var label = new Label { Text = "卡" + r.CardIndex + " · R" + r.RoundNumber + " · N " + r.TotalPoints, AutoSize = true, Location = new Point(x[0], y + dialog.Px(2)) };
                    var rate = new ThemedNumericUpDown { Minimum = 1000, Maximum = 100000000, Value = CurrentSampleRateHertz(), Width = dialog.Px(155), Location = new Point(x[1], y) };
                    var offset = new ThemedNumericUpDown { Maximum = r.TotalPoints, Value = Math.Min(preTrigger.Value, r.TotalPoints), Width = dialog.Px(144), Location = new Point(x[2], y) };
                    rates.Add(rate); offsets.Add(offset); dialog.Controls.AddRange(new Control[] { label, rate, offset });
                }
                var ok = new ModernButton { Text = "载入波形", DialogResult = DialogResult.OK };
                var cancel = new ModernButton { Text = "取消", DialogResult = DialogResult.Cancel };
                cancel.SetBounds(w - dialog.Px(100), y + line, dialog.Px(84), dialog.Px(28)); ok.SetBounds(cancel.Left - dialog.Px(100), cancel.Top, dialog.Px(94), cancel.Height);
                dialog.Controls.AddRange(new Control[] { ok, cancel }); dialog.AcceptButton = ok; dialog.CancelButton = cancel;
                UiTheme.Apply(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                for (int i = 0; i < records.Count; i++)
                { records[i].SampleRateHertz = (int)rates[i].Value; records[i].PreTriggerPoints = (int)offsets[i].Value; }
                return true;
            }
        }

        void SwitchWaveRecords(List<StoredRecord> records)
        {
            referenceA = null; expanded = null;
            lastReadFrame = null; lastReadRecord = null;
            overlay.ReleaseRecords();
            foreach (var frame in waveFrames.Values) frame.Dispose();
            waveFrames.Clear();
            offlineRecords = records;
            multiReadPanel.Visible = false; delta.Visible = false;
            RefreshPlots(); UpdateActionButtons(); LayoutWorkBody();
        }

        void ShowOfflineRecords(List<StoredRecord> records)
        {
            SwitchWaveRecords(records);
            sourceBadge.Text = "离线 CSV";
            actionNote.Text = "已载入离线 CSV · " + records.Count + " 张卡。";
        }

        void ReturnToCapture()
        {
            SwitchWaveRecords(null);
            sourceBadge.Text = session.Simulated ? "模拟采集" : "硬件采集";
            ShowRoundTexts();
            actionNote.Text = "已返回采集。";
        }
    }
}
