using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Qingdu.Desktop
{
    /// <summary>
    /// Owns the always-running parts of the app: the floating ball, the transient
    /// reading card, the optional main window and the tray icon.
    /// </summary>
    internal sealed class AppController : ApplicationContext
    {
        private const int PollIntervalMilliseconds = 150;
        private const int PointerLeaveDelayMilliseconds = 320;
        private const int FocusLeaveDelayMilliseconds = 320;

        private readonly AppOptions _options;
        private readonly string _executablePath;
        private readonly AppSettings _settings;
        private readonly Control _invoker;
        private readonly ExplorerFocusMonitor _monitor;
        private readonly ContextMenuStrip _menu;
        private readonly NotifyIcon _trayIcon;
        private readonly Icon _trayIconImage;
        private readonly System.Windows.Forms.Timer _pollTimer;
        private ToolStripMenuItem _autoStartItem;
        private ToolStripMenuItem _defaultItem;

        private FloatingBallForm _ball;
        private PreviewForm _preview;
        private MainForm _main;
        private Point _homeLocation;
        private bool _started;
        private bool _exiting;
        private bool _openingPreview;
        private int _previewRequestId;
        private string _previewPath;
        private string _suppressedPath;
        private bool _pointerEnteredPreview;
        private DateTime _pointerLeftAt = DateTime.MinValue;
        private DateTime _focusLeftAt = DateTime.MinValue;
        private DateTime _mainHiddenAt = DateTime.MinValue;
        private bool _skipNextAutoPreview;
        private string _lastProbeSignature;
        private Thread _pipeThread;

        public AppController(AppOptions options)
        {
            _options = options ?? new AppOptions();
            _executablePath = Application.ExecutablePath;
            _settings = AppSettings.Load();
            _invoker = new Control();
            var handle = _invoker.Handle; // Creates the marshalling handle on the UI thread.
            AppLog.Write("controller init; exe=" + _executablePath);

            _monitor = new ExplorerFocusMonitor();
            _menu = new ContextMenuStrip();
            BuildMenu();
            _trayIconImage = AppIcon.LoadTrayIcon();
            _trayIcon = new NotifyIcon
            {
                Icon = _trayIconImage,
                Text = "清读 · Markdown 阅读器",
                ContextMenuStrip = _menu,
                Visible = false
            };
            _trayIcon.MouseClick += OnTrayMouseClick;
            _pollTimer = new System.Windows.Forms.Timer { Interval = PollIntervalMilliseconds };
            _pollTimer.Tick += OnPollTick;
            StartPipeServer();
        }

        public void Start()
        {
            if (_started) return;
            _started = true;
            WebViewRuntime.Prepare();

            if (!_options.SkipAssociation)
            {
                try
                {
                    FileAssociationService.Register(_executablePath, false);
                    AppLog.Write("association registered; .md default=" +
                                 FileAssociationService.IsDefaultFor(".md", _executablePath));
                }
                catch (Exception error)
                {
                    AppLog.Error("register file association", error);
                }
            }

            if (AutoStartService.IsEnabled())
            {
                // Keep the startup command pointing at the current executable if
                // the user moves the portable exe to another folder.
                AutoStartService.SetEnabled(true, _executablePath);
            }

            _trayIcon.Visible = true;
            _pollTimer.Start();

            AppLog.Write("start path=" + (_options.FilePath ?? "-") + " showMain=" + _options.ShowMain);
            if (!string.IsNullOrEmpty(_options.FilePath))
            {
                ShowMainWithFile(_options.FilePath);
            }
            else if (_options.ShowMain)
            {
                OpenMainFromUser();
            }
            else
            {
                ShowBallOnly();
            }
        }

        private void BuildMenu()
        {
            var openMain = new ToolStripMenuItem("打开阅读器");
            openMain.Click += (sender, args) => OpenMainFromUser();
            var openFile = new ToolStripMenuItem("打开 Markdown 文件…");
            openFile.Click += (sender, args) => ChooseFileFromMenu();
            _defaultItem = new ToolStripMenuItem("设为默认 Markdown 打开方式…");
            _defaultItem.Click += (sender, args) => MakeDefaultFromMenu();
            _autoStartItem = new ToolStripMenuItem("开机自动启动");
            _autoStartItem.Click += (sender, args) => ToggleAutoStart();
            var exit = new ToolStripMenuItem("退出清读");
            exit.Click += (sender, args) => ExitApp();

            _menu.Items.Add(openMain);
            _menu.Items.Add(openFile);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_defaultItem);
            _menu.Items.Add(_autoStartItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(exit);
            _menu.Opening += (sender, args) =>
            {
                var isDefault = FileAssociationService.IsDefaultFor(".md", _executablePath);
                _defaultItem.Checked = isDefault;
                _defaultItem.Text = isDefault
                    ? "Markdown 默认打开方式：清读"
                    : "设为默认 Markdown 打开方式…";
                _autoStartItem.Checked = AutoStartService.IsEnabled();
            };
        }

        private void OnTrayMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) OpenMainFromUser();
        }

        private void ChooseFileFromMenu()
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "选择 Markdown 文档",
                Filter = "Markdown 文档|*.md;*.markdown;*.mdown;*.mkd;*.mkdn;*.mdwn|文本文件|*.txt|所有文件|*.*",
                CheckFileExists = true,
                Multiselect = false
            })
            {
                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    ShowMainWithFile(dialog.FileName);
                }
            }
        }

        private void MakeDefaultFromMenu()
        {
            try
            {
                FileAssociationService.Register(_executablePath, true);
                var isDefault = FileAssociationService.IsDefaultFor(".md", _executablePath);
                AppLog.Write("default requested; effective=" + isDefault);
                if (isDefault)
                {
                    _trayIcon.ShowBalloonTip(3200, "清读", "现在双击 .md 文件会用清读打开。", ToolTipIcon.Info);
                }
                else
                {
                    MessageBox.Show(
                        "清读已经登记为 Markdown 的打开方式，但 Windows 仍保留着当前的默认应用。\r\n\r\n" +
                        "请在接下来打开的“默认应用”设置里，把 .md 的默认程序选为“清读”。",
                        "清读",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    FileAssociationService.OpenDefaultAppsSettings();
                }
            }
            catch (Exception error)
            {
                AppLog.Error("make default", error);
                MessageBox.Show("无法更新默认应用：" + error.Message, "清读", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void ToggleAutoStart()
        {
            if (NativeMethods.IsCurrentProcessLowIntegrity())
            {
                MessageBox.Show(
                    "当前「清读」是从受限制的文件夹直接运行的，Windows 不允许它写入开机启动项。\r\n\r\n" +
                    "请把 清读.exe 放到普通的本地文件夹后再运行；或直接双击 .md 文件，用已安装的清读打开，然后在悬浮球菜单里设置。",
                    "清读 · 开机自启动",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                _autoStartItem.Checked = AutoStartService.IsEnabled();
                return;
            }

            var enabled = !AutoStartService.IsEnabled();
            string error;
            if (!AutoStartService.TrySetEnabled(enabled, _executablePath, out error))
            {
                var detail = string.IsNullOrWhiteSpace(error) ? "Windows 拒绝了这次修改。" : error;
                MessageBox.Show(
                    "无法更新开机启动设置。\r\n\r\n" + detail +
                    "\r\n\r\n可以先关闭安全软件拦截，或在资源管理器地址栏输入 shell:startup，把清读的快捷方式放进启动文件夹。",
                    "清读 · 开机自启动",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                _autoStartItem.Checked = AutoStartService.IsEnabled();
                return;
            }

            _autoStartItem.Checked = AutoStartService.IsEnabled();
            AppLog.Write("autostart=" + (enabled ? "enabled" : "disabled") + " path=" + _executablePath);
            try
            {
                _trayIcon.ShowBalloonTip(
                    3200,
                    "清读",
                    enabled ? "已开启开机自动启动，下次登录 Windows 后会在托盘静默运行。" : "已关闭开机自动启动。",
                    ToolTipIcon.Info);
            }
            catch
            {
                // Some shells disable balloon notifications; the registry state is already saved.
            }
        }

        private FloatingBallForm EnsureBall()
        {
            if (_ball != null) return _ball;
            _ball = new FloatingBallForm();
            _ball.BallClicked += OnBallClicked;
            _ball.BallMoved += OnBallMoved;
            _ball.ContextMenuStrip = _menu;
            var primary = Screen.PrimaryScreen.WorkingArea;
            var fallback = new Point(primary.Right - _ball.Width - 28, primary.Bottom - _ball.Height - 28);
            _homeLocation = _settings.HasBallPosition
                ? _ball.ClampToScreen(new Point(_settings.BallX, _settings.BallY))
                : fallback;
            _ball.Location = _homeLocation;
            return _ball;
        }

        private void OnBallClicked()
        {
            OpenMainFromUser();
        }

        private void OnBallMoved()
        {
            if (_ball == null) return;
            _homeLocation = _ball.Location;
            _settings.HasBallPosition = true;
            _settings.BallX = _homeLocation.X;
            _settings.BallY = _homeLocation.Y;
            _settings.Save();
            AppLog.Write("ball moved to " + _homeLocation);
        }

        private PreviewForm EnsurePreview()
        {
            if (_preview != null) return _preview;
            _preview = new PreviewForm();
            _preview.ExpandRequested += OnPreviewExpandRequested;
            AppLog.Write("preview form created");
            return _preview;
        }

        private void OnPreviewExpandRequested()
        {
            if (!string.IsNullOrEmpty(_previewPath))
            {
                ShowMainWithFile(_previewPath);
            }
            else
            {
                OpenMainFromUser();
            }
        }

        private void ShowBallOnly()
        {
            if (_exiting) return;
            if (_main != null && _main.Visible) return;
            if (_preview != null && _preview.Visible) return;
            var ball = EnsureBall();
            if (!ball.Visible)
            {
                ball.Location = _homeLocation;
                ball.Show();
                AppLog.Write("ball shown at " + ball.Location);
            }
        }

        private MainForm EnsureMain()
        {
            if (_main != null) return _main;
            _main = new MainForm();
            _main.HiddenToTray += OnMainHidden;
            AppLog.Write("main form created");
            return _main;
        }

        private void OnMainHidden()
        {
            if (_exiting) return;
            _skipNextAutoPreview = true;
            _mainHiddenAt = DateTime.UtcNow;
            _lastProbeSignature = null;
            _previewRequestId += 1;
            if (_preview != null && _preview.Visible) _preview.Hide();
            _previewPath = null;
            _suppressedPath = null;
            ResetPointerState();
            ShowBallOnly();
            // Let the form finish hiding before checking its Visible state again.
            PostToUi(ShowBallOnly);
            AppLog.Write("main hidden to tray");
        }

        private void OpenMainFromUser()
        {
            if (_exiting) return;
            if (_preview != null && _preview.Visible && !string.IsNullOrEmpty(_previewPath))
            {
                ShowMainWithFile(_previewPath);
                return;
            }
            if (_main != null && _main.HasContent)
            {
                HidePreviewForMain();
                _main.ShowExisting();
                return;
            }
            HidePreviewForMain();
            var main = EnsureMain();
            main.ShowWelcome();
        }

        private void ShowMainWithFile(string path)
        {
            if (_exiting) return;
            AppLog.Write("show main file=" + path);
            HidePreviewForMain();
            var main = EnsureMain();
            main.OpenFile(path);
        }

        private void HidePreviewForMain()
        {
            _previewRequestId += 1;
            if (_preview != null && _preview.Visible) _preview.Hide();
            _previewPath = null;
            _suppressedPath = null;
            ResetPointerState();
            if (_ball != null && _ball.Visible) _ball.Hide();
        }

        private void ResetPointerState()
        {
            _pointerEnteredPreview = false;
            _pointerLeftAt = DateTime.MinValue;
            _focusLeftAt = DateTime.MinValue;
        }

        private void OnPollTick(object sender, EventArgs e)
        {
            if (!_started || _exiting) return;
            try
            {
                if (_main != null && _main.Visible)
                {
                    if (_preview != null && _preview.Visible) _preview.Hide();
                    return;
                }
                if (_openingPreview) return;

                var probe = _monitor.Probe();
                LogProbe(probe);
                if (probe.IsSelf) return;

                if (_skipNextAutoPreview)
                {
                    if (probe.IsExplorer && probe.Focus != null)
                    {
                        _suppressedPath = probe.Focus.Path;
                        _skipNextAutoPreview = false;
                        AppLog.Write("post-main preview suppression=" + (_suppressedPath ?? "-"));
                    }
                    else if ((DateTime.UtcNow - _mainHiddenAt).TotalMilliseconds < 800)
                    {
                        // Explorer restores its list-view focus a moment after
                        // our window hides. Wait briefly for that focus to settle
                        // instead of treating the transient empty focus as "not
                        // Markdown" and immediately popping the card up again.
                        return;
                    }
                    else
                    {
                        _skipNextAutoPreview = false;
                        _suppressedPath = null;
                        AppLog.Write("post-main preview holdoff ended");
                    }
                }

                if (_preview != null && _preview.Visible)
                {
                    HandleVisiblePreview(probe, DateTime.UtcNow);
                    return;
                }

                if (probe.IsExplorer && probe.Focus != null)
                {
                    if (string.IsNullOrEmpty(_suppressedPath) ||
                        !string.Equals(_suppressedPath, probe.Focus.Path, StringComparison.OrdinalIgnoreCase))
                    {
                        _suppressedPath = null;
                        OpenPreview(probe.Focus);
                    }
                }
                else
                {
                    _suppressedPath = null;
                    ResetPointerState();
                }
            }
            catch (Exception error)
            {
                AppLog.Error("poll Timer", error);
            }
        }

        private void HandleVisiblePreview(FocusProbe probe, DateTime now)
        {
            if (_preview == null) return;
            var cursor = Cursor.Position;
            var inside = _preview.Bounds.Contains(cursor);
            if (inside)
            {
                _pointerEnteredPreview = true;
                _pointerLeftAt = DateTime.MinValue;
            }
            else if (_pointerEnteredPreview && _pointerLeftAt == DateTime.MinValue)
            {
                _pointerLeftAt = now;
            }

            if (probe.IsExplorer && probe.Focus != null)
            {
                _focusLeftAt = DateTime.MinValue;
                if (!string.Equals(probe.Focus.Path, _previewPath, StringComparison.OrdinalIgnoreCase))
                {
                    SwitchPreview(probe.Focus);
                    return;
                }
                if (_pointerEnteredPreview && !inside && _pointerLeftAt != DateTime.MinValue &&
                    (now - _pointerLeftAt).TotalMilliseconds >= PointerLeaveDelayMilliseconds)
                {
                    CollapsePreview(_previewPath, "pointer left");
                }
                return;
            }

            if (probe.IsExplorer)
            {
                CollapsePreview(null, "focus left markdown");
                return;
            }

            if (probe.IsOther)
            {
                if (_focusLeftAt == DateTime.MinValue) _focusLeftAt = now;
                if ((now - _focusLeftAt).TotalMilliseconds >= FocusLeaveDelayMilliseconds)
                {
                    CollapsePreview(null, "another app got focus");
                    return;
                }
                if (_pointerEnteredPreview && !inside && _pointerLeftAt != DateTime.MinValue &&
                    (now - _pointerLeftAt).TotalMilliseconds >= PointerLeaveDelayMilliseconds)
                {
                    CollapsePreview(null, "pointer left");
                }
                return;
            }

            // Foreground belongs to one of our own windows (normally only if the
            // user clicked inside the preview). Keep it open until the pointer leaves.
            if (_pointerEnteredPreview && !inside && _pointerLeftAt != DateTime.MinValue &&
                (now - _pointerLeftAt).TotalMilliseconds >= PointerLeaveDelayMilliseconds)
            {
                CollapsePreview(_previewPath, "pointer left");
            }
        }

        private async void OpenPreview(MdFocus focus)
        {
            if (_exiting || _openingPreview) return;
            if (_main != null && _main.Visible) return;
            _openingPreview = true;
            var requestId = ++_previewRequestId;
            try
            {
                DocumentText document;
                try
                {
                    document = MarkdownFile.Read(focus.Path);
                }
                catch (Exception error)
                {
                    AppLog.Error("read preview file", error);
                    _suppressedPath = focus.Path;
                    return;
                }

                var preview = EnsurePreview();
                var bounds = ComputePreviewBounds(focus.Bounds, preview.Size);
                if (_ball != null && _ball.Visible)
                {
                    // Glide the ball to the reading card's corner. The popup then
                    // takes its place, matching the "moves beside the focused file"
                    // feel instead of teleporting in from nowhere.
                    await AnimateBallAsync(new Point(bounds.Left + 15, bounds.Top + 12), 190);
                    if (requestId != _previewRequestId || _exiting) return;
                    if (_main != null && _main.Visible)
                    {
                        if (_ball.Visible) _ball.Hide();
                        return;
                    }
                    _ball.Hide();
                }
                _previewPath = focus.Path;
                ResetPointerState();
                AppLog.Write("preview open path=" + focus.Path + " bounds=" + bounds);
                await preview.ShowDocumentAsync(document, bounds);
                if (requestId != _previewRequestId) return;
                if (!preview.Visible)
                {
                    _suppressedPath = focus.Path;
                    _previewPath = null;
                    if (_main == null || !_main.Visible) ShowBallOnly();
                    AppLog.Write("preview did not become visible");
                }
            }
            catch (Exception error)
            {
                AppLog.Error("open preview", error);
                _suppressedPath = focus.Path;
                _previewPath = null;
                if (_preview != null && _preview.Visible) _preview.Hide();
                if (_main == null || !_main.Visible) ShowBallOnly();
            }
            finally
            {
                _openingPreview = false;
            }
        }

        private async void SwitchPreview(MdFocus focus)
        {
            if (_exiting || _openingPreview || _preview == null || !_preview.Visible) return;
            _openingPreview = true;
            var requestId = ++_previewRequestId;
            try
            {
                DocumentText document;
                try
                {
                    document = MarkdownFile.Read(focus.Path);
                }
                catch (Exception error)
                {
                    AppLog.Error("read preview file", error);
                    CollapsePreview(null, "read error");
                    _suppressedPath = focus.Path;
                    return;
                }
                _previewPath = focus.Path;
                ResetPointerState();
                var bounds = ComputePreviewBounds(focus.Bounds, _preview.Size);
                AppLog.Write("preview switch path=" + focus.Path + " bounds=" + bounds);
                await _preview.ShowDocumentAsync(document, bounds);
                if (requestId != _previewRequestId) return;
                if (!_preview.Visible)
                {
                    _suppressedPath = focus.Path;
                    _previewPath = null;
                    if (_main == null || !_main.Visible) ShowBallOnly();
                }
            }
            catch (Exception error)
            {
                AppLog.Error("switch preview", error);
            }
            finally
            {
                _openingPreview = false;
            }
        }

        private void CollapsePreview(string suppressPath, string reason)
        {
            if (_preview == null || !_preview.Visible) return;
            _previewRequestId += 1;
            _preview.Hide();
            _previewPath = null;
            _suppressedPath = suppressPath;
            ResetPointerState();
            AppLog.Write("preview collapsed reason=" + reason +
                         " suppress=" + (suppressPath ?? "-"));
            ShowBallOnly();
        }

        private static Rectangle ComputePreviewBounds(Rectangle focusBounds, Size preferredSize)
        {
            if (focusBounds.Width <= 0 || focusBounds.Height <= 0)
            {
                var cursor = Cursor.Position;
                focusBounds = new Rectangle(cursor.X - 40, cursor.Y - 10, 80, 20);
            }
            var area = Screen.FromRectangle(focusBounds).WorkingArea;
            var width = Math.Min(preferredSize.Width, Math.Max(280, area.Width - 24));
            var height = Math.Min(preferredSize.Height, Math.Max(220, area.Height - 24));
            const int gap = 12;
            int left;
            if (focusBounds.Right + gap + width <= area.Right - 10)
            {
                left = focusBounds.Right + gap;
            }
            else if (focusBounds.Left - gap - width >= area.Left + 10)
            {
                left = focusBounds.Left - gap - width;
            }
            else
            {
                left = area.Right - width - 12;
            }
            left = Math.Max(area.Left + 10, Math.Min(left, area.Right - width - 10));
            var top = focusBounds.Top - 8;
            top = Math.Max(area.Top + 10, Math.Min(top, area.Bottom - height - 10));
            return new Rectangle(left, top, width, height);
        }

        private async Task AnimateBallAsync(Point target, int durationMilliseconds)
        {
            if (_ball == null || !_ball.Visible) return;
            var start = _ball.Location;
            var watch = Stopwatch.StartNew();
            while (true)
            {
                if (_exiting || _ball == null || !_ball.Visible) return;
                var progress = Math.Min(1.0, watch.ElapsedMilliseconds / (double)durationMilliseconds);
                var eased = 1.0 - Math.Pow(1.0 - progress, 3.0);
                _ball.Location = new Point(
                    (int)Math.Round(start.X + (target.X - start.X) * eased),
                    (int)Math.Round(start.Y + (target.Y - start.Y) * eased));
                if (progress >= 1.0) break;
                await Task.Delay(15);
            }
        }

        private void LogProbe(FocusProbe probe)
        {
            if (!AppLog.Enabled) return;
            string signature;
            if (probe.IsSelf) signature = "self";
            else if (probe.IsExplorer && probe.Focus != null) signature = "md:" + probe.Focus.Path;
            else if (probe.IsExplorer) signature = "explorer:no-md";
            else signature = "other";
            if (string.Equals(signature, _lastProbeSignature, StringComparison.Ordinal)) return;
            _lastProbeSignature = signature;
            var bounds = probe.Focus == null ? string.Empty : " bounds=" + probe.Focus.Bounds;
            AppLog.Write("focus " + signature + bounds);
        }

        private void StartPipeServer()
        {
            _pipeThread = new Thread(() =>
            {
                while (!_exiting)
                {
                    try
                    {
                        using (var server = new NamedPipeServerStream(
                                   Ipc.PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None))
                        {
                            server.WaitForConnection();
                            string payload;
                            using (var reader = new StreamReader(server, Encoding.UTF8, false, 4096, true))
                            {
                                payload = reader.ReadToEnd();
                            }
                            PostToUi(() => HandlePipePayload(payload));
                        }
                    }
                    catch (Exception error)
                    {
                        if (!_exiting)
                        {
                            AppLog.Error("IPC server", error);
                            Thread.Sleep(250);
                        }
                    }
                }
            })
            {
                IsBackground = true,
                Name = "Qingdu IPC"
            };
            _pipeThread.Start();
        }

        private void PostToUi(Action action)
        {
            if (_invoker.IsDisposed) return;
            try { _invoker.BeginInvoke(action); }
            catch (Exception error) { AppLog.Error("post to UI", error); }
        }

        private void HandlePipePayload(string payload)
        {
            if (_exiting) return;
            payload = (payload ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            AppLog.Write("IPC payload=" + payload.Replace("\n", " | "));
            if (payload.StartsWith("exit", StringComparison.Ordinal))
            {
                ExitApp();
            }
            else if (payload.StartsWith("show\n", StringComparison.Ordinal))
            {
                var path = payload.Substring(5).Trim();
                if (!string.IsNullOrEmpty(path)) ShowMainWithFile(path);
                else OpenMainFromUser();
            }
            else if (payload.StartsWith("welcome", StringComparison.Ordinal))
            {
                OpenMainFromUser();
            }
        }

        public void ExitApp()
        {
            if (_exiting) return;
            _exiting = true;
            AppLog.Write("exit requested");
            try { _pollTimer.Stop(); } catch { }
            try { _trayIcon.Visible = false; } catch { }
            try { _main?.CloseForExit(); } catch { }
            try { if (_preview != null && !_preview.IsDisposed) _preview.Close(); } catch { }
            try { _ball?.Close(); } catch { }
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _exiting = true;
                try { _pollTimer.Dispose(); } catch { }
                try { _trayIcon.Visible = false; _trayIcon.Dispose(); } catch { }
                try { _trayIconImage.Dispose(); } catch { }
                try { _menu.Dispose(); } catch { }
                try { _monitor.Dispose(); } catch { }
                try { _main?.Dispose(); } catch { }
                try { _preview?.Dispose(); } catch { }
                try { _ball?.Dispose(); } catch { }
                try { _invoker.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
