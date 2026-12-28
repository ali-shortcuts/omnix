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
        // Click-to-Run update channel evidence: AudienceId GUID +
        // CDNBaseUrl as read (channel was not read at all, so
        // Current vs Monthly Enterprise vs Insider was unknowable
        // from a bug file). Provenance says WHERE the office facts
        // came from: click-to-run-64 | click-to-run-32 | msi |
        // process-fallback | unknown. ProbeFailed lists probes that
        // threw, so a measured negative is never confused with
        // "could not detect".
        public string OfficeAudienceId = "";
        public string OfficeCdnBaseUrl = "";
        public string OfficeProvenance = "unknown";
        public string ProbeFailed = "";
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

        /// <summary>Build component of OfficeVersionRaw ("16.0.17928.20114"
        /// -&gt; 17928); 0 when the raw value carries no build.</summary>
        public int OfficeBuild
        {
            get
            {
                string[] parts = (OfficeVersionRaw ?? "").Split('.');
                int build;
                return parts.Length >= 3 && int.TryParse(parts[2], out build) && build > 0
                    ? build : 0;
            }
        }

        /// <summary>Release family (2013/2016/2019/2021/2024/365). All of
        /// 2016-365 report major 16, so this needs ProductReleaseIds; without
        /// them a 16.0 install is only known to be "2016 or newer" and the
        /// feature floor stays Office 2016 (fail closed).</summary>
        /// <summary>Major with the Click-to-Run fallback: product
        /// ids present but VersionToReport unreadable still proves a
        /// 16.0-family install (all C2R Office is major 16), instead
        /// of major 0 / "Office ?" / not-ready.</summary>
        public int EffectiveOfficeMajor
        {
            get
            {
                if (OfficeMajor > 0) return OfficeMajor;
                return string.IsNullOrEmpty(OfficeProduct) ? 0 : 16;
            }
        }

        public OfficeRelease Release
        {
            get { return OfficeCompatibility.Classify(EffectiveOfficeMajor, OfficeBuild, OfficeProduct); }
        }

        public string OfficeName
        {
            get
            {
                switch (Release)
                {
                    case OfficeRelease.Microsoft365: return "Microsoft 365";
                    case OfficeRelease.Office2024: return "Office 2024";
                    case OfficeRelease.Office2021: return "Office 2021";
                    case OfficeRelease.Office2019: return "Office 2019";
                    case OfficeRelease.Office2016:
                        // Product ids proved 2016, or only the 16.0 major is
                        // known -- never claim 365/2021 without evidence.
                        return string.IsNullOrEmpty(OfficeProduct)
                            ? "Microsoft 365 / Office 2016+" : "Office 2016";
                    case OfficeRelease.Office2013: return "Office 2013";
                    case OfficeRelease.Office2010: return "Office 2010";
                    case OfficeRelease.Office2007: return "Office 2007";
                    case OfficeRelease.FutureOffice: return "Office " + OfficeMajor + ".0";
                    default: return "Office ?";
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

        /// <summary>Independent copy: the detector caches one
        /// instance for the process, and handing that mutable
        /// object to every caller let one host's CurrentHost /
        /// dictionary writes race another reader (About export on
        /// a background thread).</summary>
        public EnvironmentInfo Clone()
        {
            var copy = new EnvironmentInfo
            {
                CurrentHost = CurrentHost,
                WordInstalled = WordInstalled,
                ExcelInstalled = ExcelInstalled,
                PowerPointInstalled = PowerPointInstalled,
                OfficeVersionRaw = OfficeVersionRaw,
                OfficePlatform = OfficePlatform,
                OfficeProduct = OfficeProduct,
                OfficeAudienceId = OfficeAudienceId,
                OfficeCdnBaseUrl = OfficeCdnBaseUrl,
                OfficeProvenance = OfficeProvenance,
                ProbeFailed = ProbeFailed,
                WindowsBuild = WindowsBuild,
                WindowsDisplay = WindowsDisplay,
                DotNet48OrLater = DotNet48OrLater,
                VstoRuntimePresent = VstoRuntimePresent
            };
            foreach (var pair in AddinLoadBehavior)
                copy.AddinLoadBehavior[pair.Key] = pair.Value;
            return copy;
        }

        public bool IsReady
        {
            get { return DotNet48OrLater && VstoRuntimePresent && CompatibilityGate.IsWindowsSupported(WindowsBuild) && EffectiveOfficeMajor >= OfficeCompatibility.MinimumSupportedMajor && SelfCheckHints(false).Count == 0; }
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
            if (EffectiveOfficeMajor > 0 && EffectiveOfficeMajor < OfficeCompatibility.MinimumSupportedMajor)
                hints.Add(fa ? "این نسخهٔ Office قدیمی است؛ Office 2013 یا جدیدتر لازم است."
                             : "This Office is too old; Office 2013 or newer is required.");
            // Unknown is the fail-closed case: it must explain
            // itself, not show "Check needed" with zero hints.
            if (EffectiveOfficeMajor <= 0)
                hints.Add(fa ? "نسخهٔ Office شناسایی نشد؛ نصاب OMNIX را دوباره اجرا کنید."
                             : "Office version could not be detected; re-run the OMNIX installer.");
            if (WindowsBuild > 0 && !CompatibilityGate.IsWindowsSupported(WindowsBuild))
                hints.Add(fa ? "این Windows قدیمی است؛ Windows 10 یا 11 لازم است."
                             : "This Windows is too old; Windows 10 or 11 is required.");
            if (WindowsBuild <= 0)
                hints.Add(fa ? "نسخهٔ Windows شناسایی نشد؛ Windows 10 یا 11 لازم است."
                             : "Windows version could not be detected; Windows 10 or 11 is required.");
            return hints;
        }
    }

    /// <summary>Office release family. Ordered oldest to newest so a plain
    /// &gt;= comparison is a feature-floor check. Microsoft 365 is last: it
    /// receives new functions continuously, ahead of every perpetual
    /// release. Unknown sorts first so every gated feature fails closed.</summary>
    public enum OfficeRelease
    {
        Unknown = 0,
        Office2007 = 1,
        Office2010 = 2,
        Office2013 = 3,
        Office2016 = 4,
        Office2019 = 5,
        Office2021 = 6,
        Office2024 = 7,
        Microsoft365 = 8,
        FutureOffice = 9
    }

    /// <summary>
    /// Compatibility matrix: which Excel functions/features exist per Office
    /// release. The formula catalog only emits functions available in the
    /// minimum supported version (2013); model-written formulas are checked
    /// against the detected release so a newer function is refused with a
    /// fallback hint instead of landing as #NAME? in an older Excel.
    /// </summary>
    public static class OfficeCompatibility
    {
        public const int MinimumSupportedMajor = 15; // Office 2013 (last PIA version)

        /// <summary>Release family from major + build + Click-to-Run
        /// ProductReleaseIds. 2016/2019/2021/2024/365 all report major 16
        /// and their build ranges overlap over time (a serviced 2019 retail
        /// build passes an early 2021 build), so build alone can never
        /// prove the family: ProductReleaseIds ("ProPlus2021Retail",
        /// "O365ProPlusRetail", ...) are authoritative, and without them
        /// 16.0 classifies as the Office 2016 floor. 2016 Click-to-Run ids
        /// carry no year ("ProPlusRetail"), so a non-empty id list with no
        /// year and no O365 token is 2016.</summary>
        public static OfficeRelease Classify(int officeMajor, int officeBuild,
            string productReleaseIds)
        {
            string ids = productReleaseIds ?? "";
            // Product ids without a readable version still prove a
            // 16.0-family Click-to-Run install.
            if (officeMajor == 0 && ids.Trim().Length > 0)
                officeMajor = 16;
            switch (officeMajor)
            {
                case 12: return OfficeRelease.Office2007;
                case 14: return OfficeRelease.Office2010;
                case 15: return OfficeRelease.Office2013;
                case 16: break;
                default:
                    return officeMajor > 16 ? OfficeRelease.FutureOffice
                                            : OfficeRelease.Unknown;
            }
            // Token-wise, suite/host products only: substring search
            // over the whole list let "Visio2021Retail" upgrade a
            // ProPlus2019 suite to 2021 and the Excel function gate
            // then allowed functions the real Excel lacks.
            var suite = new List<string>();
            var all = new List<string>();
            foreach (string raw in ids.Split(','))
            {
                string token = raw.Trim();
                if (token.Length == 0) continue;
                all.Add(token);
                if (!token.StartsWith("Visio",
                        StringComparison.OrdinalIgnoreCase) &&
                    !token.StartsWith("Project",
                        StringComparison.OrdinalIgnoreCase))
                    suite.Add(token);
            }
            List<string> scope = suite.Count > 0 ? suite : all;
            foreach (string token in scope)
                if (token.IndexOf("O365",
                        StringComparison.OrdinalIgnoreCase) >= 0 ||
                    token.IndexOf("Microsoft365",
                        StringComparison.OrdinalIgnoreCase) >= 0)
                    return OfficeRelease.Microsoft365;
            // Newest suite year wins within the suite scope.
            foreach (string year in new[] { "2024", "2021", "2019" })
                foreach (string token in scope)
                    if (token.IndexOf(year, StringComparison.Ordinal) >= 0)
                        return year == "2024" ? OfficeRelease.Office2024
                            : year == "2021" ? OfficeRelease.Office2021
                            : OfficeRelease.Office2019;
            // Known ids without a year = 2016 Click-to-Run; no ids at all
            // (MSI 2016, or detection missed Click-to-Run) = same floor.
            return OfficeRelease.Office2016;
        }

        public static string ReleaseName(OfficeRelease release)
        {
            switch (release)
            {
                case OfficeRelease.Office2007: return "Office 2007";
                case OfficeRelease.Office2010: return "Office 2010";
                case OfficeRelease.Office2013: return "Office 2013";
                case OfficeRelease.Office2016: return "Office 2016";
                case OfficeRelease.Office2019: return "Office 2019";
                case OfficeRelease.Office2021: return "Office 2021";
                case OfficeRelease.Office2024: return "Office 2024";
                case OfficeRelease.Microsoft365: return "Microsoft 365";
                case OfficeRelease.FutureOffice: return "a newer Office";
                default: return "this Office";
            }
        }

        // Catalog floor check by major only. Sentinel 17 = "not guaranteed
        // by the major alone": TEXTJOIN exists in 2019/2021/365 but not in
        // perpetual 2016, and all of those report major 16, so a major-only
        // check must refuse it. Use FunctionAvailableInRelease when the
        // release family is known.
        private static readonly Dictionary<string, int> FunctionSince =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                { "SUM", 12 }, { "AVERAGE", 12 }, { "COUNTA", 12 }, { "COUNT", 12 },
                { "COUNTIF", 12 }, { "SUMIF", 12 }, { "COUNTIFS", 12 }, { "SUMIFS", 12 },
                { "AVERAGEIFS", 12 }, { "OR", 12 }, { "AND", 12 },
                { "IF", 12 }, { "IFERROR", 12 }, { "INDEX", 12 }, { "MATCH", 12 },
                { "VLOOKUP", 12 }, { "MAX", 12 }, { "MIN", 12 }, { "ROUND", 12 },
                { "SUBSTITUTE", 12 }, { "SUMPRODUCT", 12 }, { "ISNUMBER", 12 }, { "ISTEXT", 12 },
                { "ISBLANK", 12 }, { "NOT", 12 }, { "COUNTBLANK", 12 },
                // Long-criteria/distinct-count forms: LEN, MMULT and
                // TRANSPOSE predate the 2013 floor by decades.
                { "LEN", 12 }, { "MMULT", 12 }, { "TRANSPOSE", 12 },
                // Typed-field validation formulas (jalali-date/phone).
                { "LEFT", 12 }, { "MID", 12 }, { "RIGHT", 12 }, { "VALUE", 12 },
                // Jalali live-validation + row-presence forms: all
                // ancient text/logic functions, pre-2013 by decades.
                { "TRIM", 12 }, { "MOD", 12 }, { "FIND", 12 }, { "CHOOSE", 12 }, { "ABS", 12 }, { "INT", 12 },
                { "TEXT", 12 }, { "TODAY", 12 }, { "ROW", 12 }, { "COLUMN", 12 }, { "IFNA", 15 },
                // ISERROR: classic, compiler-emitted; absent here it
                // failed closed (not-2013-safe). LEN/MID/LEFT/VALUE/
                // RIGHT/NOT/ISBLANK/ABS/INT/MOD are listed above.
                { "ISERROR", 12 },
                // Lookup-key guard (FormulaCatalog): ISLOGICAL/UPPER
                // are classic; absent here every clinic lookup formula
                // failed closed as not-2013-safe.
                { "ISLOGICAL", 12 }, { "UPPER", 12 },

                { "SEARCH", 12 },
                // ExcelAnalysis catalogue: MEDIAN/LARGE/SMALL are ancient;
                // AGGREGATE and RANK.EQ arrived in Office 2010 (14), still
                // inside the 2013 floor. MAXIFS/MINIFS (16/365) stay out.
                { "MEDIAN", 12 }, { "LARGE", 12 }, { "SMALL", 12 },
                { "AGGREGATE", 14 }, { "RANK.EQ", 14 },
                { "TEXTJOIN", 17 }, { "IFS", 17 }, { "SWITCH", 17 }, { "CONCAT", 17 },
                { "MAXIFS", 17 }, { "MINIFS", 17 },
                { "XLOOKUP", 17 }, { "XMATCH", 17 }, { "FILTER", 17 }, { "SORT", 17 },
                { "SORTBY", 17 }, { "UNIQUE", 17 }, { "SEQUENCE", 17 },
                { "RANDARRAY", 17 }, { "LET", 17 }, { "LAMBDA", 17 },
                { "TEXTSPLIT", 17 }, { "TEXTBEFORE", 17 }, { "TEXTAFTER", 17 },
                { "VSTACK", 17 }, { "HSTACK", 17 },
            };

        public static bool FunctionAvailable(string functionName, int officeMajor)
        {
            int since;
            if (functionName == null || !FunctionSince.TryGetValue(functionName.Trim(), out since))
                return false; // unknown function: never emit it from the catalog
            return officeMajor >= since;
        }

        // First perpetual release containing each gated function (Microsoft
        // function list "version marker" semantics): 2019 added
        // IFS/SWITCH/TEXTJOIN/CONCAT/MAXIFS/MINIFS, 2021 added the dynamic
        // arrays + XLOOKUP/XMATCH/LET, 2024 added LAMBDA and the text/array
        // reshaping set, and a small set is Microsoft 365 only. Functions
        // absent here are either classic (pre-2013) or unknown; the
        // model-formula gate only refuses functions it knows are too new,
        // so a classic function missing from this table is never blocked.
        private static readonly Dictionary<string, OfficeRelease> FunctionSinceRelease =
            new Dictionary<string, OfficeRelease>(StringComparer.OrdinalIgnoreCase)
            {
                { "IFNA", OfficeRelease.Office2013 },
                { "FORMULATEXT", OfficeRelease.Office2013 },
                { "ISFORMULA", OfficeRelease.Office2013 },
                { "FORECAST.ETS", OfficeRelease.Office2016 },
                { "FORECAST.LINEAR", OfficeRelease.Office2016 },
                { "IFS", OfficeRelease.Office2019 },
                { "SWITCH", OfficeRelease.Office2019 },
                { "TEXTJOIN", OfficeRelease.Office2019 },
                { "CONCAT", OfficeRelease.Office2019 },
                { "MAXIFS", OfficeRelease.Office2019 },
                { "MINIFS", OfficeRelease.Office2019 },
                { "XLOOKUP", OfficeRelease.Office2021 },
                { "XMATCH", OfficeRelease.Office2021 },
                { "FILTER", OfficeRelease.Office2021 },
                { "SORT", OfficeRelease.Office2021 },
                { "SORTBY", OfficeRelease.Office2021 },
                { "UNIQUE", OfficeRelease.Office2021 },
                { "SEQUENCE", OfficeRelease.Office2021 },
                { "RANDARRAY", OfficeRelease.Office2021 },
                { "LET", OfficeRelease.Office2021 },
                { "LAMBDA", OfficeRelease.Office2024 },
                { "MAP", OfficeRelease.Office2024 },
                { "REDUCE", OfficeRelease.Office2024 },
                { "SCAN", OfficeRelease.Office2024 },
                { "BYROW", OfficeRelease.Office2024 },
                { "BYCOL", OfficeRelease.Office2024 },
                { "MAKEARRAY", OfficeRelease.Office2024 },
                { "ISOMITTED", OfficeRelease.Office2024 },
                { "TEXTSPLIT", OfficeRelease.Office2024 },
                { "TEXTBEFORE", OfficeRelease.Office2024 },
                { "TEXTAFTER", OfficeRelease.Office2024 },
                { "VSTACK", OfficeRelease.Office2024 },
                { "HSTACK", OfficeRelease.Office2024 },
                { "TOCOL", OfficeRelease.Office2024 },
                { "TOROW", OfficeRelease.Office2024 },
                { "TAKE", OfficeRelease.Office2024 },
                { "DROP", OfficeRelease.Office2024 },
                { "EXPAND", OfficeRelease.Office2024 },
                { "CHOOSECOLS", OfficeRelease.Office2024 },
                { "CHOOSEROWS", OfficeRelease.Office2024 },
                { "WRAPCOLS", OfficeRelease.Office2024 },
                { "WRAPROWS", OfficeRelease.Office2024 },
                { "ARRAYTOTEXT", OfficeRelease.Office2024 },
                { "VALUETOTEXT", OfficeRelease.Office2024 },
                { "GROUPBY", OfficeRelease.Microsoft365 },
                { "PIVOTBY", OfficeRelease.Microsoft365 },
                { "REGEXTEST", OfficeRelease.Microsoft365 },
                { "REGEXEXTRACT", OfficeRelease.Microsoft365 },
                { "REGEXREPLACE", OfficeRelease.Microsoft365 },
                { "TRIMRANGE", OfficeRelease.Microsoft365 },
                { "TRANSLATE", OfficeRelease.Microsoft365 },
                { "DETECTLANGUAGE", OfficeRelease.Microsoft365 },
                { "FIELDVALUE", OfficeRelease.Microsoft365 },
                { "STOCKHISTORY", OfficeRelease.Microsoft365 },
                { "IMAGE", OfficeRelease.Microsoft365 },
                { "PY", OfficeRelease.Microsoft365 },
            };

        /// <summary>True when the function is known to exist in that
        /// release, or is not a known gated function at all (classic).
        /// Unknown release fails closed for every gated function.</summary>
        public static bool FunctionAvailableInRelease(string functionName,
            OfficeRelease release)
        {
            OfficeRelease since;
            if (functionName == null ||
                !FunctionSinceRelease.TryGetValue(functionName.Trim(), out since))
                return true; // not known-gated: classic or model-invented
            return release >= since;
        }

        /// <summary>First function in the formula that the release does not
        /// have (upper-case), or null when the formula is safe to write.
        /// String literals are ignored, and the stored future-function
        /// spelling _xlfn.XLOOKUP( is recognised.</summary>
        public static string TooNewFunction(string formula, OfficeRelease release)
        {
            if (string.IsNullOrEmpty(formula)) return null;
            string code = StripStringLiterals(formula).ToUpperInvariant();
            int i = 0;
            while (i < code.Length)
            {
                char c = code[i];
                if (!((c >= 'A' && c <= 'Z') || c == '_')) { i++; continue; }
                int start = i;
                while (i < code.Length &&
                       ((code[i] >= 'A' && code[i] <= 'Z') ||
                        (code[i] >= '0' && code[i] <= '9') ||
                        code[i] == '.' || code[i] == '_')) i++;
                string name = code.Substring(start, i - start);
                int j = i;
                while (j < code.Length && char.IsWhiteSpace(code[j])) j++;
                if (j >= code.Length || code[j] != '(') continue;
                if (name.StartsWith("_XLFN._XLWS.", StringComparison.Ordinal))
                    name = name.Substring("_XLFN._XLWS.".Length);
                else if (name.StartsWith("_XLFN.", StringComparison.Ordinal))
                    name = name.Substring("_XLFN.".Length);
                if (!FunctionAvailableInRelease(name, release)) return name;
            }
            return null;
        }

        // Blank "..." literals, '...' quoted sheet names and [...]
        // structured-reference brackets (nested, '' escapes inside
        // quotes, ' escapes inside brackets): XLOOKUP( as a sheet or
        // column name is not a call, and an apostrophe in a column
        // name cannot hide a real call after it.
        private static string StripStringLiterals(string formula)
        {
            var chars = formula.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] == '[')
                {
                    int depth = 0;
                    for (; i < chars.Length; i++)
                    {
                        char c = chars[i];
                        chars[i] = ' ';
                        if (c == '\'' && depth > 0 && i + 1 < chars.Length)
                        { chars[++i] = ' '; continue; }
                        if (c == '[') depth++;
                        else if (c == ']' && --depth == 0) break;
                    }
                    continue;
                }
                if (chars[i] != '"' && chars[i] != '\'') continue;
                char quote = chars[i];
                chars[i] = ' ';
                for (i++; i < chars.Length; i++)
                {
                    if (chars[i] == quote)
                    {
                        chars[i] = ' ';
                        if (i + 1 < chars.Length && chars[i + 1] == quote)
                        { chars[i + 1] = ' '; i++; continue; }
                        break;
                    }
                    chars[i] = ' ';
                }
            }
            return new string(chars);
        }

        /// <summary>fa/en refusal for a too-new function, naming the
        /// fallback the model (or user) should use instead.</summary>
        public static string FormulaTooNewMessage(bool fa, string functionName,
            OfficeRelease release)
        {
            string fallback = FallbackFor(functionName);
            string since = ReleaseName(FunctionSinceRelease.TryGetValue(
                functionName ?? "", out OfficeRelease r) ? r : OfficeRelease.Microsoft365);
            if (fa)
                return "تابع " + functionName + " در " + ReleaseName(release) +
                    " وجود ندارد (از " + since + " آمده است)" +
                    (fallback != null ? "؛ به‌جای آن از " + fallback + " استفاده کنید." : ".");
            return "Function " + functionName + " does not exist in " +
                ReleaseName(release) + " (added in " + since + ")" +
                (fallback != null ? "; use " + fallback + " instead." : ".");
        }

        /// <summary>Fallback for older Office, or null when none exists.</summary>
        public static string FallbackFor(string functionName)
        {
            switch ((functionName ?? "").Trim().ToUpperInvariant())
            {
                case "XLOOKUP": return "INDEX+MATCH";
                case "XMATCH": return "MATCH";
                case "IFNA": return "IFERROR";
                case "IFS": return "nested IF";
                case "SWITCH": return "nested IF or CHOOSE+MATCH";
                case "TEXTJOIN": return "CONCATENATE with & separators";
                case "CONCAT": return "CONCATENATE";
                case "MAXIFS": return "MAX over a helper column (or AGGREGATE)";
                case "MINIFS": return "MIN over a helper column (or AGGREGATE)";
                case "LET": return "the repeated expression written out";
                case "FILTER": return "a helper column plus INDEX/SMALL, or a pivot table";
                case "SORT": return "Data > Sort on a copied range";
                case "SORTBY": return "Data > Sort on a copied range";
                case "UNIQUE": return "Data > Remove Duplicates on a copied range";
                case "SEQUENCE": return "ROW()-based numbering";
                case "TEXTSPLIT": return "LEFT/MID/FIND text extraction";
                case "TEXTBEFORE": return "LEFT+FIND";
                case "TEXTAFTER": return "MID+FIND";
                case "VSTACK": return "copying the ranges under each other";
                case "HSTACK": return "copying the ranges beside each other";
                default: return null;
            }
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
                // Built into Excel from 2016; a 2013 add-in existed but is
                // not something OMNIX may assume is installed.
                case "power-query": return officeMajor >= 16;
                // Dynamic arrays cannot be proven from the major alone
                // (2016/2019 report 16 too): fail closed here.
                case "dynamic-arrays": return false;
                default: return false;
            }
        }

        public static bool FeatureAvailableInRelease(string feature,
            OfficeRelease release)
        {
            switch ((feature ?? "").ToLowerInvariant())
            {
                case "dynamic-arrays": return release >= OfficeRelease.Office2021;
                case "power-query": return release >= OfficeRelease.Office2016;
                case "slicers": return release >= OfficeRelease.Office2010;
                case "native-tables":
                case "data-validation-lists":
                case "freeze-panes":
                case "rtl-sheet":
                    return release >= OfficeRelease.Office2007;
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

        /// <summary>Both Office bitnesses are supported: every OMNIX
        /// assembly is AnyCPU and runs in-process, so the CLR matches the
        /// host bitness automatically. Anything else (or unknown) is not a
        /// platform OMNIX was built for.</summary>
        public static bool IsBitnessSupported(string officePlatform)
        {
            return string.Equals(officePlatform, "x64", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(officePlatform, "x86", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Runtime gate inside a host process. The canonical
        /// HKCU registration is version-agnostic, so an older Office
        /// installed side-by-side with a supported one WILL load OMNIX
        /// even though Setup only registered it for the supported hosts;
        /// the add-in itself must stay passive there. An unparsable
        /// Application.Version also fails closed. Windows is gated by the
        /// installer (build &gt;= 10240) and only warned about at runtime,
        /// because .NET Framework OS-version reporting is shimmed.</summary>
        public static bool RuntimeOfficeSupported(string applicationVersion)
        {
            return IsOfficeSupported(
                OfficeMajorFromVersion(applicationVersion));
        }

        /// <summary>fa/en message shown when the runtime gate keeps OMNIX
        /// passive in an unsupported host.</summary>
        public static string UnsupportedOfficeMessage(bool fa, string host,
            string applicationVersion)
        {
            string version = string.IsNullOrWhiteSpace(applicationVersion)
                ? "?" : applicationVersion.Trim();
            if (fa)
                return "OMNIX در این نسخهٔ " + host + " (" + version + ") کار نمی‌کند؛ " +
                    "Office 2013 یا جدیدتر و Windows 10 یا 11 لازم است. " +
                    "لطفاً Office را به‌روز کنید و دوباره تلاش کنید.";
            return "OMNIX does not run in this version of " + host + " (" + version +
                "); Office 2013 or newer on Windows 10 or 11 is required. " +
                "Please update Office and try again.";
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
            // Only the folder that directly contains the executable (or a
            // trailing OfficeNN folder) is evidence. An ancestor folder
            // that merely happens to be named Office16 -- a user profile,
            // a backup tree -- must not make a custom/older install look
            // supported, and a real Office16 under an Office14-named
            // ancestor must not look old.
            for (int i = segments.Length - 1; i >= 0; i--)
            {
                string s = segments[i].Trim();
                if (s.Length == 0) continue;
                int major = ParseOfficeSegment(s);
                if (major > 0) return major;
                if (i == 0) break;
                return ParseOfficeSegment(segments[i - 1].Trim());
            }
            return 0;
        }

        private static int ParseOfficeSegment(string segment)
        {
            if (segment.Length <= 6 ||
                !segment.StartsWith("Office", StringComparison.OrdinalIgnoreCase))
                return 0;
            int major;
            return int.TryParse(segment.Substring(6), out major) &&
                   major > 0 && major <= 30 ? major : 0;
        }
    }
}
