using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace Qingdu.Desktop
{
    internal static class NativeMethods
    {
        public const int WsExToolWindow = 0x00000080;
        public const int WsExNoActivate = 0x08000000;
        public const int CsDropShadow = 0x00020000;
        public const int WmMouseWheel = 0x020A;
        public const int GaRoot = 2;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public RECT rcCaret;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SID_AND_ATTRIBUTES
        {
            public IntPtr Sid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_MANDATORY_LABEL
        {
            public SID_AND_ATTRIBUTES Label;
        }

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr hWnd, int command);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetTokenInformation(
            IntPtr tokenHandle,
            int tokenInformationClass,
            IntPtr tokenInformation,
            int tokenInformationLength,
            out int returnLength);

        [DllImport("advapi32.dll")]
        private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint subAuthorityIndex);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder className, int maxCount);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT rectangle);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsChild(IntPtr parent, IntPtr child);

        [DllImport("user32.dll")]
        public static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetGUIThreadInfo(uint threadId, ref GUITHREADINFO info);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteObject(IntPtr handle);

        [DllImport("user32.dll")]
        public static extern int GetDpiForWindow(IntPtr hWnd);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref int value, int size);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int AssocQueryString(
            uint flags,
            int str,
            string association,
            string extra,
            StringBuilder output,
            ref uint length);

        public static string GetWindowClass(IntPtr hWnd)
        {
            var builder = new StringBuilder(256);
            GetClassName(hWnd, builder, builder.Capacity);
            return builder.ToString();
        }

        public static Point GetCursorPosition()
        {
            POINT point;
            return GetCursorPos(out point) ? new Point(point.X, point.Y) : Point.Empty;
        }

        public static Rectangle GetWindowBounds(IntPtr hWnd)
        {
            RECT rect;
            if (!GetWindowRect(hWnd, out rect)) return Rectangle.Empty;
            return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        }

        public static int GetWindowDpi(IntPtr hWnd)
        {
            try
            {
                var dpi = GetDpiForWindow(hWnd);
                return dpi > 0 ? dpi : 96;
            }
            catch
            {
                return 96;
            }
        }

        /// <summary>Returns the integrity RID of the current process (0x1000 = Low).</summary>
        public static int GetCurrentProcessIntegrityRid()
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                const uint tokenQuery = 0x0008;
                const int tokenIntegrityLevel = 25;
                if (!OpenProcessToken(GetCurrentProcess(), tokenQuery, out token)) return int.MaxValue;
                int required;
                GetTokenInformation(token, tokenIntegrityLevel, IntPtr.Zero, 0, out required);
                if (required <= 0) return int.MaxValue;
                var buffer = Marshal.AllocHGlobal(required);
                try
                {
                    if (!GetTokenInformation(token, tokenIntegrityLevel, buffer, required, out required))
                    {
                        return int.MaxValue;
                    }
                    var label = (TOKEN_MANDATORY_LABEL)Marshal.PtrToStructure(buffer, typeof(TOKEN_MANDATORY_LABEL));
                    if (label.Label.Sid == IntPtr.Zero) return int.MaxValue;
                    return Marshal.ReadInt32(GetSidSubAuthority(label.Label.Sid, 0));
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch
            {
                return int.MaxValue;
            }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }

        public static bool IsCurrentProcessLowIntegrity()
        {
            return GetCurrentProcessIntegrityRid() < 0x2000;
        }

        public static void SetDarkTitleBar(IntPtr hWnd, bool dark)
        {
            if (hWnd == IntPtr.Zero) return;
            try
            {
                var value = dark ? 1 : 0;
                if (DwmSetWindowAttribute(hWnd, 20, ref value, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(hWnd, 19, ref value, sizeof(int));
                }
            }
            catch
            {
                // Older Windows builds simply ignore this cosmetic hint.
            }
        }

        /// <summary>
        /// Brings a window the user explicitly asked for to the foreground, including
        /// when a second instance forwarded a double-clicked Markdown path.
        /// </summary>
        public static void ForceForeground(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return;
            try
            {
                var foreground = GetForegroundWindow();
                if (foreground == hWnd) return;
                uint ignored;
                var foregroundThread = foreground == IntPtr.Zero
                    ? 0u
                    : GetWindowThreadProcessId(foreground, out ignored);
                var currentThread = GetCurrentThreadId();
                if (foregroundThread != 0 && foregroundThread != currentThread)
                {
                    AttachThreadInput(currentThread, foregroundThread, true);
                }
                ShowWindow(hWnd, 9);
                BringWindowToTop(hWnd);
                SetForegroundWindow(hWnd);
                if (foregroundThread != 0 && foregroundThread != currentThread)
                {
                    AttachThreadInput(currentThread, foregroundThread, false);
                }
            }
            catch
            {
                // Activation is a convenience; the window has already been shown.
            }
        }

        public static string QueryAssociationExecutable(string extension)
        {
            try
            {
                uint length = 0;
                const uint noTruncate = 0x20;
                const int executable = 2;
                AssocQueryString(noTruncate, executable, extension, null, null, ref length);
                if (length == 0) return null;
                var builder = new StringBuilder((int)length);
                if (AssocQueryString(noTruncate, executable, extension, null, builder, ref length) == 0)
                {
                    return builder.ToString();
                }
            }
            catch
            {
                // Association lookups are a UI hint only.
            }
            return null;
        }
    }
}
