using System;
using System.Collections.Generic;
using System.Globalization;

namespace OMNIX.Core.Logging
{
    /// <summary>
    /// Typed PageSetup value semantics + the snapshot/apply/read-back/
    /// rollback guard every PageSetup write goes through.
    ///
    /// Why: explicit user/model PageSetup requests (page.orientation,
    /// page.fit, print_area.*, page.margins, ...) used to warning-
    /// continue on COM failure, so the tool reported success while the
    /// sheet kept the old setup, with no snapshot, no rollback and no
    /// read-back of the exact values (audit gap). Now:
    ///  - explicit requests: snapshot every property first, record
    ///    attempted/applied/readback particles with exact typed
    ///    expected/observed values, roll the whole group back to the
    ///    snapshot on any apply failure or read-back mismatch, and
    ///    throw so the caller/model sees the real failure;
    ///  - cosmetic database-build setup: same particles and rollback,
    ///    but warning-continue (a print cosmetic must never abort a
    ///    database build — Ali's FitToPagesTall rejection).
    /// Pure logic over read/write delegates: no COM here, so the guard
    /// is unit-testable with fake properties on any OS.
    /// </summary>
    public static class PageSetupValue
    {
        public const string Bool = "bool";
        public const string Int = "int";
        public const string Double = "double";
        public const string Enum = "enum";
        public const string Range = "range";
        public const string Text = "text";
        public const string Str = "string";
        // Excel Zoom is false (fit-to-page) or an exact percent:
        // Bool matching collapsed 85 and true/100 to the same
        // value and reported false rollback_verified.
        public const string Zoom = "zoom";

        // Kind is a closed set; "Text"/" text " fell to the
        // default branch, where Format returned the full
        // header text (document content) into the bug file
        // and Matches lost its trailing-mark trim.
        public static string NormalizeKind(string kind)
        {
            string k = (kind ?? Str).Trim().ToLowerInvariant();
            return k.Length == 0 ? Str : k;
        }

        /// <summary>Exact typed comparison. Bool accepts Word's -1/0
        /// and Excel Zoom's false; enum compares numeric value; range
        /// compares normalized A1 (sheet prefix and $ ignored, empty ==
        /// null); double uses the spec tolerance (Excel rounds margins
        /// to its own grid); text/string exact ordinal.</summary>
        public static bool Matches(object expected, object observed,
            string kind, double tolerance)
        {
            switch (NormalizeKind(kind))
            {
                case Bool:
                    bool e, o;
                    return TryBool(expected, out e) &&
                           TryBool(observed, out o) && e == o;
                case Zoom:
                    long ez, oz;
                    return TryZoom(expected, out ez) &&
                           TryZoom(observed, out oz) && ez == oz;
                case Int:
                    long ei, oi;
                    return TryInt(expected, out ei) &&
                           TryInt(observed, out oi) && ei == oi;
                case Enum:
                    long en, on;
                    if (TryInt(expected, out en) &&
                        TryInt(observed, out on))
                        return en == on;
                    // String enum name (xlPortrait) validated as
                    // typed but could never match the read-back
                    // enum, so a correct sheet always mismatched.
                    string eName = expected as string;
                    string oName = observed as string ??
                        (observed != null &&
                         observed.GetType().IsEnum
                            ? observed.ToString() : null);
                    if (eName == null && expected != null &&
                        expected.GetType().IsEnum)
                        eName = expected.ToString();
                    return eName != null && oName != null &&
                        string.Equals(eName.Trim(), oName.Trim(),
                            StringComparison.OrdinalIgnoreCase);
                case Double:
                    double ed, od;
                    if (!TryDouble(expected, out ed) ||
                        !TryDouble(observed, out od)) return false;
                    // Absolute tolerance: relative 1% allowed a
                    // 6pt error on a 612pt page width and called
                    // readback/rollback verified. Excel margin
                    // grid rounding is a small absolute delta.
                    double tol = tolerance > 0 ? tolerance : 0.01;
                    return Math.Abs(ed - od) <= tol;
                case Range:
                    return NormalizeRange(expected) ==
                           NormalizeRange(observed);
                case Text:
                    // Word header/footer Range.Text carries a trailing
                    // paragraph mark the setter never received.
                    return string.Equals(TrimMarks(expected),
                        TrimMarks(observed), StringComparison.Ordinal);
                default:
                    return string.Equals(
                        expected == null ? "" : expected.ToString(),
                        observed == null ? "" : observed.ToString(),
                        StringComparison.Ordinal);
            }
        }

        /// <summary>Monitor-safe exact value token. Header/footer text
        /// is document content: only its length is recorded (the exact
        /// compare still happens in Matches). Everything else is the
        /// exact typed value (enum name+number, range address, number).</summary>
        public static string Format(object value, string kind)
        {
            if (value == null) return "null";
            switch (NormalizeKind(kind))
            {
                case Bool:
                    bool b;
                    return TryBool(value, out b)
                        ? (b ? "true" : "false") : "unknown";
                case Zoom:
                    long z;
                    return TryZoom(value, out z)
                        ? (z < 0 ? "false" : z.ToString(
                            CultureInfo.InvariantCulture))
                        : "unknown";
                case Int:
                    long i;
                    return TryInt(value, out i)
                        ? i.ToString(CultureInfo.InvariantCulture)
                        : "unknown";
                case Enum:
                    long n;
                    string name = value.GetType().IsEnum
                        ? value.ToString()
                        : value is string &&
                          ((string)value).Trim().Length > 0
                            ? ((string)value).Trim() : "enum";
                    return TryInt(value, out n)
                        ? name + ":" + n.ToString(
                            CultureInfo.InvariantCulture)
                        : name;
                case Double:
                    double d;
                    // Exact typed value: "0.###" recorded a
                    // 54.1234 margin as 54.123, so the monitor
                    // disagreed with what was really applied.
                    return TryDouble(value, out d)
                        ? d.ToString("R", CultureInfo.InvariantCulture)
                        : "unknown";
                case Range:
                    string r = NormalizeRange(value);
                    return r.Length == 0 ? "empty" : r;
                case Text:
                    return "chars:" + value.ToString().Length
                        .ToString(CultureInfo.InvariantCulture);
                default:
                    return value.ToString();
            }
        }

        private static string TrimMarks(object value)
        {
            string s = value == null ? "" : value.ToString();
            while (s.EndsWith("\r", StringComparison.Ordinal) ||
                   s.EndsWith("\a", StringComparison.Ordinal))
                s = s.Substring(0, s.Length - 1);
            return s;
        }

        public static string NormalizeRange(object value)
        {
            string s = value == null ? "" : value.ToString().Trim();
            if (s.Length == 0) return "";
            // Multi-area print areas read back per area with a
            // sheet prefix each ("'S'!$A$1:$B$2,'S'!$D$1:$E$2").
            // Taking the text after the LAST '!' kept only the
            // final area: an extra area verified as absent and a
            // correct multi-area read-back mismatched. Normalise
            // every area; commas inside a quoted sheet name are
            // not area separators.
            var areas = new List<string>();
            int start = 0;
            bool inQuotes = false;
            for (int i = 0; i <= s.Length; i++)
            {
                if (i < s.Length && s[i] == '\'')
                {
                    if (inQuotes && i + 1 < s.Length &&
                        s[i + 1] == '\'') { i++; continue; }
                    inQuotes = !inQuotes;
                    continue;
                }
                if (i == s.Length || (s[i] == ',' && !inQuotes))
                {
                    areas.Add(NormalizeArea(
                        s.Substring(start, i - start)));
                    start = i + 1;
                }
            }
            return string.Join(",", areas.ToArray());
        }

        private static string NormalizeArea(string area)
        {
            string s = area.Trim();
            if (s.StartsWith("'", StringComparison.Ordinal))
            {
                // Quoted sheet name may itself contain ! or , :
                // strip through its closing quote + '!'.
                for (int i = 1; i < s.Length; i++)
                {
                    if (s[i] != '\'') continue;
                    if (i + 1 < s.Length && s[i + 1] == '\'')
                    { i++; continue; }
                    if (i + 1 < s.Length && s[i + 1] == '!')
                        s = s.Substring(i + 2);
                    break;
                }
            }
            else
            {
                int bang = s.IndexOf('!');
                if (bang >= 0) s = s.Substring(bang + 1);
            }
            return s.Replace("$", "").Replace(" ", "")
                .ToUpperInvariant();
        }

        private static bool TryBool(object value, out bool result)
        {
            result = false;
            if (value is bool) { result = (bool)value; return true; }
            long n;
            // Only the real tri-state spellings: Word -1/0,
            // Excel 1/0. Any other number (2, 0.5) is not a bool
            // read-back and must not verify as true.
            if (TryInt(value, out n) && (n == -1 || n == 0 || n == 1))
            { result = n != 0; return true; }
            bool parsed;
            if (value != null &&
                bool.TryParse(value.ToString(), out parsed))
            { result = parsed; return true; }
            return false;
        }

        private static bool TryZoom(object value, out long result)
        {
            if (value is bool) { result = (bool)value ? -1 : -2; return true; }
            return TryInt(value, out result);
        }

        private static bool TryInt(object value, out long result)
        {
            result = 0;
            if (value == null || value is bool) return false;
            // Convert.ToInt64 rounds: a 1.5/1.9 read-back matched
            // an expected 2. Only integral values are int/enum
            // read-backs. mon1407: decimal through double lost
            // identity past 2^53; compare/cast natively.
            if (value is decimal)
            {
                decimal m = (decimal)value;
                if (m != decimal.Truncate(m) ||
                    m < long.MinValue || m > long.MaxValue)
                    return false;
                result = (long)m;
                return true;
            }
            if (value is double || value is float)
            {
                double d;
                // mon1407: (double)long.MaxValue is exactly 2^63,
                // so d > long.MaxValue passed for 2^63 and the
                // cast wrapped to long.MinValue.
                if (!TryDouble(value, out d) ||
                    d != Math.Truncate(d) ||
                    d < -9223372036854775808.0 ||
                    d >= 9223372036854775808.0)
                    return false;
                result = (long)d;
                return true;
            }
            string text = value as string;
            if (text != null)
            {
                long parsed;
                if (long.TryParse(text.Trim(),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out parsed))
                { result = parsed; return true; }
                double d;
                if (double.TryParse(text.Trim(),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture, out d) &&
                    d == Math.Truncate(d) &&
                    d >= long.MinValue && d <= long.MaxValue)
                { result = (long)d; return true; }
                return false;
            }
            try
            {
                result = Convert.ToInt64(value,
                    CultureInfo.InvariantCulture);
                return true;
            }
            catch { return false; }
        }

        private static bool TryDouble(object value, out double result)
        {
            result = 0;
            if (value == null || value is bool) return false;
            try
            {
                result = Convert.ToDouble(value,
                    CultureInfo.InvariantCulture);
                return !double.IsNaN(result) &&
                       !double.IsInfinity(result);
            }
            catch { return false; }
        }
    }

    /// <summary>Typed PageSetup postcondition shape validation
    /// (pure; ExecutionPlan.ValidateCheck maps JSON token types to
    /// the valueType names here).</summary>
    public static class PageSetupCheck
    {
        public static readonly string[] Properties = new[]
        {
            "Orientation", "PaperSize", "Zoom", "FitToPagesWide",
            "FitToPagesTall", "PrintArea", "PrintTitleRows",
            "PrintTitleColumns", "TopMargin", "BottomMargin",
            "LeftMargin", "RightMargin", "CenterHorizontally",
            "CenterVertically", "PrintGridlines", "PrintHeadings",
            "Order", "CenterHeader", "CenterFooter", "LeftHeader",
            "RightHeader", "LeftFooter", "RightFooter"
        };

        public static bool IsProperty(string property)
        {
            return property != null &&
                Array.IndexOf(Properties, property) >= 0;
        }

        /// <param name="valueType">boolean|integer|float|string</param>
        public static bool IsTypedValue(string valueKind,
            string valueType, int stringLength)
        {
            if (string.IsNullOrWhiteSpace(valueKind))
                return false;
            switch (PageSetupValue.NormalizeKind(valueKind))
            {
                case PageSetupValue.Bool:
                    return valueType == "boolean";
                case PageSetupValue.Zoom:
                    return valueType == "boolean" ||
                        valueType == "integer";
                case PageSetupValue.Int:
                    return valueType == "integer";
                case PageSetupValue.Double:
                    return valueType == "integer" ||
                           valueType == "float";
                case PageSetupValue.Enum:
                    return valueType == "integer" ||
                        (valueType == "string" && stringLength <= 60);
                case PageSetupValue.Range:
                    // Multi-area print areas run past 200 chars.
                    return valueType == "string" &&
                           stringLength <= 1000;
                case PageSetupValue.Text:
                    // Excel's own header/footer section cap.
                    return valueType == "string" &&
                           stringLength <= 255;
                case PageSetupValue.Str:
                    return valueType == "string" &&
                           stringLength <= 200;
                default:
                    return false;
            }
        }
    }

    /// <summary>One typed PageSetup property in a guarded group.</summary>
    public sealed class PageSetupSpec
    {
        public string Property;
        public string Kind;
        public object Expected;
        public double Tolerance;
        public Func<object> Read;
        public Action<object> Write;
        // Target identity (sheet/section/slide) the spec belongs
        // to: evidence previously carried only the caller's
        // sheet/range strings, so a wrong-target write looked
        // correctly targeted in the file.
        public string Target;

        public PageSetupSpec(string property, string kind,
            object expected, Func<object> read, Action<object> write)
            : this(property, kind, expected, 0, read, write) { }

        public PageSetupSpec(string property, string kind,
            object expected, double tolerance,
            Func<object> read, Action<object> write)
        {
            Property = property;
            Kind = PageSetupValue.NormalizeKind(kind);
            // Callers historically declared Zoom as Bool.
            if (property == "Zoom" && Kind == PageSetupValue.Bool)
                Kind = PageSetupValue.Zoom;
            Expected = expected;
            Tolerance = tolerance;
            Read = read;
            Write = write;
        }
    }

    public static class PageSetupGuard
    {
        /// <summary>Run one PageSetup group. Returns true only when
        /// every property read back exactly as expected. Explicit
        /// requests throw on snapshot/apply/read-back failure (after
        /// rollback); cosmetic groups return false and the caller
        /// continues. Every transition is a monitor particle.</summary>
        public static bool Execute(string tool, string stage,
            string sheet, string range, string capability,
            bool explicitRequest, IList<PageSetupSpec> specs)
        {
            if (specs == null || specs.Count == 0)
            {
                // An explicit request that resolved to zero
                // properties (e.g. every argument JSON null) used
                // to report success while changing nothing.
                // Cosmetic groups still warning-continue.
                if (explicitRequest)
                    throw new InvalidOperationException(
                        "PageSetup request named no property to set; " +
                        "nothing was changed.");
                return true;
            }
            var snapshot = new object[specs.Count];
            var snapshotted = new bool[specs.Count];
            var applied = new bool[specs.Count];
            long groupStart = RuntimeDiagnosticJournal.StartTimer();
            var attempted = new bool[specs.Count];

            for (int i = 0; i < specs.Count; i++)
            {
                PageSetupSpec spec = specs[i];
                if (spec == null || spec.Read == null ||
                    spec.Write == null)
                {
                    // A null entry died inside Particle on
                    // spec.Property, escaping as a raw NRE instead
                    // of the guard's fail-closed result.
                    if (explicitRequest)
                        throw new InvalidOperationException(
                            "PageSetup spec is missing its read/write " +
                            "delegates; nothing was changed.");
                    return false;
                }
                try
                {
                    snapshot[i] = spec.Read();
                    snapshotted[i] = true;
                    Particle(tool, stage, sheet, range, capability,
                        explicitRequest, spec, "snapshot",
                        "before=" + PageSetupValue.Format(
                            snapshot[i], spec.Kind), null);
                }
                catch (Exception ex)
                {
                    Particle(tool, stage, sheet, range, capability,
                        explicitRequest, spec, "snapshot_failed",
                        "rootCause=page_setup_snapshot_failed", ex);
                    if (explicitRequest)
                        throw new InvalidOperationException(
                            "PageSetup " + spec.Property +
                            " could not be read before applying; " +
                            "nothing was changed.", ex);
                    return false;
                }
            }

            for (int i = 0; i < specs.Count; i++)
            {
                PageSetupSpec spec = specs[i];
                Particle(tool, stage, sheet, range, capability,
                    explicitRequest, spec, "attempted",
                    "expected=" + PageSetupValue.Format(
                        spec.Expected, spec.Kind) +
                    ";before=" + PageSetupValue.Format(
                        snapshot[i], spec.Kind), null);
                long writeStart = RuntimeDiagnosticJournal.StartTimer();
                // Already at the expected value: the snapshot read
                // IS the proof, and a PageSetup write is the
                // expensive leg (printer-driver round trip per
                // property). Skip it; the readback loop below
                // still verifies, and rollback skips this spec
                // (attempted stays false: nothing was written).
                bool already = PageSetupValue.Matches(
                    spec.Expected, snapshot[i], spec.Kind,
                    spec.Tolerance);
                attempted[i] = !already;
                try
                {
                    if (!already) spec.Write(spec.Expected);
                    applied[i] = true;
                    Particle(tool, stage, sheet, range, capability,
                        explicitRequest, spec, "applied",
                        "expected=" + PageSetupValue.Format(
                            spec.Expected, spec.Kind) +
                        (already ? ";already=true" : "") +
                        ";stepMs=" + RuntimeDiagnosticJournal
                            .ElapsedMs(writeStart), null);
                }
                catch (Exception ex)
                {
                    Particle(tool, stage, sheet, range, capability,
                        explicitRequest, spec, "apply_failed",
                        "expected=" + PageSetupValue.Format(
                            spec.Expected, spec.Kind) +
                        ";rootCause=page_setup_apply_failed", ex);
                    bool rolled = Rollback(tool, stage, sheet, range,
                        capability, explicitRequest, specs, snapshot,
                        snapshotted, attempted);
                    if (explicitRequest)
                    {
                        if (!rolled)
                            throw new InvalidOperationException(
                                "PageSetup " + spec.Property +
                                " failed to apply and rollback to " +
                                "the previous value also failed; " +
                                "inspect the sheet setup.", ex);
                        throw;
                    }
                    return false;
                }
            }

            bool allVerified = true;
            string firstMismatch = null;
            for (int i = 0; i < specs.Count; i++)
            {
                PageSetupSpec spec = specs[i];
                object observed = null;
                Exception readError = null;
                try { observed = spec.Read(); }
                catch (Exception ex) { readError = ex; }
                bool verified = readError == null &&
                    PageSetupValue.Matches(spec.Expected, observed,
                        spec.Kind, spec.Tolerance);
                Particle(tool, stage, sheet, range, capability,
                    explicitRequest, spec,
                    verified ? "readback_verified"
                             : "readback_mismatch",
                    "expected=" + PageSetupValue.Format(
                        spec.Expected, spec.Kind) +
                    ";observed=" + (readError != null ? "unreadable"
                        : PageSetupValue.Format(observed, spec.Kind)) +
                    ";verified=" + verified +
                    (verified ? ""
                        : ";rootCause=page_setup_readback_mismatch"),
                    readError);
                if (!verified)
                {
                    allVerified = false;
                    if (firstMismatch == null)
                        firstMismatch = spec.Property + " expected " +
                            PageSetupValue.Format(spec.Expected,
                                spec.Kind) + " but read back " +
                            (readError != null ? "unreadable"
                                : PageSetupValue.Format(observed,
                                    spec.Kind));
                }
            }
            if (allVerified)
            {
                RuntimeDiagnosticJournal.PageSetupParticle(tool, stage,
                    sheet, range, capability, explicitRequest,
                    "group", PageSetupValue.Int, "verified",
                    "properties=" + specs.Count + ";verified=true" +
                    ";totalMs=" + RuntimeDiagnosticJournal
                        .ElapsedMs(groupStart),
                    null);
                return true;
            }
            bool rolledBack = Rollback(tool, stage, sheet, range,
                capability, explicitRequest, specs, snapshot,
                snapshotted, attempted);
            if (explicitRequest)
                throw new InvalidOperationException(
                    "PageSetup read-back verification failed: " +
                    firstMismatch + ". " + (rolledBack
                        ? "Previous setup restored."
                        : "Rollback to the previous setup also " +
                          "failed; inspect the sheet setup."));
            return false;
        }

        /// <summary>
        /// Cosmetic print setup for ONE newly created sheet, batched:
        /// every property keeps its isolation (a rejected
        /// FitToPagesTall never blocks orientation/paper/footer and
        /// rolls back only itself), failures still emit the exact
        /// property particle, but successes emit ONE group particle
        /// per sheet instead of snapshot/attempted/applied/readback
        /// per property. The per-property particle flood was 506
        /// page_setup events across Ali's two builds and drowned the
        /// monitor; the applied values remain in the group detail.
        /// Returns true when every property read back as expected.
        /// </summary>
        public static bool ExecuteCosmeticBatched(string tool,
            string stage, string sheet, string range,
            IList<PageSetupSpec> specs)
        {
            List<string> ignored;
            return ExecuteCosmeticBatched(tool, stage, sheet, range,
                specs, out ignored);
        }

        /// <summary>As above, reporting exactly which properties
        /// failed: FitToPagesTall alone failing must not roll back
        /// or fail the whole fit (guard), while Zoom/FitToPagesWide
        /// failing is a real failure for an explicit page.fit.</summary>
        public static bool ExecuteCosmeticBatched(string tool,
            string stage, string sheet, string range,
            IList<PageSetupSpec> specs, out List<string> failedProperties)
        {
            failedProperties = new List<string>();
            if (specs == null || specs.Count == 0) return true;
            long groupStart = RuntimeDiagnosticJournal.StartTimer();
            int verified = 0;
            int alreadyCount = 0;
            var applied = new System.Collections.Generic.List<string>();
            var failed = new System.Collections.Generic.List<string>();
            foreach (var spec in specs)
            {
                if (spec == null || spec.Read == null ||
                    spec.Write == null)
                {
                    failed.Add(spec == null ? "null" : spec.Property);
                    continue;
                }
                object before;
                try { before = spec.Read(); }
                catch (Exception ex)
                {
                    Particle(tool, stage, sheet, range, null, false,
                        spec, "snapshot_failed",
                        "rootCause=page_setup_snapshot_failed", ex);
                    failed.Add(spec.Property);
                    continue;
                }
                // Already at the expected value (fresh-sheet
                // defaults: A4/portrait/gridlines-off on many
                // locales): snapshot read is the verification.
                // Skipping write+readback saves 2 of the 3
                // PageSetup COM round trips for that property;
                // writes are the printer-driver-expensive leg.
                if (PageSetupValue.Matches(spec.Expected, before,
                        spec.Kind, spec.Tolerance))
                {
                    verified++;
                    alreadyCount++;
                    applied.Add(spec.Property + "=" +
                        PageSetupValue.Format(spec.Expected,
                            spec.Kind)
                            .Replace(";", "_").Replace(",", "_"));
                    continue;
                }
                try
                {
                    spec.Write(spec.Expected);
                    object observed = spec.Read();
                    if (PageSetupValue.Matches(spec.Expected, observed,
                            spec.Kind, spec.Tolerance))
                    {
                        verified++;
                        applied.Add(spec.Property + "=" +
                            PageSetupValue.Format(spec.Expected,
                                spec.Kind)
                                .Replace(";", "_").Replace(",", "_"));
                        continue;
                    }
                    Particle(tool, stage, sheet, range, null, false,
                        spec, "readback_mismatch",
                        "expected=" + PageSetupValue.Format(
                            spec.Expected, spec.Kind) +
                        ";observed=" + PageSetupValue.Format(
                            observed, spec.Kind) +
                        ";verified=false" +
                        ";rootCause=page_setup_readback_mismatch",
                        null);
                    failed.Add(spec.Property);
                    try { spec.Write(before); } catch { }
                }
                catch (Exception ex)
                {
                    Particle(tool, stage, sheet, range, null, false,
                        spec, "apply_failed",
                        "expected=" + PageSetupValue.Format(
                            spec.Expected, spec.Kind) +
                        ";rootCause=page_setup_apply_failed", ex);
                    failed.Add(spec.Property);
                    try { spec.Write(before); } catch { }
                }
            }
            RuntimeDiagnosticJournal.PageSetupParticle(tool, stage,
                sheet, range, null, false, "group",
                PageSetupValue.Int,
                failed.Count == 0 ? "verified" : "warning_continued",
                "properties=" + specs.Count +
                ";verified=" + verified +
                (alreadyCount > 0
                    ? ";already=" + alreadyCount : "") +
                ";applied=" + string.Join(",", applied.ToArray()) +
                (failed.Count > 0
                    ? ";failed=" + string.Join(",", failed.ToArray())
                    : "") +
                ";totalMs=" + RuntimeDiagnosticJournal
                    .ElapsedMs(groupStart),
                null);
            failedProperties = failed;
            return failed.Count == 0;
        }

        private static bool Rollback(string tool, string stage,
            string sheet, string range, string capability,
            bool explicitRequest, IList<PageSetupSpec> specs,
            object[] snapshot, bool[] snapshotted, bool[] attempted)
        {
            bool ok = true;
            for (int i = specs.Count - 1; i >= 0; i--)
            {
                // Only what was attempted can need restoring:
                // rewriting an unattempted property (e.g. a
                // FitToPagesTall Excel rejects) turned a clean
                // partial failure into a rollback failure.
                if (!snapshotted[i] || !attempted[i]) continue;
                PageSetupSpec spec = specs[i];
                Particle(tool, stage, sheet, range, capability,
                    explicitRequest, spec, "rollback_attempted",
                    "expected=" + PageSetupValue.Format(
                        snapshot[i], spec.Kind), null);
                try
                {
                    spec.Write(snapshot[i]);
                    object observed = spec.Read();
                    bool verified = PageSetupValue.Matches(
                        snapshot[i], observed, spec.Kind,
                        spec.Tolerance);
                    Particle(tool, stage, sheet, range, capability,
                        explicitRequest, spec,
                        verified ? "rollback_verified"
                                 : "rollback_failed",
                        "expected=" + PageSetupValue.Format(
                            snapshot[i], spec.Kind) +
                        ";observed=" + PageSetupValue.Format(
                            observed, spec.Kind) +
                        ";verified=" + verified +
                        (verified ? ""
                            : ";rootCause=page_setup_rollback_failed"),
                        null);
                    if (!verified) ok = false;
                }
                catch (Exception ex)
                {
                    ok = false;
                    Particle(tool, stage, sheet, range, capability,
                        explicitRequest, spec, "rollback_failed",
                        "expected=" + PageSetupValue.Format(
                            snapshot[i], spec.Kind) +
                        ";verified=false" +
                        ";rootCause=page_setup_rollback_failed", ex);
                }
            }
            return ok;
        }

        private static void Particle(string tool, string stage,
            string sheet, string range, string capability,
            bool explicitRequest, PageSetupSpec spec, string status,
            string detail, Exception exception)
        {
            string withTarget = (string.IsNullOrEmpty(spec.Target)
                ? "" : "target=" + spec.Target + ";") + detail;
            RuntimeDiagnosticJournal.PageSetupParticle(tool, stage,
                sheet, range, capability, explicitRequest,
                spec.Property, spec.Kind, status, withTarget,
                exception);
        }
    }
}
