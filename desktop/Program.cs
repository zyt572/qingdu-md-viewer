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
