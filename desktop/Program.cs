using System;
using System.Threading;
using System.Windows.Forms;

namespace Qingdu.Desktop
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var options = AppOptions.Parse(args);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool createdNew;
            using (var mutex = new Mutex(true, Ipc.MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    string payload;
                    if (options.ExitRequested) payload = "exit";
                    else if (!string.IsNullOrEmpty(options.FilePath)) payload = "show\n" + options.FilePath;
                    else payload = "welcome";
                    var sent = Ipc.TrySend(payload, 3500);
                    if (sent && options.DebugLog)
                    {
                        try { AppLog.Write("forwarded to running instance: " + payload.Replace("\n", " | ")); } catch { }
                    }
                    return sent ? 0 : 1;
                }

                if (options.ExitRequested) return 0;
                if (options.DebugLog) AppLog.Enable();

                Application.ThreadException += (sender, eventArgs) =>
                {
                    AppLog.Error("UI thread exception", eventArgs.Exception);
                    MessageBox.Show(
                        "清读遇到了一个问题：\r\n\r\n" + eventArgs.Exception.Message,
                        "清读",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                };
                AppDomain.CurrentDomain.UnhandledException += (sender, eventArgs) =>
                {
                    var error = eventArgs.ExceptionObject as Exception;
                    if (error != null) AppLog.Error("unhandled exception", error);
                };

                try
                {
                    AppPaths.Ensure();
                    if (NativeMethods.IsCurrentProcessLowIntegrity())
                    {
                        MessageBox.Show(
                            "当前「清读」是从带有限制的文件夹直接运行的，Windows 会限制它的部分功能（例如开机自动启动和资源管理器预览）。\r\n\r\n" +
                            "请把 清读.exe 复制到一个普通的本地文件夹后再运行；或直接双击任意 .md 文件，用已安装的清读打开。",
                            "清读 · 运行位置受限",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                    }
                    using (var controller = new AppController(options))
                    {
                        controller.Start();
                        Application.Run(controller);
                    }
                    return 0;
                }
                catch (Exception error)
                {
                    AppLog.Error("fatal startup", error);
                    MessageBox.Show(
                        "清读启动失败：\r\n\r\n" + error.Message,
                        "清读",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                    return 1;
                }
            }
        }
    }
}
