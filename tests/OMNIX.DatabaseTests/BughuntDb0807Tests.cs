using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// db0807 (2026-12-25 08:07 Kabul): literal *IF(S) criteria that
// Excel re-parses (operator-leading ">5"/">=5"/"<>30", numeric
// "001", padded " TRUE ", Persian-digit "۱۲۳") must use the exact
// SUMPRODUCT twin, not "=" prefix criteria ("=>5" comparison,
// type-loose numeric/bool match). Table hash missed the table's
// own AutoFilter/headers/totals-calculation; PPT slide hash used
// design NAME only (same-name retheme invisible).
internal static class BughuntDb0807Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static string Source(params string[] parts)
    {
        string root = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && root != null; i++)
        {
            string path = root;
            foreach (string p in parts) path = Path.Combine(path, p);
            if (File.Exists(path)) return File.ReadAllText(path);
            root = Path.GetDirectoryName(root);
        }
        return "";
    }

    private static List<KeyValuePair<string, string>> Crit(
        params string[] pairs)
    {
        var list = new List<KeyValuePair<string, string>>();
        for (int i = 0; i + 1 < pairs.Length; i += 2)
            list.Add(new KeyValuePair<string, string>(
                pairs[i], pairs[i + 1]));
        return list;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        // G1: operator-leading literal -> SUMPRODUCT exact.
        string countIf = FormulaCatalog.CountIf(
            "S", "A", 5, 204, ">5");
        Check(countIf.Contains("SUMPRODUCT(--(") &&
              countIf.Contains("=\">5\")") &&
              !countIf.Contains("COUNTIF"),
            "db0807: countif literal >5 exact twin", countIf);
        string sumIfs = FormulaCatalog.SumIfs(
            "S", "B", 5, 204,
            Crit("A", ">=5", "C", FormulaCatalog.Exclude("لغو")));
        Check(sumIfs.Contains("SUMPRODUCT(--(") &&
              sumIfs.Contains("=\">=5\"") &&
              sumIfs.Contains("<>\"لغو\"") &&
              !sumIfs.Contains("SUMIFS"),
            "db0807: sumifs literal >=5 + exclusion twin", sumIfs);
        // G1b: numeric-looking literal is type-loose in criteria.
        string countIfs = FormulaCatalog.CountIfs(
            "S", 5, 204, Crit("A", "001"));
        Check(countIfs.Contains("SUMPRODUCT(--(") &&
              countIfs.Contains("=\"001\")"),
            "db0807: countifs literal 001 exact twin", countIfs);
        // G1c: padded boolean literal parses as boolean criteria.
        string sumIf = FormulaCatalog.SumIf(
            "S", "A", "B", 5, 204, " TRUE ");
        Check(sumIf.Contains("SUMPRODUCT(--(") &&
              sumIf.Contains("=\" TRUE \")"),
            "db0807: sumif padded TRUE exact twin", sumIf);
        // G1d: Persian-digit literal (fa locale numeric parse).
        string fa = FormulaCatalog.CountIf(
            "S", "A", 5, 204, "۱۲۳");
        Check(fa.Contains("SUMPRODUCT(--(") &&
              fa.Contains("=\"۱۲۳\")"),
            "db0807: countif Persian-digit literal twin", fa);
        // G1e: average over operator literal: no AVERAGEIFS.
        string avg = FormulaCatalog.AverageIfs(
            "S", "C", 5, 204,
            Crit("B", "<>30", "D", FormulaCatalog.Exclude("لغو")));
        Check(!avg.Contains("AVERAGEIFS") &&
              avg.Contains("SUMPRODUCT(--(") &&
              avg.Contains("=\"<>30\""),
            "db0807: averageifs literal <>30 exact twin", avg);
        // G1f: exclusion of numeric-looking literal, local form.
        string local = FormulaCatalog.SumIfsLocal(
            "B", 5, 204,
            Crit("A", FormulaCatalog.Exclude("001")));
        Check(local.Contains("SUMPRODUCT(--(") &&
              local.Contains("<>\"001\")") &&
              !local.Contains("SUMIFS"),
            "db0807: local exclude 001 exact twin", local);
        // Guards: ordinary/wildcard literals keep *IF(S) criteria.
        string normal = FormulaCatalog.CountIf(
            "حاضری", "D", 5, 204, "حاضر*");
        Check(normal.Contains("COUNTIF(") &&
              normal.Contains("حاضر~*"),
            "db0807: wildcard literal keeps COUNTIF", normal);
        string plain = FormulaCatalog.SumIfs(
            "S", "B", 5, 204,
            Crit("A", "پرداخت‌شده",
                 "C", FormulaCatalog.Exclude("لغو")));
        Check(plain.Contains("SUMIFS(") &&
              plain.Contains("\"<>لغو\""),
            "db0807: plain literal keeps SUMIFS", plain);

        // G2: table hash covers table filter/headers/totals.
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        int tableAt = excel.IndexOf("foreach (Excel.ListObject table",
            StringComparison.Ordinal);
        string tableSection = tableAt < 0 ? "" :
            excel.Substring(tableAt, Math.Min(3000,
                excel.Length - tableAt));
        Check(tableSection.Contains("table.AutoFilter") &&
              tableSection.Contains("table.ShowHeaders") &&
              tableSection.Contains("table.ShowAutoFilter"),
            "db0807: table hash filter+headers+dropdown");
        Check(tableSection.Contains("TotalsCalculation"),
            "db0807: table hash totals calculation");

        // G3: PPT design identity beyond name.
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        int slideAt = ppt.IndexOf("private static string CreatedSlideContentHash",
            StringComparison.Ordinal);
        string slideSection = slideAt < 0 ? "" :
            ppt.Substring(slideAt, Math.Min(30000,
                ppt.Length - slideAt));
        Check(slideSection.Contains("ThemeColorScheme") &&
              slideSection.Contains("Colors("),
            "db0807: slide hash theme colours");
        Check(slideSection.Contains("ThemeFontScheme") &&
              slideSection.Contains("MajorFont") &&
              slideSection.Contains("MinorFont"),
            "db0807: slide hash theme fonts");

        // G4: Word search resets every Find-dialog option.
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        Check(word.Contains("finder.MatchControl = false") &&
              word.Contains("finder.MatchPrefix = false") &&
              word.Contains("finder.MatchSuffix = false") &&
              word.Contains("finder.MatchPhrase = false") &&
              word.Contains("finder.MatchFuzzy = false") &&
              word.Contains("finder.HanjaPhoneticHangul = false"),
            "db0807: word search resets all find options");
        // G5: rewrite pin includes story; non-main read-back real.
        Check(word.Contains("_pendingRewriteStory") &&
              !word.Contains("mainStory ? \"\" : expected"),
            "db0807: rewrite pin story + real read-back");
        // G6: content control placeholder/lock handling.
        string lane = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityWordLane.cs");
        Check(lane.Contains("ShowingPlaceholderText") &&
              lane.Contains("LockContents"),
            "db0807: content control placeholder+lock");

        // G7: typed summary criteria stay typed (numeric field
        // "100" matches stored numbers, date field non-ISO
        // "2024/01/02" matches the serial), never text equality.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"capacity\":20,\"entities\":[" +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"paid\",\"label\":\"پرداخت\",\"type\":\"money\"}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}," +
            "{\"key\":\"day\",\"label\":\"تاریخ میلادی\",\"type\":\"date\"}]," +
            "\"rows\":[{\"paid\":0,\"amount\":5,\"day\":\"2024-01-01\"}," +
            "{\"paid\":100,\"amount\":7,\"day\":\"2024-01-02\"}]}]," +
            "\"summary\":{\"sheet\":\"گزارش\",\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"صد\",\"entity\":\"sales\",\"field\":\"paid\"," +
            "\"criteria\":\"100\",\"aggregate\":\"countif\"}," +
            "{\"label\":\"روز دوم\",\"entity\":\"sales\",\"field\":\"day\"," +
            "\"criteria\":\"2024/01/02\",\"sumField\":\"amount\",\"aggregate\":\"sumif\"}]}}",
            out errors);
        Check(spec != null, "db0807: typed summary spec parses",
            string.Join(";", errors));
        if (spec != null)
        {
            var plan = DatabaseCompiler.Compile(spec);
            var summary = plan.Stages.FirstOrDefault(
                s => s.Id == "db-summary");
            string rows = summary == null ? "" :
                summary.Args["rows"].ToString();
            Check(rows.Contains("ISNUMBER(") &&
                  rows.Contains("=100)"),
                "db0807: numeric summary criteria typed", rows);
            Check(rows.Contains("DATE(2024,1,2)"),
                "db0807: non-ISO date summary criteria serial",
                rows);
        }
    }
}
