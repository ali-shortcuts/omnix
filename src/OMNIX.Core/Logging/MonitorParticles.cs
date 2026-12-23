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

        /// <summary>Exact typed comparison. Bool accepts Word's -1/0
        /// and Excel Zoom's false; enum compares numeric value; range
        /// compares normalized A1 (sheet prefix and $ ignored, empty ==
        /// null); double uses the spec tolerance (Excel rounds margins
        /// to its own grid); text/string exact ordinal.</summary>
        public static bool Matches(object expected, object observed,
            string kind, double tolerance)
        {
            switch (kind ?? Str)
            {
                case Bool:
                    bool e, o;
                    return TryBool(expected, out e) &&
                           TryBool(observed, out o) && e == o;
                case Int:
                case Enum:
                    long ei, oi;
                    return TryInt(expected, out ei) &&
                           TryInt(observed, out oi) && ei == oi;
                case Double:
                    double ed, od;
                    if (!TryDouble(expected, out ed) ||
                        !TryDouble(observed, out od)) return false;
                    double tol = tolerance > 0 ? tolerance : 0.01;
                    return Math.Abs(ed - od) <=
                           tol * Math.Max(1.0, Math.Abs(ed));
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
            switch (kind ?? Str)
            {
                case Bool:
                    bool b;
                    return TryBool(value, out b)
                        ? (b ? "true" : "false") : "unknown";
                case Int:
                    long i;
                    return TryInt(value, out i)
                        ? i.ToString(CultureInfo.InvariantCulture)
                        : "unknown";
                case Enum:
                    long n;
                    string name = value.GetType().IsEnum
                        ? value.ToString() : "enum";
                    return TryInt(value, out n)
                        ? name + ":" + n.ToString(
                            CultureInfo.InvariantCulture)
                        : name;
                case Double:
                    double d;
                    return TryDouble(value, out d)
                        ? d.ToString("0.###", CultureInfo.InvariantCulture)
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
            int bang = s.LastIndexOf('!');
            if (bang >= 0) s = s.Substring(bang + 1);
            return s.Replace("$", "").Replace(" ", "")
                .Replace("'", "").ToUpperInvariant();
        }

        private static bool TryBool(object value, out bool result)
        {
            result = false;
            if (value is bool) { result = (bool)value; return true; }
            long n;
            if (TryInt(value, out n)) { result = n != 0; return true; }
            bool parsed;
            if (value != null &&
                bool.TryParse(value.ToString(), out parsed))
            { result = parsed; return true; }
            return false;
        }

        private static bool TryInt(object value, out long result)
        {
            result = 0;
            if (value == null) return false;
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
            switch (valueKind ?? "")
            {
                case PageSetupValue.Bool:
                    return valueType == "boolean";
                case PageSetupValue.Int:
                    return valueType == "integer";
                case PageSetupValue.Double:
                    return valueType == "integer" ||
                           valueType == "float";
                case PageSetupValue.Enum:
                    return valueType == "integer" ||
                        (valueType == "string" && stringLength <= 60);
                case PageSetupValue.Range:
                case PageSetupValue.Text:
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

        public PageSetupSpec(string property, string kind,
            object expected, Func<object> read, Action<object> write)
            : this(property, kind, expected, 0, read, write) { }

        public PageSetupSpec(string property, string kind,
            object expected, double tolerance,
            Func<object> read, Action<object> write)
        {
            Property = property;
            Kind = kind ?? PageSetupValue.Str;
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
            if (specs == null || specs.Count == 0) return true;
            var snapshot = new object[specs.Count];
            var snapshotted = new bool[specs.Count];

            for (int i = 0; i < specs.Count; i++)
            {
                PageSetupSpec spec = specs[i];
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
                try
                {
                    spec.Write(spec.Expected);
                    Particle(tool, stage, sheet, range, capability,
                        explicitRequest, spec, "applied",
                        "expected=" + PageSetupValue.Format(
                            spec.Expected, spec.Kind), null);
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
                        snapshotted);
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
                    "properties=" + specs.Count + ";verified=true",
                    null);
                return true;
            }
            bool rolledBack = Rollback(tool, stage, sheet, range,
                capability, explicitRequest, specs, snapshot,
                snapshotted);
            if (explicitRequest)
                throw new InvalidOperationException(
                    "PageSetup read-back verification failed: " +
                    firstMismatch + ". " + (rolledBack
                        ? "Previous setup restored."
                        : "Rollback to the previous setup also " +
                          "failed; inspect the sheet setup."));
            return false;
        }

        private static bool Rollback(string tool, string stage,
            string sheet, string range, string capability,
            bool explicitRequest, IList<PageSetupSpec> specs,
            object[] snapshot, bool[] snapshotted)
        {
            bool ok = true;
            for (int i = specs.Count - 1; i >= 0; i--)
            {
                if (!snapshotted[i]) continue;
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
            RuntimeDiagnosticJournal.PageSetupParticle(tool, stage,
                sheet, range, capability, explicitRequest,
                spec.Property, spec.Kind, status, detail, exception);
        }
    }
}
