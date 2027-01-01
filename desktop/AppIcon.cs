using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace Qingdu.Desktop
{
    internal static class AppIcon
    {
        public static Icon LoadWindowIcon()
        {
            try
            {
                using (var stream = OpenStream())
                {
                    return new Icon(stream);
                }
            }
            catch
            {
                return Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
        }

        public static Icon LoadTrayIcon()
        {
            try
            {
                using (var stream = OpenStream())
                {
                    return new Icon(stream, SystemInformation.SmallIconSize);
                }
            }
            catch
            {
                return Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
        }

        private static Stream OpenStream()
        {
            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Qingdu.Desktop.app.ico");
            if (stream == null) throw new InvalidOperationException("应用图标资源缺失。");
            return stream;
        }
    }
}
