using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Security;
using OMNIX.Core.Tools;

// Bug hunt 2026-12-23 22:07 (database/Excel/Word/PPT lane): 21:07
// backlog (qty totals without unit helper, pasted-invalid Jalali
// highlight + Persian-digit rejection, leave-days mismatch flag,
// same-IMEI resale, Word dropdown Value-vs-Text, irreversible
// deletes) + new finds (Jalali validation formula 2,422 chars vs
// Excel's 255 Formula1 cap, inline validation list >255, mobile
// price snapshot by model instead of IMEI, bookmark.add silent
// replace, 10k guards throwing after deleting, animation.clear
// slide-1 default). COM apply paths are source-pinned; compiler/
// formula logic is exercised directly. Real Office unproven.
internal static class BughuntDb2207Tests
{
    private static Action<bool, string> _check;
    private static void Check(bool ok, string name) { _check(ok, name); }

    public static void Run(Action<bool, string> check)
    {
        _check = check;
        JalaliCapsAndHighlight();
        LeaveMismatch();
        UnitHelperTotals();
        ImeiResale();
        DropdownCanonical();
        IrreversibleGuards();
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name + " (" + string.Join("; ", errors) + ")");
        return spec;
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch { return true; }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(
                AppDomain.CurrentDomain.BaseDirectory);
             dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
        return null;
    }

    private static void JalaliCapsAndHighlight()
    {
        // Every column up to AAA fits Excel's 255-char Formula1 cap.
        foreach (string col in new[] { "B", "Z", "AA", "AZ", "AAA" })
        {
            string rule = FormulaCatalog.JalaliDateValidationRule(col, 5);
            Check(rule.Length <= 255,
                "db2207 jalali: rule <=255 for column " + col +
                " (" + rule.Length + ")");
        }
        // Leap bitmask + 1502/1535 shift pinned for every year:
        // replicate the formula's arithmetic in C#.
        bool leapOk = true;
        for (int y = 1200; y <= 1600; y++)
        {
            bool bit = Math.Floor(1145184802d /
                Math.Pow(2, y % 33)) % 2 >= 1;
            bool exc = Math.Pow(Math.Abs(y - 1519) - 16.5, 2) < 1;
            if ((bit != exc) != JalaliCalendar.IsLeapYear(y))
                leapOk = false;
        }
        Check(leapOk, "db2207 jalali: bitmask leap exact 1200-1600");

        string cf = FormulaCatalog.JalaliInvalidHighlightRule("B", 5);
        Check(cf.Length <= 8192 && cf.Contains("SUBSTITUTE(") &&
              cf.Contains("۰") && cf.Contains("٠") &&
              cf.StartsWith("=AND($B5<>\"\",NOT(IFERROR(AND("),
            "db2207 jalali: paste highlight normalises fa/ar digits (" +
            cf.Length + " chars)");

        // Compiled: warning alert (Persian digits keepable) +
        // highlight stage per jalali-date column.
        var spec = Parse(
            "{\"title\":\"t\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"date\",\"label\":\"تاریخ\",\"type\":\"jalali-date\",\"required\":true}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}]," +
            "\"rows\":[{\"date\":\"1403/07/15\",\"amount\":5}]}]}",
            "db2207 jalali spec parses");
        if (spec != null)
        {
            var plan = DatabaseCompiler.Compile(spec);
            var val = plan.Stages.FirstOrDefault(
                s => s.Id == "db-validate-sales-date");
            var args = val == null ? null : val.Args["args"] as JObject;
            Check(args != null &&
                  (string)args["alertStyle"] == "warning" &&
                  ((string)args["formula"]).Length <= 255 &&
                  ((string)args["errorMessage"]).Contains("رقم فارسی"),
                "db2207 jalali: warning alert, Persian digits accepted");
            Check(plan.Stages.Any(s => s.Id == "db-jalali-sales-date" &&
                      (string)s.Args["capability"] ==
                          "conditional.formula"),
                "db2207 jalali: invalid-highlight stage emitted");
        }

        // Direct capability guards: >255 custom formula and inline
        // list refuse at preview instead of throwing inside COM.
        string longFormula = "=AND(" + string.Join(",",
            Enumerable.Repeat("$A5>0", 60)) + ")";
        Check(Throws(() => ExcelCapabilityPlan.Validate(
                "validation.custom_formula",
                JObject.Parse("{\"sheet\":\"S\",\"address\":\"A5:A9\"," +
                    "\"formula\":\"" + longFormula + "\"}"))),
            "db2207 validation: custom formula >255 refused at preview");
        Check(!Throws(() => ExcelCapabilityPlan.Validate(
                "validation.custom_formula",
                JObject.Parse("{\"sheet\":\"S\",\"address\":\"A5:A9\"," +
                    "\"formula\":\"=$A5>0\",\"alertStyle\":\"warning\"}"))),
            "db2207 validation: short formula + warning style accepted");
        Check(Throws(() => ExcelCapabilityPlan.Validate(
                "validation.custom_formula",
                JObject.Parse("{\"sheet\":\"S\",\"address\":\"A5:A9\"," +
                    "\"formula\":\"=$A5>0\",\"alertStyle\":\"bogus\"}"))),
            "db2207 validation: bogus alertStyle refused");
        Check(Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                string.Join(",", Enumerable.Repeat("گزینه", 80)))) &&
              !Throws(() => OfficeWriteSafety.ValidateValidationListSource(
                  "=Lists!$A$2:$A$200")),
            "db2207 validation: inline list >255 refused, range ok");
    }

    private static void LeaveMismatch()
    {
        // Ordinal arithmetic pinned: year lengths for every year.
        bool ok = true;
        for (int y = 1200; y < 1600; y++)
        {
            int length = Ordinal(y + 1, 1, 1) - Ordinal(y, 1, 1);
            if (length != (JalaliCalendar.IsLeapYear(y) ? 366 : 365))
                ok = false;
        }
        Check(ok && Ordinal(1403, 7, 5) - Ordinal(1403, 7, 1) + 1 == 5 &&
              Ordinal(1404, 1, 1) - Ordinal(1403, 12, 30) + 1 == 2 &&
              Ordinal(1405, 1, 1) - Ordinal(1404, 12, 29) + 1 == 2,
            "db2207 leave: ordinal spans exact incl. leap حوت");
        for (int digitSet = 0; digitSet < 3; digitSet++)
        {
            string rule = FormulaCatalog.LeaveDaysMismatchRule(
                "B", "C", "D", 5, digitSet);
            Check(rule.Length <= 8192 &&
                  rule.Contains("ISNUMBER($D5)"),
                "db2207 leave: mismatch rule digitSet " + digitSet +
                " fits CF cap (" + rule.Length + ")");
        }
        var spec = Parse(
            "{\"title\":\"دفتر\",\"language\":\"fa\",\"compose\":" +
            "[\"gov_employee\",\"leave\"]}",
            "db2207 leave compose parses");
        if (spec != null)
        {
            var plan = DatabaseCompiler.Compile(spec);
            Check(plan.Stages.Count(s =>
                      s.Id.StartsWith("db-leave-")) == 3,
                "db2207 leave: ascii/fa/ar mismatch stages emitted");
        }
    }

    private static int Ordinal(int y, int m, int d)
    {
        int[] residues = { 1, 5, 9, 13, 17, 22, 26, 30 };
        int leaps = (y - 1) / 33 * 8 +
            residues.Count(r => r <= (y - 1) % 33) -
            (y > 1502 ? 1 : 0) - (y > 1535 ? 1 : 0) +
            (y > 1503 ? 1 : 0) + (y > 1536 ? 1 : 0);
        int[] monthOffset =
            { 0, 31, 62, 93, 124, 155, 186, 216, 246, 276, 306, 336 };
        return 365 * (y - 1) + leaps + monthOffset[m - 1] + d;
    }

    private static void UnitHelperTotals()
    {
        var spec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"compose\":" +
            "[\"product\",\"sale\",\"purchase\",\"inventory\",\"delivery\"]}",
            "db2207 unit-helper compose parses");
        if (spec == null) return;
        foreach (string key in new[] { "sale", "purchase", "inventory",
                                       "delivery" })
        {
            var entity = spec.Entities.FirstOrDefault(
                e => e.Primitive == key);
            var unit = entity == null ? null : entity.Field("unit");
            Check(unit != null && unit.AutoFromEntity != null &&
                  AccountingSemantics.UnitField(entity) == unit,
                "db2207 unit: " + key + " helper pulls product unit");
        }
        var sale = spec.Entities.First(e => e.Primitive == "sale");
        Check(spec.Summary.Metrics.Any(m =>
                  m.Entity == sale.Key && m.Aggregate == "sumif" &&
                  m.Field == "unit" && m.SumField == "qty") &&
              !spec.Summary.Metrics.Any(m =>
                  m.Entity == sale.Key && m.Aggregate == "sum" &&
                  m.Field == "qty"),
            "db2207 unit: sale qty summary splits per unit");
        // Five-digit composition still compiles inside the stage
        // cap (summary metrics trimmed, design tiers shed).
        var bigPlan = DatabaseCompiler.Compile(spec);
        Check(bigPlan.Stages.Count <=
                  DatabaseCompiler.MaxCompiledStages &&
              bigPlan.Stages.Any(s => s.Id == "db-summary"),
            "db2207 unit: five-digit compose compiles (" +
            bigPlan.Stages.Count + " stages)");
        var small = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"compose\":" +
            "[\"product\",\"sale\"]}",
            "db2207 unit small compose parses");
        if (small == null) return;
        var plan = DatabaseCompiler.Compile(small);
        string stages = string.Join("\n",
            plan.Stages.Select(s => s.Id + " " + s.Args));
        Check(stages.Contains("مجموع دانه") &&
              plan.Stages.Any(s => s.Id.Contains("ds-totals") &&
                  s.Args.ToString().Contains("SUMIFS")),
            "db2207 unit: totals rows split per unit");
        // Totals postcondition expected value resolves the helper:
        // sample sale qty 2 of a دانه product, not 0.
        var totals = plan.Stages.Where(s =>
            s.Id.Contains("ds-totals") && s.Id.Contains("qty")).ToList();
        Check(totals.Any(s => s.Checks != null &&
                  s.Checks.ToString().Contains("\"value\": 2")),
            "db2207 unit: per-unit expected total resolves lookup");
        // Lone sale digit: helper removed, still builds.
        var lone = Parse(
            "{\"title\":\"t\",\"language\":\"fa\",\"compose\":[\"sale\"]}",
            "db2207 lone sale parses");
        if (lone != null)
            Check(lone.Entities.Where(e => e.Primitive != "product")
                      .All(e => e.Field("unit") == null ||
                      e.Field("unit").AutoFromEntity != null),
                "db2207 unit: helper downgrades without product (" +
                string.Join(",", lone.Entities.Select(e => e.Key + ":" +
                    (e.Field("unit") == null ? "none"
                        : e.Field("unit").AutoFromEntity ?? "unresolved"))) +
                ")");
    }

    private static void ImeiResale()
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load("mobile_shop",
            new JObject { ["organization"] = "نمونه" }, out errors);
        Check(spec != null, "db2207 mobile template loads");
        if (spec == null) return;
        var price = spec.Entity("sales").Field("price");
        Check(price.SnapshotFromMatchField == "imei",
            "db2207 imei: price snapshot matches device, not model");
        var plan = DatabaseCompiler.Compile(spec);
        var salesUniq = plan.Stages.FirstOrDefault(
            s => s.Id == "db-uniq-sales-imei");
        string formula = salesUniq == null ? ""
            : (string)(salesUniq.Args["args"] as JObject)["formula"];
        Check((formula.Contains("COUNTIFS(") || formula.Contains("SUMPRODUCT(")) &&
              formula.Contains("برگشتی") && formula.Contains("لغو"),
            "db2207 imei: active-duplicate sale highlight, returns exempt");
        // Sample resale rejected; resale after return accepted.
        string head =
            "{\"title\":\"t\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"phones\",\"sheet\":\"موبایل‌ها\",\"title\":\"موبایل‌ها\",\"fields\":[" +
            "{\"key\":\"imei\",\"label\":\"IMEI\",\"type\":\"text\",\"required\":true}]," +
            "\"rows\":[{\"imei\":\"111\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"imei\",\"label\":\"IMEI\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"phones\",\"field\":\"imei\"}}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\",\"choices\":[\"تکمیل\",\"برگشتی\",\"لغو\"]}],\"rows\":[";
        List<string> errs;
        var dup = DatabaseSpecParser.Parse(head +
            "{\"imei\":\"111\",\"status\":\"تکمیل\"}," +
            "{\"imei\":\"111\",\"status\":\"تکمیل\"}]}]}", out errs);
        Check(dup == null &&
              string.Join("; ", errs).Contains("second time"),
            "db2207 imei: sample double-sale rejected");
        var resale = DatabaseSpecParser.Parse(head +
            "{\"imei\":\"111\",\"status\":\"برگشتی\"}," +
            "{\"imei\":\"111\",\"status\":\"تکمیل\"}]}]}", out errs);
        Check(resale != null,
            "db2207 imei: resale after return accepted (" +
            string.Join("; ", errs) + ")");
    }

    private static void DropdownCanonical()
    {
        var entries = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("کابل", "KBL"),
            new KeyValuePair<string, string>("هرات", "HEA"),
            new KeyValuePair<string, string>("KBL", "X")
        };
        Check(WordLane.ResolveDropdownEntryText(entries, "KBL") == "KBL" &&
              WordLane.ResolveDropdownEntryText(entries, "HEA") == "هرات" &&
              WordLane.ResolveDropdownEntryText(entries, "هرات") == "هرات" &&
              WordLane.ResolveDropdownEntryText(entries, "nope") == null,
            "db2207 dropdown: Value resolves to Text, Text wins ties");
        string root = RepoRoot();
        Check(root != null, "db2207 repo root found");
        if (root == null) return;
        string lane = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs"
                .Replace('/', Path.DirectorySeparatorChar)));
        Check(lane.Contains("ResolveDropdownEntryText") &&
              lane.Contains("string text = ValidateContentControlText"),
            "db2207 dropdown: apply writes canonical text");
    }

    private static void IrreversibleGuards()
    {
        foreach (string id in new[] { "bookmark.add", "comment.delete_one",
                                      "footnote.delete", "endnote.delete" })
            Check(AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                    ToolNames.ExecuteOfficeCapability,
                    "{\"capability\":\"" + id + "\",\"args\":{}}"),
                "db2207 risk: Edit confirms " + id);
        string root = RepoRoot();
        if (root == null) return;
        Func<string, string> read = rel => File.ReadAllText(Path.Combine(
            root, rel.Replace('/', Path.DirectorySeparatorChar)));
        string engine = read(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains("cannot be journal-reverted") &&
              engine.Contains("animation.clear requires an explicit slide") &&
              engine.Contains("ValidateBookmarkName") &&
              engine.Contains("bookmark.delete read-back"),
            "db2207 irreversible: preview disclosure + bookmark guards");
        string ext = read(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        int commentPre = ext.IndexOf(
            "if(doc.Comments.Count>10000)", StringComparison.Ordinal);
        int commentLoop = ext.IndexOf(
            "while(doc.Comments.Count>0)", StringComparison.Ordinal);
        int animPre = ext.IndexOf(
            "if(seq.Count>10000)", StringComparison.Ordinal);
        int animLoop = ext.IndexOf(
            "while(seq.Count>0)", StringComparison.Ordinal);
        Check(commentPre >= 0 && commentPre < commentLoop &&
              animPre >= 0 && animPre < animLoop &&
              ext.Contains("sel.Rows.Count!=1") &&
              ext.Contains("last row") &&
              ext.Contains("table.delete_row requires an explicit row"),
            "db2207 irreversible: pre-count refusal + table guards");
        // Kind 13 WordBookmark: guarded snapshot stays reversible
        // after a partial failure; unguarded becomes evidence only.
        var guarded = new JournalSnapshot
        {
            Kind = JournalRevertKind.WordBookmark,
            BookmarkName = "Chapter1", WordStart = 10, WordEnd = 25,
            WordGuardHash = "abc", WordGuardLength = 100
        };
        var unguarded = new JournalSnapshot
        {
            Kind = JournalRevertKind.WordBookmark,
            BookmarkName = "Chapter1", WordStart = 10, WordEnd = 25
        };
        Check(!guarded.ForPartialFailure().Truncated &&
              guarded.ForPartialFailure().BookmarkName == "Chapter1" &&
              guarded.ForPartialFailure().WordEnd == 25 &&
              unguarded.ForPartialFailure().Truncated,
            "db2207 journal: kind13 bookmark partial-failure guard");
        string wordAdapter = read(
            "src/OMNIX.Core/Context/WordHostAdapter.cs");
        Check(wordAdapter.Contains("JournalRevertKind.WordBookmark") &&
              wordAdapter.Contains("TryRevertBookmark") &&
              wordAdapter.Contains("doc.Bookmarks.Add(snapshot.BookmarkName"),
            "db2207 journal: kind13 capture + revert wired");
        string excel = read(
            "src/OMNIX.Core/Context/OfficeCapabilityExcel.cs");
        Check(excel.Contains("xlValidAlertWarning") &&
              excel.Contains("\"alertStyle\""),
            "db2207 validation: warning alert style applied in COM");
    }
}
