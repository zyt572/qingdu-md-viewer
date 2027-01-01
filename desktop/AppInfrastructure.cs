using System;
using System.IO;
using System.Text;
using System.Threading;

namespace Qingdu.Desktop
{
    internal static class AppPaths
    {
        private static bool _configured;
        public static string Root { get; private set; }
        public static string WebRoot { get; private set; }
        public static string WebViewData { get; private set; }
        public static string SettingsFile { get; private set; }
        public static string DebugLog { get; private set; }

        public static void Ensure()
        {
            if (_configured) return;
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Qingdu"),
                Path.Combine(Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath) ?? ".", "QingduData"),
                Path.Combine(Path.GetTempPath(), "Qingdu")
            };
            Exception lastError = null;
            foreach (var candidate in candidates)
            {
                try
                {
                    var root = Path.GetFullPath(candidate);
                    var web = Path.Combine(root, "web");
                    var data = Path.Combine(root, "WebView2");
                    Directory.CreateDirectory(root);
                    Directory.CreateDirectory(web);
                    Directory.CreateDirectory(data);
                    var probe = Path.Combine(root, ".write-test");
                    File.WriteAllText(probe, string.Empty);
                    File.Delete(probe);
                    Root = root;
                    WebRoot = web;
                    WebViewData = data;
                    SettingsFile = Path.Combine(root, "settings.txt");
                    DebugLog = Path.Combine(root, "debug.log");
                    _configured = true;
                    return;
                }
                catch (Exception error)
                {
                    lastError = error;
                }
            }
            throw new IOException("找不到可写的数据目录。", lastError);
        }
    }

    internal static class AppLog
    {
        private static readonly object Gate = new object();
        private static bool _enabled;

        public static bool Enabled { get { return _enabled; } }

        public static void Enable()
        {
            try
            {
                AppPaths.Ensure();
                File.WriteAllText(AppPaths.DebugLog, string.Empty, new UTF8Encoding(false));
                _enabled = true;
                Write("debug log enabled");
            }
            catch
            {
                _enabled = false;
            }
        }

        public static void Write(string message)
        {
            if (!_enabled) return;
            try
            {
                lock (Gate)
                {
                    File.AppendAllText(
                        AppPaths.DebugLog,
                        DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + Environment.NewLine,
                        new UTF8Encoding(false));
                }
            }
            catch
            {
                // Logging must never break reading.
            }
        }

        public static void Error(string context, Exception error)
        {
            Write(context + ": " + (error == null ? "(null)" : error.GetType().Name + ": " + error.Message));
        }
    }

    internal sealed class AppSettings
    {
        public int BallX { get; set; }
        public int BallY { get; set; }
        public bool HasBallPosition { get; set; }

        public static AppSettings Load()
        {
            var result = new AppSettings();
            try
            {
                if (!File.Exists(AppPaths.SettingsFile)) return result;
                foreach (var line in File.ReadAllLines(AppPaths.SettingsFile, Encoding.UTF8))
                {
                    var index = line.IndexOf('=');
                    if (index <= 0) continue;
                    var key = line.Substring(0, index).Trim();
                    var value = line.Substring(index + 1).Trim();
                    if (key == "ballX")
                    {
                        int number;
                        if (int.TryParse(value, out number)) result.BallX = number;
                    }
                    else if (key == "ballY")
                    {
                        int number;
                        if (int.TryParse(value, out number)) result.BallY = number;
                    }
                    else if (key == "hasBallPosition")
                    {
                        result.HasBallPosition = value == "1";
                    }
                }
            }
            catch
            {
                // A damaged settings file falls back to the default position.
            }
            return result;
        }

        public void Save()
        {
            try
            {
                AppPaths.Ensure();
                var text = "hasBallPosition=" + (HasBallPosition ? "1" : "0") + Environment.NewLine +
                           "ballX=" + BallX + Environment.NewLine +
                           "ballY=" + BallY + Environment.NewLine;
                var temporary = AppPaths.SettingsFile + ".tmp";
                File.WriteAllText(temporary, text, new UTF8Encoding(false));
                if (File.Exists(AppPaths.SettingsFile)) File.Delete(AppPaths.SettingsFile);
                File.Move(temporary, AppPaths.SettingsFile);
            }
            catch (Exception error)
            {
                AppLog.Error("save settings", error);
            }
        }
    }

    internal sealed class AppOptions
    {
        public string FilePath { get; private set; }
        public bool DebugLog { get; private set; }
        public bool ExitRequested { get; private set; }
        public bool ShowMain { get; private set; }
        public bool SkipAssociation { get; private set; }

        public static AppOptions Parse(string[] args)
        {
            var options = new AppOptions();
            for (var i = 0; i < args.Length; i += 1)
            {
                var arg = args[i] ?? string.Empty;
                if (arg.Equals("--debug-log", StringComparison.OrdinalIgnoreCase))
                {
                    options.DebugLog = true;
                }
                else if (arg.Equals("--exit", StringComparison.OrdinalIgnoreCase))
                {
                    options.ExitRequested = true;
                }
                else if (arg.Equals("--main", StringComparison.OrdinalIgnoreCase))
                {
                    options.ShowMain = true;
                }
                else if (arg.Equals("--no-association", StringComparison.OrdinalIgnoreCase))
                {
                    options.SkipAssociation = true;
                }
                else if (!arg.StartsWith("--", StringComparison.Ordinal) && options.FilePath == null)
                {
                    try { options.FilePath = System.IO.Path.GetFullPath(arg); }
                    catch { options.FilePath = arg; }
                }
            }
            return options;
        }
    }

    internal static class MarkdownFile
    {
        public const long MaxBytes = 5L * 1024L * 1024L;

        public static bool IsMarkdownPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var extension = System.IO.Path.GetExtension(path);
            return extension.Equals(".md", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".mdown", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".mkd", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".mkdn", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".mdwn", StringComparison.OrdinalIgnoreCase);
        }

        public static DocumentText Read(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("找不到这个文件。", path);
            if (info.Length > MaxBytes) throw new InvalidOperationException("文件超过 5 MB，请选择小一点的文档。");
            var bytes = File.ReadAllBytes(path);
            return new DocumentText
            {
                FileName = info.Name,
                Text = Decode(bytes)
            };
        }

        private static string Decode(byte[] bytes)
        {
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            }
            var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
            }
            catch (DecoderFallbackException)
            {
                try { return Encoding.GetEncoding(54936).GetString(bytes); }
                catch
                {
                    try { return Encoding.GetEncoding(936).GetString(bytes); }
                    catch { return Encoding.Default.GetString(bytes); }
                }
            }
        }
    }

    internal sealed class DocumentText
    {
        public string FileName { get; set; }
        public string Text { get; set; }
    }
}
