using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// db1137 (2026-12-25 11:37 Kabul, database/Word/PPT lane):
// fresh: zero denominator via 0/{qty} and cancelling terms,
// formula literal significant digits, thousands comma / percent
// literals, Word language spellings, phone fullwidth-plus/dots,
// spec capacity null/Arabic digits, bool Persian digits.
internal static class BughuntDb1137Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static DatabaseSpec Parse(string fields, out List<string> errors)
    {
        return DatabaseSpecParser.Parse(
            "{\"title\":\"t\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"ex\",\"sheet\":\"حساب\",\"title\":\"حساب\",\"fields\":[" +
            fields + "]}]}", out errors);
    }

    private static DatabaseSpec ParseFormula(string formula,
        out List<string> errors)
    {
        return Parse(
            "{\"key\":\"amount_afn\",\"label\":\"مبلغ (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\"}," +
            "{\"key\":\"f\",\"label\":\"حاصل\",\"type\":\"formula\",\"formula\":\"" +
            formula + "\"}", out errors);
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        List<string> errors;

        // 1. Constant-zero denominator, deeper shapes:
        // {amount}/(0/{qty}) is 0 on every row (or #DIV/0! when
        // qty is 0); (2-2+{qty}*0) and ({qty}-{qty}*1) cancel to
        // zero symbolically. All built "successfully" and IFERROR
        // blanked every row. Real denominators still parse.
        foreach (string formula in new[]
            { "{amount_afn}/(0/{qty})",
              "{amount_afn}/(2-2+{qty}*0)",
              "{amount_afn}/({qty}-{qty}*1)",
              "{amount_afn}/(1*{qty}-{qty})" })
        {
            var bad = ParseFormula(formula, out errors);
            Check(bad == null && errors.Any(e =>
                    e.Contains("constant zero")),
                "db1137: zero denominator refused " + formula,
                string.Join("; ", errors));
        }
        foreach (string formula in new[]
            { "{amount_afn}/({qty}-1)", "{amount_afn}/(2-{qty})",
              "{amount_afn}/({qty}/{qty})" })
        {
            var good = ParseFormula(formula, out errors);
            Check(good != null,
                "db1137: real denominator parses " + formula,
                string.Join("; ", errors));
        }

        // 2. Numeric literal precision: the guard counted raw
        // length (<=20) while its message promises 15 significant
        // digits. 1234567890123456 (16 significant) passed and
        // Excel silently stored a rounded value; the tiny
        // 0.0000000000000000001 (1 significant, 21 chars) was
        // refused as "too large".
        var imprecise = ParseFormula(
            "{amount_afn}+1234567890123456", out errors);
        Check(imprecise == null && errors.Any(e =>
                e.Contains("significant")),
            "db1137: 16-significant-digit literal refused",
            string.Join("; ", errors));
        var tiny = ParseFormula(
            "{amount_afn}*0.0000000000000000001", out errors);
        Check(tiny != null,
            "db1137: tiny 1-significant-digit literal parses",
            string.Join("; ", errors));
        var round = ParseFormula(
            "{amount_afn}+1000000000000000", out errors);
        Check(round != null,
            "db1137: round 1e15 literal parses",
            string.Join("; ", errors));

        // 3. Formula literals as models/Afghans type them:
        // thousands comma (1,000), percent postfix (5%, ۵٪).
        // Both earned the misleading "only placeholders/numbers"
        // repair error. A comma that is not between digits and
        // a bare % stay refused.
        var comma = ParseFormula("{amount_afn}+1,000", out errors);
        Check(comma != null &&
              comma.Entity("ex").Field("f").Formula ==
                  "{amount_afn}+1000",
            "db1137: thousands comma normalized",
            comma == null ? string.Join("; ", errors)
                : comma.Entity("ex").Field("f").Formula);
        var percent = ParseFormula("{amount_afn}*5%", out errors);
        Check(percent != null &&
              percent.Entity("ex").Field("f").Formula ==
                  "{amount_afn}*5/100",
            "db1137: percent postfix normalized",
            percent == null ? string.Join("; ", errors)
                : percent.Entity("ex").Field("f").Formula);
        var faPercent = ParseFormula("{amount_afn}*۵٪", out errors);
        Check(faPercent != null &&
              faPercent.Entity("ex").Field("f").Formula ==
                  "{amount_afn}*5/100",
            "db1137: Arabic percent sign normalized",
            faPercent == null ? string.Join("; ", errors)
                : faPercent.Entity("ex").Field("f").Formula);
        var badComma = ParseFormula("{amount_afn}+,100", out errors);
        Check(badComma == null,
            "db1137: leading comma still refused",
            string.Join("; ", errors));
        var badPercent = ParseFormula("{amount_afn}+%", out errors);
        Check(badPercent == null,
            "db1137: bare percent still refused",
            string.Join("; ", errors));

        // 4. Word template language spellings: the database spec
        // accepts prs/per/farsi/fa_AF/دری and en_GB, but WordLane
        // refused them, so the same model answer built a sheet
        // and failed the letter.
        foreach (string lang in new[] { "prs", "fa_AF", "دری" })
        {
            bool persian = false, threw = false;
            try
            {
                persian = WordLane.PlanLetter(JObject.Parse(
                    "{\"language\":\"" + lang +
                    "\",\"subject\":\"s\",\"body\":\"b\"}")).Persian;
            }
            catch { threw = true; }
            Check(!threw && persian,
                "db1137: Word language " + lang + " is Persian");
        }
        bool english = true, enThrew = false;
        try
        {
            english = WordLane.PlanLetter(JObject.Parse(
                "{\"language\":\"en_GB\",\"subject\":\"s\",\"body\":\"b\"}"))
                .Persian;
        }
        catch { enThrew = true; }
        Check(!enThrew && !english,
            "db1137: Word language en_GB is English");

        // 5. Phone paste shapes: fullwidth plus (＋93…) and dot
        // grouping (0700.123.456) are the same Afghan mobile;
        // CanonicalPhone returned null, so sample rows / summary
        // criteria for that customer never matched.
        Check(AfghanReference.CanonicalPhone("＋93 700 123 456") ==
                  "0700123456",
            "db1137: fullwidth-plus phone canonical",
            AfghanReference.CanonicalPhone("＋93 700 123 456") ?? "null");
        Check(AfghanReference.CanonicalPhone("0700.123.456") ==
                  "0700123456",
            "db1137: dot-grouped phone canonical",
            AfghanReference.CanonicalPhone("0700.123.456") ?? "null");
        Check(AfghanReference.CanonicalPhone("0700.123.45") == null,
            "db1137: short dot phone still refused");

        // 6. Spec scalar coercion parity: capacity:null errored
        // (Bool/Str treat null as absent, Int did not);
        // capacity in Arabic-Indic digits (٢٠٠) errored while
        // Persian digits worked; sampleData "۱"/"۰" errored
        // while "1"/"0" worked.
        var nullCap = DatabaseSpecParser.Parse(
            "{\"title\":\"t\",\"language\":\"fa\",\"capacity\":null," +
            "\"entities\":[{\"key\":\"ex\",\"sheet\":\"حساب\"," +
            "\"title\":\"حساب\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}]}]}",
            out errors);
        Check(nullCap != null && nullCap.Capacity == 200,
            "db1137: capacity null means default",
            string.Join("; ", errors));
        var arabicCap = DatabaseSpecParser.Parse(
            "{\"title\":\"t\",\"language\":\"fa\",\"capacity\":\"٢٠٠\"," +
            "\"entities\":[{\"key\":\"ex\",\"sheet\":\"حساب\"," +
            "\"title\":\"حساب\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}]}]}",
            out errors);
        Check(arabicCap != null && arabicCap.Capacity == 200,
            "db1137: capacity Arabic-Indic digits",
            string.Join("; ", errors));
        var faBool = DatabaseSpecParser.Parse(
            "{\"title\":\"t\",\"language\":\"fa\",\"sampleData\":\"۰\"," +
            "\"entities\":[{\"key\":\"ex\",\"sheet\":\"حساب\"," +
            "\"title\":\"حساب\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}]}]}",
            out errors);
        Check(faBool != null && !faBool.SampleData,
            "db1137: sampleData Persian zero is false",
            string.Join("; ", errors));

        // 7. Formal Dari approval rejection: منظور نگردید /
        // تأیید نشد matched no excluded entry and itself read
        // as the approval marker, so rejected AND pending
        // amounts entered every total.
        var status = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
                { "منظور شد", "منظور نگردید", "در انتظار" }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(status);
        Check(excluded.Contains("منظور نگردید") &&
              excluded.Contains("در انتظار"),
            "db1137: منظور نگردید + pending excluded",
            string.Join("/", excluded));
        status.Choices = new List<string>
            { "تأیید شد", "تأیید نشد", "در انتظار" };
        excluded = AccountingSemantics.ExcludedValuesFor(status);
        Check(excluded.Contains("تأیید نشد") &&
              excluded.Contains("در انتظار"),
            "db1137: تأیید نشد + pending excluded",
            string.Join("/", excluded));

        // 8. Error-literal criteria: COUNTIF(range,"#N/A")
        // counts #N/A error cells, not text cells holding the
        // choice "#N/A"; the exact twin compares text.
        string countIf = FormulaCatalog.CountIf(
            "حاضری", "D", 5, 204, "#N/A");
        Check(countIf.StartsWith("=SUMPRODUCT", StringComparison.Ordinal),
            "db1137: #N/A criteria takes exact twin", countIf);

        // 9. Qualified rials: ریال سعودی collapsed into IRR, so
        // Saudi + Iranian rials summed as one currency and
        // halalas rounded away. دالر هنگ‌کنگ likewise merged
        // into USD.
        Check(AccountingSemantics.CurrenciesNamedInLabel(
                  "مبلغ (ریال سعودی)").Contains("SAR") &&
              !AccountingSemantics.CurrenciesNamedInLabel(
                  "مبلغ (ریال سعودی)").Contains("IRR"),
            "db1137: Saudi riyal is SAR, not IRR",
            string.Join("/", AccountingSemantics
                .CurrenciesNamedInLabel("مبلغ (ریال سعودی)")));
        Check(AccountingSemantics.CurrenciesNamedInLabel(
                  "مبلغ (ریال ایرانی)").Contains("IRR"),
            "db1137: Iranian riyal stays IRR");
        Check(AccountingSemantics.CurrenciesNamedInLabel(
                  "مبلغ (دالر هنگ‌کنگ)").Contains("HKD") &&
              !AccountingSemantics.CurrenciesNamedInLabel(
                  "مبلغ (دالر هنگ‌کنگ)").Contains("USD"),
            "db1137: Hong Kong dollar is HKD, not USD",
            string.Join("/", AccountingSemantics
                .CurrenciesNamedInLabel("مبلغ (دالر هنگ‌کنگ)")));

        // 10. Mixed-currency heading named by code: مبلغ
        // (AFN/EUR) over افغانی/یورو choices was rejected as
        // "names only افغانی" — EUR was not in the hard-coded
        // code list.
        var mixed = DatabaseSpecParser.Parse(
            "{\"title\":\"t\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"ex\",\"sheet\":\"حساب\",\"title\":\"حساب\",\"fields\":[" +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"یورو\"]}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ (AFN/EUR)\"," +
            "\"type\":\"money\",\"total\":true}]}]}", out errors);
        Check(mixed != null,
            "db1137: AFN/EUR heading names both currencies",
            string.Join("; ", errors));

        // 11. Phone trunk-in-parentheses: +93 (0)700… stripped
        // to +930700… and rejected as not an Afghan mobile.
        Check(AfghanReference.CanonicalPhone("+93 (0)700 123 456") ==
                  "0700123456",
            "db1137: +93 (0) phone canonical",
            AfghanReference.CanonicalPhone("+93 (0)700 123 456") ?? "null");

        // 12. Aggregate exclusion typed literal: excludeValues
        // ["001"] hand-quoted into SUMIFS as "<>001", which
        // Excel type-parses and also excludes batch "1"; the
        // mirror excludes only exact "001". The twin must win.
        var agg = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی فعلی\",\"type\":\"formula\"," +
            "\"aggregate\":{\"baseField\":\"opening_stock\"," +
            "\"selfMatchField\":\"name\",\"terms\":[" +
            "{\"entity\":\"sales\",\"matchField\":\"good\"," +
            "\"valueField\":\"qty\",\"sign\":-1," +
            "\"excludeField\":\"batch\",\"excludeValues\":[\"001\"]}]}}]," +
            "\"rows\":[{\"name\":\"برنج\",\"opening_stock\":20}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"batch\",\"label\":\"بچ\",\"type\":\"choice\"," +
            "\"choices\":[\"001\",\"1\",\"2\"]}]," +
            "\"rows\":[{\"good\":\"برنج\",\"qty\":5,\"batch\":\"1\"}," +
            "{\"good\":\"برنج\",\"qty\":7,\"batch\":\"001\"}]}]}",
            out errors);
        Check(agg != null, "db1137: aggregate spec parses",
            string.Join("; ", errors));
        if (agg != null)
        {
            string formula = DatabaseCompiler.FormulaFor(
                agg, agg.Entity("goods"),
                agg.Entity("goods").Field("stock"), 5, 204);
            Check(!formula.Contains("\"<>001\""),
                "db1137: typed exclusion takes exact twin", formula);
            double result;
            Check(DatabaseCompiler.TryEvaluateFormula(
                      agg, agg.Entity("goods"),
                      agg.Entity("goods").Field("stock"),
                      agg.Entity("goods").Rows[0], out result) &&
                  Math.Abs(result - 15) < 0.001,
                "db1137: mirror stock 20-5=15",
                result.ToString());
        }

        // 13. Header/footer text parity: only even-page went
        // through CleanField; header.set landed bidi-override /
        // control / unbounded text verbatim while the preview
        // sanitised it away from the approver.
        bool bidiThrew = false;
        try
        {
            WordReview.AppliedHeaderFooterText(
                "header.set", "Safe\u202Eevil");
        }
        catch { bidiThrew = true; }
        Check(bidiThrew,
            "db1137: header.set bidi text refused like even_page");
        Check(WordReview.AppliedHeaderFooterText(
                  "footer.first_page", "  متن  ") == "متن",
            "db1137: first_page text trimmed like even_page");

        // 14. Header/footer preview->apply pin (even-page
        // backlog): preview resolved section 1, apply
        // re-resolved the live selection with no pin, so a
        // click into section 2 during confirmation wrote the
        // unseen section and Reject pointed at section 1.
        string engine = System.IO.File.ReadAllText(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        string extensions = System.IO.File.ReadAllText(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        string wordLane = System.IO.File.ReadAllText(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        Check(engine.Contains("_expectedHeaderFooterPin") &&
              extensions.Contains("CheckHeaderFooterPin") &&
              wordLane.Contains("CheckHeaderFooterPin"),
            "db1137: header/footer pin stamped and verified");

        // 15. table.delete pin hashed only the first cell: an
        // edit in any other cell during confirmation passed
        // the irreversible delete unseen.
        Check(!engine.Contains("firstCell") &&
              wordLane.Contains("table.Range.Text"),
            "db1137: table pin hashes full table text");

        // 16. PPT shape.rename: no validation/read-back, so a
        // duplicate name silently uniquified by PowerPoint
        // reported success and journal Reject refused forever;
        // invisible/bidi names landed too.
        int renameAt = extensions.IndexOf("case \"shape.rename\":",
            StringComparison.Ordinal);
        string renameCase = renameAt < 0 ? "" :
            extensions.Substring(renameAt,
                Math.Min(1400, extensions.Length - renameAt));
        Check(renameCase.Contains("ValidateBoundedName") &&
              renameCase.Contains("read-back verification"),
            "db1137: shape.rename validates and read-back verifies",
            renameCase);
    }
}
