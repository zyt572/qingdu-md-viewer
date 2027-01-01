using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Qingdu.Desktop
{
    internal static class WebViewRuntime
    {
        public const string VirtualHost = "qingdu.example";
        private static readonly object Gate = new object();
        private static Task<CoreWebView2Environment> _environmentTask;
        private static bool _prepared;

        public static void Prepare()
        {
            lock (Gate)
            {
                if (_prepared) return;
                AppPaths.Ensure();
                var assembly = Assembly.GetExecutingAssembly();
                string html;
                using (var stream = assembly.GetManifestResourceStream("Qingdu.Desktop.md-viewer.html"))
                {
                    if (stream == null) throw new InvalidOperationException("内嵌的阅读页面缺失。");
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        html = reader.ReadToEnd();
                    }
                }
                var webFile = Path.Combine(AppPaths.WebRoot, "md-viewer.html");
                File.WriteAllText(webFile, html, new UTF8Encoding(false));
                _prepared = true;
            }
        }

        public static Task<CoreWebView2Environment> GetEnvironmentAsync()
        {
            lock (Gate)
            {
                if (_environmentTask == null)
                {
                    _environmentTask = CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewData);
                }
                return _environmentTask;
            }
        }

        public static string BuildUrl(string mode)
        {
            return "https://" + VirtualHost + "/md-viewer.html?mode=" + Uri.EscapeDataString(mode);
        }
    }

    internal sealed class HostMessage
    {
        public string Type { get; set; }
        public string Theme { get; set; }
        public string Name { get; set; }
        public string Mode { get; set; }
    }

    /// <summary>
    /// Owns one WebView2 and the small message bridge to the local viewer page.
    /// The page is served from a virtual HTTPS origin so localStorage and
    /// WebView2's normal security model work exactly as they do in a browser.
    /// </summary>
    internal sealed class ReaderWebSurface : IDisposable
    {
        private readonly string _mode;
        private readonly TaskCompletionSource<bool> _ready = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private Task _initializationTask;
        private bool _disposed;

        public WebView2 View { get; private set; }
        public event Action<HostMessage> MessageReceived;

        public ReaderWebSurface(string mode)
        {
            _mode = mode;
            View = new WebView2
            {
                Dock = DockStyle.Fill,
                TabStop = false,
                DefaultBackgroundColor = mode == "mini"
                    ? Color.FromArgb(254, 254, 252)
                    : Color.FromArgb(244, 247, 241)
            };
        }

        public Task EnsureInitializedAsync()
        {
            if (_initializationTask == null) _initializationTask = InitializeCoreAsync();
            return _initializationTask;
        }

        private async Task InitializeCoreAsync()
        {
            var environment = await WebViewRuntime.GetEnvironmentAsync();
            await View.EnsureCoreWebView2Async(environment);
            var core = View.CoreWebView2;
            var settings = core.Settings;
            settings.IsWebMessageEnabled = true;
            settings.AreDefaultContextMenusEnabled = true;
            settings.AreDevToolsEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = true;
            settings.IsZoomControlEnabled = false;
            settings.IsBuiltInErrorPageEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsSwipeNavigationEnabled = false;
            settings.IsPinchZoomEnabled = false;

            core.SetVirtualHostNameToFolderMapping(
                WebViewRuntime.VirtualHost,
                AppPaths.WebRoot,
                CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += OnWebMessageReceived;
            core.NewWindowRequested += OnNewWindowRequested;
            core.NavigationStarting += OnNavigationStarting;
            core.NavigationCompleted += OnNavigationCompleted;
            core.Navigate(WebViewRuntime.BuildUrl(_mode));

            var completed = await Task.WhenAny(_ready.Task, Task.Delay(20000));
            if (completed != _ready.Task || !_ready.Task.Result)
            {
                throw new TimeoutException("阅读页面没有在预期时间内就绪。");
            }
            AppLog.Write("web surface ready (" + _mode + ")");
        }

        private void OnNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (!e.IsSuccess)
            {
                AppLog.Write("web navigation failed (" + _mode + "): " + e.WebErrorStatus);
            }
        }

        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (_disposed) return;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var dictionary = serializer.DeserializeObject(e.WebMessageAsJson) as Dictionary<string, object>;
                if (dictionary == null) return;
                var message = new HostMessage
                {
                    Type = Value(dictionary, "type"),
                    Theme = Value(dictionary, "theme"),
                    Name = Value(dictionary, "name"),
                    Mode = Value(dictionary, "mode")
                };
                if (message.Type == "ready") _ready.TrySetResult(true);
                var handler = MessageReceived;
                if (handler != null) handler(message);
            }
            catch (Exception error)
            {
                AppLog.Error("parse web message", error);
            }
        }

        private static string Value(IDictionary<string, object> dictionary, string key)
        {
            object value;
            return dictionary.TryGetValue(key, out value) && value != null ? Convert.ToString(value) : null;
        }

        private void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;
            OpenExternal(e.Uri);
        }

        private void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (!_ready.Task.IsCompleted) return;
            Uri uri;
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out uri)) return;
            if (IsHomeUri(uri))
            {
                // A refresh would wipe the document the host injected into the page.
                // Fragment links are allowed; reloading the bare viewer URL is not.
                if (e.Uri.IndexOf('#') < 0) e.Cancel = true;
                return;
            }
            e.Cancel = true;
            OpenExternal(e.Uri);
        }

        private static bool IsHomeUri(Uri uri)
        {
            return uri != null
                && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                && string.Equals(uri.Host, WebViewRuntime.VirtualHost, StringComparison.OrdinalIgnoreCase)
                && string.Equals(uri.AbsolutePath, "/md-viewer.html", StringComparison.OrdinalIgnoreCase);
        }

        private static void OpenExternal(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return;
            var scheme = uri.Scheme.ToLowerInvariant();
            if (scheme != "http" && scheme != "https" && scheme != "mailto" && scheme != "tel") return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                });
            }
            catch (Exception error)
            {
                AppLog.Error("open external link", error);
            }
        }

        public void SendLoadMarkdown(string fileName, string source)
        {
            PostJson(new Dictionary<string, object>
            {
                { "type", "loadMarkdown" },
                { "name", fileName ?? "未命名文档" },
                { "source", source ?? string.Empty }
            });
        }

        public void SendShowWelcome()
        {
            PostJson(new Dictionary<string, object> { { "type", "showWelcome" } });
        }

        public async Task ShowToastAsync(string message)
        {
            if (_disposed || View.CoreWebView2 == null) return;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var argument = serializer.Serialize(message ?? string.Empty);
                await View.CoreWebView2.ExecuteScriptAsync(
                    "(function(){ if (window.Qingdu && window.Qingdu.showToast) window.Qingdu.showToast(" + argument + "); })()");
            }
            catch (Exception error)
            {
                AppLog.Error("show toast", error);
            }
        }

        private void PostJson(object payload)
        {
            if (_disposed || View.CoreWebView2 == null) return;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                View.CoreWebView2.PostWebMessageAsJson(serializer.Serialize(payload));
            }
            catch (Exception error)
            {
                AppLog.Error("post to web surface", error);
            }
        }

        public void SetTheme(string theme)
        {
            if (_disposed) return;
            var dark = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase);
            if (_mode == "mini")
            {
                View.DefaultBackgroundColor = dark
                    ? Color.FromArgb(21, 35, 28)
                    : Color.FromArgb(254, 254, 252);
            }
            else
            {
                View.DefaultBackgroundColor = dark
                    ? Color.FromArgb(14, 23, 19)
                    : Color.FromArgb(244, 247, 241);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (View.CoreWebView2 != null)
                {
                    var core = View.CoreWebView2;
                    core.WebMessageReceived -= OnWebMessageReceived;
                    core.NewWindowRequested -= OnNewWindowRequested;
                    core.NavigationStarting -= OnNavigationStarting;
                    core.NavigationCompleted -= OnNavigationCompleted;
                }
            }
            catch
            {
                // The browser process may already have exited.
            }
        }
    }
}
