using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace ArtCapture
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--apply-update") return GitHubUpdater.Worker(args);
            if (args.Length > 0 && args[0] == "--dmc-refresh-worker") return DmcHardwareRefresh.Worker(args);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += OnThreadException;

            LaunchRequest request = LaunchRequest.Parse(args);
            if (request.Error != null)
            {
                return ReportArgumentError(request);
            }
#if SELF_TEST
            if (!string.IsNullOrEmpty(request.SdkSelfTestPath))
            {
                return SdkSelfTest.Run(request.SdkSelfTestPath);
            }

#endif
            AppSession session = AppSession.Create(request);
            using (MainForm form = new MainForm(session))
            {
                Application.Run(form);
            }
            return session.ExitCode;
        }

        static void OnThreadException(object sender, System.Threading.ThreadExceptionEventArgs e)
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "startup-error.txt");
                File.WriteAllText(path, e.Exception.ToString(), new UTF8Encoding(true));
            }
            catch
            {
            }
            MessageBox.Show(e.Exception.Message, "四／五卡数据采集", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        static int ReportArgumentError(LaunchRequest request)
        {
            if (!string.IsNullOrEmpty(request.ReportPath))
            {
                try
                {
                    string directory = Path.GetDirectoryName(request.ReportPath);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }
                    string text = "ok=false\r\nerror=" + OneLine(request.Error) + "\r\n";
                    File.WriteAllText(request.ReportPath, text, new UTF8Encoding(true));
                }
                catch (Exception ex)
                {
                    TryWriteParentConsole(request.Error + " 写入报告失败：" + ex.Message);
                }
                return 2;
            }

            if (!TryWriteParentConsole(request.Error))
            {
                MessageBox.Show(request.Error, "四／五卡数据采集", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return 2;
        }

        static string OneLine(string text)
        {
            if (text == null)
            {
                return "";
            }
            return text.Replace("\r", " ").Replace("\n", " ");
        }

        static bool TryWriteParentConsole(string message)
        {
            if (!AttachConsole(-1))
            {
                return false;
            }
            IntPtr handle = GetStdHandle(-12);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            {
                return false;
            }
            byte[] bytes = new UTF8Encoding(false).GetBytes("\r\n" + message + "\r\n");
            int written;
            return WriteFile(handle, bytes, bytes.Length, out written, IntPtr.Zero);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AttachConsole(int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr GetStdHandle(int handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteFile(IntPtr handle, byte[] buffer, int count, out int written, IntPtr overlapped);
    }
}
