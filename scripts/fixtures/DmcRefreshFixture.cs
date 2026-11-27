using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

class DmcRefreshFixture : Form
{
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr handle, int command);
    protected override bool ShowWithoutActivation { get { return true; } }

    DmcRefreshFixture(string log, string scenario)
    {
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-6000, 100);
        Size = new Size(700, 440);
        var tree = new TreeView { Dock = DockStyle.Left, Width = 224, HideSelection = false };
        var system = tree.Nodes.Add("我的系统");
        var devices = system.Nodes.Add("设备和接口");
        devices.Nodes.Add("PXIe8586 \"Dev1\"");
        devices.Nodes.Add("PXIe8586D0 \"Dev5\"");
        if (scenario == "duplicate-card") devices.Nodes.Add("PXIe8586D0 \"Dev5\"");
        var strip = new ToolStrip { Dock = DockStyle.Top };
        foreach (string name in new[] { "重置", "自校准", "更新硬件信息", "更新硬件信息设置" })
        {
            if (name == "更新硬件信息" && scenario == "absent") continue;
            var button = new ToolStripButton(name);
            strip.Items.Add(button);
            button.Click += delegate { File.AppendAllText(log, name + " " + tree.SelectedNode.Text + Environment.NewLine); };
            if (name == "更新硬件信息" && scenario == "duplicate-button") strip.Items.Add(new ToolStripButton(name));
        }
        tree.AfterSelect += delegate
        {
            string shown = scenario == "stale-title" ? system.Text : tree.SelectedNode.Text;
            Text = shown + " - 设备管理 & 配置工具 - 阿尔泰科技";
        };
        Controls.Add(tree);
        Controls.Add(strip);
        system.Expand();
        tree.SelectedNode = system;
        Shown += delegate
        {
            ShowWindow(Handle, 4);  // SW_SHOWNOACTIVATE, off screen
            File.WriteAllText(log + ".hwnd", Handle.ToInt64().ToString());
        };
    }

    [STAThread] static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.Run(new DmcRefreshFixture(args[0], args[1]));
    }
}