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
            switch (kind)
            {
                case FormulaKind.Sum:
                    return persian
                        ? "مجموع " + label + " در " + rangeCitation + " را حساب می‌کند."
                        : "Adds up " + label + " in " + rangeCitation + ".";
                case FormulaKind.Average:
                    return persian
                        ? "میانگین " + label + " در " + rangeCitation + " را حساب می‌کند."
                        : "Averages " + label + " in " + rangeCitation + ".";
                case FormulaKind.Count:
                    return persian
                        ? "تعداد ردیف‌های " + rangeCitation + " را می‌شمارد."
                        : "Counts the rows in " + rangeCitation + ".";
                case FormulaKind.CountIf:
                    return persian
                        ? "ردیف‌هایی را می‌شمارد که " + label + " آن‌ها «" + criteria + "» است (" + rangeCitation + ")."
                        : "Counts rows where " + label + " is \"" + criteria + "\" (" + rangeCitation + ").";
                case FormulaKind.SumIf:
                    return persian
                        ? "مجموع " + second + " را فقط برای ردیف‌هایی حساب می‌کند که " + label +
                          " آن‌ها «" + criteria + "» است (" + rangeCitation + ")."
                        : "Adds up " + second + " only for rows where " + label +
                          " is \"" + criteria + "\" (" + rangeCitation + ").";
                case FormulaKind.Lookup:
                    return persian
                        ? label + " را خودکار از " + rangeCitation + " پیدا می‌کند؛ اگر پیدا نشد خالی می‌ماند."
                        : "Looks up " + label + " automatically from " + rangeCitation +
                          "; stays blank if not found.";
                case FormulaKind.Balance:
                    return persian
                        ? label + " منهای " + second + " است؛ تا هر دو وارد نشوند خالی می‌ماند."
                        : label + " minus " + second + "; blank until both are entered.";
                case FormulaKind.Product:
                    return persian
                        ? label + " ضربدر " + second + " است؛ تا هر دو وارد نشوند خالی می‌ماند."
                        : label + " times " + second + "; blank until both are entered.";
                case FormulaKind.Arithmetic:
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
            int dataEnd = DatabaseCompiler.DataStartRow + spec.Capacity - 1;

            if (field.Type == "id")
                return Explain(FormulaKind.SequenceId, fa, field.Label, null);

            if (field.AutoFromEntity != null)
            {
                var target = spec.Entity(field.AutoFromEntity);
                if (target == null) return null;
                string valueColumn = DatabaseCompiler.ColumnLetter(
                    target.FieldIndex(field.AutoFromValueField) + 1);
                string range = CellCitation.FormatSheetRange(target.Sheet,
                    valueColumn + DatabaseCompiler.DataStartRow + ":" + valueColumn + dataEnd, fa);
                var valueField = target.Field(field.AutoFromValueField);
                return Explain(FormulaKind.Lookup, fa,
                    valueField != null ? valueField.Label : field.Label, range);
            }

            // Formula field: recognise the two common shapes, else generic.
            var keys = Regex.Matches(field.Formula ?? "", @"\{([a-z][a-z0-9_]*)\}")
                .Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();
            string LabelOf(string key)
            {
                var f = entity.Field(key);
                return f != null ? f.Label : key;
            }
            string compact = Regex.Replace(field.Formula ?? "", @"\s+", "");
            if (keys.Count == 2 && compact == "{" + keys[0] + "}-{" + keys[1] + "}")
                return Explain(FormulaKind.Balance, fa, LabelOf(keys[0]), null, null, LabelOf(keys[1]));
            if (keys.Count == 2 && compact == "{" + keys[0] + "}*{" + keys[1] + "}")
                return Explain(FormulaKind.Product, fa, LabelOf(keys[0]), null, null, LabelOf(keys[1]));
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
            int dataEnd = DatabaseCompiler.DataStartRow + spec.Capacity - 1;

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

            switch (metric.Aggregate)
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
                default: // count: compiler counts the first text field,
                         // else the first typed (non-computed) field
                    var textField = entity.Fields.FirstOrDefault(f => f.Type == "text")
                                    ?? entity.Fields.FirstOrDefault(f => !f.IsComputed)
                                    ?? entity.Fields.FirstOrDefault();
                    return Explain(FormulaKind.Count, fa, null,
                        textField != null ? RangeOf(textField.Key)
                                          : CellCitation.FormatSheetRange(entity.Sheet, null, fa));
            }
        }

        private static string Quote(string label, bool persian)
        {
            if (string.IsNullOrEmpty(label)) return "";
            // Already-quoted input (e.g. joined arithmetic inputs) stays as is.
            if (label.StartsWith("«") || label.StartsWith("\"")) return label;
            return persian ? "«" + label + "»" : "\"" + label + "\"";
        }
    }
}
