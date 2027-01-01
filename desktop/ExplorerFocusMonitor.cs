using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Qingdu.Desktop
{
    internal sealed class MdFocus
    {
        public string Path { get; set; }
        public string Name { get; set; }
        public Rectangle Bounds { get; set; }
        public IntPtr ExplorerWindow { get; set; }
    }

    internal sealed class FocusProbe
    {
        public MdFocus Focus { get; set; }
        public bool IsExplorer { get; set; }
        public bool IsSelf { get; set; }
        public bool IsOther { get { return !IsExplorer && !IsSelf; } }
    }

    /// <summary>
    /// Looks at the foreground window and asks UI Automation whether its keyboard focus
    /// is on a file item in an Explorer window. The actual path comes from Explorer's
    /// Shell object, which is the only supported public way to get a focused file path.
    /// </summary>
    internal sealed class ExplorerFocusMonitor : IDisposable
    {
        private readonly uint _selfProcessId;
        private readonly dynamic _shell;
        private bool _disposed;
        private string _lastDiagnostic;

        private void Diagnose(string message)
        {
            if (!AppLog.Enabled || message == _lastDiagnostic) return;
            _lastDiagnostic = message;
            AppLog.Write("probe: " + message);
        }

        public ExplorerFocusMonitor()
        {
            _selfProcessId = (uint)Process.GetCurrentProcess().Id;
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType != null) _shell = Activator.CreateInstance(shellType);
            }
            catch (Exception error)
            {
                AppLog.Error("create Shell.Application", error);
            }
        }

        public FocusProbe Probe()
        {
            var result = new FocusProbe();
            if (_disposed) return result;

            var foreground = NativeMethods.GetForegroundWindow();
            if (foreground == IntPtr.Zero) return result;

            uint processId;
            NativeMethods.GetWindowThreadProcessId(foreground, out processId);
            if (processId == _selfProcessId)
            {
                result.IsSelf = true;
                return result;
            }

            var windowClass = NativeMethods.GetWindowClass(foreground);
            if (!string.Equals(windowClass, "CabinetWClass", StringComparison.Ordinal) &&
                !string.Equals(windowClass, "ExploreWClass", StringComparison.Ordinal))
            {
                return result;
            }

            result.IsExplorer = true;

            var explorerThreadId = NativeMethods.GetWindowThreadProcessId(foreground, out processId);
            var guiInfo = new NativeMethods.GUITHREADINFO();
            guiInfo.cbSize = Marshal.SizeOf(typeof(NativeMethods.GUITHREADINFO));
            try
            {
                if (!NativeMethods.GetGUIThreadInfo(explorerThreadId, ref guiInfo) || guiInfo.hwndFocus == IntPtr.Zero)
                {
                    Diagnose("Explorer has no focused child control");
                    return result;
                }
            }
            catch (Exception error)
            {
                AppLog.Error("GetGUIThreadInfo", error);
                return result;
            }
            if (guiInfo.hwndFocus != foreground && !NativeMethods.IsChild(foreground, guiInfo.hwndFocus))
            {
                Diagnose("keyboard focus is outside the foreground Explorer window");
                return result;
            }

            AutomationElement focusElement = null;
            try { focusElement = AutomationElement.FromHandle(guiInfo.hwndFocus); }
            catch (Exception error)
            {
                AppLog.Error("UIA FromHandle", error);
            }
            // Low-integrity callers (or an unusual UIA provider state) can see
            // only the DirectUIHWND shell pane. The Win32 parent chain is still
            // enough to recognize Explorer's file list, in which case the
            // Shell's FocusedItem and the cursor supply the anchor instead.
            var looksLikeItemsView = LooksLikeExplorerItemsView(guiInfo.hwndFocus);
            if (focusElement == null && !looksLikeItemsView) return result;

            try
            {
                string path = null;
                AutomationElement item = null;
                var useCursorBounds = false;
                if (focusElement != null && IsFileItem(focusElement))
                {
                    item = focusElement;
                }
                else
                {
                    // The real Win32 focus for an Explorer file list is its
                    // DirectUIHWND items view. Its UIA control type varies
                    // between UIA clients, so success is detected by looking
                    // for file items underneath the focused control instead.
                    var firstItem = focusElement == null ? null : FindFirstFileItem(focusElement);
                    if (firstItem != null)
                    {
                        path = FindFocusedPath(foreground);
                        if (!IsUsableMarkdown(path)) return result;
                        item = FindBestFileItem(focusElement, path) ?? firstItem;
                    }
                    else if (looksLikeItemsView)
                    {
                        path = FindFocusedPath(foreground);
                        if (!IsUsableMarkdown(path)) return result;
                        useCursorBounds = true;
                    }
                    else
                    {
                        Diagnose(focusElement == null
                            ? "keyboard focus is not in Explorer's file list (hwnd=" + guiInfo.hwndFocus + ")"
                            : "keyboard focus is on a non-file control: " +
                              focusElement.Current.ControlType.ProgrammaticName +
                              " name='" + focusElement.Current.Name + "' class=" + focusElement.Current.ClassName +
                              " hwnd=" + guiInfo.hwndFocus);
                        return result;
                    }
                }

                if (string.IsNullOrEmpty(path))
                {
                    path = FindFocusedPath(foreground);
                    if (!IsUsableMarkdown(path)) return result;
                }

                System.Windows.Rect rectangle = System.Windows.Rect.Empty;
                if (!useCursorBounds && item != null)
                {
                    try { rectangle = item.Current.BoundingRectangle; }
                    catch { rectangle = System.Windows.Rect.Empty; }
                }
                if (rectangle.IsEmpty || double.IsNaN(rectangle.Left) || double.IsInfinity(rectangle.Left) ||
                    rectangle.Width <= 0 || rectangle.Height <= 0)
                {
                    var cursor = NativeMethods.GetCursorPosition();
                    rectangle = new System.Windows.Rect(cursor.X - 50, cursor.Y - 10, 100, 20);
                }

                var bounds = Rectangle.FromLTRB(
                    (int)Math.Floor(rectangle.Left),
                    (int)Math.Floor(rectangle.Top),
                    (int)Math.Ceiling(rectangle.Right),
                    (int)Math.Ceiling(rectangle.Bottom));

                result.Focus = new MdFocus
                {
                    Path = path,
                    Name = System.IO.Path.GetFileName(path),
                    Bounds = bounds,
                    ExplorerWindow = foreground
                };
                if (useCursorBounds) Diagnose("using cursor anchor for file-list focus: " + path);
                Diagnose("Markdown file item found: " + path);
            }
            catch (Exception error)
            {
                AppLog.Error("inspect focused item", error);
            }
            return result;
        }

        private static bool IsUsableMarkdown(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            return MarkdownFile.IsMarkdownPath(path);
        }

        private static bool LooksLikeExplorerItemsView(IntPtr hWnd)
        {
            try
            {
                if (!string.Equals(NativeMethods.GetWindowClass(hWnd), "DirectUIHWND", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                var parent = NativeMethods.GetParent(hWnd);
                return parent != IntPtr.Zero &&
                       string.Equals(NativeMethods.GetWindowClass(parent), "SHELLDLL_DefView", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsFileItem(AutomationElement element)
        {
            if (element == null) return false;
            var type = element.Current.ControlType;
            return type == ControlType.ListItem || type == ControlType.DataItem;
        }

        private static Condition FileItemCondition()
        {
            var listItem = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem);
            var dataItem = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem);
            return new OrCondition(listItem, dataItem);
        }

        private AutomationElement FindFirstFileItem(AutomationElement scope)
        {
            if (scope == null) return null;
            try
            {
                return scope.FindFirst(TreeScope.Descendants, FileItemCondition());
            }
            catch (Exception error)
            {
                Diagnose("could not enumerate file items: " + error.GetType().Name + ": " + error.Message);
                return null;
            }
        }

        /// <summary>
        /// Finds the list item that visually represents the path returned by Shell.
        /// Selected state is preferred when Explorer's "hide extensions" setting makes
        /// multiple files share the same display stem.
        /// </summary>
        private AutomationElement FindBestFileItem(AutomationElement scope, string path)
        {
            try
            {
                var items = scope.FindAll(TreeScope.Descendants, FileItemCondition());
                var expectedName = System.IO.Path.GetFileName(path);
                var expectedStem = System.IO.Path.GetFileNameWithoutExtension(path);
                AutomationElement exact = null;
                AutomationElement selected = null;
                AutomationElement stemOne = null;
                AutomationElement first = null;
                var stemCount = 0;
                foreach (AutomationElement candidate in items)
                {
                    if (first == null) first = candidate;
                    var name = candidate.Current.Name ?? string.Empty;
                    if (name.Equals(expectedName, StringComparison.OrdinalIgnoreCase)) exact = candidate;
                    if (name.Equals(expectedStem, StringComparison.OrdinalIgnoreCase))
                    {
                        stemCount += 1;
                        stemOne = candidate;
                    }
                    try
                    {
                        var pattern = candidate.GetCurrentPattern(SelectionItemPattern.Pattern) as SelectionItemPattern;
                        if (pattern != null && pattern.Current.IsSelected) selected = candidate;
                    }
                    catch
                    {
                        // Not every list item supports SelectionItem.
                    }
                }
                if (exact != null) return exact;
                if (selected != null) return selected;
                if (stemCount == 1) return stemOne;
                return first;
            }
            catch (Exception error)
            {
                Diagnose("could not locate focused file item: " + error.GetType().Name + ": " + error.Message);
                return null;
            }
        }

        private static bool BelongsToWindow(AutomationElement element, IntPtr windowHandle, uint processId)
        {
            try
            {
                var walker = TreeWalker.ControlViewWalker;
                var cursor = element;
                for (var depth = 0; depth < 24 && cursor != null; depth += 1)
                {
                    AutomationElement parent;
                    try { parent = walker.GetParent(cursor); }
                    catch { parent = null; }
                    if (parent == null) break;

                    var nativeHandle = 0;
                    var isWindow = false;
                    try
                    {
                        nativeHandle = parent.Current.NativeWindowHandle;
                        isWindow = parent.Current.ControlType == ControlType.Window;
                    }
                    catch
                    {
                        // The element may have disappeared while Explorer refreshed.
                    }

                    if (nativeHandle != 0)
                    {
                        if (new IntPtr(nativeHandle) == windowHandle) return true;
                        if (isWindow) return false;
                    }
                    cursor = parent;
                }
                return element.Current.ProcessId == (int)processId;
            }
            catch
            {
                return false;
            }
        }

        private string FindFocusedPath(IntPtr foreground)
        {
            if (_shell == null) return null;
            object windowsObject = null;
            try
            {
                dynamic windows = _shell.Windows();
                windowsObject = windows;
                var count = Convert.ToInt32(windows.Count);
                var foregroundValue = foreground.ToInt64() & 0xFFFFFFFFL;
                for (var i = 0; i < count; i += 1)
                {
                    object windowObject = null;
                    object documentObject = null;
                    object focusedItemObject = null;
                    try
                    {
                        dynamic window = windows.Item(i);
                        windowObject = window;
                        var windowValue = Convert.ToInt64(window.HWND) & 0xFFFFFFFFL;
                        if (windowValue != foregroundValue) continue;

                        dynamic document = window.Document;
                        documentObject = document;
                        if (document == null) continue;
                        dynamic focusedItem = document.FocusedItem;
                        if (focusedItem == null) continue;
                        focusedItemObject = focusedItem;
                        return Convert.ToString(focusedItem.Path);
                    }
                    catch (Exception error)
                    {
                        AppLog.Error("read Explorer selection", error);
                    }
                    finally
                    {
                        ReleaseCom(focusedItemObject);
                        ReleaseCom(documentObject);
                        ReleaseCom(windowObject);
                    }
                }
            }
            catch (Exception error)
            {
                AppLog.Error("enumerate Explorer windows", error);
            }
            finally
            {
                ReleaseCom(windowsObject);
            }
            return null;
        }

        private static void ReleaseCom(object value)
        {
            if (value == null) return;
            try
            {
                if (Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
            }
            catch
            {
                // Shell windows come and go; failing to release one is harmless.
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_shell != null && Marshal.IsComObject(_shell)) Marshal.FinalReleaseComObject((object)_shell);
            }
            catch
            {
                // Ignore COM teardown errors during application exit.
            }
        }
    }
}
