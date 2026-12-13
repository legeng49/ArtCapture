using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed partial class MainForm
    {
        void RunEarlyRestart()
        {
            if (modeCombo.Items.Count < 3 || targetCombo.Items.Count < 1 || rows.Count < 1)
            {
                return;
            }
            modeCombo.SelectedIndex = 2;
            targetCombo.SelectedIndex = 0;
            OnStartClick(this, EventArgs.Empty);
            OnEndWaitClick(this, EventArgs.Empty);
            modeCombo.SelectedIndex = 1;
            targetCombo.SelectedIndex = 0;
            OnStartClick(this, EventArgs.Empty);
        }

        bool closingAfterCleanup;
        int activeExports;

        void FinishDeferredClose()
        {
            if (!closingAfterCleanup || detectingCards || rounds.HardwareBusy || System.Threading.Volatile.Read(ref activeExports) != 0) return;
            closingAfterCleanup = false;
            BeginInvoke((Action)Close);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel || rounds == null || (!detectingCards && !rounds.HardwareBusy && System.Threading.Volatile.Read(ref activeExports) == 0)) return;
            e.Cancel = true;
            if (closingAfterCleanup) return;
            closingAfterCleanup = true;
            Enabled = false;
            if (!detectingCards) rounds.EndWait();
            actionNote.Text = "正在完成数据保存或板卡释放，完成后将自动关闭。";
        }

        void OnRoundChanged(object sender, EventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }
            AutoSavePublishedRound();
            if (closingAfterCleanup)
            {
                FinishDeferredClose();
                return;
            }
            if (editingSettingsFull && rounds.CanSave && !AcquisitionSettingsLocked)
                ReturnToWaveSettings();
            ApplyRoundPresentation();
        }

        void OnStartClick(object sender, EventArgs e)
        {
            CloseAnalysis();
            if (AcquisitionSettingsLocked || detectingCards || offlineRecords != null || writingAutomaticCsv) return;
            string error;
            FrozenRound round = TryFreeze(out error);
            if (round == null)
            {
                actionNote.Text = error;
                return;
            }
            rounds.Start(round, delegate(string message)
            {
                actionNote.Text = message;
            });
        }

        void OnSoftwareTriggerClick(object sender, EventArgs e)
        {
            if (softTriggerButton.Enabled) rounds.SendSoftwareTrigger();
        }

        void OnEndWaitClick(object sender, EventArgs e)
        {
            rounds.EndWait();
        }

        void OnSaveClick(object sender, EventArgs e)
        {
            System.Collections.Generic.List<StoredRecord> published = rounds.LastPublished();
            if (!rounds.CanSave || published.Count == 0)
            {
                actionNote.Text = "没有本轮已完成的卡，保存全部保持禁用。";
                return;
            }
            int totalAcquisitions = rounds.TotalAcquisitions;
            string directory = Environment.GetEnvironmentVariable("ARTCAPTURE_EXPORT_DIR");
            if (string.IsNullOrEmpty(directory))
            {
                directory = AskExportDirectory(published, totalAcquisitions);
                if (string.IsNullOrEmpty(directory))
                {
                    actionNote.Text = "已取消保存，未写出文件。";
                    return;
                }
            }
            ExportRecords(published, directory, "本轮", totalAcquisitions);
        }

        internal sealed class ExportDialog : Form
        {
            public ExportDialog(Form owner, string caption, int logicalHeight) : this(owner, caption, 640, logicalHeight) { }

            public ExportDialog(Form owner, string caption, int logicalWidth, int logicalHeight)
            {
                Text = caption;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                StartPosition = FormStartPosition.Manual;
                MinimizeBox = MaximizeBox = ShowInTaskbar = false;
                Font = UiTheme.Sidebar;
                Rectangle work = Screen.FromControl(owner).WorkingArea;
                // Create the hidden HWND on the owner's monitor before measuring controls.
                Location = work.Location;
                CreateHandle();
                AutoScaleMode = AutoScaleMode.Dpi;
                AutoScaleDimensions = new SizeF(DeviceDpi, DeviceDpi);
                ClientSize = new Size(Px(logicalWidth), Px(logicalHeight));
                Location = new Point(
                    Math.Max(work.Left, Math.Min(work.Right - Width, owner.Left + (owner.Width - Width) / 2)),
                    Math.Max(work.Top, Math.Min(work.Bottom - Height, owner.Top + (owner.Height - Height) / 2)));
            }

            public int Px(int logical) { return LogicalToDeviceUnits(logical); }
        }

        string AskExportDirectory(System.Collections.Generic.List<StoredRecord> published, int totalAcquisitions)
        {
            int listHeight = 20 * (published.Count + 1);
            int captionTop = 12 + listHeight + 6;
            using (var dialog = new ExportDialog(this, "选择本轮CSV目录", captionTop + 166))
            {
                Label hint = new Label();
                hint.Location = new Point(dialog.Px(16), dialog.Px(12));
                hint.Size = new Size(dialog.Px(608), dialog.Px(listHeight));
                System.Text.StringBuilder names = new System.Text.StringBuilder();
                names.Append("总采集轮次 ").Append(totalAcquisitions).Append("。本轮将写出：");
                for (int i = 0; i < published.Count; i++)
                {
                    names.Append("\r\n");
                    names.Append(CsvExport.FileName(published[i]));
                }
                hint.Text = names.ToString();
                ExportPathBox box = new ExportPathBox();
                box.Text = InitialDatedDirectory();
                box.Name = "exportDirectory";
                box.AccessibleName = "导出目录输入";
                box.Location = new Point(dialog.Px(16), dialog.Px(captionTop + 22));
                box.Width = dialog.Px(500);
                Label caption = new Label();
                caption.Text = "保存目录";
                caption.Location = new Point(dialog.Px(16), dialog.Px(captionTop));
                caption.AutoSize = true;
                Button browse = new ModernButton();
                browse.Text = "浏览";
                browse.Location = new Point(dialog.Px(528), box.Top);
                browse.Width = dialog.Px(96);
                var useDateFolder = DateFolderOption(dialog, captionTop + 51);
                browse.Click += delegate
                {
                    string picked = BrowseDirectory(dialog);
                    if (!string.IsNullOrEmpty(picked))
                    {
                        box.Text = useDateFolder.Checked ? ResolveDatedDirectory(picked, DateTime.Now) : picked;
                        box.LastSet = box.Text;
                    }
                };
                Label feedback = new Label();
                feedback.Name = "exportFeedback";
                feedback.Location = new Point(dialog.Px(16), dialog.Px(captionTop + 78));
                feedback.Size = new Size(dialog.Px(608), dialog.Px(40));
                BindDateFolderPreview(box, useDateFolder, feedback);
                Button ok = new ModernButton();
                ok.Text = "确定";
                ok.Location = new Point(dialog.Px(448), dialog.Px(captionTop + 124));
                ok.Size = new Size(dialog.Px(80), dialog.Px(28));
                Button cancel = new ModernButton();
                cancel.Text = "取消";
                cancel.DialogResult = DialogResult.Cancel;
                cancel.Location = new Point(dialog.Px(544), ok.Top);
                cancel.Size = ok.Size;
                dialog.Controls.Add(hint);
                dialog.Controls.Add(caption);
                dialog.Controls.Add(box);
                dialog.Controls.Add(useDateFolder);
                dialog.Controls.Add(browse);
                dialog.Controls.Add(feedback);
                dialog.Controls.Add(ok);
                dialog.Controls.Add(cancel);
                browse.Height = box.Height;
                dialog.AcceptButton = ok;
                dialog.CancelButton = cancel;
                dialog.AutoValidate = AutoValidate.Disable;
                ok.CausesValidation = false;
                string chosen = null;
                ok.Click += delegate
                {
                    string raw = box.Text.Trim();
                    string full;
                    string problem = NormalizeDirectory(raw, out full);
                    if (problem != null)
                    {
                        feedback.ForeColor = UiTheme.Current.Danger;
                        feedback.Text = problem;
                        chosen = null;
                        return;
                    }
                    feedback.ForeColor = UiTheme.Current.Success;
                    feedback.Text = Directory.Exists(full) ? "将保存到 " + full : "将创建并保存到 " + full;
                    chosen = full;
                    dialog.DialogResult = DialogResult.OK;
                };
                UiTheme.Apply(dialog);
                feedback.ForeColor = UiTheme.Current.TextSecondary;
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return null;
                }
                return chosen;
            }
        }

        static CheckBox DateFolderOption(ExportDialog dialog, int y)
        {
            return new ChannelPillCheckBox {
                Name = "useDateFolder", Text = "按当天日期建子目录 (yyyy-MM-dd)",
                Checked = true, AutoSize = true, Location = new Point(dialog.Px(16), dialog.Px(y))
            };
        }

        static void BindDateFolderPreview(TextBox box, CheckBox useDateFolder, Label feedback)
        {
            Action preview = delegate
            {
                string full;
                if (NormalizeDirectory(box.Text, out full) == null)
                {
                    feedback.ForeColor = UiTheme.Current.TextSecondary;
                    feedback.Text = (Directory.Exists(full) ? "将保存到 " : "将创建并保存到 ") + full;
                }
                else feedback.Text = "";
            };
            useDateFolder.CheckedChanged += delegate
            {
                string current = box.Text;
                if (string.IsNullOrEmpty(current)) return;
                string full;
                if (NormalizeDirectory(current, out full) != null) return;
                if (useDateFolder.Checked)
                    box.Text = ResolveDatedDirectory(full, DateTime.Now);
                else if (Path.GetFileName(full) == DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    box.Text = Path.GetDirectoryName(full);
            };
            box.TextChanged += delegate { preview(); };
            preview();
        }

        string InitialDatedDirectory()
        {
            string root = lastExportDirectory;
            if (string.IsNullOrEmpty(root))
                root = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return string.IsNullOrEmpty(root) ? "" : ResolveDatedDirectory(root, DateTime.Now);
        }

        internal static string ResolveDatedDirectory(string baseDirectory, DateTime localNow)
        {
            string full = Path.GetFullPath(baseDirectory);
            string root = Path.GetPathRoot(full);
            if (full.Length > root.Length) full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string today = localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            DateTime dated;
            if (DateTime.TryParseExact(Path.GetFileName(full), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dated))
            {
                if (dated.Date == localNow.Date) return full;
                if (dated.Date < localNow.Date) return Path.Combine(Path.GetDirectoryName(full), today);
            }
            return Path.Combine(full, today);
        }

        string BrowseDirectory(IWin32Window owner)
        {
            return PickDirectory(owner, lastExportDirectory, "选择本轮CSV目录");
        }

        string PickDirectory(IWin32Window owner, string initialDirectory, string description)
        {
            using (FolderBrowserDialog browser = new FolderBrowserDialog())
            {
                if (Directory.Exists(initialDirectory)) browser.SelectedPath = initialDirectory;
                browser.Description = description;
                try
                {
                    System.Reflection.PropertyInfo upgraded = browser.GetType().GetProperty("AutoUpgradeEnabled");
                    if (upgraded != null)
                    {
                        upgraded.SetValue(browser, true, null);
                    }
                }
                catch
                {
                }
                if (browser.ShowDialog(owner) != DialogResult.OK)
                {
                    return null;
                }
                return browser.SelectedPath;
            }
        }

        static string NormalizeDirectory(string raw, out string full)
        {
            full = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return "请选择目录。未写出文件。";
            }
            string text = raw.Trim();
            if (text.Length >= 2 && text[0] == '"' && text[text.Length - 1] == '"')
            {
                text = text.Substring(1, text.Length - 2).Trim();
            }
            if (text.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                return "路径无效：含有不能使用的字符。请改正或重新浏览，未写出文件。";
            }
            try
            {
                if (text.IndexOfAny(new[] { '*', '?' }) >= 0)
                    return "路径无效：含有不能使用的字符。请改正或重新浏览，未写出文件。";
                string path = Path.GetFullPath(text);
                if (!Directory.Exists(path) && (File.Exists(path) || !Directory.Exists(Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))))
                {
                    return "目录不存在：" + text + "。请改正或重新浏览，未写出文件。";
                }
                full = path;
                return null;
            }
            catch (Exception ex)
            {
                return "路径无效：" + ex.Message + "。请改正或重新浏览，未写出文件。";
            }
        }

        static string FramePrefix(StoredRecord record)
        {
            return "第" + record.CardIndex.ToString() + "张卡_第" + record.RoundNumber.ToString() + "轮";
        }

        static string CsvFramePrefix(StoredRecord record)
        {
            return Path.GetFileNameWithoutExtension(CsvExport.FileName(record));
        }

        static string CheckFrameFileName(StoredRecord record, string fileName, out string cleaned)
        {
            cleaned = null;
            string prefix = CsvFramePrefix(record);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return "文件名必须以“" + prefix + "”开头。未写出文件。";
            }
            string name = fileName.Trim().Trim('"');
            if (!name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            {
                name = name + ".csv";
            }
            string stem = name.Substring(0, name.Length - 4);
            if (!stem.StartsWith(prefix, StringComparison.Ordinal))
            {
                return "文件名必须以“" + prefix + "”开头。当前名称与第" + record.CardIndex.ToString() + "槽第" + record.RoundNumber.ToString() + "轮不符，未写出文件。";
            }
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return "文件名含有不能使用的字符，未写出文件。";
            }
            cleaned = name;
            return null;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, System.Text.StringBuilder lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        sealed class ExportPathBox : TextBox
        {
            public string LastSet = "";

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x000C)
                {
                    string value = System.Runtime.InteropServices.Marshal.PtrToStringUni(m.LParam);
                    LastSet = value ?? "";
                }
                base.WndProc(ref m);
            }
        }

        static string ReadWindowText(IntPtr handle)
        {
            int length = (int)SendMessage(handle, 0x000E, IntPtr.Zero, IntPtr.Zero);
            if (length <= 0)
            {
                return "";
            }
            System.Text.StringBuilder builder = new System.Text.StringBuilder(length + 1);
            SendMessage(handle, 0x000D, (IntPtr)builder.Capacity, builder);
            return builder.ToString();
        }

        void SaveFrameRecord(StoredRecord record)
        {
            if (offlineRecords != null) { actionNote.Text = "当前查看原始 CSV，可用图框的 PNG 按钮导出视图。"; return; }
            if (record == null)
            {
                return;
            }
            int totalAcquisitions = rounds.TotalAcquisitions;
            string directory = Environment.GetEnvironmentVariable("ARTCAPTURE_EXPORT_DIR");
            if (!string.IsNullOrEmpty(directory))
            {
                System.Collections.Generic.List<StoredRecord> one = new System.Collections.Generic.List<StoredRecord>();
                one.Add(record);
                ExportRecords(one, directory, "图框", totalAcquisitions);
                return;
            }
            string prefix = CsvFramePrefix(record);
            using (var dialog = new ExportDialog(this, "保存第" + record.CardIndex.ToString() + "槽第" + record.RoundNumber.ToString() + "轮", 270))
            {
                Label rule = new Label();
                rule.Location = new Point(dialog.Px(16), dialog.Px(12));
                rule.Size = new Size(dialog.Px(608), dialog.Px(40));
                rule.Text = "第" + record.CardIndex + "槽，第" + record.RoundNumber + "轮，总采集轮次 " + totalAcquisitions + "。\r\n文件名以“" + prefix + "”开头，可在后面加备注。";
                Label dirCaption = new Label();
                dirCaption.Text = "保存目录";
                dirCaption.Location = new Point(dialog.Px(16), dialog.Px(56));
                dirCaption.AutoSize = true;
                ExportPathBox dirBox = new ExportPathBox();
                dirBox.Name = "exportDirectory";
                dirBox.Text = InitialDatedDirectory();
                dirBox.AccessibleName = "导出目录输入";
                dirBox.Location = new Point(dialog.Px(16), dialog.Px(77));
                dirBox.Width = dialog.Px(500);
                Button browse = new ModernButton();
                browse.Text = "浏览";
                browse.Location = new Point(dialog.Px(528), dirBox.Top);
                browse.Width = dialog.Px(96);
                var useDateFolder = DateFolderOption(dialog, 105);
                browse.Click += delegate
                {
                    string picked = BrowseDirectory(dialog);
                    if (!string.IsNullOrEmpty(picked))
                    {
                        dirBox.Text = useDateFolder.Checked ? ResolveDatedDirectory(picked, DateTime.Now) : picked;
                        dirBox.LastSet = dirBox.Text;
                    }
                };
                Label fileCaption = new Label();
                fileCaption.Text = "文件名";
                fileCaption.Location = new Point(dialog.Px(16), dialog.Px(131));
                fileCaption.AutoSize = true;
                TextBox fileBox = new TextBox();
                fileBox.AccessibleName = "导出文件名输入";
                fileBox.Location = new Point(dialog.Px(16), dialog.Px(152));
                fileBox.Width = dialog.Px(608);
                fileBox.Text = prefix + ".csv";
                Label feedback = new Label();
                feedback.Name = "saveFeedback";
                feedback.Location = new Point(dialog.Px(16), dialog.Px(183));
                feedback.Size = new Size(dialog.Px(608), dialog.Px(40));
                BindDateFolderPreview(dirBox, useDateFolder, feedback);
                Button ok = new ModernButton();
                ok.Text = "确定";
                ok.Location = new Point(dialog.Px(448), dialog.Px(228));
                ok.Size = new Size(dialog.Px(80), dialog.Px(28));
                Button cancel = new ModernButton();
                cancel.Text = "取消";
                cancel.DialogResult = DialogResult.Cancel;
                cancel.Location = new Point(dialog.Px(544), ok.Top);
                cancel.Size = ok.Size;
                dialog.Controls.Add(rule);
                dialog.Controls.Add(dirCaption);
                dialog.Controls.Add(dirBox);
                dialog.Controls.Add(useDateFolder);
                dialog.Controls.Add(browse);
                dialog.Controls.Add(fileCaption);
                dialog.Controls.Add(fileBox);
                dialog.Controls.Add(feedback);
                dialog.Controls.Add(ok);
                dialog.Controls.Add(cancel);
                browse.Height = dirBox.Height;
                dialog.AcceptButton = ok;
                dialog.CancelButton = cancel;
                dialog.AutoValidate = AutoValidate.Disable;
                ok.CausesValidation = false;
                bool writing = false;
                dialog.FormClosing += delegate(object sender, FormClosingEventArgs e) { if (writing) e.Cancel = true; };
                ok.Click += async delegate
                {
                    feedback.ForeColor = UiTheme.Current.Danger;
                    string cleaned;
                    string nameError = CheckFrameFileName(record, fileBox.Text, out cleaned);
                    if (nameError != null)
                    {
                        feedback.Text = nameError;
                        return;
                    }
                    string rawDir = dirBox.Text.Trim();
                    string fullDir;
                    string dirError = NormalizeDirectory(rawDir, out fullDir);
                    if (dirError != null)
                    {
                        feedback.Text = dirError;
                        return;
                    }
                    string target;
                    try
                    {
                        target = Path.Combine(fullDir, cleaned);
                    }
                    catch (Exception ex)
                    {
                        feedback.Text = "路径无效：" + ex.Message + "。未写出文件。";
                        return;
                    }
                    feedback.ForeColor = UiTheme.Current.TextSecondary;
                    feedback.Text = (Directory.Exists(fullDir) ? "将保存为 " : "将创建并保存到 ") + target;
                    writing = true;
                    System.Threading.Interlocked.Increment(ref activeExports);
                    ok.Enabled = cancel.Enabled = browse.Enabled = dirBox.Enabled = fileBox.Enabled = false;
                    try
                    {
                        string error = await Task.Run(delegate
                        {
                            try { Directory.CreateDirectory(fullDir); }
                            catch (IOException ex) { return "无法创建保存目录：" + ex.Message; }
                            catch (UnauthorizedAccessException ex) { return "无法创建保存目录：" + ex.Message; }
                            string detail;
                            return CsvExport.TryWriteFile(record, target, totalAcquisitions, out detail) ? null : detail;
                        });
                        if (error != null)
                        {
                            feedback.ForeColor = UiTheme.Current.Danger;
                            feedback.Text = error;
                            return;
                        }
                    }
                    finally
                    {
                        writing = false;
                        System.Threading.Interlocked.Decrement(ref activeExports);
                        ok.Enabled = cancel.Enabled = browse.Enabled = dirBox.Enabled = fileBox.Enabled = true;
                        FinishDeferredClose();
                    }
                    feedback.ForeColor = UiTheme.Current.Success;
                    RememberDirectory(fullDir);
                    actionNote.Text = "图框已保存 " + target;
                    dialog.DialogResult = DialogResult.OK;
                };
                UiTheme.Apply(dialog);
                feedback.ForeColor = UiTheme.Current.TextSecondary;
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    actionNote.Text = "已取消保存，未写出文件。";
                }
            }
        }

        void ExportRecords(System.Collections.Generic.List<StoredRecord> records, string directory, string source, int totalAcquisitions)
        {
            ExportRecordsCore(records, directory, source, totalAcquisitions, null);
        }

        // Auto-save keeps the CSV writer untouched and adds one light PNG per participating card.
        void ExportAutoSaveRecords(System.Collections.Generic.List<StoredRecord> records, string directory, int totalAcquisitions,
            bool pngEnabled, List<PlotView> views, int skipped, string mode, string axis, string snapshotError)
        {
            ExportRecordsCore(records, directory, "自动保存", totalAcquisitions,
                new AutoSavePngBatch { Enabled = pngEnabled, Views = views ?? new List<PlotView>(), Skipped = skipped, Mode = mode, Axis = axis, Error = snapshotError });
        }

        sealed class AutoSavePngBatch
        {
            public bool Enabled;
            public List<PlotView> Views;
            public int Skipped;
            public string Mode, Axis, Error;
        }

        struct ExportOutcome
        {
            public int WrittenCount;
            public string Status;
        }

        // Measured around the PNG rendering loop only; CSV time is intentionally excluded.
        internal static long LastAutoSavePngMilliseconds;
        internal static bool LastAutoSavePngParallel;

        async void ExportRecordsCore(System.Collections.Generic.List<StoredRecord> records, string directory, string source,
            int totalAcquisitions, AutoSavePngBatch png)
        {
            if (string.IsNullOrEmpty(directory) || IsDisposed || Disposing)
            {
                return;
            }
            if (source == "自动保存") writingAutomaticCsv = true;
            System.Threading.Interlocked.Increment(ref activeExports);
            ExportOutcome outcome = default(ExportOutcome);
            string error = null;
            try
            {
                if (!closingAfterCleanup)
                {
                    UpdateActionButtons();
                    if (png != null)
                        actionNote.Text = png.Enabled
                            ? "正在自动保存 " + records.Count.ToString() + " 份 CSV、" + png.Views.Count.ToString() + " 张分卡浅色 PNG" +
                                (png.Skipped > 0 ? "（跳过 " + png.Skipped.ToString() + " 张无开启通道的卡）" : "") + "…"
                            : "正在自动保存 " + records.Count.ToString() + " 份 CSV…";
                    else
                        actionNote.Text = "正在导出 " + records.Count.ToString() + " 张卡。";
                }
                outcome = await Task.Run(delegate {
                    Directory.CreateDirectory(directory);
                    if (source == "自动保存" && HasAutoSaveConflict(directory, records, png))
                        directory = Directory.CreateDirectory(Path.Combine(directory, "本轮-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6))).FullName;
                    return png == null ? WriteRecords(records, directory, source, totalAcquisitions)
                        : WriteAutoSaveRecords(records, directory, totalAcquisitions, png);
                }).ConfigureAwait(false);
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
                    {
                        string message = source + "导出失败：" + error;
                        if (source == "自动保存" && message.IndexOf("右键", StringComparison.Ordinal) < 0)
                            message += "（可右键“自动保存”更改目录）";
                        actionNote.Text = message;
                        return;
                    }
                    if (outcome.WrittenCount > 0)
                        SetExportDirectory(directory, source != "自动保存" || !session.Simulated);
                    actionNote.Text = source == "自动保存" ? outcome.Status + " 保存目录：" + directory : outcome.Status;
                }
                catch (ObjectDisposedException)
                {
                }
                finally
                {
                    cleaned = true;
                    if (source == "自动保存") writingAutomaticCsv = false;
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
                if (source == "自动保存") writingAutomaticCsv = false;
                System.Threading.Interlocked.Decrement(ref activeExports);
            }
        }

        // Both planned CSV and PNG names are checked so an automatic run never overwrites
        // historical data of either kind. The timing sidecar is checked too: a leftover
        // 第x槽_第y轮.artcapture.json must send the whole round into a fresh subdirectory.
        static bool HasAutoSaveConflict(string directory, List<StoredRecord> records, AutoSavePngBatch png)
        {
            foreach (StoredRecord record in records)
            {
                string csv = Path.Combine(directory, CsvExport.FileName(record));
                if (File.Exists(csv)) return true;
                if (File.Exists(Path.ChangeExtension(csv, ".artcapture.json"))) return true;
            }
            if (png != null && png.Views != null)
                foreach (PlotView view in png.Views)
                    if (view.Reference != null && File.Exists(Path.Combine(directory, AutoSavePngName(view.Reference)))) return true;
            return false;
        }

        internal static string AutoSavePngName(StoredRecord record)
        {
            return Path.GetFileNameWithoutExtension(CsvExport.FileName(record)) + ".png";
        }

        static ExportOutcome WriteAutoSaveRecords(List<StoredRecord> records, string directory, int totalAcquisitions, AutoSavePngBatch png)
        {
            int written = 0;
            var errors = new string[records.Count];
            Parallel.For(0, records.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
            {
                if (CsvExport.TryWrite(records[i], directory, totalAcquisitions, out errors[i]))
                    System.Threading.Interlocked.Increment(ref written);
            });
            if (!png.Enabled)
            {
                LastAutoSavePngMilliseconds = 0;
                LastAutoSavePngParallel = false;
                string only = "自动保存导出 " + written.ToString() + " 份 CSV（仅 CSV）。";
                string csvOnlyErrors = string.Join(" ", Array.FindAll(errors, e => !string.IsNullOrEmpty(e)));
                if (csvOnlyErrors.Length > 0) only += " CSV：" + csvOnlyErrors;
                if (written == 0) only += "（可右键“自动保存”更改目录）";
                return new ExportOutcome { WrittenCount = written, Status = only };
            }

            int[] pngWritten = new int[1];
            var pngErrors = new string[png.Views.Count];
            var pngClock = System.Diagnostics.Stopwatch.StartNew();
            Action<int> writeOne = index =>
            {
                PlotView view = png.Views[index];
                if (view.Reference == null) return;
                try
                {
                    WavePngExport.Write(Path.Combine(directory, AutoSavePngName(view.Reference)),
                        new List<PlotView> { view }, true, false, png.Mode, png.Axis);
                    System.Threading.Interlocked.Increment(ref pngWritten[0]);
                }
                catch (Exception ex)
                {
                    pngErrors[index] = "第" + view.Reference.CardIndex.ToString() + "槽：" + ex.Message;
                }
            };
            if (png.Views.Count == 1)
            {
                writeOne(0);
            }
            else if (png.Views.Count > 1)
            {
                Parallel.For(0, png.Views.Count,
                    new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, writeOne);
            }
            pngClock.Stop();
            LastAutoSavePngMilliseconds = pngClock.ElapsedMilliseconds;
            LastAutoSavePngParallel = png.Views.Count > 1;

            int filesWritten = written + pngWritten[0];
            string status = "自动保存导出 " + filesWritten.ToString() + " 个文件。CSV " + written.ToString() +
                " 份、PNG " + pngWritten[0].ToString() + " 张" +
                (png.Skipped > 0 ? "，跳过 " + png.Skipped.ToString() + " 张无开启通道的卡" : "") + "。";
            string csvErrors = string.Join(" ", Array.FindAll(errors, e => !string.IsNullOrEmpty(e)));
            if (csvErrors.Length > 0) status += " CSV：" + csvErrors;
            if (!string.IsNullOrEmpty(png.Error)) status += " PNG 快照失败：" + png.Error;
            var pngFailures = Array.FindAll(pngErrors, e => !string.IsNullOrEmpty(e));
            if (pngFailures.Length > 0) status += " PNG 写出失败 " + pngFailures.Length.ToString() + " 张：" + string.Join(" ", pngFailures);
            if (filesWritten == 0) status += "（可右键“自动保存”更改目录）";
            return new ExportOutcome { WrittenCount = filesWritten, Status = status };
        }

        static ExportOutcome WriteRecords(List<StoredRecord> records, string directory, string source, int totalAcquisitions)
        {
            int written = 0;
            var errors = new string[records.Count];
            Parallel.For(0, records.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
            {
                if (CsvExport.TryWrite(records[i], directory, totalAcquisitions, out errors[i]))
                    System.Threading.Interlocked.Increment(ref written);
            });
            return new ExportOutcome
            {
                WrittenCount = written,
                Status = source + "导出 " + written.ToString() + " 个文件。" + string.Join(" ", Array.FindAll(errors, e => !string.IsNullOrEmpty(e)))
            };
        }

        void RefreshPlots()
        {
            if (plotHost == null)
            {
                return;
            }
            int shown = 0;
            bool added = false;
            IEnumerable<StoredRecord> records = offlineRecords ?? session.Cards.ConvertAll(card => rounds.HistoryFor(card.DeviceId));
            foreach (StoredRecord record in records)
            {
                if (record == null)
                {
                    continue;
                }
                WaveFrame frame;
                if (!waveFrames.TryGetValue(record.DeviceId, out frame))
                {
                    frame = new WaveFrame { OfflineReview = offlineRecords != null };BindFrame(frame);
                    frame.SaveRequested += SaveFrameRecord;
                    frame.FocusRequested += delegate(WaveFrame selected)
                    {
                        expanded = expanded == selected ? null : selected;
                        plotScroll.AutoScrollPosition = Point.Empty;
                        LayoutWorkBody();
                    };
                    added = true;
                    waveFrames[record.DeviceId] = frame;
                    plotHost.Controls.Add(frame);
                }
                frame.Name = "plotFrame" + record.CardIndex.ToString();
                frame.AccessibleName = "图框第" + record.CardIndex.ToString() + "张卡";

                if (!frame.SameSample(record))
                {
                    frame.ShowRecord(record);UiTheme.Apply(frame);added=true;
                }
                shown++;

            }

            if (plotFooter != null)
            {
                plotFooter.Text = shown == 0
                    ? "当前没有波形图框。"
                    : "已显示 " + shown.ToString() + " 个波形图框。同卡通道可叠加、隐藏和恢复。每框可缩放并用光标读取原始点。";
            }
            if (bannerBody != null && session.Simulated)
            {
                string body = session.BannerBody;
                if (shown > 0)
                {
                    body = body.Replace("当前只显示设置页。", "本轮结果已按卡显示在波形区。");
                }
                bannerBody.Text = body;
            }
            if (added)
            {
                if (!overlayMode) overlay.ReleaseWaveData();
                SetReference(null);
                // SetReference arranges the frames and refreshes the overlay when it is active.
                if (!overlayMode) UpdateComparison();
            }
        }

        readonly List<string> savedShots = new List<string>();

        void ApplyRoundPresentation()
        {
            UpdateActionButtons();
            ShowRoundTexts();
            RefreshPlots();
            for (int i = 0; i < rows.Count; i++)
            {
                string text = rounds.StatusFor(rows[i].DeviceId);
                if (text != null)
                {
                    rows[i].SetRunText(text);
                    if (text.IndexOf("失败") >= 0)
                    {
                        SaveShot(Environment.GetEnvironmentVariable("ARTCAPTURE_SHOT_DIR"), "failed");
                    }
                }
            }
            if (plotHost != null && plotHost.Visible)
            {
                SaveShot(Environment.GetEnvironmentVariable("ARTCAPTURE_SHOT_DIR"), "plots-" + plotHost.Controls.Count.ToString());
            }
            SaveShotIfNeeded();
        }

        void SaveShotIfNeeded()
        {
            string dir = Environment.GetEnvironmentVariable("ARTCAPTURE_SHOT_DIR");
            if (string.IsNullOrEmpty(dir) || orderLogLabel == null)
            {
                return;
            }
            string note = rounds.Note;
            string order = rounds.OrderLog;
            string summary = rounds.RecordSummary();
            if (note.IndexOf("已结束等待") >= 0)
            {
                SaveShot(dir, "end-wait");
            }
            if (summary.IndexOf("第2轮") >= 0)
            {
                SaveShot(dir, "round2");
            }
            if (order.IndexOf("主卡") >= 0 && note.IndexOf("全部结束") >= 0)
            {
                SaveShot(dir, "master");
            }
            if (note.IndexOf("没有完成的卡") >= 0)
            {
                SaveShot(dir, "none-complete");
            }
            if (note.IndexOf("失败") >= 0 || summary.IndexOf("失败") >= 0)
            {
                SaveShot(dir, "failed");
            }
        }

        void SaveShot(string dir, string name)
        {
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name) || savedShots.Contains(name))
            {
                return;
            }
            savedShots.Add(name);
            try
            {
                Directory.CreateDirectory(dir);
                using (Bitmap bitmap = new Bitmap(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height)))
                {
                    DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                    bitmap.Save(Path.Combine(dir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            catch
            {
            }
        }

        void ShowRoundTexts()
        {
            if (orderLogLabel == null)
            {
                return;
            }
            orderLogLabel.Text = rounds.OrderLog + "   ·   总采集轮次 " + rounds.TotalAcquisitions;
            recordSummaryLabel.Text = rounds.RecordSummary();
            statsLabel.Text = rounds.StatsLine();
            if (historyLabel != null)
            {
                historyLabel.Text = rounds.HistoryLine();
            }
            if (lateLogLabel != null)
            {
                lateLogLabel.Text = rounds.LateLog;
            }
            if (offlineRecords == null && rounds.Note.Length > 0)
            {
                actionNote.Text = rounds.Note;
            }
        }

        bool AcquisitionSettingsLocked
        {
            get { return rounds.CanEndWait || rounds.HardwareBusy || loadingCsv; }
        }

        void UpdateActionButtons()
        {
            if (startButton == null)
            {
                return;
            }
            // Ending a wait publishes completed cards before the SDK finishes releasing its handles.
            bool editable = !AcquisitionSettingsLocked && offlineRecords == null;
            if (openCsv != null) openCsv.Enabled = !AcquisitionSettingsLocked && !detectingCards;
            if (autoSaveCsv != null) autoSaveCsv.Enabled = offlineRecords == null && !loadingCsv;
            foreach (CardRow row in rows) row.SetParticipationEditable(editable && !detectingCards);
            if (modeCombo.Enabled != editable)
            {
                modeCombo.Enabled = editable;
                foreach (CardRow row in rows)
                    row.ApplyMode(modeCombo.SelectedIndex, SelectedTargetRowIndex);
            }
            targetCombo.Enabled = editable && modeCombo.SelectedIndex != 0 && targetCombo.Items.Count > 0;
            if (commonPanel != null)
            {
                commonPanel.Enabled = editable;
                toolbarTips.SetToolTip(commonPanel, rounds.CanEndWait
                    ? "本轮仍在等待触发，请先点「结束等待」即可修改通道与参数。"
                    : AcquisitionChannels.Requirement);
            }
            if (presetButton != null) presetButton.Enabled = editable && !detectingCards;
            if (sampleRateUnit != null) sampleRateUnit.Enabled = editable;
            RefreshSamplingSummary();
            if (resourceBox != null) resourceBox.Enabled = editable && !detectingCards;
            if (openButton != null) openButton.Enabled = editable && !detectingCards;
            if(batchButton!=null)batchButton.Enabled=openButton.Enabled && session.Scope!=null && session.Scope.LibraryLoaded;
            ((ModernButton)saveButton).BadgeCount=rounds.CanSave?rounds.LastPublished().Count:0;saveButton.Invalidate();
            softTriggerButton.Enabled = rounds.CanSendSoftwareTrigger && !detectingCards && offlineRecords == null && !closingAfterCleanup;
            startButton.Enabled = editable && !detectingCards && !writingAutomaticCsv && rounds.CanStart && SettingsAllowStart();
            bool canEditCards = editable && rows.Count >= 2;
            if (syncCards != null) syncCards.Enabled = canEditCards;
            if (linkCardEdits != null) linkCardEdits.Enabled = canEditCards;
            endButton.Enabled = rounds.CanEndWait;
            saveButton.Enabled = rounds.CanSave && System.Threading.Volatile.Read(ref activeExports) == 0 && offlineRecords == null;
        }

        IEnumerable<CardRow> RoundParticipants()
        {
            if (modeCombo.SelectedIndex == 1)
            {
                CardRow target = SelectedTargetRow();
                if (target != null && target.Participating) yield return target;
                yield break;
            }
            foreach (CardRow row in rows)
                if (row.Participating) yield return row;
        }

        bool SettingsAllowStart()
        {
            if (rows.Count == 0)
            {
                return false;
            }
            if (!session.Simulated && (session.Scope == null || !session.Scope.LibraryLoaded))
            {
                return false;
            }
            if (preTrigger == null || totalPoints == null || sampleRate == null)
            {
                return false;
            }
            if (preTrigger.Value > totalPoints.Value || totalPoints.Value < 1 || totalPoints.Value > RoundController.MaximumChannelPoints)
            {
                return false;
            }
            if (triggerWait != null && triggerWait.Value < 1)
            {
                return false;
            }
            if (modeCombo.SelectedIndex == 2 && SelectedTargetRow() == null) return false;
            int participants = 0;
            foreach (CardRow row in RoundParticipants())
            {
                if (row.ModelName == "待现场核对" || row.Source.DiscoveryIssue != null) return false;
                participants++;
            }
            int hz = CurrentSampleRateHertz();
            if (hz < RoundController.MinimumRateHz || hz > RoundController.MaximumRateHz) return false;
            int channelsUsed = CheckedChannelCount();
            return participants > 0 && AcquisitionChannels.IsValidMask(CheckedChannelMask()) &&
                (long)totalPoints.Value * participants * channelsUsed <= RoundController.MaximumRoundCells;
        }

        int CheckedChannelCount()
        {
            int count = 0;
            for (int i = 0; i < channelBoxes.Count; i++)
            {
                if (channelBoxes[i].Checked)
                {
                    count++;
                }
            }
            return count;
        }

        FrozenRound TryFreeze(out string error)
        {
            error = null;
            if (!AcquisitionChannels.IsValidMask(CheckedChannelMask()))
            {
                error = AcquisitionChannels.Requirement;
                return null;
            }
            if (!SettingsAllowStart())
            {
                error = "请选择就绪的参与卡和通道，并检查目标卡、采样点数 N 和预触发点数 P。";
                return null;
            }
            int mode = modeCombo.SelectedIndex;
            FrozenRound round = new FrozenRound();
            round.Mode = mode;
            round.SampleRateHertz = CurrentSampleRateHertz();
            round.TotalPoints = (int)totalPoints.Value;
            round.PreTriggerPoints = (int)preTrigger.Value;
            round.TriggerWaitSeconds = triggerWait == null ? 60 : (int)triggerWait.Value;
            for (int i = 0; i < channelBoxes.Count; i++)
            {
                if (channelBoxes[i].Checked)
                {
                    round.Channels.Add(i);
                }
            }
            if (!AcquisitionChannels.IsValidChannelList(round.Channels))
            {
                error = AcquisitionChannels.Requirement;
                return null;
            }
            foreach (CardRow row in RoundParticipants()) round.Cards.Add(row.CaptureCard());
            if (mode == 1 || mode == 2) round.MasterIndex = SelectedTargetRow().Index;
            return round;
        }
    }
}
