using System;
using System.IO;
using System.Collections.Generic;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Security;

// Database/Excel/Word/PPT bug-hunt regressions (base 559f94e, cycle
// 2026-12-24 21:37 Kabul). COM-bound fixes are source contracts, as
// in previous shards; pure logic is exercised directly.
internal static class BughuntDb2137Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        NumberFormatEscapeHiding();
        HeaderFooterCap();
        TableBuilderContracts();
        AccountingFoldGaps();
        FilterCriteriaEscapedCap();
        JalaliFullwidth();
        ExplainerCountColumn();
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static string Source(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            string path = cwd;
            foreach (string part in parts)
                path = Path.Combine(path, part);
            if (File.Exists(path)) return File.ReadAllText(path);
            cwd = Path.GetDirectoryName(cwd);
        }
        return "";
    }

    private static void NumberFormatEscapeHiding()
    {
        // "\0" displays a literal zero, "_0" blank width, "*0" a
        // row of zeros: the consumed char was counted as the
        // placeholder, so every value hid behind a fake digit.
        Check(Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat("\\0")),
            "bughunt-db2137: escaped-zero numberFormat refused");
        Check(Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat("_0")),
            "bughunt-db2137: width-only numberFormat refused");
        Check(Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat("*0")),
            "bughunt-db2137: fill-zero numberFormat refused");
        Check(Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat("\\0;0")),
            "bughunt-db2137: escaped-zero first section refused");
        // Real accounting/money formats keep their placeholders.
        Check(!Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat(
                    "_(* #,##0_);_(* (#,##0);_(* \"-\"_);_(@_)")),
            "bughunt-db2137: accounting format still allowed");
        Check(!Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat("0\\;0")),
            "bughunt-db2137: escaped semicolon is not a section");
        Check(!Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat("#,##0\" افغانی\"")),
            "bughunt-db2137: AFN money format still allowed");
        // With conditions the third section is a catch-all, not
        // zero-only: a literal there would hide negatives.
        Check(Throws(() =>
                OfficeWriteSafety.ValidateNumberFormat(
                    "[>100]0;[>0]0;\"zero\"")),
            "bughunt-db2137: conditional catch-all literal refused");
    }

    private static void HeaderFooterCap()
    {
        // Excel caps a header/footer section at 255 chars; the
        // validator allowed 1000, so preview passed and Apply
        // threw (or truncated) after confirmation.
        Check(Throws(() =>
                OfficeWriteSafety.ValidateExcelHeaderFooterText(
                    new string('م', 256))),
            "bughunt-db2137: 256-char header/footer refused");
        Check(!Throws(() =>
                OfficeWriteSafety.ValidateExcelHeaderFooterText(
                    new string('م', 255))),
            "bughunt-db2137: 255-char header/footer allowed");
        // General model text still may not plant page codes;
        // only the compiler footer path allows &A/&P/&N.
        Check(Throws(() =>
                OfficeWriteSafety.ValidateExcelHeaderFooterText(
                    "&A — Page &P of &N")),
            "bughunt-db2137: general header page codes still refused");
    }

    private static void TableBuilderContracts()
    {
        string builder = Source("src", "OMNIX.Core", "Tools",
            "ExcelTableBuilder.cs");
        // 1e308 is finite in JSON but above Excel's ~9.999e307
        // maximum: passed preview, overflowed at Apply. The cap
        // lives in the plan validator the builder delegates to.
        string validator = Source("src", "OMNIX.Core", "Tools",
            "ExcelPureLogic.cs");
        Check(validator.Contains("9.99999999999999e307") &&
              builder.Contains("ExcelTablePlanValidator.ValidatePlan"),
            "bughunt-db2137: table builder caps float at Excel max");
        // The compiler footer "&A — صفحه &P از &N" was silently
        // dropped because IsSafeFooter used the general validator
        // that refuses &A/&P/&N; exactly those codes are allowed
        // on the design-footer path, &F/&[Path] still are not.
        string safety = Source("src", "OMNIX.Core", "Security",
            "OfficeWriteSafety.cs");
        Check(builder.Contains("ValidateExcelDesignFooterText") &&
              safety.Contains("designFooter &&") &&
              safety.Contains("next == 'A' || next == 'P' || next == 'N'"),
            "bughunt-db2137: design footer allows sheet/page/total codes");
        string design = Source("src", "OMNIX.Core", "Agent",
            "Database", "DesignSystem.cs");
        Check(design.Contains("&A — صفحه &P از &N"),
            "bughunt-db2137: compiler footer shape pinned");
    }

    private static DbField Choice(string key, string label,
        params string[] choices)
    {
        return new DbField
        {
            Key = key, Label = label, Type = "choice",
            Choices = new List<string>(choices)
        };
    }

    private static void AccountingFoldGaps()
    {
        // Arabic-comma qualifier: boundary set had no ، so
        // returned/cancelled money entered every total.
        Check(AccountingSemantics.ExcludedValuesFor(
                Choice("status", "حالت", "تکمیل", "برگشتی، از مشتری"))
                .Length == 1,
            "bughunt-db2137: برگشتی، qualifier excluded");
        Check(AccountingSemantics.ExcludedValuesFor(
                Choice("status", "حالت", "لغو، توسط مشتری")).Length == 1,
            "bughunt-db2137: لغو، qualifier excluded");
        // ZWNJ pending form: raw StartsWith("در انتظار") missed
        // در‌انتظار, counting pending as approved spending.
        var approval = AccountingSemantics.ExcludedValuesFor(
            Choice("state", "حالت", "منظور‌شده", "ردشده", "در‌انتظار"));
        Check(approval.Length == 2,
            "bughunt-db2137: ZWNJ در‌انتظار pending excluded",
            string.Join(",", approval));
        // Arabic-yeh label وضعيت: status field never recognised.
        var entity = new DbEntity
        {
            Key = "sales", Sheet = "فروش", Title = "فروش",
            Fields = new List<DbField>
            {
                Choice("halat", "وضعيت فروش", "لغو", "تکمیل")
            }
        };
        Check(AccountingSemantics.ExcludedStatusFields(entity).Count == 1,
            "bughunt-db2137: Arabic-yeh وضعيت is status-like");
        // Arabic ك/ي units: کیلو+کارتن summed together.
        var unitEntity = new DbEntity
        {
            Key = "stock", Sheet = "موجودی", Title = "موجودی",
            Fields = new List<DbField>
            {
                Choice("unit_type", "نوع پیمانه", "كيلو", "كارتن")
            }
        };
        Check(AccountingSemantics.UnitField(unitEntity) != null,
            "bughunt-db2137: Arabic-spelled units are a dimension");
        Check(AccountingSemantics.ExcludedValuesFor(
                Choice("status", "حالت", "مردود", "ردیف")).Length == 0,
            "bughunt-db2137: مردود/ردیف still not excluded");
    }

    private static void FilterCriteriaEscapedCap()
    {
        // 254 chars + "*" passed the raw 255 cap, then escaping
        // emitted a 257-char AutoFilter criteria.
        Check(Throws(() => ExcelAnalysisPlanner.Filter("Sheet1", "A1:B10",
                new List<string> { "نام", "مبلغ" }, "نام",
                new string('a', 254) + "*")),
            "bughunt-db2137: escaped filter criteria over 255 refused");
        Check(!Throws(() => ExcelAnalysisPlanner.Filter("Sheet1", "A1:B10",
                new List<string> { "نام", "مبلغ" }, "نام",
                new string('a', 250) + "*")),
            "bughunt-db2137: escaped filter criteria within 255 allowed");
    }

    private static void JalaliFullwidth()
    {
        int y, m, d;
        Check(JalaliCalendar.TryParse("１４０３／０７／１５",
                out y, out m, out d) && y == 1403 && m == 7 && d == 15,
            "bughunt-db2137: fullwidth Jalali separators parse");
        Check(JalaliCalendar.TryParse("\uFEFF1403/07/15\u200C",
                out y, out m, out d) && y == 1403 && m == 7 && d == 15,
            "bughunt-db2137: edge BOM/ZWNJ Jalali parses");
        Check(!JalaliCalendar.TryParse("1403/ 07/15", out y, out m, out d),
            "bughunt-db2137: internal-space Jalali still rejected");
        Check(!JalaliCalendar.TryParse("1403/07-15", out y, out m, out d),
            "bughunt-db2137: mixed-separator Jalali still rejected");
    }

    private static void ExplainerCountColumn()
    {
        // Compiler counts a row when ANY typed field is filled
        // (notes col A or amount col B); the explainer must cite
        // both columns, not anchor on one.
        var spec = new DatabaseSpec
        {
            Language = "en",
            Entities = new List<DbEntity>
            {
                new DbEntity
                {
                    Key = "sales", Sheet = "Sales", Title = "Sales",
                    Fields = new List<DbField>
                    {
                        new DbField { Key = "notes", Label = "Notes",
                            Type = "text" },
                        new DbField { Key = "amount", Label = "Amount",
                            Type = "money", Required = true }
                    }
                }
            }
        };
        string text = FormulaExplainer.ForMetric(spec, new DbMetric
        {
            Label = "Count", Entity = "sales", Aggregate = "count"
        });
        Check(text != null && text.Contains("A5:A204") &&
              text.Contains("B5:B204"),
            "bughunt-db2137: count explanation cites compiler column",
            text);
    }
}
