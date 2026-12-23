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
            string quoted = persian ? "«" + sheet + "»" : "\"" + sheet + "\"";
            return string.IsNullOrEmpty(address) ? quoted : quoted + " " + address;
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
        public static List<CellCitation> Build(DatabaseSpec spec, CompiledDatabasePlan plan,
            int completedStages = int.MaxValue)
        {
            var citations = new List<CellCitation>();
            if (spec == null || plan == null) return citations;
            bool fa = spec.IsPersian;
            int dataEnd = DatabaseCompiler.DataStartRow + spec.Capacity - 1;

            bool Created(string stageId)
            {
                int index = plan.Stages.FindIndex(s => s.Id == stageId);
                return index >= 0 && index < completedStages;
            }

            // Reference-lists sheet (long choice lists such as provinces).
            if (Created("db-lists"))
            {
                var stage = plan.Stages.First(s => s.Id == "db-lists");
                citations.Add(new CellCitation
                {
                    Sheet = stage.RevealSheet,
                    Address = stage.RevealAddress,
                    Label = fa ? "فهرست‌های مرجع" : "Reference lists",
                    Kind = CitationKind.ReferenceList
                });
            }

            foreach (var entity in DatabaseSpecParser.DependencyOrder(spec))
            {
                if (!Created("db-create-" + entity.Key)) continue;
                string lastCol = DatabaseCompiler.ColumnLetter(entity.Fields.Count);
                int tableRows = Math.Max(1, entity.Rows.Count);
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
                bool freezePlanned = plan.Stages.Any(s => s.Id == "db-freeze-" + entity.Key);
                if (!freezePlanned || Created("db-freeze-" + entity.Key))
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
                    if (!field.IsComputed) continue;
                    // Aggregate fields fill via db-aggregate-fill-*,
                    // not db-fill-*: gating only on the latter cited
                    // a blank aggregate column as a live formula.
                    string fillId = "db-fill-" + entity.Key + "-" + field.Key;
                    string aggregateFillId = "db-aggregate-fill-" +
                        entity.Key + "-" + field.Key;
                    if ((plan.Stages.Any(s => s.Id == fillId) && !Created(fillId)) ||
                        (plan.Stages.Any(s => s.Id == aggregateFillId) &&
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

            if (spec.Summary != null && spec.Summary.Metrics.Count > 0 && Created("db-summary"))
            {
                int rows = spec.Summary.Metrics.Count + (spec.SampleData ? 1 : 0);
                citations.Add(new CellCitation
                {
                    Sheet = spec.Summary.Sheet,
                    Address = "A" + DatabaseCompiler.HeaderRow + ":B" +
                              (DatabaseCompiler.HeaderRow + Math.Max(1, rows)),
                    Label = spec.Summary.Title,
                    Kind = CitationKind.Summary
                });
                for (int i = 0; i < spec.Summary.Metrics.Count; i++)
                {
                    var metric = spec.Summary.Metrics[i];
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
                sb.Append("• ").Append(citation.Format(persian))
                  .Append(" — ").Append(citation.Label);
                if (!string.IsNullOrEmpty(citation.Explanation))
                    sb.Append(persian ? "؛ " : "; ").Append(citation.Explanation);
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }
    }
}
