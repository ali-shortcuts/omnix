using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>One exact change a build will make, known before anything is written.</summary>
    public enum PreviewDiffKind
    {
        NewSheet,
        TableWritten,
        FormulaColumn,
        DropDown,
        SummaryMetric,
        TotalsRow,
        FreezePanes,
        Untouched
    }

    public sealed class PreviewDiffEntry
    {
        public PreviewDiffKind Kind;
        public string Sheet;
        public string Address;   // A1 notation, may be null (e.g. Untouched)
        public string TextFa;
        public string TextEn;
        // Formula CELLS this entry writes (a formula column is
        // filled down the whole capacity, a totals row carries
        // one formula per total field): the summary count must
        // not understate the build as entry count.
        public int FormulaCells;

        public string Text(bool persian) { return persian ? TextFa : TextEn; }

        /// <summary>Navigable citation for this entry, or null when it has no address.</summary>
        public CellCitation ToCitation(bool persian)
        {
            if (string.IsNullOrEmpty(Sheet) || string.IsNullOrEmpty(Address)) return null;
            return new CellCitation
            {
                Sheet = Sheet,
                Address = Address,
                Label = Text(persian),
                Kind = Kind == PreviewDiffKind.SummaryMetric ? CitationKind.MetricValue
                     : Kind == PreviewDiffKind.FormulaColumn ? CitationKind.FormulaColumn
                     : CitationKind.Table
            };
        }
    }

    /// <summary>
    /// Preview-diff for a database build: exactly what will change (new sheets,
    /// ranges written, formula/drop-down columns, summary cells, frozen
    /// headers, and what stays untouched), derived deterministically from the
    /// compiled plan before the user confirms. Extends the existing
    /// confirmation preview (DatabaseCompiler.PreviewText appends this diff;
    /// ToolExecutor also attaches the model to WritePreview.Diff for the UI).
    /// Pure logic, unit-tested fa + en.
    /// </summary>
    public sealed class BuildPreviewDiff
    {
        public List<PreviewDiffEntry> Entries = new List<PreviewDiffEntry>();

        public int CountOf(PreviewDiffKind kind)
        {
            return Entries.Count(e => e.Kind == kind);
        }

        public static BuildPreviewDiff Build(DatabaseSpec spec, CompiledDatabasePlan plan)
        {
            var diff = new BuildPreviewDiff();
            if (spec == null || plan == null) return diff;
            int dataEnd = DatabaseCompiler.DataEndFor(spec);

            foreach (string sheet in plan.Sheets)
                diff.Entries.Add(new PreviewDiffEntry
                {
                    Kind = PreviewDiffKind.NewSheet,
                    Sheet = sheet,
                    Address = "A1",
                    TextFa = "شیت جدید «" + sheet + "» ساخته می‌شود.",
                    TextEn = "New sheet \"" + sheet + "\" will be created."
                });

            foreach (var entity in DatabaseSpecParser.DependencyOrder(spec))
            {
                string lastCol = DatabaseCompiler.ColumnLetter(entity.Fields.Count);
                int tableRows = Math.Max(1, entity.Rows.Count);
                string tableAddress = "A" + DatabaseCompiler.HeaderRow + ":" + lastCol +
                                      (DatabaseCompiler.HeaderRow + tableRows);
                diff.Entries.Add(new PreviewDiffEntry
                {
                    Kind = PreviewDiffKind.TableWritten,
                    Sheet = entity.Sheet,
                    Address = tableAddress,
                    TextFa = "جدول «" + entity.Sheet + "» در " + tableAddress + " نوشته می‌شود (" +
                             entity.Fields.Count + " ستون، " + entity.Rows.Count +
                             " ردیف نمونه)؛ تا ردیف " + dataEnd + " آماده ورود داده است.",
                    TextEn = "Table \"" + entity.Sheet + "\" will be written at " + tableAddress +
                             " (" + entity.Fields.Count + " columns, " + entity.Rows.Count +
                             " sample rows); ready for data down to row " + dataEnd + "."
                });

                for (int c = 0; c < entity.Fields.Count; c++)
                {
                    var field = entity.Fields[c];
                    string column = DatabaseCompiler.ColumnLetter(c + 1);
                    string address = column + DatabaseCompiler.DataStartRow + ":" + column + dataEnd;
                    if (field.IsComputed)
                    {
                        diff.Entries.Add(new PreviewDiffEntry
                        {
                            Kind = PreviewDiffKind.FormulaColumn,
                            FormulaCells = dataEnd - DatabaseCompiler.DataStartRow + 1,
                            Sheet = entity.Sheet,
                            Address = address,
                            TextFa = "فرمول خودکار «" + field.Label + "» در «" + entity.Sheet + "» " +
                                     address + "؛ " + FormulaExplainer.ForField(Twin(spec, "fa"), entity, field),
                            TextEn = "Auto formula \"" + field.Label + "\" in \"" + entity.Sheet +
                                     "\" " + address + "; " +
                                     FormulaExplainer.ForField(Twin(spec, "en"), entity, field)
                        });
                    }
                    else if (field.Type == "choice" || field.Type == "lookup")
                    {
                        string sourceFa, sourceEn;
                        if (field.Type == "lookup")
                        {
                            var target = spec.Entity(field.LookupEntity);
                            sourceFa = "از جدول «" + (target != null ? target.Sheet : field.LookupEntity) + "»";
                            sourceEn = "from the \"" + (target != null ? target.Sheet : field.LookupEntity) + "\" table";
                        }
                        else if (field.ChoicesAreProvinces)
                        {
                            sourceFa = "با ۳۴ ولایت افغانستان";
                            sourceEn = "with the 34 Afghan provinces";
                        }
                        else
                        {
                            int count = field.Choices != null ? field.Choices.Count : 0;
                            sourceFa = "با " + count + " گزینه";
                            sourceEn = "with " + count + " choices";
                        }
                        diff.Entries.Add(new PreviewDiffEntry
                        {
                            Kind = PreviewDiffKind.DropDown,
                            Sheet = entity.Sheet,
                            Address = address,
                            TextFa = "فهرست انتخابی «" + field.Label + "» در «" + entity.Sheet + "» " +
                                     address + " " + sourceFa + ".",
                            TextEn = "Drop-down \"" + field.Label + "\" in \"" + entity.Sheet + "\" " +
                                     address + " " + sourceEn + "."
                        });
                    }
                }

                diff.Entries.Add(FreezeEntry(entity.Sheet, entity.Fields.Count));
            }

            // Reference-lists table and totals rows are real writes too:
            // derive them from the compiled stages actually present (a
            // totals tier dropped by the stage bound must not be promised
            // in the preview the user confirms).
            var listsStage = plan.Stages.FirstOrDefault(st => st.Id == "db-lists");
            if (listsStage != null)
                diff.Entries.Add(new PreviewDiffEntry
                {
                    Kind = PreviewDiffKind.TableWritten,
                    Sheet = listsStage.RevealSheet,
                    Address = listsStage.RevealAddress,
                    TextFa = "فهرست‌های مرجع (ولایت‌ها و گزینه‌های طولانی) در «" +
                             listsStage.RevealSheet + "» " + listsStage.RevealAddress +
                             " نوشته می‌شود.",
                    TextEn = "Reference lists (provinces and long choice lists) " +
                             "will be written at \"" + listsStage.RevealSheet +
                             "\" " + listsStage.RevealAddress + "."
                });
            // Totals label + SUM cells are batched into ds-totals-*
            // insert_formula cells stages: one preview entry per
            // label cell, formula cells counted on the same sheet+row
            // (a chunked row may span stages).
            var totalsCells = plan.Stages
                .Where(st => st.Id != null &&
                       st.Id.StartsWith("ds-totals-") &&
                       !st.Id.StartsWith("ds-totals-style-") &&
                       st.Args != null && st.Args["cells"] is JArray)
                .SelectMany(st => ((JArray)st.Args["cells"])
                    .OfType<JObject>()
                    .Select(c => new { Stage = st, Cell = c }))
                .ToList();
            foreach (var labelCell in totalsCells.Where(x =>
                         x.Cell["value"] != null &&
                         x.Cell["formula"] == null))
            {
                string label = labelCell.Cell["value"].ToString();
                string address = (string)labelCell.Cell["address"] ??
                    labelCell.Stage.RevealAddress;
                string sheet = labelCell.Stage.RevealSheet;
                string row = new string((address ?? "")
                    .Where(char.IsDigit).ToArray());
                int formulaCells = totalsCells.Count(x =>
                    x.Stage.RevealSheet == sheet &&
                    x.Cell["formula"] != null &&
                    new string(((string)x.Cell["address"] ?? "")
                        .Where(char.IsDigit).ToArray()) == row);
                diff.Entries.Add(new PreviewDiffEntry
                {
                    Kind = PreviewDiffKind.TotalsRow,
                    FormulaCells = Math.Max(1, formulaCells),
                    Sheet = sheet,
                    Address = address,
                    TextFa = "ردیف «" + label + "» زیر جدول «" + sheet +
                             "» در " + address +
                             " با فرمول زنده نوشته می‌شود (لغو/برگشتی شمرده نمی‌شود).",
                    TextEn = "Totals row \"" + label + "\" will be written below " +
                             "the \"" + sheet + "\" table at " +
                             address +
                             " with live formulas (cancelled/returned excluded)."
                });
            }

            var keptMetrics = DatabaseCompiler.KeptSummaryMetrics(spec);
            if (spec.Summary != null && keptMetrics.Count > 0)
            {
                for (int i = 0; i < keptMetrics.Count; i++)
                {
                    var metric = keptMetrics[i];
                    string cell = "B" + (DatabaseCompiler.DataStartRow + i);
                    diff.Entries.Add(new PreviewDiffEntry
                    {
                        Kind = PreviewDiffKind.SummaryMetric,
                        FormulaCells = 1,
                        Sheet = spec.Summary.Sheet,
                        Address = cell,
                        TextFa = "«" + metric.Label + "» در «" + spec.Summary.Sheet + "» " + cell +
                                 "؛ " + FormulaExplainer.ForMetric(Twin(spec, "fa"), metric),
                        TextEn = "\"" + metric.Label + "\" in \"" + spec.Summary.Sheet + "\" " + cell +
                                 "; " + FormulaExplainer.ForMetric(Twin(spec, "en"), metric)
                    });
                }
                diff.Entries.Add(FreezeEntry(spec.Summary.Sheet, 2));
            }

            diff.Entries.Add(new PreviewDiffEntry
            {
                Kind = PreviewDiffKind.Untouched,
                TextFa = "هیچ شیت یا داده موجودی تغییر نمی‌کند و حذف نمی‌شود.",
                TextEn = "No existing sheet or data will be changed or deleted."
            });
            return diff;
        }

        private static PreviewDiffEntry FreezeEntry(string sheet, int columnCount)
        {
            return new PreviewDiffEntry
            {
                Kind = PreviewDiffKind.FreezePanes,
                Sheet = sheet,
                // Same address the compiler freezes (wide tables also
                // freeze the first column: B5, not A5).
                Address = DesignSystem.FreezeAddress(columnCount),
                TextFa = "سرستون‌های «" + sheet + "» ثابت می‌مانند.",
                TextEn = "Headers in \"" + sheet + "\" will stay frozen."
            };
        }

        // Explanations are language-driven by spec.Language; a shallow twin in
        // the wanted language yields that text without mutating the real spec.
        // (Field/sheet labels stay as authored — they are the user's words.)
        private static DatabaseSpec Twin(DatabaseSpec spec, string language)
        {
            if (spec.Language == language) return spec;
            return new DatabaseSpec
            {
                Kind = spec.Kind,
                Title = spec.Title,
                Language = language,
                Rtl = spec.Rtl,
                Capacity = spec.Capacity,
                SampleData = spec.SampleData,
                Entities = spec.Entities,
                Summary = spec.Summary
            };
        }

        public int FormulaCount
        {
            get
            {
                return Entries.Sum(e => e.FormulaCells);
            }
        }

        /// <summary>Compact summary first (counts + sheet names), so the
        /// confirmation never opens as an exact-changes text wall. The
        /// exact entries stay available via <see cref="ToText"/> behind an
        /// expander. Sheet names are the authored words, bidi-isolated by
        /// the UI layer.</summary>
        public string SummaryText(bool persian)
        {
            var sheets = Entries
                .Where(e => e.Kind == PreviewDiffKind.NewSheet)
                .Select(e => e.Sheet).ToList();
            int tables = CountOf(PreviewDiffKind.TableWritten);
            int dropdowns = CountOf(PreviewDiffKind.DropDown);
            string sheetList = string.Join(persian ? "، " : ", ", sheets);
            if (persian)
                return sheets.Count + " شیت جدید (" + sheetList + ") · " +
                       tables + " جدول · " + FormulaCount + " فرمول · " +
                       dropdowns + " فهرست انتخابی. داده‌های موجود دست‌نخورده می‌مانند.";
            return sheets.Count + " new sheets (" + sheetList + ") · " +
                   tables + " tables · " + FormulaCount + " formulas · " +
                   dropdowns + " drop-downs. Existing data stays untouched.";
        }

        /// <summary>Final result summary after the live build completes:
        /// sheets/formulas/checks, shown in the result card (never as a
        /// pre-build modal wall).</summary>
        public string ResultText(bool persian, int verifiedStages, int totalStages)
        {
            var sheets = Entries
                .Where(e => e.Kind == PreviewDiffKind.NewSheet)
                .Select(e => e.Sheet).ToList();
            string sheetList = string.Join(persian ? "، " : ", ", sheets);
            if (persian)
                return "ساخته و بررسی شد: " + sheets.Count + " شیت (" + sheetList +
                       ") · " + FormulaCount + " فرمول زنده · " +
                       verifiedStages + "/" + totalStages + " مرحله تأیید شد.";
            return "Built and verified: " + sheets.Count + " sheets (" + sheetList +
                   ") · " + FormulaCount + " live formulas · " +
                   verifiedStages + "/" + totalStages + " stages verified.";
        }

        /// <summary>Compact diff block for the confirmation preview.</summary>
        public string ToText(bool persian)
        {
            var sb = new StringBuilder();
            sb.AppendLine(persian ? "تغییرات دقیق:" : "Exact changes:");
            foreach (var entry in Entries)
                sb.AppendLine("• " + entry.Text(persian));
            return sb.ToString().TrimEnd();
        }
    }
}
