using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Database/Excel/Word/PPT bug-hunt regressions (base 82c68fa, cycle
// 2026-12-25 05:07 Kabul): db0407 backlog — created-sheet Reject had
// identity markers but no content guard; cell capture claimed
// reversible over mixed runs/style errors/array formulas/merged
// cells; PPT created-content hash ignored table/chart/picture/notes
// and insert_slide partial failure left no hash at all (unguarded
// Reject); DatabaseCompiler silently emitted "$5" for an unknown
// placeholder in programmatic specs; aggregate summed AFN base with
// USD terms across sheets; qualified-currency columns wore the
// wrong currency suffix.
internal static class BughuntDb0507Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        CreatedSheetContentGuard();
        CellCaptureFailClosed();
        PptCreatedHashGuard();
        CompilerUnknownPlaceholder();
        AggregateCrossCurrency();
        QualifiedCurrencyFormat();
    }

    private static JournalEntry Entry(JournalSnapshot snapshot)
    {
        return new JournalEntry
        {
            Host = "Excel",
            DocumentKey = JournalEntry.DocumentKeyFor(
                "C:\\books\\data.xlsx"),
            Snapshot = snapshot
        };
    }

    // Marker proves OMNIX created the sheet, not whose content is on
    // it now: user rows entered days later were deleted by Reject.
    private static void CreatedSheetContentGuard()
    {
        Check(!Entry(new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelNewSheets,
                Sheets = new List<string> { "Data" },
                SheetMarkers = JournalSnapshot.SheetMarkersFor(
                    new List<string> { "Data" })
            }).Reversible,
            "bughunt-db0507: marked sheet without content hash not reversible");
        Check(Entry(new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelNewSheets,
                Sheets = new List<string> { "Data" },
                SheetMarkers = JournalSnapshot.SheetMarkersFor(
                    new List<string> { "Data" }),
                SheetContentHashes = new List<string> { "abc" }
            }).Reversible,
            "bughunt-db0507: marked+hashed sheet stays reversible");
        Check(!Entry(new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelNewSheets,
                Sheets = new List<string> { "Data", "Sales" },
                SheetMarkers = JournalSnapshot.SheetMarkersFor(
                    new List<string> { "Data", "Sales" }),
                SheetContentHashes = new List<string> { "only-one" }
            }).Reversible,
            "bughunt-db0507: content hash count mismatch not reversible");
        Check(JournalSnapshot.ContentHashOf(new[] { "a", "b" }) ==
                JournalSnapshot.ContentHashOf(new[] { "a", "b" }) &&
              JournalSnapshot.ContentHashOf(new[] { "a", "b" }) !=
                JournalSnapshot.ContentHashOf(new[] { "b", "a" }) &&
              JournalSnapshot.ContentHashOf(new[] { "a", "b" }) !=
                JournalSnapshot.ContentHashOf(new[] { "a", "c" }),
            "bughunt-db0507: content hash deterministic and order-sensitive");
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        string delete = Slice(excel, "private static bool DeleteSheets",
            "private static void RestoreCell");
        Check(delete.Contains("edited since OMNIX created") &&
              delete.IndexOf("SheetContentHash", StringComparison.Ordinal) >= 0 &&
              delete.IndexOf("SheetContentHash", StringComparison.Ordinal) <
              delete.IndexOf("sheet.Delete()", StringComparison.Ordinal),
            "bughunt-db0507: DeleteSheets verifies content hash before delete");
        Check(excel.Contains("StampSheetContentHashes"),
            "bughunt-db0507: sheet content hashes stamped after apply");
        string executor = Source("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        Check(executor.Contains("StampSheetContentHashes"),
            "bughunt-db0507: database build stamps sheet content hashes");
    }

    // Capture claimed reversible while flattening mixed rich-text
    // runs, stripping uncaptured fills, un-arraying CSE formulas and
    // losing merge topology on Reject.
    private static void CellCaptureFailClosed()
    {
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        string capture = Slice(excel,
            "public static JournalSnapshot Capture",
            "Stamp the live after-cells");
        Check(capture.Contains("HasArray"),
            "bughunt-db0507: cell capture fails closed on array formula");
        Check(capture.Contains("MergeCells"),
            "bughunt-db0507: cell capture fails closed on merged cells");
        Check(capture.Contains("Characters("),
            "bughunt-db0507: cell capture probes mixed rich-text runs");
        Check(!capture.Contains("catch { }"),
            "bughunt-db0507: cell style read error truncates, never silent");
    }

    private static void PptCreatedHashGuard()
    {
        var slide = new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointNewSlide, SlideId = 257
        };
        Check(!Entry(slide).Reversible,
            "bughunt-db0507: hashless created slide not reversible");
        Check(slide.ForPartialFailure().Truncated,
            "bughunt-db0507: partial insert_slide without hash evidence-only");
        var shape = new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointCreatedShape,
            SlideId = 257, ShapeId = 9
        };
        Check(!Entry(shape).Reversible,
            "bughunt-db0507: hashless created shape not reversible");
        Check(shape.ForPartialFailure().Truncated,
            "bughunt-db0507: partial created shape without hash evidence-only");
        slide.PptCreatedContentHash = "abc";
        shape.PptCreatedContentHash = "abc";
        Check(Entry(slide).Reversible && Entry(shape).Reversible &&
              !slide.ForPartialFailure().Truncated &&
              !shape.ForPartialFailure().Truncated,
            "bughunt-db0507: hashed created slide/shape stays reversible");

        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        string fingerprint = Slice(ppt,
            "private static bool AppendShapeFingerprint",
            "private static string HashFingerprint");
        Check(fingerprint.Contains("HasTable") &&
              fingerprint.Contains("HasChart") &&
              fingerprint.Contains("GroupItems"),
            "bughunt-db0507: fingerprint covers table/chart/group or fails closed");
        string slideHash = Slice(ppt,
            "private static string CreatedSlideContentHash",
            "private static bool AppendShapeFingerprint");
        Check(slideHash.Contains("GetNotesBodyShape"),
            "bughunt-db0507: slide hash covers speaker notes");
        string insert = Slice(ppt, "case ToolNames.InsertSlide:",
            "case ToolNames.AddSpeakerNotes:");
        // The apply switch is the last InsertSlide case; Slice finds
        // the first, so search the tail occurrence explicitly.
        int at = ppt.LastIndexOf("case ToolNames.InsertSlide:",
            StringComparison.Ordinal);
        int end = ppt.IndexOf("case ToolNames.AddSpeakerNotes:", at,
            StringComparison.Ordinal);
        insert = at >= 0 && end > at ? ppt.Substring(at, end - at) : "";
        Check(insert.Contains("finally"),
            "bughunt-db0507: insert_slide stamps hash on partial failure");
        string compact = ppt.Replace(" ", "").Replace("\r", "")
            .Replace("\n", "").Replace("\t", "");
        Check(compact.Contains(
                "IsNullOrEmpty(snapshot.PptCreatedContentHash)||"),
            "bughunt-db0507: PPT revert refuses empty created-content hash");
    }

    // User path already rejects unknown placeholders at parse; the
    // compiler itself emitted "$5" for programmatic/post-mutation
    // specs and the mirror evaluator silently used the sample token.
    private static void CompilerUnknownPlaceholder()
    {
        var entity = new DbEntity
        {
            Key = "fees", Sheet = "فیس", Title = "فیس",
            Fields = new List<DbField>
            {
                new DbField { Key = "fee", Label = "فیس (افغانی)",
                    Type = "money" },
                new DbField { Key = "balance", Label = "باقی‌مانده",
                    Type = "formula", Formula = "{fee}-{paid}" }
            }
        };
        var spec = new DatabaseSpec { Title = "T", Language = "fa" };
        spec.Entities.Add(entity);
        string message = null;
        try
        {
            DatabaseCompiler.FormulaFor(spec, entity,
                entity.Field("balance"), 5, 100);
        }
        catch (ArgumentException ex) { message = ex.Message; }
        Check(message != null && message.Contains("{paid}"),
            "bughunt-db0507: compiler unknown placeholder throws clearly",
            message);
        double value;
        Check(!DatabaseCompiler.TryEvaluateFormula(spec, entity,
                entity.Field("balance"),
                new JObject { ["fee"] = 100, ["paid"] = 40 },
                out value),
            "bughunt-db0507: evaluator unknown placeholder is missing, not sample");
        entity.Field("balance").Formula = "{fee}-10";
        Check(DatabaseCompiler.FormulaFor(spec, entity,
                entity.Field("balance"), 5, 100).Contains("$A5"),
            "bughunt-db0507: known placeholder still compiles");
        // Fresh hunt: every other FieldIndex+1 site (aggregate,
        // lookup, summary, totals) shared the silent ColumnLetter(0)
        // = "" hole for programmatic specs.
        bool columnThrew = false;
        try { DatabaseCompiler.ColumnLetter(0); }
        catch (ArgumentException) { columnThrew = true; }
        Check(columnThrew &&
              DatabaseCompiler.ColumnLetter(27) == "AA",
            "bughunt-db0507: ColumnLetter(0) throws, never empty");
    }

    // Mixed-sheet aggregate was already rejected; AFN base minus USD
    // payments across single-currency sheets summed silently, while
    // the legitimate per-currency alsoMatch aggregate was refused.
    private static string AggregateSpec(string baseLabel, string termLabel,
        bool alsoMatch, bool currencyFields = false)
    {
        currencyFields = currencyFields || alsoMatch;
        return "{\"title\":\"مشتریان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"customers\",\"sheet\":\"مشتریان\",\"title\":\"مشتریان\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"opening\",\"label\":\"" + baseLabel + "\",\"type\":\"money\"}," +
            (currencyFields
                ? "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
                  "\"choices\":[\"افغانی\",\"دالر\"]},"
                : "") +
            "{\"key\":\"balance\",\"label\":\"باقی‌مانده\",\"type\":\"formula\",\"aggregate\":{" +
            "\"baseField\":\"opening\",\"selfMatchField\":\"name\",\"terms\":[{" +
            "\"entity\":\"pay\",\"matchField\":\"customer\",\"valueField\":\"due\",\"sign\":-1" +
            (alsoMatch
                ? ",\"alsoMatchField\":\"currency\",\"alsoSelfField\":\"currency\""
                : "") +
            "}]}}],\"rows\":[{\"name\":\"الف\",\"opening\":1000" +
            (currencyFields ? ",\"currency\":\"افغانی\"" : "") + "}]}," +
            "{\"key\":\"pay\",\"sheet\":\"پرداخت‌ها\",\"title\":\"پرداخت‌ها\",\"fields\":[" +
            "{\"key\":\"customer\",\"label\":\"مشتری\",\"type\":\"text\"}," +
            "{\"key\":\"due\",\"label\":\"" + termLabel + "\",\"type\":\"money\"}" +
            (currencyFields
                ? ",{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
                  "\"choices\":[\"افغانی\",\"دالر\"]}"
                : "") +
            "],\"rows\":[]}]}";
    }

    private static void AggregateCrossCurrency()
    {
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(
            AggregateSpec("مانده اول دوره (افغانی)", "مبلغ (دالر)", false),
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("currencies")),
            "bughunt-db0507: AFN base minus USD term aggregate rejected",
            string.Join("; ", errors));
        var same = DatabaseSpecParser.Parse(
            AggregateSpec("مانده اول دوره (افغانی)", "مبلغ (افغانی)", false),
            out errors);
        Check(same != null,
            "bughunt-db0507: same-currency aggregate still parses",
            string.Join("; ", errors));
        var perCurrency = DatabaseSpecParser.Parse(
            AggregateSpec("مانده اول دوره", "مبلغ (افغانی/دالر)", true),
            out errors);
        Check(perCurrency != null,
            "bughunt-db0507: per-currency alsoMatch aggregate parses",
            string.Join("; ", errors));
        var mixed = DatabaseSpecParser.Parse(
            AggregateSpec("مانده اول دوره", "مبلغ (افغانی/دالر)", false, true),
            out errors);
        Check(mixed == null,
            "bughunt-db0507: mixed-sheet aggregate without dimension still rejected",
            string.Join("; ", errors));
    }

    // Qualified variants wore the generic/wrong suffix: دالر کانادایی
    // as plain دالر (USD), روپیه هندی/پاکستانی as افغانی.
    private static void QualifiedCurrencyFormat()
    {
        var spec = new DatabaseSpec { Title = "T", Language = "fa" };
        Func<string, string, string> format = (key, label) =>
            DesignSystem.NumberFormatFor(spec, new DbField
            {
                Key = key, Label = label, Type = "money"
            });
        Check(format("amount", "مبلغ (دالر کانادایی)") ==
                DesignSystem.DecimalFormat,
            "bughunt-db0507: Canadian dollar column not labelled USD");
        Check(!format("amount", "مبلغ (روپیه هندی)").Contains("افغانی"),
            "bughunt-db0507: Indian rupee column not labelled AFN");
        Check(format("amount", "مبلغ (روپیه پاکستانی)") ==
                DesignSystem.MoneyFormatPkrFa,
            "bughunt-db0507: Pakistani rupee column wears کلدار");
        Check(format("amount_cad", "مبلغ") ==
                DesignSystem.DecimalFormat,
            "bughunt-db0507: amount_cad key not labelled AFN");
        Check(format("amount", "مبلغ (دالر)") ==
                DesignSystem.MoneyFormatUsdFa &&
              format("amount", "مبلغ (افغانی)") ==
                DesignSystem.MoneyFormatFa,
            "bughunt-db0507: plain USD/AFN formats unchanged");
    }

    private static string Slice(string text, string start, string end)
    {
        int at = text.IndexOf(start, StringComparison.Ordinal);
        if (at < 0) return "";
        int stop = text.IndexOf(end, at + start.Length,
            StringComparison.Ordinal);
        return stop > at ? text.Substring(at, stop - at) : "";
    }

    private static string Source(params string[] parts)
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = dir;
            foreach (string part in parts)
                candidate = Path.Combine(candidate, part);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = Directory.GetParent(dir) == null
                ? null : Directory.GetParent(dir).FullName;
        }
        throw new FileNotFoundException(string.Join("/", parts));
    }
}
