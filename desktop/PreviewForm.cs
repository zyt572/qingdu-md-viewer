using System;
using System.Drawing;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Qingdu.Desktop
{
    internal sealed class PreviewForm : Form, IMessageFilter
    {
        private readonly ReaderWebSurface _surface;
        private Task _initializationTask;
        private int _loadVersion;
        private bool _messageFilterInstalled;
        private float _wheelRemainder;
        private string _theme = "light";

        public event Action ExpandRequested;

        public PreviewForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Text = "清读预览";
            Size = new Size(400, 360);
            MinimumSize = new Size(320, 250);
            Padding = new Padding(1);
            BackColor = Color.FromArgb(221, 230, 221);
            DoubleBuffered = true;
            try { Icon = AppIcon.LoadWindowIcon(); } catch { }

            _surface = new ReaderWebSurface("mini");
            _surface.MessageReceived += OnSurfaceMessage;
            Controls.Add(_surface.View);
            UpdateRegion();

            Application.AddMessageFilter(this);
            _messageFilterInstalled = true;
        }

        private void OnSurfaceMessage(HostMessage message)
        {
            if (message == null) return;
            if (message.Type == "theme" && !string.IsNullOrEmpty(message.Theme))
            {
                _theme = message.Theme;
                _surface.SetTheme(_theme);
                BackColor = _theme == "dark"
                    ? Color.FromArgb(42, 64, 52)
                    : Color.FromArgb(221, 230, 221);
            }
            else if (message.Type == "expand")
            {
                var handler = ExpandRequested;
                if (handler != null) handler();
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ClassStyle |= NativeMethods.CsDropShadow;
                parameters.ExStyle |= NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate;
                return parameters;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UpdateRegion();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateRegion();
        }

        private void UpdateRegion()
        {
            if (Width <= 0 || Height <= 0) return;
            var handle = NativeMethods.CreateRoundRectRgn(0, 0, Width + 1, Height + 1, 32, 32);
            if (handle == IntPtr.Zero) return;
            try
            {
                var old = Region;
                Region = Region.FromHrgn(handle);
                if (old != null) old.Dispose();
            }
            finally
            {
                NativeMethods.DeleteObject(handle);
            }
        }

        public async Task ShowDocumentAsync(DocumentText document, Rectangle bounds)
        {
            if (document == null) return;
            Bounds = bounds;
            if (!Visible) Show();
            var version = ++_loadVersion;
            try
            {
                await EnsureReadyAsync();
                if (version != _loadVersion || !Visible) return;
                _surface.SendLoadMarkdown(document.FileName, document.Text);
                AppLog.Write("preview document sent: " + document.FileName);
            }
            catch (Exception error)
            {
                AppLog.Error("preview web surface", error);
                Hide();
            }
        }

        private async Task EnsureReadyAsync()
        {
            if (_initializationTask == null)
            {
                _initializationTask = _surface.EnsureInitializedAsync();
            }
            try
            {
                await _initializationTask;
            }
            catch
            {
                _initializationTask = null;
                throw;
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) _wheelRemainder = 0f;
        }

        public bool PreFilterMessage(ref Message message)
        {
            if (message.Msg != NativeMethods.WmMouseWheel || !Visible || IsDisposed) return false;
            if (message.HWnd != Handle && !NativeMethods.IsChild(Handle, message.HWnd)) return false;

            var value = message.WParam.ToInt64();
            var delta = (short)((value >> 16) & 0xFFFF);
            if (delta == 0) return true;

            var lines = SystemInformation.MouseWheelScrollLines;
            if (lines <= 0) lines = 3;
            _wheelRemainder += -delta * lines * 0.29f;
            var pixels = (int)_wheelRemainder;
            if (pixels != 0)
            {
                _wheelRemainder -= pixels;
                var core = _surface.View.CoreWebView2;
                if (core != null)
                {
                    var script = "window.scrollBy({ top: " + pixels.ToString(CultureInfo.InvariantCulture) +
                                 ", left: 0, behavior: 'instant' });";
                    try { _ = core.ExecuteScriptAsync(script); } catch { }
                    if (AppLog.Enabled) LogScrollPosition(core);
                }
            }
            // The mini window is normally not the foreground window. Handling the
            // wheel here makes scrolling work even when "scroll inactive windows"
            // is disabled in Windows.
            return true;
        }

        private static async void LogScrollPosition(Microsoft.Web.WebView2.Core.CoreWebView2 core)
        {
            try
            {
                await Task.Delay(45);
                var value = await core.ExecuteScriptAsync(
                    "JSON.stringify({ y: Math.round(window.scrollY), max: Math.max(0, document.documentElement.scrollHeight - window.innerHeight) })");
                AppLog.Write("preview scroll " + value);
            }
            catch
            {
                // Diagnostics only.
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_messageFilterInstalled)
                {
                    Application.RemoveMessageFilter(this);
                    _messageFilterInstalled = false;
                }
                _surface.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
