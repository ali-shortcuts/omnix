using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>Every formula shape OMNIX generates (see FormulaCatalog).</summary>
    public enum FormulaKind
    {
        Sum,
        Average,
        Count,
        CountIf,
        SumIf,
        Lookup,
        Balance,
        Product,
        Arithmetic,
        SequenceId
    }

    /// <summary>
    /// Deterministic, short fa/en explanations for the formulas OMNIX itself
    /// generates — derived from the spec (field labels, ranges, criteria),
    /// never written by the model. Wired into build citations/reports so the
    /// user sees what each total/column does and where it reads from.
    /// Pure logic, unit-tested.
    /// </summary>
    public static class FormulaExplainer
    {
        /// <summary>
        /// One short sentence. <paramref name="rangeCitation"/> is an already
        /// formatted citation such as «شاگردان» F5:F204 (see CellCitation).
        /// </summary>
        public static string Explain(FormulaKind kind, bool persian, string fieldLabel,
            string rangeCitation, string criteria = null, string secondLabel = null)
        {
            string label = Quote(fieldLabel, persian);
            string second = Quote(secondLabel, persian);
            // A missing range/criteria/operand must not print as
            // "in ." or an empty quote pair: omit the clause (or,
            // for a two-operand shape, the whole sentence).
            string range = CellCitation.SafeDisplayText(rangeCitation, true);
            bool hasRange = range.Length > 0;
            string crit = Quote(criteria, persian);
            switch (kind)
            {
                case FormulaKind.Sum:
                    return persian
                        ? "مجموع " + label + (hasRange ? " در " + range : "") +
                          " را حساب می‌کند."
                        : "Adds up " + label + (hasRange ? " in " + range : "") + ".";
                case FormulaKind.Average:
                    return persian
                        ? "میانگین " + label + (hasRange ? " در " + range : "") +
                          " را حساب می‌کند."
                        : "Averages " + label + (hasRange ? " in " + range : "") + ".";
                case FormulaKind.Count:
                    return persian
                        ? (hasRange ? "تعداد ردیف‌های " + range + " را می‌شمارد."
                                    : "تعداد ردیف‌ها را می‌شمارد.")
                        : (hasRange ? "Counts the rows in " + range + "."
                                    : "Counts the rows.");
                case FormulaKind.CountIf:
                    if (crit.Length == 0)
                        return persian
                            ? "ردیف‌های " + label + " را می‌شمارد" +
                              (hasRange ? " (" + range + ")" : "") + "."
                            : "Counts rows by " + label +
                              (hasRange ? " (" + range + ")" : "") + ".";
                    return persian
                        ? "ردیف‌هایی را می‌شمارد که " + label + " آن‌ها " + crit +
                          " است" + (hasRange ? " (" + range + ")" : "") + "."
                        : "Counts rows where " + label + " is " + crit +
                          (hasRange ? " (" + range + ")" : "") + ".";
                case FormulaKind.SumIf:
                    if (second.Length == 0) return "";
                    if (crit.Length == 0)
                        return persian
                            ? "مجموع " + second + " را برای ردیف‌های " + label +
                              " حساب می‌کند" +
                              (hasRange ? " (" + range + ")" : "") + "."
                            : "Adds up " + second + " for rows by " + label +
                              (hasRange ? " (" + range + ")" : "") + ".";
                    return persian
                        ? "مجموع " + second + " را فقط برای ردیف‌هایی حساب می‌کند که " + label +
                          " آن‌ها " + crit + " است" +
                          (hasRange ? " (" + range + ")" : "") + "."
                        : "Adds up " + second + " only for rows where " + label +
                          " is " + crit +
                          (hasRange ? " (" + range + ")" : "") + ".";
                case FormulaKind.Lookup:
                    return persian
                        ? label + " را خودکار" +
                          (hasRange ? " از " + range : "") +
                          " پیدا می‌کند؛ اگر پیدا نشد خالی می‌ماند."
                        : "Looks up " + label + " automatically" +
                          (hasRange ? " from " + range : "") +
                          "; stays blank if not found.";
                case FormulaKind.Balance:
                    if (label.Length == 0 || second.Length == 0) return "";
                    return persian
                        ? label + " منهای " + second + " است؛ تا هر دو وارد نشوند خالی می‌ماند."
                        : label + " minus " + second + "; blank until both are entered.";
                case FormulaKind.Product:
                    if (label.Length == 0 || second.Length == 0) return "";
                    return persian
                        ? label + " ضربدر " + second + " است؛ تا هر دو وارد نشوند خالی می‌ماند."
                        : label + " times " + second + "; blank until both are entered.";
                case FormulaKind.Arithmetic:
                    if (label.Length == 0)
                        return persian
                            ? "خودکار حساب می‌شود؛ تا همه ورودی‌ها وارد نشوند خالی می‌ماند."
                            : "Calculated automatically; blank until every input is entered.";
                    return persian
                        ? "از روی " + label + " خودکار حساب می‌شود؛ تا همه ورودی‌ها وارد نشوند خالی می‌ماند."
                        : "Calculated automatically from " + label +
                          "; blank until every input is entered.";
                case FormulaKind.SequenceId:
                    return persian
                        ? "شماره خودکار هر ردیف است (۱، ۲، ۳…)."
                        : "Automatic row number (1, 2, 3…).";
                default:
                    return "";
            }
        }

        /// <summary>Explanation for a computed column, or null for plain fields.</summary>
        public static string ForField(DatabaseSpec spec, DbEntity entity, DbField field)
        {
            if (spec == null || entity == null || field == null || !field.IsComputed) return null;
            bool fa = spec.IsPersian;
            int dataEnd = DatabaseCompiler.DataEndFor(spec);

            if (field.Type == "id")
                return Explain(FormulaKind.SequenceId, fa, field.Label, null);

            if (field.AutoFromEntity != null)
            {
                var target = spec.Entity(field.AutoFromEntity);
                if (target == null) return null;
                int valueIndex = target.FieldIndex(field.AutoFromValueField);
                // FieldIndex -1 + 1 = ColumnLetter(0), which throws:
                // a dangling autoFrom killed the whole citation
                // report instead of omitting one explanation.
                if (valueIndex < 0) return null;
                string valueColumn = DatabaseCompiler.ColumnLetter(
                    valueIndex + 1);
                string range = CellCitation.FormatSheetRange(target.Sheet,
                    valueColumn + DatabaseCompiler.DataStartRow + ":" + valueColumn + dataEnd, fa);
                var valueField = target.Field(field.AutoFromValueField);
                return Explain(FormulaKind.Lookup, fa,
                    valueField != null ? valueField.Label : field.Label, range);
            }

            // Formula field: recognise the two common shapes, else generic.
            var placeholders = Regex.Matches(field.Formula ?? "",
                    @"\{([a-z][a-z0-9_]*)\}")
                .Cast<Match>().Select(m => m.Groups[1].Value).ToList();
            var keys = placeholders.Distinct().ToList();
            string LabelOf(string key)
            {
                var f = entity.Field(key);
                return f != null ? f.Label : key;
            }
            string compact = Regex.Replace(field.Formula ?? "", @"\s+", "");
            // Placeholder count, not distinct keys: {a}-{a} is a
            // balance of a column with itself, not generic inputs.
            if (placeholders.Count == 2 &&
                compact == "{" + placeholders[0] + "}-{" + placeholders[1] + "}")
                return Explain(FormulaKind.Balance, fa,
                    LabelOf(placeholders[0]), null, null,
                    LabelOf(placeholders[1]));
            if (placeholders.Count == 2 &&
                compact == "{" + placeholders[0] + "}*{" + placeholders[1] + "}")
                return Explain(FormulaKind.Product, fa,
                    LabelOf(placeholders[0]), null, null,
                    LabelOf(placeholders[1]));
            if (keys.Count == 0)
                return Explain(FormulaKind.Arithmetic, fa, null, null);
            string inputs = string.Join(fa ? " و " : " and ",
                keys.Select(k => Quote(LabelOf(k), fa)));
            return Explain(FormulaKind.Arithmetic, fa, inputs, null);
        }

        /// <summary>Explanation for a summary metric, citing its source range.</summary>
        public static string ForMetric(DatabaseSpec spec, DbMetric metric)
        {
            if (spec == null || metric == null) return null;
            var entity = spec.Entity(metric.Entity ?? "");
            if (entity == null) return null;
            bool fa = spec.IsPersian;
            int dataEnd = DatabaseCompiler.DataEndFor(spec);

            string RangeOf(string fieldKey)
            {
                var f = entity.Field(fieldKey ?? "");
                if (f == null) return CellCitation.FormatSheetRange(entity.Sheet, null, fa);
                string column = DatabaseCompiler.ColumnLetter(entity.FieldIndex(f.Key) + 1);
                return CellCitation.FormatSheetRange(entity.Sheet,
                    column + DatabaseCompiler.DataStartRow + ":" + column + dataEnd, fa);
            }
            string LabelOf(string fieldKey)
            {
                var f = entity.Field(fieldKey ?? "");
                return f != null ? f.Label : fieldKey;
            }

            switch ((metric.Aggregate ?? "").Trim().ToLowerInvariant())
            {
                case "sum":
                    return Explain(FormulaKind.Sum, fa, LabelOf(metric.Field), RangeOf(metric.Field));
                case "average":
                    return Explain(FormulaKind.Average, fa, LabelOf(metric.Field), RangeOf(metric.Field));
                case "countif":
                    return Explain(FormulaKind.CountIf, fa, LabelOf(metric.Field),
                        RangeOf(metric.Field), metric.Criteria);
                case "sumif":
                    return Explain(FormulaKind.SumIf, fa, LabelOf(metric.Field),
                        RangeOf(metric.Field), metric.Criteria, LabelOf(metric.SumField));
                default: // count: compiler counts a row when ANY typed
                         // (non-computed) field is non-blank
                    var typed = entity.Fields.Where(f => !f.IsComputed).ToList();
                    if (typed.Count == 0) typed = entity.Fields.Take(1).ToList();
                    return Explain(FormulaKind.Count, fa, null,
                        typed.Count > 0
                            ? string.Join(", ", typed.Select(f => RangeOf(f.Key)).ToArray())
                            : CellCitation.FormatSheetRange(entity.Sheet, null, fa));
            }
        }

        private static string Quote(string label, bool persian)
        {
            if (string.IsNullOrWhiteSpace(label)) return "";
            string open = persian ? "«" : "\"";
            string close = persian ? "»" : "\"";
            // Already-quoted input (joined arithmetic inputs) stays
            // as is only when every part is one clean quoted span;
            // "«Fee» forged «x»" nested quotes and forged a second
            // label/range inside the explanation.
            string joiner = persian ? " و " : " and ";
            string[] parts = label.Split(
                new[] { joiner }, StringSplitOptions.None);
            if (parts.All(part =>
            {
                string trimmed = part.Trim();
                return trimmed.Length >= 2 &&
                    trimmed.StartsWith(open) && trimmed.EndsWith(close) &&
                    CellCitation.SafeDisplayText(
                        trimmed.Substring(1, trimmed.Length - 2),
                        false) ==
                        trimmed.Substring(1, trimmed.Length - 2);
            }))
                return string.Join(joiner,
                    parts.Select(part => part.Trim()));
            string safe = CellCitation.SafeDisplayText(label, false);
            return safe.Length == 0 ? "" : open + safe + close;
        }
    }
}
