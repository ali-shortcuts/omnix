using System;
using System.IO;
using Microsoft.Win32;
using OMNIX.Core.Logging;

namespace OMNIX.Core.Diagnostics
{
    /// <summary>
    /// Auto-detection of the environment via registry/file checks only — the
    /// app never shells out. Cached after first read; every probe is guarded
    /// so detection can never crash the host. Runs on demand (About/system
    /// card, startup self-check), not on the chat hot path.
    /// </summary>
    public static class EnvironmentDetector
    {
        private static readonly object Gate = new object();
        private static EnvironmentInfo _cached;

        public static EnvironmentInfo Detect(string currentHost)
        {
            lock (Gate)
            {
                if (_cached != null)
                {
                    if (!string.IsNullOrEmpty(currentHost)) _cached.CurrentHost = currentHost;
                    return _cached;
                }
                var info = new EnvironmentInfo { CurrentHost = currentHost ?? "" };
                try { ProbeOffice(info); } catch (Exception ex) { Logger.Error("diagnostics", "Office probe failed", ex); }
                try { ProbeWindows(info); } catch (Exception ex) { Logger.Error("diagnostics", "Windows probe failed", ex); }
                try { ProbeRuntimes(info); } catch (Exception ex) { Logger.Error("diagnostics", "Runtime probe failed", ex); }
                try { ProbeAddinRegistration(info); } catch (Exception ex) { Logger.Error("diagnostics", "Add-in probe failed", ex); }
                _cached = info;
                Logger.Startup("Environment: " + info.SystemCard(false) +
                    " | Word=" + info.WordInstalled + " Excel=" + info.ExcelInstalled +
                    " PowerPoint=" + info.PowerPointInstalled +
                    " OfficeRaw=" + info.OfficeVersionRaw + " Platform=" + info.OfficePlatform +
                    " WinBuild=" + info.WindowsBuild + " DotNet48=" + info.DotNet48OrLater +
                    " VSTO=" + info.VstoRuntimePresent);
                return info;
            }
        }

        private static void ProbeOffice(EnvironmentInfo info)
        {
            // Click-to-Run (Microsoft 365 / 2016+): authoritative platform + version.
            using (var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Office\ClickToRun\Configuration"))
            {
                if (key != null)
                {
                    info.OfficePlatform = Cap(key.GetValue("Platform") as string, 16);
                    info.OfficeVersionRaw = Cap(key.GetValue("VersionToReport") as string, 32);
                    string products = (key.GetValue("ProductReleaseIds") as string) ?? "";
                    info.OfficeProduct = products.Length > 80 ? products.Substring(0, 80) : products;
                }
            }
            // App Paths: which hosts are actually installed (any install type).
            info.ExcelInstalled = AppPathExists("EXCEL.EXE");
            info.WordInstalled = AppPathExists("WINWORD.EXE");
            info.PowerPointInstalled = AppPathExists("POWERPNT.EXE");
            // MSI installs: versioned Office keys, newest first.
            if (info.OfficeVersionRaw.Length == 0)
            {
                foreach (string version in new[] { "16.0", "15.0", "14.0", "12.0" })
                {
                    using (var key = Registry.LocalMachine.OpenSubKey(
                        @"SOFTWARE\Microsoft\Office\" + version + @"\Common\InstallRoot"))
                    {
                        if (key != null && key.GetValue("Path") is string)
                        {
                            info.OfficeVersionRaw = version;
                            break;
                        }
                    }
                }
            }
            if (info.OfficePlatform.Length == 0)
                info.OfficePlatform = Environment.Is64BitProcess ? "x64" : "x86";
        }

        private static string Cap(string value, int max)
        {
            value = value ?? "";
            return value.Length > max ? value.Substring(0, max) : value;
        }

        private static bool AppPathExists(string exe)
        {
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                using (var key = hive.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe))
                {
                    if (key != null && key.GetValue(null) is string path && path.Length > 0 && File.Exists(path.Trim('"')))
                        return true;
                }
            }
            return false;
        }

        private static void ProbeWindows(EnvironmentInfo info)
        {
            using (var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                if (key == null) return;
                int build;
                if (int.TryParse((key.GetValue("CurrentBuildNumber") as string) ?? "", out build))
                    info.WindowsBuild = build;
                info.WindowsDisplay = Cap(key.GetValue("DisplayVersion") as string, 16);
            }
            if (info.WindowsBuild == 0)
                info.WindowsBuild = Environment.OSVersion.Version.Build;
        }

        private static void ProbeRuntimes(EnvironmentInfo info)
        {
            // .NET Framework 4.8 = Release >= 528040.
            using (var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
            {
                if (key != null && key.GetValue("Release") is int release)
                    info.DotNet48OrLater = release >= 528040;
            }
            // VSTO runtime: registry key or the runtime folder.
            foreach (string vstoKey in new[] { @"SOFTWARE\Microsoft\VSTO Runtime Setup\v4R",
                                               @"SOFTWARE\Microsoft\VSTO Runtime Setup\v4" })
            {
                using (var key = Registry.LocalMachine.OpenSubKey(vstoKey))
                {
                    if (key != null) { info.VstoRuntimePresent = true; break; }
                }
            }
            if (!info.VstoRuntimePresent)
            {
                string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);
                info.VstoRuntimePresent = Directory.Exists(
                    Path.Combine(programFiles, "Microsoft Shared", "VSTO", "10.0"));
            }
        }

        private static void ProbeAddinRegistration(EnvironmentInfo info)
        {
            foreach (string host in new[] { "Excel", "Word", "PowerPoint" })
            {
                string basePath = @"Software\Microsoft\Office\" + host + @"\Addins";
                foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                {
                    using (var addins = hive.OpenSubKey(basePath))
                    {
                        if (addins == null) continue;
                        foreach (string name in addins.GetSubKeyNames())
                        {
                            if (name.IndexOf("OMNIX", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            using (var addin = addins.OpenSubKey(name))
                            {
                                object value = addin == null ? null : addin.GetValue("LoadBehavior");
                                if (!info.AddinLoadBehavior.ContainsKey(host))
                                    info.AddinLoadBehavior[host] = value is int ? (int)value : -1;
                            }
                        }
                    }
                }
            }
        }
    }
}
