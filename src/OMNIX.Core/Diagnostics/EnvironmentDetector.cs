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


        // Both registry views, always: a 32-bit Office process on 64-bit
        // Windows reads HKLM through WOW6432Node by default and can miss
        // the native Click-to-Run configuration (platform, version,
        // ProductReleaseIds), while a 64-bit process can miss the 32-bit
        // MSI/App Paths entries of a side-by-side 32-bit Office. The
        // installer and the registration-maintenance script already probe
        // both views; detection must not be narrower than they are.
        private static RegistryKey OpenHklm(string subKey)
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    {
                        var key = baseKey.OpenSubKey(subKey);
                        if (key != null) return key;
                    }
                }
                catch { /* view unavailable on this Windows bitness */ }
            }
            return null;
        }

        private static string HklmString(string subKey, string valueName)
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var key = baseKey.OpenSubKey(subKey))
                    {
                        string value = key == null ? null : key.GetValue(valueName) as string;
                        if (!string.IsNullOrEmpty(value)) return value;
                    }
                }
                catch { /* view unavailable on this Windows bitness */ }
            }
            return null;
        }

        private static void ProbeOffice(EnvironmentInfo info)
        {
            // Click-to-Run (Microsoft 365 / 2016+): authoritative platform,
            // version and product ids (the only reliable way to tell
            // 2016/2019/2021/2024/365 apart -- all report major 16).
            const string c2r = @"SOFTWARE\Microsoft\Office\ClickToRun\Configuration";
            info.OfficePlatform = Cap(HklmString(c2r, "Platform"), 16);
            info.OfficeVersionRaw = Cap(
                HklmString(c2r, "VersionToReport") ??
                HklmString(c2r, "ClientVersionToReport"), 32);
            string products = HklmString(c2r, "ProductReleaseIds") ?? "";
            info.OfficeProduct = products.Length > 80 ? products.Substring(0, 80) : products;
            // App Paths: which hosts are actually installed (any install type).
            info.ExcelInstalled = AppPathExists("EXCEL.EXE");
            info.WordInstalled = AppPathExists("WINWORD.EXE");
            info.PowerPointInstalled = AppPathExists("POWERPNT.EXE");
            // MSI installs: versioned Office keys, newest first.
            if (info.OfficeVersionRaw.Length == 0)
            {
                foreach (string version in new[] { "16.0", "15.0", "14.0", "12.0" })
                {
                    if (HklmString(@"SOFTWARE\Microsoft\Office\" + version +
                            @"\Common\InstallRoot", "Path") != null)
                    {
                        info.OfficeVersionRaw = version;
                        break;
                    }
                }
            }
            // In-process add-in: the process bitness IS the Office
            // bitness, so this fallback is exact, not a guess.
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
            string subKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe;
            string path = HklmString(subKey, null);
            if (path != null && File.Exists(path.Trim('"'))) return true;
            using (var key = Registry.CurrentUser.OpenSubKey(subKey))
            {
                return key != null && key.GetValue(null) is string userPath &&
                    userPath.Length > 0 && File.Exists(userPath.Trim('"'));
            }
        }

        private static void ProbeWindows(EnvironmentInfo info)
        {
            const string winKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            int build;
            if (int.TryParse(HklmString(winKey, "CurrentBuildNumber") ?? "", out build))
                info.WindowsBuild = build;
            info.WindowsDisplay = Cap(HklmString(winKey, "DisplayVersion"), 16);
            if (info.WindowsBuild == 0)
                info.WindowsBuild = Environment.OSVersion.Version.Build;
        }

        private static void ProbeRuntimes(EnvironmentInfo info)
        {
            // .NET Framework 4.8 = Release >= 528040 (DWORD, either view).
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var key = baseKey.OpenSubKey(
                        @"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                    {
                        if (key != null && key.GetValue("Release") is int release &&
                            release >= 528040)
                            info.DotNet48OrLater = true;
                    }
                }
                catch { /* view unavailable on this Windows bitness */ }
            }
            // VSTO runtime: registry key (either view) or the runtime folder.
            foreach (string vstoKey in new[] { @"SOFTWARE\Microsoft\VSTO Runtime Setup\v4R",
                                               @"SOFTWARE\Microsoft\VSTO Runtime Setup\v4" })
            {
                using (var key = OpenHklm(vstoKey))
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
                // HKCU is shared across bitnesses; HKLM needs both views
                // (a 32-bit Office reads the WOW6432 view). Prefer a
                // healthy LoadBehavior 3 over a disabled duplicate key:
                // enumeration order must not decide the self-check.
                foreach (var root in AddinRoots(basePath))
                {
                    using (root)
                    {
                        if (root == null) continue;
                        foreach (string name in root.GetSubKeyNames())
                        {
                            if (name.IndexOf("OMNIX", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            using (var addin = root.OpenSubKey(name))
                            {
                                object value = addin == null ? null : addin.GetValue("LoadBehavior");
                                int behavior = value is int ? (int)value : -1;
                                int existing;
                                if (!info.AddinLoadBehavior.TryGetValue(host, out existing) ||
                                    (existing != 3 && behavior == 3))
                                    info.AddinLoadBehavior[host] = behavior;
                            }
                        }
                    }
                }
            }
        }

        private static System.Collections.Generic.IEnumerable<RegistryKey> AddinRoots(
            string basePath)
        {
            RegistryKey hkcu = null;
            try { hkcu = Registry.CurrentUser.OpenSubKey(basePath); } catch { }
            yield return hkcu;
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                RegistryKey key = null;
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                        key = baseKey.OpenSubKey(basePath);
                }
                catch { /* view unavailable on this Windows bitness */ }
                yield return key;
            }
        }
    }
}
