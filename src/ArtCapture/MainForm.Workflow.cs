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
        ModernButton autoSaveCsv, openCsv, openLogs, copyDetails, exportDiagnostics;
        ToolStripMenuItem autoSavePngMenuItem;
        string autoSaveDirectory;
        bool sessionExportDirectoryChosen;
        int lastAutoSavedAttempt;
        bool loadingCsv, writingAutomaticCsv;
        bool restoringAutoSave;
        List<StoredRecord> offlineRecords;
        List<AutoSavePngSummary> lastAutoSaveSummaries;

        // The tracking list deliberately keeps only scalar values and small arrays. It must never
        // retain PlotView, StoredRecord or sample buffers after the background export completes.
        sealed class AutoSavePngSummary
        {
            public int CardIndex;
            public int RoundNumber;
            public int First;
            public int Last;
            public bool IsLightTheme;
            public int[] Channels;
            public int[] InvertedChannels;
            public string[] Labels;
        }

        void BuildWorkflowButtons(Panel bar)
        {
            autoSaveCsv = Command("自动保存", ToggleAutoSave);
            autoSaveCsv.Name = "autoSaveCsv";
            autoSaveCsv.Role = ButtonRole.Toggle;
            var directoryMenu = new ContextMenuStrip();
            directoryMenu.Items.Add("更改自动保存目录…", null, delegate
            {
                string chosen = PickDirectory(this, autoSaveDirectory ?? lastExportDirectory, "选择自动保存目录");
                if (!SetAutoSaveDirectory(chosen)) return;
                SaveAutoSavePreferences();
                actionNote.Text = "自动保存目录：" + autoSaveDirectory;
            });
            autoSavePngMenuItem = new ToolStripMenuItem("同时自动保存波形 PNG（浅色背景）")
            {
                Name = "autoSavePngMenuItem",
                CheckOnClick = true,
                Checked = true,
                ToolTipText = "每轮按卡保存 第x槽_第y轮.png，强制浅色背景，仅含该卡当前开启的通道。"
            };
            autoSavePngMenuItem.CheckedChanged += delegate
            {
                if (restoringAutoSave) return;
                SaveAutoSavePreferences();
                UpdateAutoSaveTip();
                if (!AutoSavePngEnabled) lastAutoSaveSummaries = null;
                actionNote.Text = "自动保存模式：" + (AutoSavePngEnabled ? "CSV + 分卡浅色波形 PNG。" : "仅 CSV。");
            };
            directoryMenu.Items.Add(autoSavePngMenuItem);
            RestoreAutoSavePreferences();
            autoSaveCsv.ContextMenuStrip = directoryMenu;
            autoSaveCsv.Disposed += delegate { directoryMenu.Dispose(); };
            UpdateAutoSaveTip();
            openCsv = Command("打开CSV", OpenCsv);
            openCsv.Name = "openCsv";
            toolbarTips.SetToolTip(openCsv, "离线回看 1～5 张卡的波形 (Ctrl+O)");
            checkUpdate=Command("检查更新",ShowUpdateDialog); checkUpdate.Name="checkUpdate";
            tutorialButton = Command("新手教程", ShowTutorialDialog);
            tutorialButton.Name = "tutorialButton";
            tutorialButton.Role = ButtonRole.Primary;
            toolbarTips.SetToolTip(tutorialButton, "打开新手教程与基础功能引导 (F1)");
            editSettingsButton = Command("返回修改设置", EditSettingsFull);
            editSettingsButton.Name = "editSettingsButton";
            editSettingsButton.Role = ButtonRole.Primary;
            editSettingsButton.Visible = false;
            bar.Controls.AddRange(new Control[] { autoSaveCsv, openCsv, checkUpdate, tutorialButton, editSettingsButton });
        }

        void LayoutStatusButtons(int gap, int y)
        {
            int right = openDirectory.Visible ? openDirectory.Left : detailsButton.Left;
            autoSaveCsv.SetBounds(right - Px(83), y, Px(80), Px(24));
            openCsv.SetBounds(autoSaveCsv.Left - Px(79), y, Px(76), Px(24));
            checkUpdate.SetBounds(openCsv.Left-Px(92),y,Px(89),Px(24));
            tutorialButton.SetBounds(checkUpdate.Left - Px(83), y, Px(80), Px(24));
            actionNote.AutoEllipsis = true;
            int width = editSettingsButton.Parent.ClientSize.Width;
            int statusRight = tutorialButton.Left;
            int noteLeft = gap;
            if (width < Px(650))
            {
                y -= modeCombo.Height + Px(4);
                statusRight = width;
                if (editSettingsButton.Visible)
                {
                    editSettingsButton.SetBounds(gap, y, Px(112), modeCombo.Height);
                    noteLeft = editSettingsButton.Right + gap;
                }
            }
            else if (editSettingsButton.Visible)
            {
                if (NeedsStackedToolbar(width))
                    editSettingsButton.SetBounds(gap, y - modeCombo.Height - Px(4), Px(112), modeCombo.Height);
                else
                {
                    editSettingsButton.SetBounds(tutorialButton.Left - Px(116), y, Px(112), Px(24));
                    statusRight = editSettingsButton.Left;
                }
            }
            actionNote.SetBounds(noteLeft, y, Math.Max(1, statusRight - noteLeft - gap), Px(24));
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
            SaveAutoSavePreferences();
            UpdateAutoSaveTip();
            autoSaveCsv.Invalidate();
            if (!autoSaveCsv.Checked) lastAutoSaveSummaries = null;
            actionNote.Text = autoSaveCsv.Checked
                ? "自动保存（" + (AutoSavePngEnabled ? "CSV + 分卡浅色 PNG" : "仅 CSV") + "）：" + autoSaveDirectory
                : "已关闭自动保存。";
        }

        void RestoreAutoSavePreferences()
        {
            if (!RememberAcquisition) return;
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SettingsKey))
                {
                    if (key == null) return;
                    restoringAutoSave = true;
                    try
                    {
                        // The PNG switch is independent of the directory, so restore it even when
                        // the remembered directory has since been removed.
                        if (autoSavePngMenuItem != null)
                            autoSavePngMenuItem.Checked = ReadOption(key, "AutoSavePng", 1, 1) == 1;
                        string path = key.GetValue("AutoSaveDirectory") as string;
                        if (!Directory.Exists(path)) return;
                        autoSaveDirectory = path;
                        autoSaveCsv.Checked = ReadOption(key, "AutoSaveEnabled", 0, 1) == 1;
                    }
                    finally { restoringAutoSave = false; }
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }

        void SaveAutoSavePreferences()
        {
            if (!RememberAcquisition) return;
            SavePreference("AutoSaveDirectory", autoSaveDirectory);
            SavePreference("AutoSaveEnabled", autoSaveCsv.Checked ? 1 : 0);
            SavePreference("AutoSavePng", AutoSavePngEnabled ? 1 : 0);
        }

        bool AutoSavePngEnabled
        {
            get { return autoSavePngMenuItem == null || autoSavePngMenuItem.Checked; }
        }

        void UpdateAutoSaveTip()
        {
            string mode = AutoSavePngEnabled ? "CSV + 分卡浅色波形 PNG" : "仅 CSV";
            toolbarTips.SetToolTip(autoSaveCsv, autoSaveCsv.Checked
                ? "自动保存目录：" + autoSaveDirectory + "。当前：" + mode + "。右键可更改。"
                : "每轮结束时自动保存已读完的卡（" + mode + "）。右键可选择目录。");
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
            List<StoredRecord> records = rounds.LastPublished();
            string directory = ResolveDatedDirectory(autoSaveDirectory, DateTime.Now);
            if (!AutoSavePngEnabled)
            {
                lastAutoSaveSummaries = null;
                ExportAutoSaveRecords(records, directory, lastAutoSavedAttempt, false, null, 0,
                    AutoSaveModeCaption(records), AutoSaveAxisCaption(), null);
                return;
            }
            // Build every snapshot on the UI thread before RefreshPlots replaces the frames:
            // round 1 has no frame yet, and later rounds would otherwise capture the previous
            // round's StoredRecord. The record passed in here is always this round's publish.
            var views = new List<PlotView>();
            int skipped = 0;
            string snapshotError = null;
            try
            {
                foreach (StoredRecord record in records)
                {
                    PlotView view = BuildAutoSaveView(record);
                    if (view == null || view.Traces.Count == 0)
                    {
                        skipped++;
                        continue;
                    }
                    views.Add(view);
                }
                ApplyAutoSaveAxis(views);
            }
            catch (Exception ex)
            {
                // A snapshot failure must never take down the acquisition event; CSV still lands.
                views.Clear();
                snapshotError = ex.Message;
            }
            var summaries = new List<AutoSavePngSummary>(views.Count);
            foreach (PlotView view in views) summaries.Add(SummarizeAutoSaveView(view));
            lastAutoSaveSummaries = summaries.Count == 0 ? null : summaries;
            ExportAutoSaveRecords(records, directory, lastAutoSavedAttempt, true, views, skipped,
                AutoSaveModeCaption(records), AutoSaveAxisCaption(), snapshotError);
        }

        static AutoSavePngSummary SummarizeAutoSaveView(PlotView view)
        {
            var channels = new List<int>(view.Traces.Count);
            var inverted = new List<int>();
            var labels = new List<string>(view.Traces.Count);
            foreach (WaveTrace trace in view.Traces)
            {
                channels.Add(trace.Channel);
                if (trace.Inverted) inverted.Add(trace.Channel);
                labels.Add(trace.Label);
            }
            return new AutoSavePngSummary
            {
                CardIndex = view.Reference.CardIndex,
                RoundNumber = view.Reference.RoundNumber,
                First = view.First,
                Last = view.Last,
                IsLightTheme = object.ReferenceEquals(view.Theme, UiTheme.Light),
                Channels = channels.ToArray(),
                InvertedChannels = inverted.ToArray(),
                Labels = labels.ToArray()
            };
        }

        // A light-theme snapshot of one card: only its currently displayed channels, with the
        // card's polarity. Frames are reused only when they already show this round's channel set;
        // a first round or a changed channel set therefore starts from every acquired channel.
        PlotView BuildAutoSaveView(StoredRecord record)
        {
            if (record == null || record.Samples == null || record.Channels == null) return null;
            WaveFrame frame;
            waveFrames.TryGetValue(record.DeviceId, out frame);
            bool reuseFrame = frame != null && frame.ShownRecord != null && WaveFrame.SameChannelSet(frame.ShownRecord, record);
            int mask = RecordInversions(record);
            var view = new PlotView
            {
                Reference = record,
                ReferenceIndex = null,
                First = 0,
                Last = Math.Max(0, record.TotalPoints - 1),
                TimeAxis = timeAxis,
                TriggerLines = triggerLines,
                Theme = UiTheme.Light
            };
            for (int i = 0; i < record.Channels.Count && i < record.Samples.Length; i++)
            {
                int channel = record.Channels[i];
                if (record.Samples[i] == null) continue;
                if (reuseFrame && !frame.ShowsChannel(channel)) continue;
                bool inverted = reuseFrame ? frame.IsInverted(channel) : (mask & (1 << channel)) != 0;
                double multiplier = reuseFrame ? frame.ChannelMultiplier(channel) : RecordMultiplier(record, channel);
                view.Traces.Add(new WaveTrace
                {
                    Record = record,
                    Data = record.Samples[i],
                    Channel = channel,
                    ColorIndex = channel,
                    Inverted = inverted,
                    Multiplier = multiplier,
                    Label = WaveTrace.ChannelCaption(channel, inverted, multiplier)
                });
            }
            return view;
        }

        void ApplyAutoSaveAxis(List<PlotView> views)
        {
            double? low = null, high = null;
            if (axisMode == 1)
            {
                foreach (PlotView view in views)
                {
                    double l, h;
                    if (!view.Extents(out l, out h)) continue;
                    low = low.HasValue ? Math.Min(low.Value, l) : l;
                    high = high.HasValue ? Math.Max(high.Value, h) : h;
                }
            }
            foreach (PlotView view in views)
            {
                if (view.Reference == null) continue;
                if (axisMode == 2)
                {
                    double range = PlotView.Range(view.Reference);
                    if (range <= 0) continue;
                    view.FixedMin = -range;
                    view.FixedMax = range;
                }
                else if (axisMode == 1 && low.HasValue && high.HasValue)
                {
                    view.FixedMin = low.Value;
                    view.FixedMax = high.Value;
                }
            }
        }

        static string AutoSaveModeCaption(List<StoredRecord> records)
        {
            return string.Join(" / ", records.Select(record => record.ModeName).Distinct().ToArray());
        }

        string AutoSaveAxisCaption()
        {
            return "纵轴 " + Axes[axisMode] + " · " + (timeAxis ? "相对时间" : "采样点");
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
            exportDiagnostics = Command("导出诊断包", delegate { ExportDiagnostics(); });
            exportDiagnostics.Name = "exportDiagnostics";
            toolbarTips.SetToolTip(exportDiagnostics, "将近期日志、配置和槽位证据保存为 ZIP，供现场排查。");
            panel.Controls.AddRange(new Control[] { exportDiagnostics, openLogs, copyDetails });
        }

        static string ProfileDirectory()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArtCapture");
        }

        static string[] LogDirectories()
        {
            return new[] { AcquisitionTrace.LastDirectory,
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AcquisitionLogs"),
                Path.Combine(ProfileDirectory(), "AcquisitionLogs") };
        }

        static string LogDirectory() { return LogDirectories().FirstOrDefault(Directory.Exists); }

        async void ExportDiagnostics()
        {
            if (IsDisposed || Disposing || closingAfterCleanup || !exportDiagnostics.Enabled) return;
            string path = Environment.GetEnvironmentVariable("ARTCAPTURE_DIAG_ZIP");
            if (string.IsNullOrWhiteSpace(path))
            {
                using (var picker = new SaveFileDialog
                {
                    Title = "导出诊断包", Filter = "ZIP 压缩包 (*.zip)|*.zip", DefaultExt = "zip",
                    FileName = "ArtCapture-Diag-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip",
                    InitialDirectory = Directory.Exists(lastExportDirectory) ? lastExportDirectory :
                        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
                })
                {
                    if (picker.ShowDialog(this) != DialogResult.OK) return;
                    path = picker.FileName;
                }
            }

            // Capture UI state before dispatching file IO to a worker.
            var summary = new System.Text.StringBuilder();
            summary.AppendLine("ArtCapture " + typeof(MainForm).Assembly.GetName().Version + " x64");
            summary.AppendLine("Windows " + Environment.OSVersion.Version + "  " + DateTimeOffset.Now.ToString("o"));
            summary.AppendLine("会话：" + (offlineRecords != null ? "离线 CSV" : session.Simulated ? "模拟" : "硬件")
                + "  已执行采集=" + rounds.TotalAcquisitions + "  卡数=" + rows.Count);
            foreach (CardRow row in rows)
            {
                CardInfo card = row.Source;
                summary.AppendLine("卡" + card.Index + " 型号=" + card.Model + " 资源=" + card.ResourceName +
                    " 设备=" + card.DeviceId + " 槽位=" + card.SlotLabel + " 反转掩码=" +
                    DeviceInversions(card.DeviceId) + " 状态=" + row.StatusText);
            }
            foreach (Label label in detailsPanel.Controls.OfType<Label>()) summary.AppendLine(label.Text);
            string report = summary.ToString();
            string[] logDirectories = LogDirectories();
            string appConfig = typeof(MainForm).Assembly.Location + ".config";
            string profileDirectory = PreferencesEnabled ? ProfileDirectory() : null;
            exportDiagnostics.Enabled = false;
            System.Threading.Interlocked.Increment(ref activeExports);
            UpdateActionButtons();
            actionNote.Text = "正在导出诊断包…";
            try
            {
                await Task.Run(() => DiagnosticBundle.Write(path, report, logDirectories, appConfig, profileDirectory));
                if (!IsDisposed && !Disposing && !closingAfterCleanup)
                    actionNote.Text = "诊断包已导出：" + Path.GetFullPath(path);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing && !closingAfterCleanup)
                    actionNote.Text = "导出诊断包失败：" + ex.Message;
            }
            finally
            {
                System.Threading.Interlocked.Decrement(ref activeExports);
                if (!IsDisposed && !Disposing)
                {
                    exportDiagnostics.Enabled = true;
                    if (!closingAfterCleanup) UpdateActionButtons();
                    FinishDeferredClose();
                }
            }
        }

        int LayoutDetails(int pad, int width, int height)
        {
            var labels = detailsPanel.Controls.OfType<Label>().ToList();
            int line = Math.Max(Font.Height + 5, Px(24));
            int right = width - pad;
            foreach (ModernButton button in new[] { copyDetails, openLogs, exportDiagnostics })
            {
                int buttonWidth = Rounded.TextWidth(button) + Px(16);
                button.SetBounds(right - buttonWidth, Px(4), buttonWidth, line);
                right = button.Left - Px(3);
            }

            bool separate = right - pad < Px(168);
            int labelTop = Px(6) + (separate ? line : 0);
            int dh = detailsOpen ? Math.Min(height, labelTop + labels.Count * line + Px(4)) : 0;
            detailsPanel.SetBounds(pad, height + pad - dh, width, dh);
            if (detailsOpen) openLogs.Enabled = LogDirectory() != null;
            for (int i = 0; i < labels.Count; i++)
                labels[i].SetBounds(pad, labelTop + i * line,
                    Math.Max(1, i == 0 && !separate ? right - pad : width - 2 * pad), line);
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
            System.Threading.Interlocked.Increment(ref activeExports);
            UpdateActionButtons();
            actionNote.Text = "正在读取离线 CSV…";
            List<StoredRecord> records = null;
            string error = null;
            try { records = await Task.Run(() => CsvImport.Read(paths)).ConfigureAwait(false); }
            catch (Exception ex) { error = ex.Message; }

            bool cleaned = false;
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
                    cleaned = true;
                    loadingCsv = false;
                    System.Threading.Interlocked.Decrement(ref activeExports);
                    if (!IsDisposed && !Disposing)
                    {
                        if (!closingAfterCleanup) UpdateActionButtons();
                        FinishDeferredClose();
                    }
                }
            });
            if (!dispatched && !cleaned)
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
            catch (ObjectDisposedException)
            {
                return false;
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
            lastAutoSaveSummaries = null;
            editingSettingsFull = false;
            referenceA = null; expanded = null;
            lastReadFrame = null; lastReadRecord = null;
            overlay.ReleaseRecords();
            foreach (var frame in waveFrames.Values)
            {
                if (plotHost != null) plotHost.Controls.Remove(frame);
                frame.Dispose();
            }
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
