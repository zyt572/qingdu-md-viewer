using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Qingdu.Desktop
{
    internal sealed class MainForm : Form
    {
        private const string BaseTitle = "清读 · Markdown 阅读器";
        private readonly ReaderWebSurface _surface;
        private readonly Panel _host;
        private Task _initializationTask;
        private int _loadVersion;
        private bool _allowClose;
        private string _theme = "light";

        public event Action HiddenToTray;
        public bool HasContent { get; private set; }

        public MainForm()
        {
            Text = BaseTitle;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1180, 840);
            MinimumSize = new Size(760, 540);
            BackColor = Color.FromArgb(244, 247, 241);
            AutoScaleMode = AutoScaleMode.Dpi;
            try { Icon = AppIcon.LoadWindowIcon(); } catch { }

            _surface = new ReaderWebSurface("main");
            _surface.MessageReceived += OnSurfaceMessage;
            _host = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(244, 247, 241),
                Padding = new Padding(0)
            };
            _host.Controls.Add(_surface.View);
            Controls.Add(_host);
        }

        private void OnSurfaceMessage(HostMessage message)
        {
            if (message == null) return;
            if (message.Type == "theme" && !string.IsNullOrEmpty(message.Theme))
            {
                _theme = message.Theme;
                _surface.SetTheme(_theme);
                var dark = _theme == "dark";
                var color = dark ? Color.FromArgb(14, 23, 19) : Color.FromArgb(244, 247, 241);
                BackColor = color;
                _host.BackColor = color;
                NativeMethods.SetDarkTitleBar(Handle, dark);
            }
            else if (message.Type == "documentShown" && !string.IsNullOrEmpty(message.Name))
            {
                HasContent = true;
                Text = message.Name + " · 清读";
            }
        }

        public void ShowForUser()
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
            NativeMethods.ForceForeground(Handle);
            // A UI Automation invoke or a second-instance message may still be
            // unwinding when the window is first shown; a single deferred focus
            // request makes sure it ends up in front of the previous app.
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (!IsDisposed && Visible) NativeMethods.ForceForeground(Handle);
                }));
            }
            catch
            {
                // The form may be in the middle of disposal during shutdown.
            }
        }

        public void ShowExisting()
        {
            ShowForUser();
        }

        public void ShowWelcome()
        {
            ShowForUser();
            HasContent = true;
            var version = ++_loadVersion;
            Text = BaseTitle;
            _ = LoadWelcomeAsync(version);
        }

        private async Task LoadWelcomeAsync(int version)
        {
            try
            {
                await EnsureReadyAsync();
                if (version != _loadVersion) return;
                _surface.SendShowWelcome();
            }
            catch (Exception error)
            {
                if (version == _loadVersion) ShowFatalError(error);
            }
        }

        public void OpenFile(string path)
        {
            ShowForUser();
            HasContent = true;
            DocumentText document;
            try
            {
                document = MarkdownFile.Read(path);
            }
            catch (Exception error)
            {
                AppLog.Error("open document", error);
                MessageBox.Show(this, error.Message, "清读", MessageBoxButtons.OK, MessageBoxIcon.Information);
                if (!HasShownPage()) ShowWelcome();
                return;
            }

            var version = ++_loadVersion;
            Text = document.FileName + " · 清读";
            _ = LoadDocumentAsync(document, version);
        }

        private async Task LoadDocumentAsync(DocumentText document, int version)
        {
            try
            {
                await EnsureReadyAsync();
                if (version != _loadVersion) return;
                _surface.SendLoadMarkdown(document.FileName, document.Text);
            }
            catch (Exception error)
            {
                if (version == _loadVersion) ShowFatalError(error);
            }
        }

        private bool HasShownPage()
        {
            return _initializationTask != null && _initializationTask.Status == TaskStatus.RanToCompletion;
        }

        private async Task EnsureReadyAsync()
        {
            if (_initializationTask == null)
            {
                try
                {
                    _initializationTask = _surface.EnsureInitializedAsync();
                }
                catch (Exception error)
                {
                    _initializationTask = null;
                    throw error;
                }
            }
            try
            {
                await _initializationTask;
                NativeMethods.SetDarkTitleBar(Handle, _theme == "dark");
            }
            catch
            {
                _initializationTask = null;
                throw;
            }
        }

        private void ShowFatalError(Exception error)
        {
            AppLog.Error("main web surface", error);
            MessageBox.Show(
                this,
                "阅读页面没有成功载入。\r\n\r\n" + error.Message,
                "清读",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.SetDarkTitleBar(Handle, _theme == "dark");
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Closing the reading window should leave the quiet ball behind.
            // Windows shutdown and Task Manager can still end the process normally.
            if (!_allowClose &&
                e.CloseReason != CloseReason.WindowsShutDown &&
                e.CloseReason != CloseReason.TaskManagerClosing)
            {
                e.Cancel = true;
                Hide();
                var handler = HiddenToTray;
                if (handler != null) handler();
                return;
            }
            base.OnFormClosing(e);
        }

        public void CloseForExit()
        {
            _allowClose = true;
            Close();
        }
    }
}
