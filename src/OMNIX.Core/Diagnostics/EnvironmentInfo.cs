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
                return int.TryParse(head, out major) ? major : 0;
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
            get { return DotNet48OrLater && VstoRuntimePresent && OfficeMajor >= OfficeCompatibility.MinimumSupportedMajor && SelfCheckHints(false).Count == 0; }
        }

        /// <summary>Short fix hints when registration/load looks broken; empty = healthy.</summary>
        public List<string> SelfCheckHints(bool fa)
        {
            var hints = new List<string>();
            foreach (var pair in AddinLoadBehavior)
            {
                // LoadBehavior 3 = load at startup. 0/2 = disabled by Office after a crash.
                if (pair.Value == 0 || pair.Value == 2)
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
}
