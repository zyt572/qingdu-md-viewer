using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace Qingdu.Desktop
{
    internal static class Ipc
    {
        public const string MutexName = @"Local\Qingdu.Markdown.Reader.SingleInstance";

        public static string PipeName
        {
            get
            {
                var user = Environment.UserName ?? "user";
                var builder = new StringBuilder();
                foreach (var character in user)
                {
                    builder.Append(char.IsLetterOrDigit(character) ? character : '_');
                }
                return "Qingdu.Markdown.Reader." + Process.GetCurrentProcess().SessionId + "." + builder;
            }
        }

        /// <summary>Sends a command to the already running instance.</summary>
        public static bool TrySend(string payload, int timeoutMilliseconds)
        {
            var deadline = Environment.TickCount + Math.Max(200, timeoutMilliseconds);
            while (Environment.TickCount < deadline)
            {
                try
                {
                    using (var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                    {
                        client.Connect(300);
                        var bytes = Encoding.UTF8.GetBytes(payload ?? string.Empty);
                        client.Write(bytes, 0, bytes.Length);
                        client.Flush();
                        return true;
                    }
                }
                catch (TimeoutException)
                {
                    Thread.Sleep(70);
                }
                catch (IOException)
                {
                    Thread.Sleep(70);
                }
                catch (UnauthorizedAccessException)
                {
                    Thread.Sleep(70);
                }
            }
            return false;
        }
    }

    internal static class AutoStartService
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "Qingdu";

        public static bool IsEnabled()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath))
                {
                    return key != null && key.GetValue(ValueName) != null;
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool SetEnabled(bool enabled, string executablePath)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null) return false;
                    if (enabled)
                    {
                        key.SetValue(ValueName, "\"" + executablePath + "\"", Microsoft.Win32.RegistryValueKind.String);
                    }
                    else
                    {
                        key.DeleteValue(ValueName, false);
                    }
                }
                return true;
            }
            catch (Exception error)
            {
                AppLog.Error("update auto-start", error);
                return false;
            }
        }
    }
}
