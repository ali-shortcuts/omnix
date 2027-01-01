using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>What a citation points at inside a built database.</summary>
    public enum CitationKind
    {
        Table,
        ReadyRange,
        FormulaColumn,
        Summary,
        MetricValue,
        ReferenceList,
        /// <summary>Deterministic target of a general (non-database) write:
        /// sheet/range, slide/shape or paragraph, from validated arguments.</summary>
        GeneralTarget,
        /// <summary>Source of content the model only read
        /// (read_document_section). Chip click reveals it read-only.
        /// Appended last: journal files store the numeric value.</summary>
        ReadOnlySource
    }

    /// <summary>
    /// One precise, code-generated reference to a place OMNIX built
    /// (sheet + A1 address). Citations are computed deterministically from the
    /// validated spec and compiled plan — the model only quotes them, it never
    /// invents an address. The UI can render each citation as a chip and, on
    /// click, navigate via Tools.CitationNavigator (existing Excel reveal hook).
    /// Pure logic: no Office dependency, unit-tested fa + en.
    /// </summary>
    public sealed class CellCitation
    {
        public string Sheet;
        public string Address;       // A1 notation, e.g. "A4:G5" or "B7"
        public string Label;         // short user-facing label, spec language
        public CitationKind Kind;
        public string Explanation;   // optional short formula explanation, spec language

        /// <summary>«شاگردان» A4:G5 (fa) / "Students" A4:G5 (en).</summary>
        public string Format(bool persian)
        {
            return FormatSheetRange(Sheet, Address, persian);
        }

        public static string FormatSheetRange(string sheet, string address, bool persian)
        {
            // Sheet names come from the host/spec and labels from the
            // model: a quote, newline or bidi override inside them
            // forged extra citation lines ("Fake" Z9) in the report
            // the user trusts to locate what was built. Flatten and
            // de-quote display text; drop a malformed address rather
            // than echoing it as a location.
            string safeSheet = SafeDisplayText(sheet, false);
            string quoted = persian ? "«" + safeSheet + "»"
                                    : "\"" + safeSheet + "\"";
            return IsDisplayAddress(address)
                ? quoted + " " + address.Trim() : quoted;
        }

        /// <summary>One-line display text: control/bidi/BOM/lone-
        /// surrogate characters removed, whitespace collapsed, and
        /// (unless <paramref name="keepQuotes"/>) quote delimiters
        /// replaced so embedded text cannot close its own quoting.</summary>
        internal static string SafeDisplayText(string text, bool keepQuotes)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder();
            bool pendingSpace = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < text.Length &&
                        char.IsLowSurrogate(text[i + 1]))
                    {
                        if (pendingSpace && sb.Length > 0) sb.Append(' ');
                        pendingSpace = false;
                        sb.Append(c).Append(text[i + 1]);
                        i++;
                    }
                    continue; // lone surrogate: drop
                }
                if (char.IsLowSurrogate(c)) continue;
                if (char.IsWhiteSpace(c)) { pendingSpace = true; continue; }
                if (char.IsControl(c) ||
                    (c >= '\u202A' && c <= '\u202E') ||
                    (c >= '\u2066' && c <= '\u2069') ||
                    c == '\u200E' || c == '\u200F' || c == '\u061C' ||
                    c == '\uFEFF' || c == '\u00AD')
                    continue;
                if (pendingSpace && sb.Length > 0) sb.Append(' ');
                pendingSpace = false;
                if (!keepQuotes && c == '"') sb.Append('\'');
                else if (!keepQuotes && c == '«') sb.Append('‹');
                else if (!keepQuotes && c == '»') sb.Append('›');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>A1 cell/range (absolute $ allowed), whole-column
        /// or whole-row range, inside Excel bounds.</summary>
        internal static bool IsDisplayAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address)) return false;
            string[] parts = address.Trim().Split(':');
            if (parts.Length > 2) return false;
            foreach (string part in parts)
            {
                string cell = part.Trim().Replace("$", "");
                int split = 0;
                while (split < cell.Length &&
                       cell[split] >= 'A' && cell[split] <= 'Z' ||
                       split < cell.Length &&
                       cell[split] >= 'a' && cell[split] <= 'z')
                    split++;
                string letters = cell.Substring(0, split);
                string digits = cell.Substring(split);
                if (letters.Length > 3 || digits.Length > 7) return false;
                if (letters.Length == 0 && digits.Length == 0) return false;
                if (digits.Length > 0 &&
                    !digits.All(ch => ch >= '0' && ch <= '9')) return false;
                if (letters.Length > 0 && ColumnNumberBounded(letters) == 0)
                    return false;
                int row;
                if (digits.Length > 0 &&
                    (!int.TryParse(digits, out row) ||
                     row < 1 || row > 1048576)) return false;
            }
            // A single bare column/row is not a location.
            if (parts.Length == 1)
            {
                string cell = parts[0].Trim().Replace("$", "");
                if (!cell.Any(char.IsLetter) || !cell.Any(char.IsDigit))
                    return false;
            }
            return true;
        }

        internal static int ColumnNumberBounded(string letters)
        {
            if (string.IsNullOrEmpty(letters) || letters.Length > 3)
                return 0;
            int number = 0;
            foreach (char c in letters)
            {
                char upper = char.ToUpperInvariant(c);
                if (upper < 'A' || upper > 'Z') return 0;
                number = number * 26 + (upper - 'A' + 1);
            }
            return number <= 16384 ? number : 0; // XFD
        }

        public override string ToString()
        {
            return FormatSheetRange(Sheet, Address, false);
        }
    }

    /// <summary>Builds the citation list for a compiled database plan.</summary>
    public static class DatabaseCitations
    {
        /// <summary>
        /// Citations for everything the plan creates. When
        /// <paramref name="completedStages"/> is given (partial build), only
        /// sheets whose create stage already completed are cited, so a failed
        /// build never claims locations that do not exist yet.
        /// </summary>
        /// <summary>True when an A1 range address (B5:D204 or B5:B204)
        /// spans the given column letter.</summary>
        private static bool AddressCoversColumn(string address, string column)
        {
            int first, last;
            if (!TryAddressColumns(address, out first, out last))
                return false;
            int columnNumber = CellCitation.ColumnNumberBounded(column);
            return columnNumber > 0 &&
                   first <= columnNumber && columnNumber <= last;
        }

        /// <summary>Strict A1 range columns. The old letter-prefix
        /// parse overflowed int on long letter runs (a pending fill
        /// stopped covering its column) and accepted sheet-qualified
        /// or row-less shapes as coverage.</summary>
        private static bool TryAddressColumns(string address,
            out int first, out int last)
        {
            first = last = 0;
            if (string.IsNullOrWhiteSpace(address)) return false;
            string[] parts = address.Trim().Split(':');
            if (parts.Length > 2) return false;
            int[] columns = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                string cell = parts[i].Trim();
                int split = 0;
                while (split < cell.Length &&
                       (cell[split] == '$' ||
                        (cell[split] >= 'A' && cell[split] <= 'Z') ||
                        (cell[split] >= 'a' && cell[split] <= 'z')))
                    split++;
                string letters = cell.Substring(0, split).Replace("$", "");
                string digits = cell.Substring(split).Replace("$", "");
                int row;
                if (digits.Length == 0 || digits.Length > 7 ||
                    !digits.All(ch => ch >= '0' && ch <= '9') ||
                    !int.TryParse(digits, out row) ||
                    row < 1 || row > 1048576)
                    return false;
                columns[i] = CellCitation.ColumnNumberBounded(letters);
                if (columns[i] == 0) return false;
            }
            first = columns[0];
            last = columns[columns.Length - 1];
            return first <= last;
        }

        private static bool FreezeBatchNamesSheet(
            CompiledStage stage, string sheet)
        {
            var args = stage.Args == null ? null
                : stage.Args["args"] as Newtonsoft.Json.Linq.JObject;
            var items = args == null ? null
                : args["items"] as Newtonsoft.Json.Linq.JArray;
            if (items == null) return false;
            foreach (var token in items)
            {
                var item = token as Newtonsoft.Json.Linq.JObject;
                if (item != null && string.Equals(
                        (string)item["sheet"], sheet,
                        StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static List<CellCitation> Build(DatabaseSpec spec, CompiledDatabasePlan plan,
            int completedStages = int.MaxValue)
        {
            var citations = new List<CellCitation>();
            if (spec == null || plan == null) return citations;
            bool fa = spec.IsPersian;
            var stages = plan.Stages ?? new List<CompiledStage>();
            int dataEnd = DatabaseCompiler.DataEndFor(spec);

            // Long entity/field keys hash-rename stage ids past
            // 40 chars; match the pre-normalization id too or the
            // table citation (and its Reject sheet) vanishes.
            bool Created(string stageId)
            {
                int index = stages.FindIndex(s => s != null &&
                    (s.Id == stageId || s.OriginalId == stageId));
                return index >= 0 && index < completedStages;
            }
            bool Planned(string stageId)
            {
                return stages.Any(s => s != null &&
                    (s.Id == stageId || s.OriginalId == stageId));
            }

            // Reference-lists sheet (long choice lists such as provinces).
            if (Created("db-lists"))
            {
                var stage = stages.First(s => s != null &&
                    (s.Id == "db-lists" || s.OriginalId == "db-lists"));
                citations.Add(new CellCitation
                {
                    Sheet = stage.RevealSheet,
                    Address = stage.RevealAddress,
                    Label = fa ? "فهرست‌های مرجع" : "Reference lists",
                    Kind = CitationKind.ReferenceList
                });
            }

            var ordered = DatabaseSpecParser.DependencyOrder(spec) ??
                          new List<DbEntity>();
            foreach (var entity in ordered)
            {
                // A zero-field/null-fields entity has no table to
                // cite; ColumnLetter(0) threw and killed the whole
                // report for one malformed entity.
                if (entity == null || string.IsNullOrEmpty(entity.Key) ||
                    entity.Fields == null || entity.Fields.Count == 0)
                    continue;
                if (!Created("db-create-" + entity.Key)) continue;
                string lastCol = DatabaseCompiler.ColumnLetter(entity.Fields.Count);
                int tableRows = Math.Max(1,
                    entity.Rows == null ? 0 : entity.Rows.Count);
                citations.Add(new CellCitation
                {
                    Sheet = entity.Sheet,
                    Address = "A" + DatabaseCompiler.HeaderRow + ":" + lastCol +
                              (DatabaseCompiler.HeaderRow + tableRows),
                    Label = entity.Title,
                    Kind = CitationKind.Table
                });
                // Ready range / formula columns are only true once the
                // freeze / fill stages ran; a build that stopped right
                // after creating the table must not cite them as ready.
                // Freeze batches across sheets (db-freeze-0
                // items=[{sheet,...}]): planned/created is the
                // batch stage naming this sheet, not a
                // per-entity db-freeze-{key} stage.
                int freezeIndex = stages.FindIndex(s =>
                    s != null && (s.Id ?? "").StartsWith(
                        "db-freeze-", StringComparison.Ordinal) &&
                    FreezeBatchNamesSheet(s, entity.Sheet));
                bool freezePlanned = freezeIndex >= 0 ||
                    Planned("db-freeze-" + entity.Key);
                bool freezeCreated = freezeIndex >= 0
                    ? freezeIndex < completedStages
                    : Created("db-freeze-" + entity.Key);
                if (!freezePlanned || freezeCreated)
                    citations.Add(new CellCitation
                    {
                        Sheet = entity.Sheet,
                        Address = "A" + DatabaseCompiler.DataStartRow + ":" + lastCol + dataEnd,
                        Label = fa ? "محدوده آماده ورود داده" : "Ready data range",
                        Kind = CitationKind.ReadyRange
                    });
                for (int c = 0; c < entity.Fields.Count; c++)
                {
                    var field = entity.Fields[c];
                    if (field == null || !field.IsComputed) continue;
                    // Aggregate fields fill via db-aggregate-fill-*,
                    // not db-fill-*: gating only on the latter cited
                    // a blank aggregate column as a live formula.
                    string fillId = "db-fill-" + entity.Key + "-" + field.Key;
                    string aggregateFillId = "db-aggregate-fill-" +
                        entity.Key + "-" + field.Key;
                    // Grouped fill: one db-fill stage covers a run of
                    // contiguous computed columns (id = first field);
                    // a column is ready only when the stage whose
                    // address covers it has applied.
                    string columnLetter = DatabaseCompiler.ColumnLetter(c + 1);
                    // A pending grouped fill blocks the citation when
                    // it covers this column OR when its sheet/address
                    // shape is malformed: coverage cannot be disproven
                    // then, and the old cast-based probe threw (or the
                    // overflowed column parse missed) and the blank
                    // column was cited as a live formula.
                    var coveringFill = stages.FirstOrDefault(s =>
                    {
                        if (s == null) return false;
                        string stageId = s.OriginalId ?? s.Id;
                        if (stageId == null ||
                            (!stageId.StartsWith(
                                "db-fill-" + entity.Key + "-") &&
                             !stageId.StartsWith(
                                "db-aggregate-fill-" + entity.Key + "-")))
                            return false;
                        var args = s.Args == null ? null
                            : s.Args["args"] as Newtonsoft.Json.Linq.JObject;
                        var sheetToken = args == null ? null : args["sheet"];
                        string sheet = sheetToken != null &&
                            sheetToken.Type ==
                                Newtonsoft.Json.Linq.JTokenType.String
                            ? (string)sheetToken : null;
                        if (sheet != null && sheet != entity.Sheet)
                            return false;
                        // Batched fill: top address is only the first
                        // run; every items[] address is a real fill
                        // range on this sheet. A malformed item fails
                        // closed (coverage cannot be disproven).
                        var addresses = new System.Collections.Generic
                            .List<string>();
                        var addressToken = args == null ? null
                            : args["address"];
                        addresses.Add(addressToken != null &&
                            addressToken.Type ==
                                Newtonsoft.Json.Linq.JTokenType.String
                            ? (string)addressToken : null);
                        var items = args == null ? null
                            : args["items"] as Newtonsoft.Json.Linq.JArray;
                        if (items != null)
                            foreach (var token in items)
                            {
                                var item = token as
                                    Newtonsoft.Json.Linq.JObject;
                                var itemAddress = item == null ? null
                                    : item["address"];
                                addresses.Add(itemAddress != null &&
                                    itemAddress.Type == Newtonsoft.Json
                                        .Linq.JTokenType.String
                                    ? (string)itemAddress : null);
                            }
                        foreach (string address in addresses)
                        {
                            int fillFirst, fillLast;
                            if (address == null ||
                                !TryAddressColumns(address,
                                    out fillFirst, out fillLast))
                                return true;
                            if (AddressCoversColumn(address,
                                    columnLetter))
                                return true;
                        }
                        return false;
                    });
                    if ((coveringFill != null &&
                         !Created(coveringFill.OriginalId ??
                                  coveringFill.Id)) ||
                        (Planned(fillId) && !Created(fillId)) ||
                        (Planned(aggregateFillId) &&
                         !Created(aggregateFillId)))
                        continue;
                    string column = DatabaseCompiler.ColumnLetter(c + 1);
                    citations.Add(new CellCitation
                    {
                        Sheet = entity.Sheet,
                        Address = column + DatabaseCompiler.DataStartRow + ":" + column + dataEnd,
                        Label = field.Label,
                        Kind = CitationKind.FormulaColumn,
                        Explanation = FormulaExplainer.ForField(spec, entity, field)
                    });
                }
            }

            var keptMetrics = DatabaseCompiler.KeptSummaryMetrics(spec);
            if (spec.Summary != null && keptMetrics.Count > 0 &&
                Created("db-summary"))
            {
                int rows = keptMetrics.Count + (spec.SampleData ? 1 : 0);
                citations.Add(new CellCitation
                {
                    Sheet = spec.Summary.Sheet,
                    Address = "A" + DatabaseCompiler.HeaderRow + ":B" +
                              (DatabaseCompiler.HeaderRow + Math.Max(1, rows)),
                    Label = spec.Summary.Title,
                    Kind = CitationKind.Summary
                });
                for (int i = 0; i < keptMetrics.Count; i++)
                {
                    var metric = keptMetrics[i];
                    if (metric == null) continue;
                    citations.Add(new CellCitation
                    {
                        Sheet = spec.Summary.Sheet,
                        Address = "B" + (DatabaseCompiler.DataStartRow + i),
                        Label = metric.Label,
                        Kind = CitationKind.MetricValue,
                        Explanation = FormulaExplainer.ForMetric(spec, metric)
                    });
                }
            }
            return citations;
        }

        /// <summary>
        /// Short report block listing every citation (plus its formula
        /// explanation when present). Plain text; the UI should pass it through
        /// Localization.BidiText.ForUi before display so LTR addresses inside
        /// Persian sentences never scramble.
        /// </summary>
        public static string ReportText(IList<CellCitation> citations, bool persian)
        {
            if (citations == null || citations.Count == 0) return "";
            var sb = new StringBuilder();
            sb.AppendLine(persian ? "نشانی‌های دقیق:" : "Exact locations:");
            foreach (var citation in citations)
            {
                if (citation == null) continue;
                // One citation, one line: a newline/bidi override in
                // a label or explanation forged extra locations.
                sb.Append("• ").Append(citation.Format(persian))
                  .Append(" — ")
                  .Append(CellCitation.SafeDisplayText(
                      citation.Label, false));
                string explanation = CellCitation.SafeDisplayText(
                    citation.Explanation, true);
                if (explanation.Length > 0)
                    sb.Append(persian ? "؛ " : "; ").Append(explanation);
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }
    }
}
