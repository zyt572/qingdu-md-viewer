using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Qingdu.Desktop
{
    internal static class FileAssociationService
    {
        public const string ProgId = "Qingdu.Markdown";
        public const string RegisteredAppName = "Qingdu";
        public const string FriendlyName = "清读 Markdown 文档";

        public static readonly string[] Extensions =
        {
            ".md", ".markdown", ".mdown", ".mkd", ".mkdn", ".mdwn"
        };

        private static readonly string[] PrimaryExtensions = { ".md", ".markdown" };

        public static bool Register(string executablePath, bool claimDefault)
        {
            if (string.IsNullOrWhiteSpace(executablePath)) return false;
            executablePath = Path.GetFullPath(executablePath);
            var quotedExe = "\"" + executablePath + "\"";
            var exeName = Path.GetFileName(executablePath);

            using (var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes"))
            {
                if (classes == null) return false;
                using (var progId = classes.CreateSubKey(ProgId))
                {
                    if (progId == null) return false;
                    progId.SetValue(string.Empty, FriendlyName, RegistryValueKind.String);
                    progId.SetValue("FriendlyTypeName", FriendlyName, RegistryValueKind.String);
                    using (var icon = progId.CreateSubKey("DefaultIcon"))
                    {
                        icon.SetValue(string.Empty, quotedExe + ",0", RegistryValueKind.String);
                    }
                    using (var command = progId.CreateSubKey(@"shell\open\command"))
                    {
                        command.SetValue(string.Empty, quotedExe + " \"%1\"", RegistryValueKind.String);
                    }
                }

                using (var application = classes.CreateSubKey(@"Applications\" + exeName))
                {
                    if (application != null)
                    {
                        application.SetValue("FriendlyAppName", "清读", RegistryValueKind.String);
                        application.SetValue("ApplicationDescription", "轻巧的 Markdown 阅读器", RegistryValueKind.String);
                        application.SetValue("ApplicationIcon", quotedExe + ",0", RegistryValueKind.String);
                        using (var command = application.CreateSubKey(@"shell\open\command"))
                        {
                            command.SetValue(string.Empty, quotedExe + " \"%1\"", RegistryValueKind.String);
                        }
                        using (var supported = application.CreateSubKey("SupportedTypes"))
                        {
                            foreach (var extension in Extensions)
                            {
                                supported.SetValue(extension, string.Empty, RegistryValueKind.String);
                            }
                        }
                    }
                }

                foreach (var extension in Extensions)
                {
                    using (var extensionKey = classes.CreateSubKey(extension))
                    {
                        if (extensionKey == null) continue;
                        using (var openWith = extensionKey.CreateSubKey("OpenWithProgids"))
                        {
                            try
                            {
                                openWith.SetValue(ProgId, new byte[0], RegistryValueKind.None);
                            }
                            catch
                            {
                                openWith.SetValue(ProgId, string.Empty, RegistryValueKind.String);
                            }
                        }
                        if (claimDefault && PrimaryExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                        {
                            extensionKey.SetValue(string.Empty, ProgId, RegistryValueKind.String);
                        }
                        else if (PrimaryExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) &&
                                 string.IsNullOrEmpty(extensionKey.GetValue(string.Empty) as string))
                        {
                            if (MayClaimDefault(extension))
                            {
                                extensionKey.SetValue(string.Empty, ProgId, RegistryValueKind.String);
                            }
                        }
                    }
                }
            }

            using (var capabilities = Registry.CurrentUser.CreateSubKey(@"Software\Qingdu\Capabilities"))
            {
                if (capabilities != null)
                {
                    capabilities.SetValue("ApplicationName", "清读", RegistryValueKind.String);
                    capabilities.SetValue("ApplicationDescription", "轻巧的 Markdown 阅读器", RegistryValueKind.String);
                    capabilities.SetValue("ApplicationIcon", quotedExe + ",0", RegistryValueKind.String);
                    using (var associations = capabilities.CreateSubKey("FileAssociations"))
                    {
                        if (associations != null)
                        {
                            foreach (var extension in Extensions)
                            {
                                associations.SetValue(extension, ProgId, RegistryValueKind.String);
                            }
                        }
                    }
                }
            }

            using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            {
                if (registered != null)
                {
                    registered.SetValue(RegisteredAppName, @"Software\Qingdu\Capabilities", RegistryValueKind.String);
                }
            }

            // Tell Explorer that the association table and icons have changed.
            NativeMethods.SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            return true;
        }

        private static bool MayClaimDefault(string extension)
        {
            var userChoice = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" + extension + @"\UserChoice");
            if (userChoice != null)
            {
                using (userChoice)
                {
                    var chosen = userChoice.GetValue("ProgId") as string;
                    if (!string.IsNullOrEmpty(chosen) &&
                        !chosen.Equals(ProgId, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }

            var existing = ReadDefaultValue(Registry.CurrentUser, @"Software\Classes\" + extension);
            if (!string.IsNullOrEmpty(existing) && !existing.Equals(ProgId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var machine = ReadDefaultValue(Registry.ClassesRoot, extension);
            if (!string.IsNullOrEmpty(machine) && !machine.Equals(ProgId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return true;
        }

        private static string ReadDefaultValue(RegistryKey root, string path)
        {
            try
            {
                using (var key = root.OpenSubKey(path))
                {
                    return key == null ? null : key.GetValue(string.Empty) as string;
                }
            }
            catch
            {
                return null;
            }
        }

        public static bool IsDefaultFor(string extension, string executablePath)
        {
            try
            {
                var current = NativeMethods.QueryAssociationExecutable(extension);
                if (string.IsNullOrWhiteSpace(current)) return false;
                return string.Equals(
                    Path.GetFullPath(current.Trim().Trim('"')),
                    Path.GetFullPath(executablePath),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static void OpenDefaultAppsSettings()
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "ms-settings:defaultapps",
                    UseShellExecute = true
                });
            }
            catch (Exception error)
            {
                AppLog.Error("open default apps settings", error);
            }
        }
    }
}
