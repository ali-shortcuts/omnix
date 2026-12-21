using System;
using System.Collections.Generic;
using OMNIX.Core.Localization;

namespace OMNIX.Core.Diagnostics
{
    /// <summary>Detected environment snapshot. Filled by EnvironmentDetector on
    /// Windows (registry/file checks); pure formatting/matrix logic lives here
    /// so it is unit-tested on any OS.</summary>
    public sealed class EnvironmentInfo
    {
        public string CurrentHost = "";          // Excel | Word | PowerPoint
        public bool WordInstalled;
        public bool ExcelInstalled;
        public bool PowerPointInstalled;
        public string OfficeVersionRaw = "";     // e.g. "16.0.17928.20114" or "16.0"
        public string OfficePlatform = "";       // x64 | x86
        public string OfficeProduct = "";        // ClickToRun ProductReleaseIds, sanitized
        public int WindowsBuild;                 // e.g. 22631
        public string WindowsDisplay = "";       // e.g. "23H2"
        public bool DotNet48OrLater;
        public bool VstoRuntimePresent;
        public readonly Dictionary<string, int> AddinLoadBehavior =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // host -> LoadBehavior, -1 unknown

        public int OfficeMajor
        {
            get
            {
                int major;
                string raw = OfficeVersionRaw ?? "";
                int dot = raw.IndexOf('.');
                string head = dot > 0 ? raw.Substring(0, dot) : raw;
                return int.TryParse(head, out major) && major > 0 ? major : 0;
            }
        }

        public string OfficeName
        {
            get
            {
                switch (OfficeMajor)
                {
                    case 16: return "Microsoft 365 / Office 2016+";
                    case 15: return "Office 2013";
                    case 14: return "Office 2010";
                    case 12: return "Office 2007";
                    default: return OfficeMajor > 16 ? "Office " + OfficeMajor + ".0" : "Office ?";
                }
            }
        }

        public string Bitness
        {
            get
            {
                if (string.Equals(OfficePlatform, "x64", StringComparison.OrdinalIgnoreCase)) return "64-bit";
                if (string.Equals(OfficePlatform, "x86", StringComparison.OrdinalIgnoreCase)) return "32-bit";
                return "";
            }
        }

        public string WindowsName
        {
            get
            {
                if (WindowsBuild >= 22000) return "Windows 11";
                if (WindowsBuild >= 10240) return "Windows 10";
                if (WindowsBuild >= 9600) return "Windows 8.1";
                if (WindowsBuild > 0) return "Windows (build " + WindowsBuild + ")";
                return "Windows ?";
            }
        }

        /// <summary>Short system-card line, e.g. "Excel · Microsoft 365 / Office 2016+ · 64-bit · Windows 11 · آماده ✅".</summary>
        public string SystemCard(bool fa)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(CurrentHost)) parts.Add(CurrentHost);
            parts.Add(OfficeName);
            if (Bitness.Length > 0) parts.Add(Bitness);
            parts.Add(WindowsName);
            parts.Add(IsReady ? (fa ? "آماده ✅" : "Ready ✅") : (fa ? "نیاز به بررسی ⚠" : "Check needed ⚠"));
            // Isolate English names/numbers inside the Persian card (bidi-safe).
            if (fa)
                for (int i = 0; i < parts.Count - 1; i++) parts[i] = BidiText.IsolateLtr(parts[i]);
            return string.Join(" · ", parts);
        }

        public bool IsReady
        {
            get { return DotNet48OrLater && VstoRuntimePresent && CompatibilityGate.IsWindowsSupported(WindowsBuild) && OfficeMajor >= OfficeCompatibility.MinimumSupportedMajor && SelfCheckHints(false).Count == 0; }
        }

        /// <summary>Short fix hints when registration/load looks broken; empty = healthy.</summary>
        public List<string> SelfCheckHints(bool fa)
        {
            var hints = new List<string>();
            foreach (var pair in AddinLoadBehavior)
            {
                // LoadBehavior 3 = load at startup. 0/2 = disabled by Office
                // after a crash; 1/8/16 load only on demand, so the pane
                // silently never appears. -1 = value unreadable, no hint.
                if (pair.Value >= 0 && pair.Value != 3)
                    hints.Add(fa
                        ? "افزونه در " + pair.Key + " غیرفعال شده: File → Options → Add-ins → COM Add-ins → OMNIX را فعال کنید."
                        : "Add-in disabled in " + pair.Key + ": File → Options → Add-ins → COM Add-ins → enable OMNIX.");
            }
            if (!DotNet48OrLater)
                hints.Add(fa ? ".NET Framework 4.8 نصب نیست؛ نصاب OMNIX را دوباره اجرا کنید."
                             : ".NET Framework 4.8 missing; re-run the OMNIX installer.");
            if (!VstoRuntimePresent)
                hints.Add(fa ? "VSTO Runtime نصب نیست؛ نصاب OMNIX را دوباره اجرا کنید."
                             : "VSTO Runtime missing; re-run the OMNIX installer.");
            if (OfficeMajor > 0 && OfficeMajor < OfficeCompatibility.MinimumSupportedMajor)
                hints.Add(fa ? "این نسخهٔ Office قدیمی است؛ Office 2013 یا جدیدتر لازم است."
                             : "This Office is too old; Office 2013 or newer is required.");
            if (WindowsBuild > 0 && !CompatibilityGate.IsWindowsSupported(WindowsBuild))
                hints.Add(fa ? "این Windows قدیمی است؛ Windows 10 یا 11 لازم است."
                             : "This Windows is too old; Windows 10 or 11 is required.");
            return hints;
        }
    }

    /// <summary>
    /// Compatibility matrix: which Excel functions/features exist per Office
    /// major version. The formula catalog only emits functions available in
    /// the minimum supported version; newer functions get fallbacks.
    /// </summary>
    public static class OfficeCompatibility
    {
        public const int MinimumSupportedMajor = 15; // Office 2013 (PIAs shipped)

        private static readonly Dictionary<string, int> FunctionSince =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                { "SUM", 12 }, { "AVERAGE", 12 }, { "COUNTA", 12 }, { "COUNT", 12 },
                { "COUNTIF", 12 }, { "SUMIF", 12 }, { "COUNTIFS", 12 }, { "SUMIFS", 12 },
                { "AVERAGEIFS", 12 }, { "OR", 12 }, { "AND", 12 },
                { "IF", 12 }, { "IFERROR", 12 }, { "INDEX", 12 }, { "MATCH", 12 },
                { "VLOOKUP", 12 }, { "MAX", 12 }, { "MIN", 12 }, { "ROUND", 12 },
                { "TEXT", 12 }, { "TODAY", 12 }, { "ROW", 12 }, { "COLUMN", 12 }, { "IFNA", 15 },
                { "TEXTJOIN", 17 }, { "IFS", 17 }, { "SWITCH", 17 },
                { "XLOOKUP", 17 }, { "FILTER", 17 }, { "SORT", 17 }, { "UNIQUE", 17 },
            };

        public static bool FunctionAvailable(string functionName, int officeMajor)
        {
            int since;
            if (functionName == null || !FunctionSince.TryGetValue(functionName.Trim(), out since))
                return false; // unknown function: never emit it
            return officeMajor >= since;
        }

        /// <summary>Fallback function for older Office, or null when none exists.</summary>
        public static string FallbackFor(string functionName)
        {
            if (string.Equals(functionName, "XLOOKUP", StringComparison.OrdinalIgnoreCase)) return "INDEX+MATCH";
            if (string.Equals(functionName, "IFNA", StringComparison.OrdinalIgnoreCase)) return "IFERROR";
            if (string.Equals(functionName, "IFS", StringComparison.OrdinalIgnoreCase)) return "IF";
            return null;
        }

        public static bool FeatureAvailable(string feature, int officeMajor)
        {
            switch ((feature ?? "").ToLowerInvariant())
            {
                case "native-tables": return officeMajor >= 12;
                case "data-validation-lists": return officeMajor >= 12;
                case "freeze-panes": return officeMajor >= 12;
                case "rtl-sheet": return officeMajor >= 12;
                case "slicers": return officeMajor >= 14;
                case "power-query": return officeMajor >= 16;
                default: return false;
            }
        }
    }

    /// <summary>Installer compatibility-gate outcome. Numeric values mirror
    /// CompatGateDecision in installer/runtime-policy.iss exactly:
    /// 0 allow, 1 allow + warn about older Office, 2 block (Windows),
    /// 3 block (Office too old), 4 block (no Office found).</summary>
    public enum CompatGateDecision
    {
        Allow = 0,
        AllowWithOlderOfficeWarning = 1,
        BlockWindowsTooOld = 2,
        BlockOfficeTooOld = 3,
        BlockOfficeNotFound = 4
    }

    /// <summary>
    /// Pure version-gate decision shared (by mirrored logic) with the Inno
    /// installer: Windows 10/11 (build &gt;= 10240) and Office 2013+
    /// (major &gt;= 15) are hard requirements. An older Office sitting next
    /// to a supported one only warns — OMNIX registers for the supported
    /// hosts and never for the older ones. Unknown values fail closed.
    /// </summary>
    public static class CompatibilityGate
    {
        public const int MinimumWindowsBuild = 10240; // Windows 10 RTM

        public static bool IsWindowsSupported(int windowsBuild)
        {
            return windowsBuild >= MinimumWindowsBuild;
        }

        public static bool IsOfficeSupported(int officeMajor)
        {
            return officeMajor >= OfficeCompatibility.MinimumSupportedMajor;
        }

        public static CompatGateDecision Evaluate(int windowsBuild, int highestOfficeMajor,
            bool olderOfficePresent)
        {
            if (!IsWindowsSupported(windowsBuild)) return CompatGateDecision.BlockWindowsTooOld;
            if (IsOfficeSupported(highestOfficeMajor))
                return olderOfficePresent
                    ? CompatGateDecision.AllowWithOlderOfficeWarning
                    : CompatGateDecision.Allow;
            if (highestOfficeMajor > 0 || olderOfficePresent)
                return CompatGateDecision.BlockOfficeTooOld;
            return CompatGateDecision.BlockOfficeNotFound;
        }

        /// <summary>Major version from a version string ("16.0.17928" -&gt; 16,
        /// "15.0" -&gt; 15); 0 when unparsable.</summary>
        public static int OfficeMajorFromVersion(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return 0;
            string head = version.Trim();
            int dot = head.IndexOf('.');
            if (dot > 0) head = head.Substring(0, dot);
            int major;
            return int.TryParse(head, out major) && major > 0 ? major : 0;
        }

        /// <summary>Major version from an Office install path segment
        /// ("...\Microsoft Office\root\Office16\EXCEL.EXE" -&gt; 16,
        /// "...\Office14\WINWORD.EXE" -&gt; 14); 0 when no OfficeNN segment
        /// exists (custom install folder — caller must use registry data,
        /// never guess).</summary>
        public static int OfficeMajorFromPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return 0;
            string[] segments = path.Trim().Trim('"').Split('\\', '/');
            foreach (string segment in segments)
            {
                string s = segment.Trim();
                if (s.Length <= 6 || !s.StartsWith("Office", StringComparison.OrdinalIgnoreCase))
                    continue;
                int major;
                if (int.TryParse(s.Substring(6), out major) && major > 0 && major <= 30) return major;
            }
            return 0;
        }
    }
}
