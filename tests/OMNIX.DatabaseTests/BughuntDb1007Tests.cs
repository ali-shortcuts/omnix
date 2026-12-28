using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;

// db1007 (2026-12-25 10:07 Kabul, database/Word/PPT lane):
// backlog crop unit scale (COM crop is in ORIGINAL-picture
// points, the guard mixed in displayed shape Width); fresh:
// constant-division money rounding, *0 zero denominator,
// Arabic/fullwidth formula literals.
internal static class BughuntDb1007Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }
    private static string Src(string path)
    { return System.IO.File.ReadAllText(path); }

    private static DatabaseSpec Parse(string fields, out List<string> errors)
    {
        return DatabaseSpecParser.Parse(
            "{\"title\":\"t\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"ex\",\"sheet\":\"حساب\",\"title\":\"حساب\",\"fields\":[" +
            fields + "]}]}", out errors);
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;

        // 1. MoneyDecimals: division by a CONSTANT is scaling,
        // not a unit rate. {amount_afn}/2 and
        // {amount_afn}*{discount_percent}/100 stored unrounded
        // fractions under a whole-AFN display, so displayed
        // lines missed the displayed total (IsMoneyLike already
        // knew this via HasPlaceholderDivision; MoneyDecimals
        // used any "/"). Division BY A FIELD stays unrounded.
        List<string> errors;
        var spec = Parse(
            "{\"key\":\"amount_afn\",\"label\":\"مبلغ (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"amount_usd\",\"label\":\"مبلغ (دالر)\",\"type\":\"money\"}," +
            "{\"key\":\"discount_percent\",\"label\":\"فیصدی تخفیف\",\"type\":\"number\"}," +
            "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\"}," +
            "{\"key\":\"half_afn\",\"label\":\"سهم (افغانی)\",\"type\":\"formula\",\"formula\":\"{amount_afn}/2\"}," +
            "{\"key\":\"discount_afn\",\"label\":\"تخفیف (افغانی)\",\"type\":\"formula\",\"formula\":\"{amount_afn}*{discount_percent}/100\"}," +
            "{\"key\":\"half_usd\",\"label\":\"سهم (دالر)\",\"type\":\"formula\",\"formula\":\"{amount_usd}/2\"}," +
            "{\"key\":\"unit_rate\",\"label\":\"نرخ هر واحد (افغانی)\",\"type\":\"formula\",\"formula\":\"{amount_afn}/{qty}\"}",
            out errors);
        Check(spec != null, "db1007: money spec parses",
            string.Join("; ", errors));
        if (spec != null)
        {
            var ex = spec.Entity("ex");
            Check(AccountingSemantics.MoneyDecimals(
                    ex, ex.Field("half_afn")) == 0,
                "db1007: AFN half ({amount}/2) rounds whole",
                Convert.ToString(AccountingSemantics.MoneyDecimals(
                    ex, ex.Field("half_afn"))));
            Check(AccountingSemantics.MoneyDecimals(
                    ex, ex.Field("discount_afn")) == 0,
                "db1007: AFN percent discount (/100) rounds whole",
                Convert.ToString(AccountingSemantics.MoneyDecimals(
                    ex, ex.Field("discount_afn"))));
            Check(AccountingSemantics.MoneyDecimals(
                    ex, ex.Field("half_usd")) == 2,
                "db1007: USD half ({amount}/2) rounds cents",
                Convert.ToString(AccountingSemantics.MoneyDecimals(
                    ex, ex.Field("half_usd"))));
            Check(AccountingSemantics.MoneyDecimals(
                    ex, ex.Field("unit_rate")) == null,
                "db1007: AFN unit rate (/{qty}) stays unrounded");
        }

        // 2. Constant-zero denominator hidden by *0:
        // {amount}/({qty}*0) built "successfully" and IFERROR
        // blanked every row, total 0. Same for 0*{qty} and
        // {qty}-{qty}+0. A real denominator still parses.
        foreach (string formula in new[]
            { "{amount_afn}/({qty}*0)", "{amount_afn}/(0*{qty})",
              "{amount_afn}/({qty}-{qty}+0)" })
        {
            var bad = Parse(
                "{\"key\":\"amount_afn\",\"label\":\"مبلغ (افغانی)\",\"type\":\"money\"}," +
                "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\"}," +
                "{\"key\":\"bad\",\"label\":\"بد\",\"type\":\"formula\",\"formula\":\"" +
                formula + "\"}", out errors);
            Check(bad == null && errors.Any(e =>
                    e.Contains("constant zero")),
                "db1007: zero denominator refused " + formula,
                string.Join("; ", errors));
        }
        var good = Parse(
            "{\"key\":\"amount_afn\",\"label\":\"مبلغ (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\"}," +
            "{\"key\":\"ok\",\"label\":\"خوب\",\"type\":\"formula\",\"formula\":\"{amount_afn}/({qty}*2)\"}",
            out errors);
        Check(good != null, "db1007: real denominator still parses",
            string.Join("; ", errors));

        // 3. Formula literals in Afghan typing: Arabic decimal
        // separator U+066B, thousands U+066C and fullwidth
        // digits/operators are the same arithmetic. Persian
        // digits were already converted; these earned a
        // misleading "only placeholders/numbers" repair error.
        var local = Parse(
            "{\"key\":\"amount_afn\",\"label\":\"مبلغ (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"a\",\"label\":\"الف\",\"type\":\"formula\",\"formula\":\"{amount_afn}*٥٫٥\"}," +
            "{\"key\":\"b\",\"label\":\"ب\",\"type\":\"formula\",\"formula\":\"{amount_afn}+١٬٠٠٠\"}," +
            "{\"key\":\"c\",\"label\":\"ج\",\"type\":\"formula\",\"formula\":\"{amount_afn}＋５０\"}",
            out errors);
        Check(local != null, "db1007: Arabic/fullwidth formula parses",
            string.Join("; ", errors));
        if (local != null)
        {
            var ex = local.Entity("ex");
            Check(ex.Field("a").Formula == "{amount_afn}*5.5",
                "db1007: Arabic decimal separator normalized",
                ex.Field("a").Formula);
            Check(ex.Field("b").Formula == "{amount_afn}+1000",
                "db1007: Arabic thousands separator normalized",
                ex.Field("b").Formula);
            Check(ex.Field("c").Formula == "{amount_afn}+50",
                "db1007: fullwidth digit/operator normalized",
                ex.Field("c").Formula);
        }

        // 4. Crop unit scale (backlog): PowerPoint CropLeft/
        // Right/Top/Bottom are points relative to the ORIGINAL
        // picture size (Microsoft docs: 100pt picture rescaled
        // to 200pt, CropTop=50 crops 100 displayed points).
        // The guard compared new crops against displayed
        // shape.Width + old crops, mixing scales: a 200%
        // picture could pass a crop that removes the whole
        // original (COM clamp/throw mid-apply), a 50% picture
        // was refused valid crops. Pure guard now takes the
        // original size; COM probe stays unproven here.
        Check(PowerPointFidelity.CropRemovesWholePicture(
                60, 60, 0, 0, 100, 80),
            "db1007: crop 60+60 removes 100pt original");
        Check(!PowerPointFidelity.CropRemovesWholePicture(
                40, 40, 30, 30, 100, 80),
            "db1007: crop inside original allowed");
        Check(PowerPointFidelity.CropRemovesWholePicture(
                0, 0, 40, 40, 100, 80),
            "db1007: crop 40+40 removes 80pt original height");
        string ppt = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        Check(!ppt.Contains("shape.Width + format.CropLeft") &&
              ppt.Contains("CropRemovesWholePicture"),
            "db1007: crop guard uses original size, not displayed");
    }
}
