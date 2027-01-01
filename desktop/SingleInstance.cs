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
            string ignored;
            return TrySetEnabled(enabled, executablePath, out ignored);
        }

        public static bool TrySetEnabled(bool enabled, string executablePath, out string error)
        {
            error = null;
            var expected = "\"" + executablePath + "\"";
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null)
                    {
                        error = "无法打开当前用户的启动项注册表键。";
                        return false;
                    }
                    if (enabled)
                    {
                        key.SetValue(ValueName, expected, Microsoft.Win32.RegistryValueKind.String);
                    }
                    else
                    {
                        key.DeleteValue(ValueName, false);
                    }
                    key.Flush();
                }

                using (var verify = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath))
                {
                    var actual = verify == null ? null : verify.GetValue(ValueName) as string;
                    var correct = enabled
                        ? string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
                        : string.IsNullOrEmpty(actual);
                    if (!correct)
                    {
                        error = enabled ? "启动项写入后校验失败。" : "启动项删除后校验失败。";
                        return false;
                    }
                }
                return true;
            }
            catch (Exception exception)
            {
                AppLog.Error("update auto-start", exception);
                error = exception.Message;
                return false;
            }
        }
    }
}
