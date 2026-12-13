using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ArtCapture
{
    partial class MainForm
    {
        ModernButton checkUpdate;
        ReleaseInfo availableRelease;
        Task<ReleaseInfo> checkingRelease;
        bool updateStaged;
        string updateDiagnostic="";
        bool UpdatesDisabled { get { return Environment.GetEnvironmentVariable("ARTCAPTURE_NO_UPDATE") == "1"; } }
        bool AutoChecksEnabled()
        {
            try { return Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\ArtCapture","AutoCheckUpdate",1) ?? 1) != 0; }
            catch { return false; }
        }
        async Task<ReleaseInfo> CheckRelease()
        {
            if (checkingRelease == null) checkingRelease = Task.Run((Func<ReleaseInfo>)GitHubUpdater.Check);
            var pending = checkingRelease;
            try { return await pending; }
            finally { if (checkingRelease == pending) checkingRelease = null; }
        }
        async void CheckReleaseOnStartup()
        {
            if (session.Simulated || !PreferencesEnabled || UpdatesDisabled || !AutoChecksEnabled()) return;
            try
            {
                var found = await CheckRelease();
                if (IsDisposed || closingAfterCleanup || found == null) return;
                availableRelease = found;
                checkUpdate.Text = "新版 v" + found.Version.ToString(3);
                checkUpdate.Role = ButtonRole.Primary;
            }
            catch (Exception ex) { if (!IsDisposed && !closingAfterCleanup) {
                string why=ex.GetBaseException().Message;
                toolbarTips.SetToolTip(checkUpdate,"上次检查更新："+why);
                updateDiagnostic="上次检查更新："+why;
            } }
        }
        void ShowUpdateDialog()
        {
            using(var dialog=new Form { Text="ArtCapture 软件更新", Font=Font, StartPosition=FormStartPosition.CenterParent,
                ClientSize=new Size(Px(560),Px(340)), MinimumSize=new Size(Px(490),Px(310)), MaximizeBox=false, MinimizeBox=false })
            using(var body=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1, RowCount=5, Padding=new Padding(Px(12)) })
            {
                var title=new Label { AutoSize=true, Text="正在检查更新…", Font=UiTheme.Heading };
                var notes=new TextBox { Multiline=true, ReadOnly=true, Dock=DockStyle.Fill, ScrollBars=ScrollBars.Vertical };
                var automatic=new CheckBox { Text="启动时自动检查更新", AutoSize=true, Enabled=PreferencesEnabled && !session.Simulated && !UpdatesDisabled };
                automatic.Checked=automatic.Enabled && AutoChecksEnabled();
                automatic.CheckedChanged+=delegate { if(automatic.Enabled) SavePreference("AutoCheckUpdate",automatic.Checked?1:0); };
                var actions=new FlowLayoutPanel { Dock=DockStyle.Fill, AutoSize=true };
                var install=Command("下载并更新",delegate{}); install.Enabled=false;
                var page=Command("打开 Release 页面",delegate { Process.Start(availableRelease==null ? GitHubUpdater.Releases : availableRelease.Page.AbsoluteUri); });
                var later=Command("稍后",delegate { dialog.Close(); });
                foreach(var b in new[]{install,page,later}) { b.AutoSize=true; actions.Controls.Add(b); }
                dialog.CancelButton=later;
                body.RowStyles.Add(new RowStyle(SizeType.AutoSize)); body.RowStyles.Add(new RowStyle(SizeType.Percent,100));
                body.RowStyles.Add(new RowStyle(SizeType.AutoSize));body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var preserve = new Label { AutoSize = true, MaximumSize = new Size(Px(430), 0),
                    Text = "更新时将自动保留本机已保存的采集参数、板卡顺序、参数方案、槽位登记、自动保存设置与界面偏好。" };
                body.Controls.Add(title);body.Controls.Add(notes);body.Controls.Add(automatic);body.Controls.Add(preserve);body.Controls.Add(actions);
                dialog.Controls.Add(body); UiTheme.Apply(dialog);
                bool installing=false;
                dialog.FormClosing+=delegate(object sender,FormClosingEventArgs e){ if(installing) e.Cancel=true; };
                dialog.Shown+=async delegate
                {
                    try
                    {
                        if(availableRelease==null && !UpdatesDisabled) availableRelease=await CheckRelease();
                        if(dialog.IsDisposed) return;
                        var found=availableRelease;
                        title.Text=found!=null ? "可更新至 v"+found.Version.ToString(3) : UpdatesDisabled ? "本次启动已禁用更新检查" : "当前已是最新正式版";
                        notes.Text=found!=null ? found.body : "当前版本 v"+GitHubUpdater.Current.ToString(3);
                        install.Enabled=found!=null && !UpdatesDisabled && !AcquisitionSettingsLocked;
                    }
                    catch(Exception ex){ if(!dialog.IsDisposed){title.Text="暂时无法检查更新";notes.Text=ex.GetBaseException().Message;} }
                };
                install.Click+=async delegate
                {
                    if(installing || AcquisitionSettingsLocked || rounds.CanEndWait || writingAutomaticCsv || loadingCsv) return;
                    if(waveFrames.Count!=0 && MessageBox.Show(dialog,"窗口中有波形。确认已保存所需数据，并重启更新？","更新前确认",MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
                    installing=true; install.Enabled=later.Enabled=false;
                    try
                    {
                        title.Text="正在下载并校验更新包…";
                        var found=availableRelease;
                        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ArtCapture","Updates");
                        string stage=await Task.Run(()=>GitHubUpdater.Stage(found,root));
                        string app=Application.ExecutablePath;
                        string target=Path.GetDirectoryName(app);
                        using(var test=new FileStream(Path.Combine(target,".write-"+Guid.NewGuid().ToString("N")),FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose)) {}
                        SaveLastPresetNow();
                        string worker=Path.Combine(stage,"ArtCapture.exe");
                        File.Copy(app,worker);
                        string escapedTarget = target.EndsWith("\\", StringComparison.Ordinal) ? target + "\\" : target;
                        using(var current=Process.GetCurrentProcess())
                        using(var child=Process.Start(new ProcessStartInfo(worker,string.Format("--apply-update {0} {1} \"{2}\" {3}",current.Id,current.StartTime.ToUniversalTime().Ticks,escapedTarget,found.Version)){UseShellExecute=false}))
                        {
                            string ready = Path.Combine(stage,"worker.ready");
                            var wait = Stopwatch.StartNew();
                            while (!File.Exists(ready) && !child.HasExited && wait.Elapsed < TimeSpan.FromSeconds(30))
                                await Task.Delay(100);
                            if (!File.Exists(ready))
                            {
                                if (!child.HasExited) child.Kill();
                                string error = Path.Combine(stage,"worker-error.txt");
                                throw new IOException(File.Exists(error) ? File.ReadAllText(error) : "更新助手未就绪，原程序仍在运行。");
                            }
                        }
                        updateStaged=true; installing=false; dialog.Close();
                    }
                    catch(Exception ex){ title.Text="更新未完成";notes.Text=ex.GetBaseException().Message; }
                    finally { installing=false;install.Enabled=later.Enabled=true; }
                };
                dialog.ShowDialog(this);
            }
            if(updateStaged) Close();
        }

        void ShowDeviceTable()
        {
            using(var dialog=new Form { Text="设备与接线对照", Font=Font, StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(Px(850),Px(360)) })
            using(var grid=new DataGridView { Dock=DockStyle.Fill, ReadOnly=true, AllowUserToAddRows=false,AllowUserToDeleteRows=false, RowHeadersVisible=false,
                AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor=UiTheme.Current.SurfaceBack })
            {
                foreach(string name in new[]{"物理槽位","卡号","资源名","型号","驱动 / 固件"}) grid.Columns.Add(name,name);
                grid.Columns[4].FillWeight=240;
                grid.Columns.Add(new DataGridViewButtonColumn {HeaderText="槽位操作",Text="核对",UseColumnTextForButtonValue=true});
                Action fill=delegate {
                    grid.Rows.Clear();
                    foreach(var row in rows.OrderBy(r=>r.Source.PhysicalSlot==0?int.MaxValue:r.Source.PhysicalSlot).ThenBy(r=>r.Source.Index))
                    {
                        var card=row.Source; string versions; driverVersions.TryGetValue(card.ResourceName??"",out versions);
                        int i=grid.Rows.Add(card.PhysicalSlot>0?"第"+card.PhysicalSlot+"槽":"待核槽","第"+card.Index+"张卡",card.ResourceName,row.ModelName,versions??"未报告");
                        grid.Rows[i].Tag=row; grid.Rows[i].Cells[0].ToolTipText=row.SlotDescription();
                    }
                };
                fill();
                grid.CellContentClick+=delegate(object sender,DataGridViewCellEventArgs e){if(e.ColumnIndex==5 && e.RowIndex>=0 && !AcquisitionSettingsLocked){((CardRow)grid.Rows[e.RowIndex].Tag).EditPanelSlot();fill();}};
                var log=new TextBox{ Dock=DockStyle.Bottom, Height=Px(104),ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Visible=false,
                    Text=updateDiagnostic+Environment.NewLine+controlBoardLabel.Text+Environment.NewLine+(session.Probe==null?"":session.Probe.Notes) };
                var toggle=Command("展开探测明细",delegate{ log.Visible=!log.Visible; });toggle.Dock=DockStyle.Bottom;
                dialog.Controls.Add(grid);dialog.Controls.Add(log);dialog.Controls.Add(toggle);UiTheme.Apply(dialog);
                grid.DefaultCellStyle.BackColor=UiTheme.Current.SurfaceBack;grid.DefaultCellStyle.ForeColor=UiTheme.Current.TextPrimary;
                grid.EnableHeadersVisualStyles=false;grid.ColumnHeadersDefaultCellStyle.BackColor=UiTheme.Current.SubHeaderBack;
                grid.ColumnHeadersDefaultCellStyle.ForeColor=UiTheme.Current.TextPrimary;dialog.ShowDialog(this);
            }
        }
    }
}
