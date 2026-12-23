using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>One deterministic build stage: an existing whitelisted tool call + native checks.</summary>
    public sealed class CompiledStage
    {
        public string Id;
        public string Description;   // user-facing, Persian or English per spec language
        public string Tool;          // create_data_table | format_range | execute_office_capability
        public JObject Args;
        public JArray Checks;
        public string RevealSheet;
        public string RevealAddress;
        // Cosmetic finishing stage (freeze/format/tab/print/banding):
        // a COM failure warns and the build continues, exactly like an
        // isolated PageSetup property. Functional stages (create,
        // validation, fill-down, aggregates, totals, summary) never
        // carry this flag and still fail the build honestly.
        public bool Cosmetic;
    }

    public sealed class CompiledDatabasePlan
    {
        public string Title;
        public List<string> Sheets = new List<string>();
        public List<CompiledStage> Stages = new List<CompiledStage>();

        /// <summary>ExecutionPlan step JSON (id/tool/args/checks) for the existing plan machinery.</summary>
        public JArray ToPlanSteps()
        {
            var steps = new JArray();
            foreach (var stage in Stages)
                steps.Add(new JObject
                {
                    ["id"] = stage.Id,
                    ["tool"] = stage.Tool,
                    ["args"] = stage.Args.DeepClone(),
                    ["checks"] = stage.Checks.DeepClone(),
                    ["cosmetic"] = stage.Cosmetic
                });
            return steps;
        }
    }

    /// <summary>
    /// Turns a validated DatabaseSpec into an ordered staged build. All cell
    /// addresses, formula references, validation sources, totals and formats are
    /// computed here in code — the model never computes an Excel reference.
    /// Layout convention (same as existing templates): title rows 1-2, header
    /// row 4, data from row 5, capacity blank rows formatted/validated.
    /// Pure logic: no Office dependency, golden-testable.
    /// </summary>
    public static class DatabaseCompiler
    {
        public const int HeaderRow = 4;
        public const int DataStartRow = 5;

        /// <summary>
        /// Hard bound on compiled stages, mirrored by
        /// ExecutionPlan.SubmitCompiled. The largest shipped template
        /// (fuel_station) compiles to 113 base stages; design finishing
        /// tiers additionally degrade inside the same bound. A custom
        /// spec beyond this bound fails here with a repair hint instead of
        /// dying later inside plan submission.
        /// </summary>
        public const int MaxCompiledStages = 160;

        public static CompiledDatabasePlan Compile(DatabaseSpec spec, string listsSuffix = "")
        {
            GuardSpecBounds(spec);
            AccountingSemantics.ResolveAggregateMoney(spec);
            var plan = new CompiledDatabasePlan { Title = spec.Title };
            int dataEnd = DataStartRow + spec.Capacity - 1;
            var ordered = DatabaseSpecParser.DependencyOrder(spec);
            if (ordered == null) throw new ArgumentException("lookup/autoFrom/snapshotFrom references form a cycle.");

            // Design finishing stages are collected in priority tiers and
            // appended after the build stages, inside the plan bound.
            var designSheets = new List<DesignSheet>();

            // Long choice lists (provinces) live on a reference sheet; inline
            // validation sources are capped at 255 characters by Excel.
            var listColumns = CollectListColumns(spec);
            var listColumnIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < listColumns.Count; i++)
                foreach (string key in listColumns[i].Keys)
                    listColumnIndex[key] = i;
            string listsSheet = (spec.IsPersian ? "فهرست‌ها" : "Lists") + (listsSuffix ?? "");
            if (listsSheet.Length > 31) listsSheet = listsSheet.Substring(0, 31).TrimEnd();
            if (listColumns.Count > 0)
            {
                plan.Sheets.Add(listsSheet);
                plan.Stages.Add(ListsStage(spec, listsSheet, listColumns, dataEnd));
                designSheets.Add(new DesignSheet
                {
                    Sheet = listsSheet, Title = spec.IsPersian ? "فهرست‌های مرجع" : "Reference lists",
                    Role = "reference", DataEnd = dataEnd,
                    Fields = listColumns.Select(c => new DbField
                        { Key = c.Keys[0], Label = c.Header, Type = "text" }).ToList()
                });
            }

            foreach (var entity in ordered)
            {
                plan.Sheets.Add(entity.Sheet);
                plan.Stages.Add(CreateTableStage(spec, entity, dataEnd));
                plan.Stages.AddRange(FormatStages(spec, entity, dataEnd));
                plan.Stages.AddRange(ValidationStages(spec, entity, dataEnd, listsSheet, listColumns, listColumnIndex));
                plan.Stages.AddRange(FillDownStages(spec, entity, dataEnd));
                plan.Stages.Add(FreezeStage(spec, entity));
                designSheets.Add(new DesignSheet
                {
                    Sheet = entity.Sheet, Title = entity.Title, Role = "data",
                    Fields = entity.Fields, DataEnd = dataEnd, Entity = entity
                });
            }

            // Derived aggregate fields (stock) reference movement sheets
            // that may be created after their own sheet (sales lookup ->
            // goods, goods stock aggregates sales): insert their formulas
            // only once every entity sheet exists.
            plan.Stages.AddRange(AggregateStages(spec, ordered, dataEnd));

            if (spec.Summary != null && spec.Summary.Metrics.Count > 0)
            {
                plan.Sheets.Add(spec.Summary.Sheet);
                plan.Stages.Add(SummaryStage(spec, dataEnd));
                plan.Stages.Add(FreezeStage(spec, null));
                designSheets.Add(new DesignSheet
                {
                    Sheet = spec.Summary.Sheet, Title = spec.Summary.Title, Role = "summary",
                    DataEnd = HeaderRow + spec.Summary.Metrics.Count +
                              (spec.SampleData ? 1 : 0),
                    Fields = new List<DbField>
                    {
                        new DbField { Key = "metric", Type = "text",
                            Label = spec.IsPersian ? "شاخص" : "Metric" },
                        new DbField { Key = "value", Type = "formula",
                            Label = spec.IsPersian ? "مقدار" : "Value" }
                    }
                });
            }
            GuardCreateTableStages(plan);
            AppendDesignStages(spec, plan, designSheets);
            NormalizeStageIds(plan);
            if (plan.Stages.Count > MaxCompiledStages)
                throw new ArgumentException(
                    "spec compiles to " + plan.Stages.Count + " stages; at most " +
                    MaxCompiledStages + " are supported. Fix: fewer entities/fields " +
                    "(each field adds format/validation/fill stages), or split the system.");
            return plan;
        }

        /// <summary>
        /// Bounds for specs built in code (templates, composition, tests),
        /// which bypass DatabaseSpecParser's caps. Without this, a spec with
        /// Capacity=int.MaxValue overflowed dataEnd negative and a spec with
        /// a huge entity/field/row count built an unbounded stage list
        /// before the MaxCompiledStages check ever ran. Bounds are generous
        /// versus the parser (8 entities/16 fields/20 rows) so shipped
        /// templates are unaffected.
        /// </summary>
        private static void GuardSpecBounds(DatabaseSpec spec)
        {
            if (spec == null) throw new ArgumentException("spec is null. Fix: send a database spec.");
            if (spec.Capacity < 20 || spec.Capacity > 500)
                throw new ArgumentException("capacity must be 20..500 (got " + spec.Capacity + "). Fix: use 200.");
            if (spec.Entities == null || spec.Entities.Count < 1 || spec.Entities.Count > 32)
                throw new ArgumentException("spec must have 1..32 entities. Fix: one object per sheet.");
            foreach (var entity in spec.Entities)
            {
                if (entity == null || entity.Fields == null ||
                    entity.Fields.Count < 1 || entity.Fields.Count > 64)
                    throw new ArgumentException("each entity must have 1..64 fields.");
                if (entity.Rows == null) entity.Rows = new List<JObject>();
                if (entity.Rows.Count > 1000)
                    throw new ArgumentException("entity '" + entity.Key + "' has too many sample rows (max 1000).");
                foreach (var field in entity.Fields)
                {
                    if (field == null) throw new ArgumentException("entity '" + entity.Key + "' has a null field.");
                    if (field.Choices != null && field.Choices.Count > 500)
                        throw new ArgumentException("field '" + field.Key + "' has too many choices (max 500).");
                }
            }
            if (spec.Summary != null && spec.Summary.Metrics == null)
                spec.Summary.Metrics = new List<DbMetric>();
            if (spec.Summary != null && spec.Summary.Metrics.Count > 200)
                throw new ArgumentException("summary has too many metrics (max 200).");
        }


        /// <summary>
        /// Every create_data_table stage must satisfy ExcelTableBuilder's
        /// bounds (24 headers, 50 rows, 512 cells, 32000 argument chars,
        /// unique trimmed headers) BEFORE any sheet is written. Parser caps
        /// alone do not guarantee this: snapshot helpers + the inserted id
        /// can push an entity past 24 columns, auto-generated summary
        /// metrics past 50 rows, and long sample text past 32000 chars —
        /// each previously compiled cleanly and then died mid-build in
        /// Excel, after earlier sheets already existed.
        /// </summary>
        private static void GuardCreateTableStages(CompiledDatabasePlan plan)
        {
            foreach (var stage in plan.Stages)
            {
                if (stage.Tool != "create_data_table") continue;
                var headers = stage.Args["headers"] as JArray;
                var rows = stage.Args["rows"] as JArray;
                int headerCount = headers == null ? 0 : headers.Count;
                int rowCount = rows == null ? 0 : rows.Count;
                if (headerCount < 1 || headerCount > 24 || rowCount > 50 ||
                    (rowCount + 1) * headerCount > 512)
                    throw new ArgumentException(
                        "stage '" + stage.Id + "' needs " + headerCount +
                        " columns x " + rowCount + " rows; one create_data_table " +
                        "stage allows at most 24 headers, 50 rows and 512 cells. " +
                        "Fix: fewer fields, sample rows or summary metrics " +
                        "(send an explicit summary with fewer metrics), or split the system.");
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var header in headers)
                {
                    string text = header.Type == JTokenType.String
                        ? (string)header : null;
                    if (string.IsNullOrWhiteSpace(text) || text.Length > 100 ||
                        !seen.Add(text.Trim()))
                        throw new ArgumentException(
                            "stage '" + stage.Id + "' has a blank, over-long or " +
                            "duplicate table header. Fix: give every field a " +
                            "unique label of at most 100 characters.");
                }
                int argChars = stage.Args.ToString(Formatting.None).Length;
                if (argChars > 32000)
                    throw new ArgumentException(
                        "stage '" + stage.Id + "' arguments are " + argChars +
                        " characters; at most 32000 are supported. Fix: " +
                        "shorter or fewer sample rows / choice lists.");
            }
        }

        /// <summary>ExecutionPlan step ids are at most 40 chars and unique;
        /// legal 40-char entity/field keys pushed composed ids past that and
        /// the whole build was rejected before any write. Shorten with a
        /// deterministic hash suffix, keeping short ids untouched.</summary>
        private static void NormalizeStageIds(CompiledDatabasePlan plan)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var stage in plan.Stages)
            {
                string id = stage.Id ?? "stage";
                if (id.Length > 40 || used.Contains(id))
                {
                    int hash = 17;
                    foreach (char c in id) hash = hash * 31 + c;
                    string suffix = "-" + (hash & 0x7fffffff).ToString("x8");
                    string baseId = id.Length > 40 - suffix.Length
                        ? id.Substring(0, 40 - suffix.Length) : id;
                    id = baseId + suffix;
                    int n = 2;
                    while (used.Contains(id))
                    {
                        // Re-truncate: appending "-2" to an already
                        // 40-char id pushed it past the step-id bound.
                        string tail = suffix + "-" + (n++);
                        string stem = baseId.Length > 40 - tail.Length
                            ? baseId.Substring(0, 40 - tail.Length) : baseId;
                        id = stem + tail;
                    }
                    stage.Id = id;
                }
                used.Add(stage.Id);
            }
        }

        // ---------- reference lists sheet ----------

        private sealed class ListColumn
        {
            public string Header;
            public List<string> Values;
            public List<string> Keys = new List<string>(); // entityKey.fieldKey
        }

        private static readonly char[] InlineUnsafeChars = { ',', '"', '|' };

        private static List<ListColumn> CollectListColumns(DatabaseSpec spec)
        {
            var columns = new List<ListColumn>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var columnsBySignature =
                new Dictionary<string, ListColumn>(StringComparer.Ordinal);
            var usedHeaders =
                new HashSet<string>(StringComparer.Ordinal);
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                {
                    if (field.Type != "choice" || field.Choices == null) continue;
                    // Inline length arithmetically: joining up to 500
                    // choices per field just to measure it allocated the
                    // whole validation source on every compile.
                    int inlineLength = Math.Max(0, field.Choices.Count - 1);
                    bool unsafeInline = false;
                    foreach (string choice in field.Choices)
                    {
                        inlineLength += (choice ?? "").Length;
                        if (!unsafeInline && choice != null &&
                            choice.IndexOfAny(InlineUnsafeChars) >= 0)
                            unsafeInline = true;
                        if (inlineLength > 200) break; // already sheet-bound
                    }
                    // Inline validation sources are comma-separated: a choice
                    // containing a comma/quote would silently split into two
                    // drop-down entries, so those lists go to the sheet too.
                    bool needsSheet = field.ChoicesAreProvinces ||
                        inlineLength > 200 || unsafeInline;
                    if (!needsSheet) continue;
                    string key = entity.Key + "." + field.Key;
                    if (!seen.Add(key)) continue;
                    // Identical lists share ONE column: every template has
                    // several ولایت province fields, and one column per field
                    // made duplicate "ولایت" headers, which the table builder
                    // (unique headers) rejects before any write in Excel.
                    // Indexed by length-prefixed choice signature and by
                    // header set instead of rescanning columns per field.
                    string signature = string.Join("\u0001",
                        field.Choices.Select(c =>
                            (c ?? "").Length + ":" + (c ?? "")).ToArray());
                    ListColumn shared;
                    if (columnsBySignature.TryGetValue(signature, out shared))
                    {
                        if (!shared.Keys.Contains(key)) shared.Keys.Add(key);
                        continue;
                    }
                    // Folded: ولایت vs ولايت (Arabic ي) are the same
                    // visible header on the lists sheet.
                    string header = field.Label;
                    if (usedHeaders.Contains(
                            DatabaseSpecParser.FoldKey(header)))
                        header = field.Label + " (" + entity.Sheet + ")";
                    int n = 2;
                    string unique = header;
                    while (usedHeaders.Contains(
                               DatabaseSpecParser.FoldKey(unique)))
                        unique = header + " " + (n++);
                    usedHeaders.Add(DatabaseSpecParser.FoldKey(unique));
                    var column = new ListColumn
                    {
                        Header = unique,
                        Values = field.Choices
                    };
                    column.Keys.Add(key);
                    columns.Add(column);
                    columnsBySignature[signature] = column;
                }
            // The lists sheet is one create_data_table stage: enforce its
            // bounds here as a repair hint instead of dying in Excel.
            int rowCount = columns.Count == 0 ? 0 :
                columns.Max(c => c.Values.Count);
            if (columns.Count > 24 || rowCount > 50 ||
                (rowCount + 1) * columns.Count > 512)
                throw new ArgumentException(
                    "reference lists need " + columns.Count + " columns x " +
                    rowCount + " rows; one table stage allows at most 24 " +
                    "headers, 50 rows and 512 cells. Fix: shorten long " +
                    "choice lists (at most 50 choices) or use fewer of them.");
            return columns;
        }

        private static CompiledStage ListsStage(DatabaseSpec spec, string sheet, List<ListColumn> columns, int dataEnd)
        {
            int rowCount = columns.Max(c => c.Values.Count);
            var headers = new JArray(columns.Select(c => (JToken)c.Header));
            var rows = new JArray();
            for (int r = 0; r < rowCount; r++)
            {
                var row = new JArray();
                foreach (var column in columns)
                    row.Add(r < column.Values.Count ? (JToken)column.Values[r] : JValue.CreateNull());
                rows.Add(row);
            }
            string title = spec.IsPersian ? "فهرست‌های مرجع" : "Reference lists";
            string lastCol = ColumnLetter(columns.Count);
            return new CompiledStage
            {
                Id = "db-lists",
                Description = spec.IsPersian ? "ساخت شیت فهرست‌های مرجع" : "Create reference lists sheet",
                Tool = "create_data_table",
                Args = TableArgs(sheet, title, headers, rows, DesignSystem.SheetDesign(spec,
                    "reference", title, columns.Select(c => new DbField
                        { Key = c.Keys[0], Label = c.Header, Type = "text" }).ToList(), dataEnd)),
                Checks = new JArray(
                    HeadingCheck(sheet, title, lastCol, rowCount),
                    TableCheck(sheet, headers, rowCount, lastCol)),
                RevealSheet = sheet,
                RevealAddress = "A1:" + lastCol + (HeaderRow + rowCount)
            };
        }

        // ---------- entity table ----------

        private static CompiledStage CreateTableStage(DatabaseSpec spec, DbEntity entity, int dataEnd)
        {
            var headers = new JArray(entity.Fields.Select(f => (JToken)f.Label));
            var rows = new JArray();
            foreach (var sample in entity.Rows)
            {
                var row = new JArray();
                for (int c = 0; c < entity.Fields.Count; c++)
                    row.Add(CellValue(spec, entity, entity.Fields[c], sample, DataStartRow + rows.Count, dataEnd));
                rows.Add(row);
            }
            int tableRows = Math.Max(1, rows.Count);
            string lastCol = ColumnLetter(entity.Fields.Count);
            var checks = new JArray(
                HeadingCheck(entity.Sheet, entity.Title, lastCol, tableRows),
                TableCheck(entity.Sheet, headers, tableRows, lastCol),
                new JObject
                {
                    ["kind"] = "no_errors", ["sheet"] = entity.Sheet,
                    ["address"] = "A" + HeaderRow + ":" + lastCol + (HeaderRow + tableRows)
                });

            // Exact formula checks for the first sample row where code can compute the value.
            if (entity.Rows.Count > 0)
                for (int c = 0; c < entity.Fields.Count && checks.Count < 12; c++)
                {
                    var field = entity.Fields[c];
                    // Formula fields and numeric autoFrom pulls both land as
                    // real Excel formulas; both get exact postconditions.
                    if (field.IsAggregate) continue; // checked in AggregateStages
                    if (field.Type != "formula" &&
                        !(field.AutoFromEntity != null && field.IsNumeric)) continue;
                    double expected;
                    if (TryEvaluateFormula(spec, entity, field, entity.Rows[0], out expected))
                        checks.Add(new JObject
                        {
                            ["kind"] = "formula", ["sheet"] = entity.Sheet,
                            ["address"] = ColumnLetter(c + 1) + DataStartRow,
                            ["formula"] = FormulaFor(spec, entity, field, DataStartRow, dataEnd),
                            ["value"] = expected
                        });
                }

            return new CompiledStage
            {
                Id = "db-create-" + entity.Key,
                Description = (spec.IsPersian ? "ساخت جدول «" : "Create table \"") + entity.Sheet +
                              (spec.IsPersian ? "»" : "\""),
                Tool = "create_data_table",
                Args = TableArgs(entity.Sheet, entity.Title, headers, rows,
                    DesignSystem.SheetDesign(spec, "data", entity.Title, entity.Fields, dataEnd)),
                Checks = checks,
                RevealSheet = entity.Sheet,
                RevealAddress = "A1:" + lastCol + (HeaderRow + tableRows)
            };
        }

        private static JToken CellValue(DatabaseSpec spec, DbEntity entity, DbField field,
            JObject sample, int row, int dataEnd)
        {
            if (field.IsAggregate)
                return JValue.CreateNull(); // formula inserted by AggregateStages
            if (field.IsComputed)
            {
                var cell = new JObject { ["formula"] = FormulaFor(spec, entity, field, row, dataEnd) };
                string format = NumberFormatFor(spec, entity, field);
                if (format != null) cell["numberFormat"] = format;
                return cell;
            }
            var value = sample[field.Key];
            if (value == null || value.Type == JTokenType.Null) return JValue.CreateNull();
            if (field.Type == "date")
                return new JObject { ["date"] = value.ToString(), ["numberFormat"] = AfghanReference.DateFormat };
            if (field.Type == "jalali-date")
            {
                // Canonical yyyy/mm/dd text: unpadded or Persian-digit
                // samples ("1403/7/5", "۱۴۰۳/۰۷/۱۵") otherwise sort wrong
                // and display inconsistently next to typed rows.
                int y, m, d;
                if (JalaliCalendar.TryParse(value.ToString(), out y, out m, out d))
                    return new JValue(JalaliCalendar.Format(y, m, d));
            }
            if (field.Type == "money" || field.Type == "number")
                return value.DeepClone();
            return new JValue(value.ToString());
        }

        /// <summary>The one place Excel formulas are generated. Model never writes references.</summary>
        public static string FormulaFor(DatabaseSpec spec, DbEntity entity, DbField field, int row, int dataEnd)
        {
            if (field.Type == "id")
                return FormulaCatalog.SequenceId(HeaderRow);

            if (field.AutoFromEntity != null)
            {
                var target = spec.Entity(field.AutoFromEntity);
                var lookupField = entity.Fields.FirstOrDefault(f =>
                        f.Type == "lookup" && f.LookupEntity == target.Key &&
                        f.LookupField == field.AutoFromMatchField)
                    ?? entity.Fields.First(f => f.Type == "lookup" &&
                        f.LookupEntity == target.Key);
                string matchColumn = ColumnLetter(entity.FieldIndex(lookupField.Key) + 1);
                string targetMatch = ColumnLetter(target.FieldIndex(field.AutoFromMatchField) + 1);
                string targetValue = ColumnLetter(target.FieldIndex(field.AutoFromValueField) + 1);
                return FormulaCatalog.LookupValue("$" + matchColumn + row, target.Sheet,
                    targetMatch, targetValue, DataStartRow, dataEnd);
            }

            if (field.IsAggregate)
                return AggregateFormula(spec, entity, field, row, dataEnd);

            // formula field: {fee}-{paid} -> guarded arithmetic on this row.
            // One manual placeholder scan (FormulaFor runs per sample row
            // per formula field; two Regex passes + Distinct/Select
            // allocations per call were the compile hot spot).
            var inputs = new List<string>();
            var inputKeys = new List<string>();
            var seenInputs = new HashSet<string>(StringComparer.Ordinal);
            string body = ReplacePlaceholders(field.Formula, key =>
            {
                string cell = "$" + ColumnLetter(entity.FieldIndex(key) + 1) + row;
                if (seenInputs.Add(key)) { inputs.Add(cell); inputKeys.Add(key); }
                return cell;
            });
            // Computed money is stored rounded to its currency precision
            // (AFN whole, USD/mixed cents) so displayed lines add up to
            // the displayed total; see AccountingSemantics.MoneyDecimals.
            int? decimals = AccountingSemantics.MoneyDecimals(entity, field);
            if (decimals != null)
                body = "ROUND(" + body + "," + decimals.Value + ")";
            // Only required operands gate the COUNT guard: a blank
            // پرداخت‌شده on a full-credit sale is 0, so the balance must
            // still show (and SUM must count it). See RequiredFormulaKeys.
            var requiredKeys = RequiredFormulaKeys(entity, field);
            var requiredCells = new List<string>();
            for (int i = 0; i < inputKeys.Count; i++)
                if (requiredKeys.Contains(inputKeys[i]))
                    requiredCells.Add(inputs[i]);
            return FormulaCatalog.GuardedArithmetic(body, inputs, requiredCells);
        }

        // Additive operands that are genuinely optional when blank
        // (blank = 0): payments, discounts, deductions, movements…
        // Deliberately an allowlist, not "every +/- operand": a blank
        // meter_start or book_stock is an incomplete row, and treating
        // it as 0 would poison litres/variance and every total over
        // them. Unknown keys stay required (blank-until-complete).
        private static readonly HashSet<string> OptionalAdditiveTokens =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "paid", "payment", "payments", "cash", "discount",
                "advance", "stone", "making", "received", "sold",
                "deduction", "deductions", "tax", "pension",
                "allowance", "allowances", "overtime", "bonus",
                "points", "spent", "parts", "lodging", "food", "other"
            };

        /// <summary>
        /// Which placeholder keys must be present for a formula field to
        /// show a value. The first top-level additive term anchors the
        /// row (all its operands required, so capacity rows stay
        /// blank); a later term that is one bare placeholder is
        /// optional only when its key is a known optional additive
        /// (paid, discount, stone_weight…) and the field is a plain
        /// typed input — computed/snapshot/required fields and every
        /// multiplicative or division operand stay required, as does a
        /// key required by any other occurrence. If nothing would be
        /// required (e.g. "100-{paid}"), every key is required.
        /// TryEvaluateFormula mirrors this exactly.
        /// </summary>
        private static HashSet<string> RequiredFormulaKeys(DbEntity entity,
            DbField field)
        {
            var required = new HashSet<string>(StringComparer.Ordinal);
            if (field == null || string.IsNullOrEmpty(field.Formula))
                return required;
            List<string> terms = AdditiveTerms(field.Formula);
            for (int t = 0; t < terms.Count; t++)
            {
                List<string> keys = PlaceholderKeys(terms[t]);
                if (keys.Count == 0) continue;
                if (t > 0 && keys.Count == 1 && IsBarePlaceholderTerm(terms[t]) &&
                    IsOptionalAdditiveKey(entity, keys[0]))
                    continue; // optional: blank reads as 0
                foreach (string key in keys) required.Add(key);
            }
            if (required.Count == 0)
                foreach (string key in PlaceholderKeys(field.Formula))
                    required.Add(key);
            return required;
        }

        private static bool IsOptionalAdditiveKey(DbEntity entity, string key)
        {
            DbField dependency = entity == null ? null : entity.Field(key);
            // A computed/snapshot cell blank means its own inputs are
            // missing (book_stock, making_total…), never a typed 0;
            // an explicitly required field is the spec author's word.
            if (dependency != null && (dependency.IsComputed ||
                dependency.IsSnapshot || dependency.Required))
                return false;
            if (key == "stock_in" || key == "stock_out") return true;
            foreach (string token in key.Split('_'))
                if (OptionalAdditiveTokens.Contains(token)) return true;
            return false;
        }

        /// <summary>Top-level additive terms: split on binary +/-
        /// outside parentheses. Unary signs stay with their term.</summary>
        private static List<string> AdditiveTerms(string formula)
        {
            var terms = new List<string>();
            int depth = 0, start = 0;
            char prev = '\0'; // last non-space char
            for (int i = 0; i < formula.Length; i++)
            {
                char c = formula[i];
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (depth == 0 && (c == '+' || c == '-') &&
                         (prev == '}' || prev == ')' || char.IsDigit(prev)))
                {
                    terms.Add(formula.Substring(start, i - start));
                    start = i + 1;
                }
                if (!char.IsWhiteSpace(c)) prev = c;
            }
            terms.Add(formula.Substring(start));
            return terms;
        }

        /// <summary>True when a term is one placeholder with only
        /// unary signs/parentheses around it — no * or / scaling it.</summary>
        private static bool IsBarePlaceholderTerm(string term)
        {
            string s = term.Replace(" ", "").Replace("\t", "");
            while (s.Length > 1 &&
                   ((s[0] == '(' && s[s.Length - 1] == ')') ||
                    s[0] == '+' || s[0] == '-'))
                s = s[0] == '(' ? s.Substring(1, s.Length - 2) : s.Substring(1);
            return s.Length > 2 && s[0] == '{' && s[s.Length - 1] == '}' &&
                   PlaceholderKeys(s).Count == 1;
        }

        /// <summary>Distinct {placeholder} keys in first-use order,
        /// scanned manually: exactly the old Regex
        /// \{([a-z][a-z0-9_]*)\} language, no match objects.</summary>
        private static List<string> PlaceholderKeys(string formula)
        {
            var keys = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            ReplacePlaceholders(formula, key =>
            {
                if (seen.Add(key)) keys.Add(key);
                return key;
            });
            return keys;
        }

        /// <summary>Replace each {placeholder} with replace(key);
        /// non-placeholder braces pass through untouched, as Regex did.</summary>
        private static string ReplacePlaceholders(string formula,
            Func<string, string> replace)
        {
            if (string.IsNullOrEmpty(formula)) return formula;
            int brace = formula.IndexOf('{');
            if (brace < 0) return formula;
            var sb = new StringBuilder(formula.Length);
            int i = 0;
            while (i < formula.Length)
            {
                if (formula[i] == '{' && i + 2 < formula.Length &&
                    formula[i + 1] >= 'a' && formula[i + 1] <= 'z')
                {
                    int j = i + 2;
                    while (j < formula.Length &&
                           ((formula[j] >= 'a' && formula[j] <= 'z') ||
                            (formula[j] >= '0' && formula[j] <= '9') ||
                            formula[j] == '_'))
                        j++;
                    if (j < formula.Length && formula[j] == '}')
                    {
                        sb.Append(replace(formula.Substring(i + 1, j - i - 1)));
                        i = j + 1;
                        continue;
                    }
                }
                sb.Append(formula[i]);
                i++;
            }
            return sb.ToString();
        }

        /// <summary>
        /// Derived stock formula: base +/- SUMIFS/COUNTIFS per movement
        /// term, matched on the self key, cancelled/returned movement rows
        /// excluded. Blank until the key (and base) are present; negative
        /// stock stays visible to expose errors (never MAX-hidden).
        /// </summary>
        private static string AggregateFormula(DatabaseSpec spec, DbEntity entity,
            DbField field, int row, int dataEnd)
        {
            string selfColumn = ColumnLetter(entity.FieldIndex(field.AggregateSelfMatchField) + 1);
            string selfCell = "$" + selfColumn + row;
            var body = new StringBuilder();
            string guard = selfCell + "=\"\"";
            if (field.AggregateBaseField != null)
            {
                string baseCell = "$" + ColumnLetter(
                    entity.FieldIndex(field.AggregateBaseField) + 1) + row;
                guard += ",COUNT(" + baseCell + ")=0";
                body.Append(baseCell);
            }
            else body.Append('0');
            foreach (var term in field.AggregateTerms)
            {
                var target = spec.Entity(term.Entity);
                var criteria = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>(
                        ColumnLetter(target.FieldIndex(term.MatchField) + 1), null)
                };
                // Match criteria is a cell reference, not a literal: build
                // the SUMIFS manually instead of FormulaCatalog quoting.
                var args = new StringBuilder();
                // Exact-text criteria: a جنس name containing * or ? must
                // not wildcard-match other items' movements (stock would
                // silently include them; see FormulaCatalog).
                args.Append(FormulaCatalog.Range(target.Sheet, criteria[0].Key,
                    DataStartRow, dataEnd)).Append(',')
                    .Append(FormulaCatalog.ExactTextCriteria(selfCell));
                var exclusionPairs = ResolveExclusions(target, term);
                foreach (var pair in exclusionPairs)
                    foreach (string value in pair.Value)
                        args.Append(',').Append(FormulaCatalog.Range(target.Sheet,
                                ColumnLetter(target.FieldIndex(pair.Key) + 1),
                                DataStartRow, dataEnd))
                            .Append(",\"<>").Append(value.Replace("\"", "\"\"")
                                .Replace("~", "~~").Replace("*", "~*").Replace("?", "~?"))
                            .Append("\"");
                string matchRange = FormulaCatalog.Range(target.Sheet,
                    criteria[0].Key, DataStartRow, dataEnd);
                // A جنس/مشتری name typed longer than 255 characters
                // makes SUMIFS/COUNTIFS return #VALUE! for the whole
                // stock column (criteria-string limit), so long keys
                // take a SUMPRODUCT equality term instead: "=" is
                // wildcard-free, type-sensitive like the expected-value
                // evaluator, and has no length limit. Exclusions keep
                // the same "<>لغو" meaning (blank status still counts
                // as not-cancelled); the comma form ignores text in
                // the value range exactly as SUMIFS does.
                var factors = new StringBuilder("(" + matchRange + "=" +
                    selfCell + ")");
                foreach (var pair in exclusionPairs)
                    foreach (string value in pair.Value)
                        factors.Append("*(").Append(FormulaCatalog.Range(
                                target.Sheet,
                                ColumnLetter(target.FieldIndex(pair.Key) + 1),
                                DataStartRow, dataEnd))
                            .Append("<>").Append(FormulaCatalog.TextLiteral(value))
                            .Append(')');
                // "--" is load-bearing: a lone boolean array passed to
                // SUMPRODUCT is treated as zeroes, not 1/0.
                string longTerm = term.ValueField != null
                    ? "SUMPRODUCT(--" + factors + "," + FormulaCatalog.Range(
                          target.Sheet,
                          ColumnLetter(target.FieldIndex(term.ValueField) + 1),
                          DataStartRow, dataEnd) + ")"
                    : "SUMPRODUCT(--" + factors + ")";
                string termFormula = term.ValueField != null
                    ? "SUMIFS(" + FormulaCatalog.Range(target.Sheet,
                          ColumnLetter(target.FieldIndex(term.ValueField) + 1),
                          DataStartRow, dataEnd) + "," + args + ")"
                    : "COUNTIFS(" + args + ")";
                // A compile-time excluded value whose escaped
                // "<>..." criteria exceeds 255 (weak models send
                // excludeValues uncapped, unlike 80-char choices)
                // breaks SUMIFS for EVERY key, so that term is
                // SUMPRODUCT-only; otherwise branch on the key's
                // escaped criteria length, not its raw length.
                bool exclusionTooLong = exclusionPairs
                    .SelectMany(pair => pair.Value)
                    .Any(v => FormulaCatalog.ExcludedValueTooLong(v));
                body.Append(term.Sign < 0 ? "-" : "+");
                if (exclusionTooLong)
                    body.Append(longTerm);
                else
                    body.Append("IF(")
                        .Append(FormulaCatalog.LongTextCriteriaCondition(selfCell))
                        .Append(',').Append(longTerm).Append(',')
                        .Append(termFormula).Append(')');
            }
            int? decimals = AccountingSemantics.MoneyDecimals(entity, field);
            string core = decimals == null ? body.ToString()
                : "ROUND(" + body + "," + decimals.Value + ")";
            return "=IF(OR(" + guard + "),\"\",IFERROR(" + core + ",\"\"))";
        }


        /// <summary>Aggregate-term exclusions as (field, values) pairs,
        /// deriving whichever half a weak model omitted: excludeField
        /// without values takes that field's cancelled choices; values
        /// without a field take the entity's status field; neither
        /// takes the status field + values. Every OTHER status field
        /// (حالت ثبت حذف‌شده soft-delete) also excludes, exactly as
        /// totals/summary already did — honouring only the first let
        /// soft-deleted movement rows move stock.</summary>
        private static List<KeyValuePair<string, string[]>> ResolveExclusions(
            DbEntity target, AggregateTerm term)
        {
            var pairs = new List<KeyValuePair<string, string[]>>();
            string excludeField = term.ExcludeField;
            string[] excluded = term.ExcludeValues;
            if (excludeField != null && (excluded == null || excluded.Length == 0))
                excluded = AccountingSemantics.ExcludedValuesFor(
                    target.Field(excludeField));
            if (excludeField == null)
            {
                string[] statusValues;
                var status = AccountingSemantics.ExcludedStatusField(
                    target, out statusValues);
                if (status != null)
                {
                    excludeField = status.Key;
                    if (excluded == null || excluded.Length == 0)
                        excluded = statusValues;
                }
            }
            if (excludeField != null && excluded != null && excluded.Length > 0)
            {
                // Excel criteria compare codepoints: an explicit
                // لغو‌شده (ZWNJ) never excludes a لغو شده (space) cell.
                // Map each value to the field's own choice spelling
                // when a folded match exists.
                var choiceField = target.Field(excludeField);
                if (choiceField != null && choiceField.Choices != null)
                    excluded = excluded.Select(v => choiceField.Choices
                        .FirstOrDefault(c =>
                            DatabaseSpecParser.FoldKey(c) ==
                            DatabaseSpecParser.FoldKey(v)) ?? v).ToArray();
                pairs.Add(new KeyValuePair<string, string[]>(
                    excludeField, excluded));
            }
            foreach (var pair in AccountingSemantics.ExcludedStatusFields(target))
                if (pair.Key.Key != excludeField)
                    pairs.Add(new KeyValuePair<string, string[]>(
                        pair.Key.Key, pair.Value));
            return pairs;
        }

        private static IEnumerable<CompiledStage> AggregateStages(
            DatabaseSpec spec, List<DbEntity> ordered, int dataEnd)
        {
            foreach (var entity in ordered)
                for (int c = 0; c < entity.Fields.Count; c++)
                {
                    var field = entity.Fields[c];
                    if (!field.IsAggregate) continue;
                    string column = ColumnLetter(c + 1);
                    string cell = column + DataStartRow;
                    string formula = FormulaFor(spec, entity, field, DataStartRow, dataEnd);
                    var checks = new JArray(new JObject
                    {
                        ["kind"] = "no_errors", ["sheet"] = entity.Sheet,
                        ["address"] = cell
                    });
                    double expected;
                    if (entity.Rows.Count > 0 &&
                        TryEvaluateFormula(spec, entity, field, entity.Rows[0], out expected))
                        checks.Add(new JObject
                        {
                            ["kind"] = "formula", ["sheet"] = entity.Sheet,
                            ["address"] = cell, ["formula"] = formula,
                            ["value"] = expected
                        });
                    yield return new CompiledStage
                    {
                        Id = "db-aggregate-" + entity.Key + "-" + field.Key,
                        Description = spec.IsPersian
                            ? "موجودی محاسبه‌شده ستون «" + field.Label + "» در «" + entity.Sheet + "»"
                            : "Derived stock formula for \"" + field.Label + "\" in \"" + entity.Sheet + "\"",
                        Tool = "insert_formula",
                        Args = new JObject
                        {
                            ["sheet"] = entity.Sheet, ["address"] = cell,
                            ["formula"] = formula
                        },
                        Checks = checks,
                        RevealSheet = entity.Sheet, RevealAddress = cell
                    };
                    yield return new CompiledStage
                    {
                        Id = "db-aggregate-fill-" + entity.Key + "-" + field.Key,
                        Description = spec.IsPersian
                            ? "فرمول خودکار ستون «" + field.Label + "»"
                            : "Auto formula for \"" + field.Label + "\"",
                        Tool = "execute_office_capability",
                        Args = new JObject
                        {
                            ["capability"] = "range.fill_down",
                            ["args"] = new JObject
                            {
                                ["sheet"] = entity.Sheet,
                                ["address"] = column + DataStartRow + ":" + column + dataEnd
                            }
                        },
                        Checks = new JArray(new JObject
                        {
                            ["kind"] = "no_errors", ["sheet"] = entity.Sheet,
                            ["address"] = column + DataStartRow + ":" + column +
                                Math.Min(dataEnd, DataStartRow + Math.Max(1, entity.Rows.Count) - 1)
                        }),
                        RevealSheet = entity.Sheet,
                        RevealAddress = column + DataStartRow + ":" + column + dataEnd
                    };
                }
        }

        /// <summary>Excel key equality for MATCH/SUMIFS: text compares
        /// case-insensitively, numeric keys by value (1 matches 1.0).
        /// The ordinal string compare used before made expected values
        /// diverge from Excel for e.g. "ABC" vs "abc" item names.</summary>
        private static bool KeyEquals(JToken a, JToken b)
        {
            if (a == null || b == null) return false;
            bool aNum = a.Type == JTokenType.Integer || a.Type == JTokenType.Float;
            bool bNum = b.Type == JTokenType.Integer || b.Type == JTokenType.Float;
            if (aNum && bNum)
                return Convert.ToDouble(a, CultureInfo.InvariantCulture) ==
                       Convert.ToDouble(b, CultureInfo.InvariantCulture);
            // MATCH is type-sensitive: numeric 123 never matches text
            // "123" (and vice versa), so the evaluator must not either,
            // or expected values claim a pull Excel leaves blank.
            if (aNum != bNum) return false;
            return string.Equals(a.ToString(), b.ToString(),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Computes a formula field's expected sample value for postconditions.
        /// Resolves chains recursively ({balance}={total}-{paid} where total
        /// is itself a formula) and autoFrom pulls (matched through the
        /// entity's lookup field against the target's sample rows), so chained
        /// money columns get exact formula/value postconditions instead of
        /// none. Returns false when a required input is missing or the result
        /// is non-finite (Excel shows blank via the COUNT/IFERROR guards;
        /// optional additive operands such as blank paid evaluate as 0).
        /// </summary>
        public static bool TryEvaluateFormula(DatabaseSpec spec, DbEntity entity, DbField field,
            JObject sample, out double result)
        {
            return TryEvaluate(spec, entity, field, sample,
                new HashSet<string>(StringComparer.Ordinal), out result);
        }

        private static bool TryEvaluate(DatabaseSpec spec, DbEntity entity, DbField field,
            JObject sample, HashSet<string> visiting, out double result)
        {
            result = 0;
            if (field == null || sample == null) return false;
            string visitKey = entity.Key + "." + field.Key;
            if (!visiting.Add(visitKey)) return false; // cycle: validator rejects; never loop
            try
            {
                if (field.SnapshotFromEntity != null)
                {
                    // نرخ ثابت هر فروش: the stored row value wins; only a
                    // sample row that omitted it defaults to the current
                    // catalogue price (Normalize normally fills it first).
                    var stored = sample[field.Key];
                    if (stored != null && (stored.Type == JTokenType.Integer ||
                                           stored.Type == JTokenType.Float))
                    {
                        result = Convert.ToDouble(stored, CultureInfo.InvariantCulture);
                        return !double.IsNaN(result) && !double.IsInfinity(result);
                    }
                    var target = spec.Entity(field.SnapshotFromEntity);
                    if (target == null) return false;
                    var lookupField = entity.Fields.FirstOrDefault(
                            f => f.Type == "lookup" && f.LookupEntity == target.Key &&
                                 f.LookupField == field.SnapshotFromMatchField)
                        ?? entity.Fields.FirstOrDefault(
                            f => f.Type == "lookup" && f.LookupEntity == target.Key);
                    var keyToken = lookupField == null ? null : sample[lookupField.Key];
                    if (keyToken == null) return false;
                    foreach (var targetRow in target.Rows)
                    {
                        if (!KeyEquals(targetRow[field.SnapshotFromMatchField], keyToken))
                            continue;
                        var value = targetRow[field.SnapshotFromValueField];
                        if (value == null || (value.Type != JTokenType.Integer &&
                                               value.Type != JTokenType.Float)) return false;
                        result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                        return !double.IsNaN(result) && !double.IsInfinity(result);
                    }
                    return false;
                }
                if (field.AutoFromEntity != null)
                {
                    var target = spec.Entity(field.AutoFromEntity);
                    var lookupField = entity.Fields.FirstOrDefault(
                            f => f.Type == "lookup" && f.LookupEntity == target.Key &&
                                 f.LookupField == field.AutoFromMatchField)
                        ?? entity.Fields.FirstOrDefault(
                            f => f.Type == "lookup" && f.LookupEntity == target.Key);
                    var keyToken = lookupField == null ? null : sample[lookupField.Key];
                    if (keyToken == null) return false;
                    foreach (var targetRow in target.Rows)
                    {
                        var match = targetRow[field.AutoFromMatchField];
                        if (!KeyEquals(match, keyToken)) continue;
                        var valueField = target.Field(field.AutoFromValueField);
                        if (valueField != null && valueField.IsComputed)
                            return TryEvaluate(spec, target, valueField, targetRow, visiting, out result);
                        var value = targetRow[field.AutoFromValueField];
                        if (value == null || (value.Type != JTokenType.Integer &&
                                               value.Type != JTokenType.Float)) return false;
                        result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                        return !double.IsNaN(result) && !double.IsInfinity(result);
                    }
                    return false;
                }
                if (field.IsAggregate)
                {
                    var selfToken = sample[field.AggregateSelfMatchField];
                    if (selfToken == null) return false;
                    double total = 0;
                    if (field.AggregateBaseField != null)
                    {
                        var baseToken = sample[field.AggregateBaseField];
                        if (baseToken == null ||
                            (baseToken.Type != JTokenType.Integer &&
                             baseToken.Type != JTokenType.Float)) return false;
                        total = Convert.ToDouble(baseToken, CultureInfo.InvariantCulture);
                    }
                    foreach (var term in field.AggregateTerms)
                    {
                        var target = spec.Entity(term.Entity);
                        if (target == null) return false;
                        var exclusionPairs = ResolveExclusions(target, term);
                        double termSum = 0;
                        foreach (var movement in target.Rows)
                        {
                            var match = movement[term.MatchField];
                            if (!KeyEquals(match, selfToken)) continue;
                            bool excludedRow = false;
                            foreach (var pair in exclusionPairs)
                            {
                                var statusToken = movement[pair.Key];
                                if (statusToken != null && pair.Value.Any(v =>
                                        string.Equals(statusToken.ToString().Trim(), v,
                                            StringComparison.OrdinalIgnoreCase)))
                                { excludedRow = true; break; }
                            }
                            if (excludedRow) continue;
                            if (term.ValueField == null) { termSum += 1; continue; }
                            var valueField = target.Field(term.ValueField);
                            double value;
                            if (valueField != null && (valueField.IsComputed || valueField.IsSnapshot))
                            {
                                if (!TryEvaluate(spec, target, valueField, movement,
                                        visiting, out value)) continue;
                            }
                            else
                            {
                                var token = movement[term.ValueField];
                                if (token == null ||
                                    (token.Type != JTokenType.Integer &&
                                     token.Type != JTokenType.Float)) continue;
                                value = Convert.ToDouble(token, CultureInfo.InvariantCulture);
                            }
                            termSum += value;
                        }
                        total += term.Sign * termSum;
                    }
                    result = AccountingSemantics.RoundMoney(entity, field, total);
                    return !double.IsNaN(result) && !double.IsInfinity(result);
                }
                if (field.Type != "formula" || string.IsNullOrWhiteSpace(field.Formula))
                    return false;
                bool missing = false;
                // Mirror the Excel COUNT guard exactly: only required
                // operands missing means blank; an optional additive
                // operand (blank پرداخت‌شده) evaluates as 0, or totals
                // postconditions would understate what Excel shows.
                var requiredKeys = RequiredFormulaKeys(entity, field);
                // Resolve each distinct placeholder once: a chained formula
                // repeating {b} many times must not re-evaluate b per
                // occurrence (exponential over chained fields).
                var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string key in PlaceholderKeys(field.Formula))
                {
                    var dependency = entity.Field(key);
                    double dependencyValue;
                    if (dependency != null && (dependency.IsComputed || dependency.IsSnapshot))
                    {
                        if (!TryEvaluate(spec, entity, dependency, sample, visiting,
                                out dependencyValue))
                        {
                            if (requiredKeys.Contains(key)) missing = true;
                            resolved[key] = "0";
                        }
                        else resolved[key] = dependencyValue.ToString(
                            "R", CultureInfo.InvariantCulture);
                        continue;
                    }
                    var token = sample[key];
                    if (token == null || (token.Type != JTokenType.Integer &&
                                           token.Type != JTokenType.Float))
                    {
                        if (requiredKeys.Contains(key)) missing = true;
                        resolved[key] = "0";
                    }
                    else resolved[key] = Convert.ToDouble(token, CultureInfo.InvariantCulture)
                        .ToString("R", CultureInfo.InvariantCulture);
                }
                string expression = ReplacePlaceholders(field.Formula,
                    key => resolved[key]);
                if (missing) return false;
                result = AccountingSemantics.RoundMoney(entity, field,
                    new ArithmeticParser(expression).Parse());
                return !double.IsNaN(result) && !double.IsInfinity(result);
            }
            catch { result = 0; return false; }
            finally { visiting.Remove(visitKey); }
        }

        // ---------- format / validation / fill / freeze stages ----------

        private static IEnumerable<CompiledStage> FormatStages(DatabaseSpec spec, DbEntity entity, int dataEnd)
        {
            // One stage per column: number format + design-system alignment,
            // wrap, font and thin grid. Derived columns are marked pale-yellow
            // italic so nobody types over a formula.
            for (int c = 0; c < entity.Fields.Count; c++)
            {
                var field = entity.Fields[c];
                string format = NumberFormatFor(spec, entity, field);
                string column = ColumnLetter(c + 1);
                string address = column + DataStartRow + ":" + column + dataEnd;
                string alignment = DesignSystem.AlignmentFor(field, spec.IsPersian);
                var args = new JObject
                {
                    ["sheet"] = entity.Sheet,
                    ["address"] = address,
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.BodyFontSize,
                    ["fontColor"] = DesignSystem.Ink,
                    ["horizontalAlignment"] = alignment,
                    ["verticalAlignment"] = "center",
                    ["wrapText"] = DesignSystem.WrapFor(field),
                    ["border"] = "thin"
                };
                if (format != null) args["numberFormat"] = format;
                if (field.IsComputed)
                {
                    args["fillColor"] = DesignSystem.DerivedFill;
                    args["italic"] = true;
                }
                var check = new JObject
                {
                    ["kind"] = "format", ["sheet"] = entity.Sheet,
                    ["address"] = column + DataStartRow,
                    ["horizontalAlignment"] = alignment,
                    ["fontSize"] = DesignSystem.BodyFontSize
                };
                if (format != null) check["numberFormat"] = format;
                yield return new CompiledStage
                {
                    Id = "db-format-" + entity.Key + "-" + field.Key, Cosmetic = true,
                    Description = (spec.IsPersian ? "قالب‌بندی ستون «" : "Format column \"") + field.Label +
                                  (spec.IsPersian ? "» در «" : "\" in \"") + entity.Sheet + (spec.IsPersian ? "»" : "\""),
                    Tool = "format_range",
                    Args = args,
                    Checks = new JArray(check),
                    RevealSheet = entity.Sheet,
                    RevealAddress = address
                };
            }
        }

        private static IEnumerable<CompiledStage> ValidationStages(DatabaseSpec spec, DbEntity entity,
            int dataEnd, string listsSheet, List<ListColumn> listColumns,
            Dictionary<string, int> listColumnIndex)
        {
            for (int c = 0; c < entity.Fields.Count; c++)
            {
                var field = entity.Fields[c];
                string source = null;
                if (field.Type == "choice" && field.Choices != null)
                {
                    int listIndex;
                    if (listColumnIndex.TryGetValue(
                            entity.Key + "." + field.Key, out listIndex))
                    {
                        var listColumn = listColumns[listIndex];
                        string column = ColumnLetter(listIndex + 1);
                        source = "=" + SheetRef(listsSheet) + "!$" + column + "$" + DataStartRow +
                                 ":$" + column + "$" + (DataStartRow + listColumn.Values.Count - 1);
                    }
                    else
                    {
                        source = "\"" + string.Join(",", field.Choices.Select(v => v.Replace("\"", "\"\""))) + "\"";
                    }
                }
                else if (field.Type == "lookup")
                {
                    var target = spec.Entity(field.LookupEntity);
                    string column = ColumnLetter(target.FieldIndex(field.LookupField) + 1);
                    source = "=" + SheetRef(target.Sheet) + "!$" + column + "$" + DataStartRow +
                             ":$" + column + "$" + dataEnd;
                }
                if (source == null) continue;

                string ownColumn = ColumnLetter(c + 1);
                string address = ownColumn + DataStartRow + ":" + ownColumn + dataEnd;
                yield return new CompiledStage
                {
                    Id = "db-validate-" + entity.Key + "-" + field.Key,
                    Description = (spec.IsPersian ? "فهرست انتخابی ستون «" : "Drop-down list for \"") + field.Label +
                                  (spec.IsPersian ? "» در «" : "\" in \"") + entity.Sheet + (spec.IsPersian ? "»" : "\""),
                    Tool = "execute_office_capability",
                    Args = new JObject
                    {
                        ["capability"] = "validation.list",
                        ["args"] = new JObject
                        {
                            ["sheet"] = entity.Sheet,
                            ["address"] = address,
                            ["source"] = source
                        }
                    },
                    Checks = new JArray(new JObject
                    {
                        ["kind"] = "no_errors", ["sheet"] = entity.Sheet,
                        ["address"] = ownColumn + DataStartRow + ":" + ownColumn +
                                      Math.Min(dataEnd, DataStartRow + Math.Max(1, entity.Rows.Count) - 1)
                    }),
                    RevealSheet = entity.Sheet,
                    RevealAddress = address
                };
            }
        }

        private static IEnumerable<CompiledStage> FillDownStages(DatabaseSpec spec, DbEntity entity, int dataEnd)
        {
            for (int c = 0; c < entity.Fields.Count; c++)
            {
                var field = entity.Fields[c];
                if (!field.IsComputed || field.IsAggregate) continue;
                string column = ColumnLetter(c + 1);
                string address = column + DataStartRow + ":" + column + dataEnd;
                if (entity.Rows.Count == 0)
                {
                    // No sample row means the create stage wrote no formula
                    // cell for FillDown to copy: sampleData=false (or an
                    // entity without rows) left id/formula/autoFrom columns
                    // blank forever. Seed row 5 first, exactly as
                    // AggregateStages does for derived stock. Dependencies
                    // are safe here: lookup/autoFrom targets are created
                    // earlier by DependencyOrder, formula inputs are local.
                    string cell = column + DataStartRow;
                    yield return new CompiledStage
                    {
                        Id = "db-seed-" + entity.Key + "-" + field.Key,
                        Description = (spec.IsPersian ? "فرمول آغازین ستون «" : "Seed formula for \"") + field.Label +
                                      (spec.IsPersian ? "» در «" : "\" in \"") + entity.Sheet + (spec.IsPersian ? "»" : "\""),
                        Tool = "insert_formula",
                        Args = new JObject
                        {
                            ["sheet"] = entity.Sheet, ["address"] = cell,
                            ["formula"] = FormulaFor(spec, entity, field, DataStartRow, dataEnd)
                        },
                        Checks = new JArray(new JObject
                        {
                            ["kind"] = "no_errors", ["sheet"] = entity.Sheet,
                            ["address"] = cell
                        }),
                        RevealSheet = entity.Sheet, RevealAddress = cell
                    };
                }
                yield return new CompiledStage
                {
                    Id = "db-fill-" + entity.Key + "-" + field.Key,
                    Description = (spec.IsPersian ? "فرمول خودکار ستون «" : "Auto formula for \"") + field.Label +
                                  (spec.IsPersian ? "» در «" : "\" in \"") + entity.Sheet + (spec.IsPersian ? "»" : "\""),
                    Tool = "execute_office_capability",
                    Args = new JObject
                    {
                        ["capability"] = "range.fill_down",
                        ["args"] = new JObject { ["sheet"] = entity.Sheet, ["address"] = address }
                    },
                    Checks = new JArray(new JObject
                    {
                        ["kind"] = "no_errors", ["sheet"] = entity.Sheet,
                        ["address"] = column + DataStartRow + ":" + column +
                                      Math.Min(dataEnd, DataStartRow + Math.Max(1, entity.Rows.Count) - 1)
                    }),
                    RevealSheet = entity.Sheet,
                    RevealAddress = address
                };
            }
        }

        private static CompiledStage FreezeStage(DatabaseSpec spec, DbEntity entity)
        {
            string sheet = entity != null ? entity.Sheet : spec.Summary.Sheet;
            string title = entity != null ? entity.Title : spec.Summary.Title;
            return new CompiledStage
            {
                Id = "db-freeze-" + (entity != null ? entity.Key : "summary"), Cosmetic = true,
                Description = (spec.IsPersian ? "ثابت‌کردن سرستون‌ها در «" : "Freeze headers in \"") + sheet +
                              (spec.IsPersian ? "»" : "\""),
                Tool = "execute_office_capability",
                Args = new JObject
                {
                    ["capability"] = "window.freeze_panes",
                    ["args"] = new JObject { ["sheet"] = sheet, ["address"] = DesignSystem.FreezeAddress(entity != null ? entity.Fields.Count : 2) }
                },
                Checks = new JArray(new JObject
                {
                    ["kind"] = "heading", ["sheet"] = sheet,
                    ["address"] = "A1:" + ColumnLetter(entity != null ? entity.Fields.Count : 2) + "1",
                    ["text"] = title
                }),
                RevealSheet = sheet,
                RevealAddress = DesignSystem.FreezeAddress(entity != null ? entity.Fields.Count : 2)
            };
        }

        // ---------- summary ----------

        /// <summary>SUMIFS criteria excluding cancelled/returned rows.</summary>
        private static List<KeyValuePair<string, string>> ExclusionCriteria(DbEntity entity)
        {
            var criteria = new List<KeyValuePair<string, string>>();
            foreach (var pair in AccountingSemantics.ExcludedStatusFields(entity))
            {
                string column = ColumnLetter(entity.FieldIndex(pair.Key.Key) + 1);
                foreach (string value in pair.Value)
                    criteria.Add(new KeyValuePair<string, string>(
                        column, "<>" + value));
            }
            return criteria;
        }

        /// <summary>Exclusions for a metric that already pins one field to a
        /// criteria value: an explicit "مجموع لغو" sumif must not also carry
        /// status&lt;&gt;لغو (that sums to zero), while other status fields
        /// (soft-delete) still exclude.</summary>
        private static List<KeyValuePair<string, string>> ExclusionCriteriaExcept(
            DbEntity entity, string pinnedFieldKey, string pinnedValue)
        {
            var criteria = new List<KeyValuePair<string, string>>();
            foreach (var pair in AccountingSemantics.ExcludedStatusFields(entity))
            {
                string column = ColumnLetter(entity.FieldIndex(pair.Key.Key) + 1);
                foreach (string value in pair.Value)
                {
                    if (pair.Key.Key == pinnedFieldKey &&
                        DatabaseSpecParser.FoldKey(value) ==
                        DatabaseSpecParser.FoldKey(pinnedValue ?? ""))
                        continue;
                    criteria.Add(new KeyValuePair<string, string>(
                        column, "<>" + value));
                }
            }
            return criteria;
        }


        private static CompiledStage SummaryStage(DatabaseSpec spec, int dataEnd)
        {
            var headers = new JArray(
                spec.IsPersian ? "شاخص" : "Metric",
                spec.IsPersian ? "مقدار" : "Value");
            var rows = new JArray();
            foreach (var metric in spec.Summary.Metrics)
            {
                var entity = spec.Entity(metric.Entity);
                string formula;
                string format = AfghanReference.NumberFormat;
                if (metric.Aggregate == "count")
                {
                    // Count a typed column, never a computed one: COUNTA over
                    // the id/formula column counts every capacity row (the
                    // formula is filled down), reporting e.g. 200 records in
                    // an empty table with no text field. Cancelled/deleted
                    // rows leave the count too (COUNTIFS on "<>" alone would
                    // count blank capacity rows, so the typed column must
                    // also be non-empty: "<>").
                    // !IsComputed matters for text too: an autoFrom text
                    // pull is a filled-down formula returning "" on blank
                    // capacity rows, and COUNTA counts "" — the summary
                    // reported the full capacity as the record count.
                    var textField = entity.Fields.FirstOrDefault(
                            f => f.Type == "text" && !f.IsComputed)
                        ?? entity.Fields.FirstOrDefault(f => !f.IsComputed)
                        ?? entity.Fields[0];
                    string column = ColumnLetter(entity.FieldIndex(textField.Key) + 1);
                    var exclusions = ExclusionCriteria(entity);
                    if (exclusions.Count == 0)
                        formula = FormulaCatalog.Count(entity.Sheet, column, DataStartRow, dataEnd);
                    else
                    {
                        var criteria = new List<KeyValuePair<string, string>>
                        {
                            new KeyValuePair<string, string>(column, "<>")
                        };
                        criteria.AddRange(exclusions);
                        formula = FormulaCatalog.CountIfs(entity.Sheet,
                            DataStartRow, dataEnd, criteria);
                    }
                }
                else if (metric.Aggregate == "countif")
                {
                    // Cancelled/returned rows leave counts too (a count of
                    // افغانی payments included لغو rows while the matching
                    // sum excluded them) — unless the metric explicitly
                    // counts the excluded value itself.
                    string column = ColumnLetter(entity.FieldIndex(metric.Field) + 1);
                    var criteria = new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>(column, metric.Criteria)
                    };
                    criteria.AddRange(ExclusionCriteriaExcept(entity,
                        metric.Field, metric.Criteria));
                    formula = criteria.Count == 1
                        ? FormulaCatalog.CountIf(entity.Sheet, column, DataStartRow, dataEnd, metric.Criteria)
                        : FormulaCatalog.CountIfs(entity.Sheet, DataStartRow, dataEnd, criteria);
                }
                else if (metric.Aggregate == "sumif")
                {
                    var sumField = entity.Field(metric.SumField);
                    string criteriaColumn =
                        ColumnLetter(entity.FieldIndex(metric.Field) + 1);
                    var criteria = new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>(
                            criteriaColumn, metric.Criteria)
                    };
                    criteria.AddRange(ExclusionCriteriaExcept(entity,
                        metric.Field, metric.Criteria));
                    formula = FormulaCatalog.SumIfs(entity.Sheet,
                        ColumnLetter(entity.FieldIndex(metric.SumField) + 1),
                        DataStartRow, dataEnd, criteria);
                    // Summary values inherit the source column's format
                    // (AFN label, grams decimals), not plain integers.
                    format = NumberFormatFor(spec, entity, sumField) ?? format;
                    // A per-currency sumif row knows its currency: wear it.
                    string currencyFormat = DesignSystem.MoneyFormatForCurrency(
                        spec, metric.Criteria);
                    if (currencyFormat != null &&
                        AccountingSemantics.CurrencyField(entity) != null &&
                        metric.Field == AccountingSemantics.CurrencyField(entity).Key)
                        format = currencyFormat;
                }
                else
                {
                    var field = entity.Field(metric.Field);
                    string column = ColumnLetter(entity.FieldIndex(field.Key) + 1);
                    var exclusions = ExclusionCriteria(entity);
                    formula = exclusions.Count == 0
                        ? (metric.Aggregate == "average"
                            ? FormulaCatalogue.AverageGuarded(entity.Sheet, column, DataStartRow, dataEnd)
                            : FormulaCatalog.Sum(entity.Sheet, column, DataStartRow, dataEnd))
                        : (metric.Aggregate == "average"
                            ? FormulaCatalog.AverageIfs(entity.Sheet, column, DataStartRow, dataEnd, exclusions)
                            : FormulaCatalog.SumIfs(entity.Sheet, column, DataStartRow, dataEnd, exclusions));
                    format = NumberFormatFor(spec, entity, field) ?? format;
                }
                rows.Add(new JArray(metric.Label,
                    new JObject { ["formula"] = formula, ["numberFormat"] = format }));
            }
            if (spec.SampleData)
                rows.Add(new JArray(
                    spec.IsPersian ? "یادداشت" : "Note",
                    spec.IsPersian
                        ? "ردیف‌های نمونه را حذف کنید؛ فرمول‌ها و مجموع‌ها خودکار محاسبه می‌شوند."
                        : "Delete the sample rows; formulas and totals recalculate automatically."));

            int tableRows = Math.Max(1, rows.Count);
            return new CompiledStage
            {
                Id = "db-summary",
                Description = spec.IsPersian ? "ساخت شیت گزارش کلی" : "Create summary sheet",
                Tool = "create_data_table",
                Args = TableArgs(spec.Summary.Sheet, spec.Summary.Title, headers, rows,
                    DesignSystem.SheetDesign(spec, "summary", spec.Summary.Title,
                        new List<DbField>
                        {
                            new DbField { Key = "metric", Type = "text", Label = (string)headers[0] },
                            new DbField { Key = "value", Type = "formula", Label = (string)headers[1] }
                        }, HeaderRow + tableRows)),
                Checks = new JArray(
                    HeadingCheck(spec.Summary.Sheet, spec.Summary.Title, "B", tableRows),
                    TableCheck(spec.Summary.Sheet, headers, tableRows, "B"),
                    new JObject
                    {
                        ["kind"] = "no_errors", ["sheet"] = spec.Summary.Sheet,
                        ["address"] = "A" + HeaderRow + ":B" + (HeaderRow + tableRows)
                    }),
                RevealSheet = spec.Summary.Sheet,
                RevealAddress = "A1:B" + (HeaderRow + tableRows)
            };
        }


        // ---------- design finishing stages (DesignSystem) ----------

        private sealed class DesignSheet
        {
            public string Sheet;
            public string Title;
            public string Role; // data | summary | reference
            public List<DbField> Fields;
            public int DataEnd;
            public DbEntity Entity; // null for summary/reference
            public string LastCol { get { return ColumnLetter(Math.Max(1, Fields.Count)); } }
        }

        /// <summary>
        /// Applies the design system with existing whitelisted tools, in
        /// priority tiers. A tier is appended only if the whole tier fits the
        /// MaxCompiledStages (160) plan bound — the old 80 cap silently
        /// dropped every design tier for templates whose base build alone
        /// exceeds 80 stages (fuel_station: 113) — so a huge spec degrades
        /// to header/tab/
        /// print design instead of failing; the full contract always travels
        /// in args["design"]. Tier order: header style, summary values, tab
        /// colours, print orientation, totals rows, title banner, banding,
        /// negative-balance highlighting, summary note.
        /// </summary>
        private static void AppendDesignStages(DatabaseSpec spec, CompiledDatabasePlan plan,
            List<DesignSheet> sheets)
        {
            var tiers = new List<List<CompiledStage>>
            {
                sheets.Select((sh, i) => HeaderDesignStage(spec, sh, i)).ToList(),
                SummaryValueStages(spec, sheets),
            };
            // Totals rows outrank tab/print/banding and split per sheet:
            // one giant totals tier never fit large templates (fuel), so
            // totals silently vanished while cosmetic tiers landed.
            for (int i = 0; i < sheets.Count; i++)
            {
                var totals = TotalsStages(spec, sheets[i], i);
                if (totals.Count > 0) tiers.Add(totals);
            }
            // Tab/print also split per sheet so a large template keeps
            // some of each instead of losing the whole tier.
            for (int i = 0; i < sheets.Count; i++)
            {
                var sh = sheets[i];
                tiers.Add(new List<CompiledStage> { CapabilityStage(spec, sh, "ds-tab-" + i,
                    "worksheet.tab_color",
                    new JObject { ["sheet"] = sh.Sheet, ["color"] = DesignSystem.TabColorFor(sh.Role) },
                    spec.IsPersian ? "رنگ زبانهٔ «" + sh.Sheet + "»" : "Tab colour for \"" + sh.Sheet + "\"",
                    "A1:" + sh.LastCol + "2") });
            }
            for (int i = 0; i < sheets.Count; i++)
            {
                var sh = sheets[i];
                tiers.Add(new List<CompiledStage> { CapabilityStage(spec, sh, "ds-print-" + i,
                    "page.orientation",
                    new JObject { ["sheet"] = sh.Sheet,
                        ["orientation"] = DesignSystem.OrientationFor(sh.Fields) },
                    spec.IsPersian ? "جهت چاپ «" + sh.Sheet + "»" : "Print orientation for \"" + sh.Sheet + "\"",
                    "A1:" + sh.LastCol + HeaderRow) });
            }
            tiers.Add(sheets.Select((sh, i) => TitleDesignStage(spec, sh, i)).ToList());
            tiers.Add(sheets.Select((sh, i) => BandingStage(spec, sh, i)).ToList());
            tiers.Add(sheets.SelectMany((sh, i) => NegativeStages(spec, sh, i)).ToList());
            tiers.Add(SummaryNoteStages(spec, sheets));
            foreach (var tier in tiers)
                if (tier.Count > 0 && plan.Stages.Count + tier.Count <= MaxCompiledStages)
                    plan.Stages.AddRange(tier);
        }

        private static JObject HeadingCheckFor(DesignSheet sh)
        {
            return new JObject
            {
                ["kind"] = "heading", ["sheet"] = sh.Sheet,
                ["address"] = "A1:" + sh.LastCol + "1", ["text"] = sh.Title
            };
        }

        private static CompiledStage CapabilityStage(DatabaseSpec spec, DesignSheet sh, string id,
            string capability, JObject args, string description, string reveal)
        {
            return new CompiledStage
            {
                Id = id, Description = description, Tool = "execute_office_capability", Cosmetic = true,
                Args = new JObject { ["capability"] = capability, ["args"] = args },
                Checks = new JArray(HeadingCheckFor(sh)),
                RevealSheet = sh.Sheet, RevealAddress = reveal
            };
        }

        private static CompiledStage FormatStage(DesignSheet sh, string id, string description,
            string address, JObject style, JObject check)
        {
            style["sheet"] = sh.Sheet;
            style["address"] = address;
            return new CompiledStage
            {
                Id = id, Description = description, Tool = "format_range", Args = style, Cosmetic = true,
                Checks = new JArray(check), RevealSheet = sh.Sheet, RevealAddress = address
            };
        }

        private static CompiledStage HeaderDesignStage(DatabaseSpec spec, DesignSheet sh, int i)
        {
            string address = "A" + HeaderRow + ":" + sh.LastCol + HeaderRow;
            return FormatStage(sh, "ds-hdr-" + i,
                spec.IsPersian ? "طراحی سرستون‌های «" + sh.Sheet + "»"
                               : "Design headers of \"" + sh.Sheet + "\"",
                address,
                new JObject
                {
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.HeaderFontSize, ["bold"] = true,
                    ["fillColor"] = DesignSystem.Accent, ["fontColor"] = DesignSystem.AccentInk,
                    ["horizontalAlignment"] = "center", ["verticalAlignment"] = "center",
                    ["wrapText"] = true, ["border"] = "thin"
                },
                new JObject
                {
                    ["kind"] = "format", ["sheet"] = sh.Sheet, ["address"] = "A" + HeaderRow,
                    ["bold"] = true, ["fontSize"] = DesignSystem.HeaderFontSize,
                    ["horizontalAlignment"] = "center", ["wrapText"] = true
                });
        }

        private static CompiledStage TitleDesignStage(DatabaseSpec spec, DesignSheet sh, int i)
        {
            string address = "A1:" + sh.LastCol + "1";
            return FormatStage(sh, "ds-title-" + i,
                spec.IsPersian ? "طراحی عنوان «" + sh.Sheet + "»"
                               : "Design title of \"" + sh.Sheet + "\"",
                address,
                new JObject
                {
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.TitleFontSize, ["bold"] = true,
                    ["fillColor"] = DesignSystem.AccentTint, ["fontColor"] = DesignSystem.Accent,
                    ["horizontalAlignment"] = "center", ["verticalAlignment"] = "center",
                    ["border"] = "thin"
                },
                new JObject
                {
                    ["kind"] = "format", ["sheet"] = sh.Sheet, ["address"] = "A1",
                    ["bold"] = true, ["fontSize"] = DesignSystem.TitleFontSize,
                    ["horizontalAlignment"] = "center"
                });
        }

        private static List<CompiledStage> SummaryValueStages(DatabaseSpec spec,
            List<DesignSheet> sheets)
        {
            var stages = new List<CompiledStage>();
            var sh = sheets.FirstOrDefault(x => x.Role == "summary");
            if (sh == null || spec.Summary == null) return stages;
            int lastMetric = HeaderRow + spec.Summary.Metrics.Count;
            string address = "B" + DataStartRow + ":B" + lastMetric;
            stages.Add(FormatStage(sh, "ds-summary-value",
                spec.IsPersian ? "برجسته‌کردن مقدارهای گزارش" : "Highlight summary values",
                address,
                new JObject
                {
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.BodyFontSize, ["bold"] = true,
                    ["fillColor"] = DesignSystem.AccentTint, ["fontColor"] = DesignSystem.Ink,
                    ["horizontalAlignment"] = "right", ["verticalAlignment"] = "center",
                    ["border"] = "thin"
                },
                new JObject
                {
                    ["kind"] = "format", ["sheet"] = sh.Sheet, ["address"] = "B" + DataStartRow,
                    ["bold"] = true, ["horizontalAlignment"] = "right"
                }));
            // Metric labels follow reading direction.
            string labels = "A" + DataStartRow + ":A" + lastMetric;
            stages.Add(FormatStage(sh, "ds-summary-label",
                spec.IsPersian ? "تراز عنوان‌های گزارش" : "Align summary labels",
                labels,
                new JObject
                {
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.BodyFontSize, ["fontColor"] = DesignSystem.Ink,
                    ["horizontalAlignment"] = DesignSystem.StartAlignment(spec.IsPersian),
                    ["verticalAlignment"] = "center", ["border"] = "thin"
                },
                new JObject
                {
                    ["kind"] = "format", ["sheet"] = sh.Sheet, ["address"] = "A" + DataStartRow,
                    ["horizontalAlignment"] = DesignSystem.StartAlignment(spec.IsPersian)
                }));
            return stages;
        }

        private static List<CompiledStage> SummaryNoteStages(DatabaseSpec spec,
            List<DesignSheet> sheets)
        {
            var stages = new List<CompiledStage>();
            var sh = sheets.FirstOrDefault(x => x.Role == "summary");
            if (sh == null || spec.Summary == null || !spec.SampleData) return stages;
            int noteRow = HeaderRow + spec.Summary.Metrics.Count + 1;
            string address = "A" + noteRow + ":B" + noteRow;
            stages.Add(FormatStage(sh, "ds-summary-note",
                spec.IsPersian ? "طراحی یادداشت گزارش" : "Design summary note",
                address,
                new JObject
                {
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.SmallFontSize, ["italic"] = true,
                    ["fontColor"] = DesignSystem.Muted,
                    ["horizontalAlignment"] = DesignSystem.StartAlignment(spec.IsPersian),
                    ["verticalAlignment"] = "center", ["wrapText"] = true
                },
                new JObject
                {
                    ["kind"] = "format", ["sheet"] = sh.Sheet, ["address"] = "A" + noteRow,
                    ["italic"] = true, ["fontSize"] = DesignSystem.SmallFontSize
                }));
            return stages;
        }

        /// <summary>
        /// Totals row below the capacity area (separator row, then totals):
        /// label + live SUM per total field + bold tinted style. Skipped when
        /// the expected sample total cannot be computed in code (the design
        /// object still carries the row for the builder hook).
        /// </summary>
        private static List<CompiledStage> TotalsStages(DatabaseSpec spec, DesignSheet sh, int i)
        {
            var stages = new List<CompiledStage>();
            if (sh.Entity == null) return stages;
            var entity = sh.Entity;
            // id is a filled-down sequence (1..capacity): summing it
            // totals the capacity, and its expected value is 0, so a
            // correct build failed its own totals postcondition.
            var totalFields = entity.Fields.Where(
                f => f.Total && f.IsNumeric && f.Type != "id" && f.Key != "id").ToList();
            if (totalFields.Count == 0) return stages;

            // Accounting semantics: cancelled/returned rows never enter a
            // total; mixed-currency money gets one totals row per currency
            // (never افغانی+دالر in one SUM). Non-money totals ride the
            // first row only.
            var currency = AccountingSemantics.CurrencyField(entity);
            bool splitCurrency = currency != null &&
                                 totalFields.Any(f => AccountingSemantics.IsMoneyLike(entity, f));
            var rowSpecs = new List<KeyValuePair<string, string>>(); // label -> currency or null
            if (!splitCurrency)
                rowSpecs.Add(new KeyValuePair<string, string>(
                    spec.IsPersian ? "مجموع" : "Total", null));
            else
                foreach (string choice in currency.Choices)
                    rowSpecs.Add(new KeyValuePair<string, string>(
                        (spec.IsPersian ? "مجموع " : "Total ") + choice, choice));

            // Expected sample values per (row, field); null = skip totals
            // entirely (uncomputable typed sample, previous behaviour).
            var expected = new Dictionary<string, double>();
            for (int r = 0; r < rowSpecs.Count; r++)
                foreach (var field in totalFields)
                {
                    bool money = AccountingSemantics.IsMoneyLike(entity, field);
                    if (splitCurrency && !money && r > 0) continue;
                    double sum = 0;
                    foreach (var row in entity.Rows)
                    {
                        if (AccountingSemantics.IsExcludedRow(entity, row)) continue;
                        if (splitCurrency && money)
                        {
                            var token = row[currency.Key];
                            if (token == null || !string.Equals(token.ToString(),
                                    rowSpecs[r].Value, StringComparison.OrdinalIgnoreCase))
                                continue;
                        }
                        if (field.IsComputed)
                        {
                            double v;
                            if (TryEvaluateFormula(spec, entity, field, row, out v)) sum += v;
                        }
                        else
                        {
                            var token = row[field.Key];
                            if (token == null || token.Type == JTokenType.Null) continue;
                            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                                return stages;
                            sum += Convert.ToDouble(token, CultureInfo.InvariantCulture);
                        }
                    }
                    expected[r + ":" + field.Key] = sum;
                }

            var labelField = entity.Fields.FirstOrDefault(f => !totalFields.Contains(f));
            for (int r = 0; r < rowSpecs.Count; r++)
            {
                int totalsRow = sh.DataEnd + 2 + r;
                string suffix = rowSpecs.Count > 1 ? "-" + r : "";
                if (labelField != null)
                {
                    string cell = ColumnLetter(entity.FieldIndex(labelField.Key) + 1) + totalsRow;
                    stages.Add(new CompiledStage
                    {
                        Id = "ds-totals-label-" + i + suffix,
                        Description = spec.IsPersian ? "ردیف مجموع «" + sh.Sheet + "»"
                                                     : "Totals row of \"" + sh.Sheet + "\"",
                        Tool = "write_to_cell",
                        Args = new JObject { ["sheet"] = sh.Sheet, ["address"] = cell, ["value"] = rowSpecs[r].Key },
                        Checks = new JArray(new JObject
                        {
                            ["kind"] = "cell_value", ["sheet"] = sh.Sheet,
                            ["address"] = cell, ["value"] = rowSpecs[r].Key
                        }),
                        RevealSheet = sh.Sheet, RevealAddress = cell
                    });
                }
                foreach (var field in totalFields)
                {
                    double want;
                    if (!expected.TryGetValue(r + ":" + field.Key, out want)) continue;
                    string col = ColumnLetter(entity.FieldIndex(field.Key) + 1);
                    string cell = col + totalsRow;
                    var criteria = ExclusionCriteria(entity);
                    if (splitCurrency && AccountingSemantics.IsMoneyLike(entity, field))
                        criteria.Add(new KeyValuePair<string, string>(
                            ColumnLetter(entity.FieldIndex(currency.Key) + 1),
                            rowSpecs[r].Value));
                    string formula = criteria.Count == 0
                        ? "=SUM(" + col + DataStartRow + ":" + col + sh.DataEnd + ")"
                        // Own-sheet totals must not carry a sheet qualifier:
                        // Excel normalizes it away in Range.Formula read-back,
                        // so the exact-formula postcondition could never pass.
                        : FormulaCatalog.SumIfsLocal(col, DataStartRow, sh.DataEnd, criteria);
                    stages.Add(new CompiledStage
                    {
                        Id = "ds-totals-" + i + "-" + field.Key + suffix,
                        Description = (spec.IsPersian ? "مجموع «" : "Total of \"") + field.Label +
                                      (spec.IsPersian ? "»" : "\""),
                        Tool = "insert_formula",
                        Args = new JObject { ["sheet"] = sh.Sheet, ["address"] = cell, ["formula"] = formula },
                        Checks = new JArray(new JObject
                        {
                            ["kind"] = "formula", ["sheet"] = sh.Sheet, ["address"] = cell,
                            ["formula"] = formula, ["value"] = want
                        }),
                        RevealSheet = sh.Sheet, RevealAddress = cell
                    });
                }
                string address = "A" + totalsRow + ":" + sh.LastCol + totalsRow;
                var style = new JObject
                {
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.BodyFontSize, ["bold"] = true,
                    ["fillColor"] = DesignSystem.AccentTint, ["fontColor"] = DesignSystem.Ink,
                    ["horizontalAlignment"] = "right", ["verticalAlignment"] = "center",
                    ["border"] = "thin"
                };
                var formats = totalFields.Select(f => NumberFormatFor(spec, entity, f)).Distinct().ToList();
                // Split-currency totals row: its money cells wear that
                // row's currency, not the generic mixed format.
                if (splitCurrency && rowSpecs[r].Value != null &&
                    totalFields.All(f => AccountingSemantics.IsMoneyLike(entity, f)))
                {
                    string rowFormat = DesignSystem.MoneyFormatForCurrency(
                        spec, rowSpecs[r].Value);
                    if (rowFormat != null) formats = new List<string> { rowFormat };
                }
                if (formats.Count == 1 && formats[0] != null) style["numberFormat"] = formats[0];
                stages.Add(FormatStage(sh, "ds-totals-style-" + i + suffix,
                    spec.IsPersian ? "طراحی ردیف مجموع «" + sh.Sheet + "»"
                                   : "Design totals row of \"" + sh.Sheet + "\"",
                    address, style,
                    new JObject
                    {
                        ["kind"] = "format", ["sheet"] = sh.Sheet,
                        ["address"] = ColumnLetter(entity.FieldIndex(totalFields[0].Key) + 1) + totalsRow,
                        ["bold"] = true, ["horizontalAlignment"] = "right"
                    }));
            }
            return stages;
        }

        private static CompiledStage BandingStage(DatabaseSpec spec, DesignSheet sh, int i)
        {
            // Conditional banding extends past the native table (capacity rows)
            // and follows rows when the user inserts/deletes.
            string address = "A" + DataStartRow + ":" + sh.LastCol + sh.DataEnd;
            var stage = CapabilityStage(spec, sh, "ds-band-" + i, "conditional.formula",
                new JObject
                {
                    ["sheet"] = sh.Sheet, ["address"] = address,
                    ["formula"] = "=ROW()/2=ROUND(ROW()/2,0)", ["fillColor"] = DesignSystem.BandFill
                },
                spec.IsPersian ? "ردیف‌های یکی‌درمیان «" + sh.Sheet + "»"
                               : "Banded rows of \"" + sh.Sheet + "\"",
                address);
            stage.Checks = new JArray(new JObject
            {
                ["kind"] = "no_errors", ["sheet"] = sh.Sheet,
                ["address"] = "A" + HeaderRow + ":" + sh.LastCol +
                              Math.Min(sh.DataEnd, DataStartRow + 1)
            });
            return stage;
        }

        private static List<CompiledStage> NegativeStages(DatabaseSpec spec, DesignSheet sh, int i)
        {
            // Negative computed balances (overpaid / owing) get the danger tint;
            // the red-parentheses number format carries the same signal in print.
            var stages = new List<CompiledStage>();
            if (sh.Entity == null) return stages;
            for (int c = 0; c < sh.Fields.Count; c++)
            {
                var field = sh.Fields[c];
                if (field.Type != "formula") continue;
                string col = ColumnLetter(c + 1);
                string address = col + DataStartRow + ":" + col + sh.DataEnd;
                var stage = CapabilityStage(spec, sh, "ds-neg-" + i + "-" + field.Key,
                    "conditional.cell_value",
                    new JObject
                    {
                        ["sheet"] = sh.Sheet, ["address"] = address,
                        ["operator"] = "lessThan", ["minOrValue"] = "0",
                        ["fillColor"] = DesignSystem.DangerFill
                    },
                    (spec.IsPersian ? "برجسته‌کردن باقی منفی «" : "Highlight negative \"") +
                        field.Label + (spec.IsPersian ? "»" : "\""),
                    address);
                stage.Checks = new JArray(new JObject
                {
                    ["kind"] = "no_errors", ["sheet"] = sh.Sheet,
                    ["address"] = col + DataStartRow + ":" + col +
                                  Math.Min(sh.DataEnd, DataStartRow + 1)
                });
                stages.Add(stage);
            }
            return stages;
        }

        // ---------- helpers ----------

        private static JObject TableArgs(string sheet, string title, JArray headers, JArray rows,
            JObject design)
        {
            return new JObject
            {
                ["sheet"] = sheet,
                ["uniqueName"] = false,
                ["title"] = title,
                ["startRow"] = HeaderRow,
                ["headers"] = headers,
                ["rows"] = rows,
                // Deterministic design contract (DesignSystem): palette,
                // alignment, widths, RTL, print, action map. The table
                // builder consumes it; finishing stages apply the rest.
                ["design"] = design
            };
        }

        private static JObject HeadingCheck(string sheet, string title, string lastCol, int tableRows)
        {
            return new JObject
            {
                ["kind"] = "heading", ["sheet"] = sheet,
                ["address"] = "A1:" + lastCol + "1",
                ["text"] = title,
                ["aboveTable"] = "A" + HeaderRow + ":" + lastCol + (HeaderRow + tableRows)
            };
        }

        private static JObject TableCheck(string sheet, JArray headers, int tableRows, string lastCol)
        {
            return new JObject
            {
                ["kind"] = "table", ["sheet"] = sheet,
                ["address"] = "A" + HeaderRow + ":" + lastCol + (HeaderRow + tableRows),
                ["headers"] = headers.DeepClone(),
                ["rows"] = tableRows
            };
        }

        public static string NumberFormatFor(DatabaseSpec spec, DbField field)
        {
            return DesignSystem.NumberFormatFor(spec, field);
        }

        public static string NumberFormatFor(DatabaseSpec spec, DbEntity entity, DbField field)
        {
            return DesignSystem.NumberFormatFor(spec,
                entity != null ? entity.Fields : null, field);
        }

        public static string ColumnLetter(int column)
        {
            var sb = new StringBuilder();
            while (column > 0)
            {
                int remainder = (column - 1) % 26;
                sb.Insert(0, (char)('A' + remainder));
                column = (column - 1) / 26;
            }
            return sb.ToString();
        }

        public static string SheetRef(string sheet)
        {
            return "'" + sheet.Replace("'", "''") + "'";
        }

        /// <summary>Human preview shown once before the whole build is confirmed.</summary>
        public static string PreviewText(DatabaseSpec spec, CompiledDatabasePlan plan)
        {
            var sb = new StringBuilder();
            sb.AppendLine(spec.Title);
            foreach (var entity in DatabaseSpecParser.DependencyOrder(spec))
            {
                sb.AppendLine("• " + entity.Sheet + ": " +
                              string.Join("، ", entity.Fields.Select(f => f.Label)));
            }
            if (spec.Summary != null && spec.Summary.Metrics.Count > 0)
                sb.AppendLine("• " + spec.Summary.Sheet + ": " +
                              string.Join("، ", spec.Summary.Metrics.Select(m => m.Label)));
            sb.AppendLine(spec.IsPersian
                ? "شیت‌های جدید ساخته می‌شوند؛ داده‌های موجود دست‌نخورده می‌مانند. ردیف‌های نمونه مشخص‌اند و فرمول‌ها خودکارند."
                : "New sheets only; existing data is untouched. Sample rows are marked and formulas are automatic.");
            // Exact preview-diff: every sheet/range/formula that will change,
            // computed from the compiled plan before the user confirms.
            sb.Append(BuildPreviewDiff.Build(spec, plan).ToText(spec.IsPersian));
            return sb.ToString();
        }

        /// <summary>Tiny arithmetic evaluator for expected sample values (no eval of model text beyond + - * / ()).</summary>
        private sealed class ArithmeticParser
        {
            private readonly string _text;
            private int _pos;
            private int _depth;
            public ArithmeticParser(string text) { _text = text; }

            public double Parse()
            {
                double value = Expression();
                Skip();
                if (_pos != _text.Length) throw new FormatException("trailing characters");
                return value;
            }

            private void Skip() { while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++; }
            private bool Eat(char c) { Skip(); if (_pos < _text.Length && _text[_pos] == c) { _pos++; return true; } return false; }

            private double Expression()
            {
                double value = Term();
                while (true)
                {
                    if (Eat('+')) value += Term();
                    else if (Eat('-')) value -= Term();
                    else return value;
                }
            }

            private double Term()
            {
                double value = Factor();
                while (true)
                {
                    if (Eat('*')) value *= Factor();
                    else if (Eat('/')) value /= Factor();
                    else return value;
                }
            }

            private double Factor()
            {
                // Spec validation caps nesting, but never let a programmatic
                // spec overflow the stack inside Office: depth is bounded
                // and excess is a FormatException the caller already handles.
                if (++_depth > 64) throw new FormatException("expression nested too deep");
                try
                {
                    if (Eat('-')) return -Factor();
                    if (Eat('+')) return Factor();
                    if (Eat('('))
                    {
                        double value = Expression();
                        if (!Eat(')')) throw new FormatException("missing )");
                        return value;
                    }
                    return Number();
                }
                finally { _depth--; }
            }

            private double Number()
            {
                Skip();
                int start = _pos;
                while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '.')) _pos++;
                if (start == _pos) throw new FormatException("number expected");
                // Resolved dependency values are formatted "R", which uses
                // exponent form outside ~1e-4..1e15 ("1E+15"): without this
                // a chained formula's expected value silently failed to
                // evaluate and its totals check compared against 0.
                if (_pos < _text.Length && (_text[_pos] == 'E' || _text[_pos] == 'e'))
                {
                    int exp = _pos + 1;
                    if (exp < _text.Length && (_text[exp] == '+' || _text[exp] == '-')) exp++;
                    int expStart = exp;
                    while (exp < _text.Length && char.IsDigit(_text[exp])) exp++;
                    if (exp > expStart) _pos = exp;
                }
                return double.Parse(_text.Substring(start, _pos - start), CultureInfo.InvariantCulture);
            }
        }
    }
}
