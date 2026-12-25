using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 5e151bc, cycle
// 2026-12-24 10:37 Kabul, continuation of 09:37 backlog + fresh
// hunter particles). Each group was proven failing first.
internal static class BughuntDb1037Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        CashBookRunningBalance();
        GenericUnitDimension();
        WordAstralWholeWord();
        FontNameTab();
        RevisionKeySeparator();
        LoneSurrogates();
        PptMapSafeAstral();
        PptPersianInvalidIndex();
    }

    private static void PptPersianInvalidIndex()
    {
        // Adapter is COM-bound (not in this assembly): source contract.
        // Persian-digit index "۲" failed int.TryParse -> 0 -> silently
        // appended; explicit invalid index did the same.
        string src = System.IO.File.ReadAllText(
            "src/OMNIX.Core/Context/PowerPointHostAdapter.cs");
        Check(src.Contains("HostGuards.TryParseIntArg(s, out v)"),
            "bughunt-db1037: ppt ParseInt accepts Persian digits");
        Check(src.Contains("InsertIndexArg(args)") &&
              src.Contains("omit it to append at the end"),
            "bughunt-db1037: explicit invalid insert index refuses");
        Check(src.Contains("slideIndex <= 0 && !explicitIndex"),
            "bughunt-db1037: reveal never falls back on explicit invalid");
        int v;
        Check(HostGuards.TryParseIntArg("۲", out v) && v == 2,
            "bughunt-db1037: Persian digit index parses to 2");
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static void CashBookRunningBalance()
    {
        // مانده نقدی is a RUNNING balance: row 1 must show the balance
        // after row 1 only, not the final account total repeated on
        // every row (the aggregate summed the whole account range).
        var spec = Parse(
            "{\"title\":\"دفتر نقدی\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"cash_book\",\"sheet\":\"دفتر نقدی\",\"title\":\"دفتر نقدی\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"account\",\"label\":\"صندوق\",\"type\":\"text\"}," +
            "{\"key\":\"received\",\"label\":\"دریافت (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"paid_out\",\"label\":\"پرداخت (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"balance\",\"label\":\"مانده نقدی (افغانی)\",\"type\":\"formula\"," +
            "\"aggregate\":{\"selfMatchField\":\"account\",\"terms\":[" +
            "{\"entity\":\"cash_book\",\"matchField\":\"account\",\"valueField\":\"received\",\"sign\":1}," +
            "{\"entity\":\"cash_book\",\"matchField\":\"account\",\"valueField\":\"paid_out\",\"sign\":-1}]}}]," +
            "\"rows\":[" +
            "{\"account\":\"صندوق اصلی\",\"received\":10000,\"paid_out\":0}," +
            "{\"account\":\"صندوق اصلی\",\"received\":0,\"paid_out\":2500}," +
            "{\"account\":\"صندوق دیگر\",\"received\":500,\"paid_out\":0}," +
            "{\"account\":\"صندوق اصلی\",\"received\":1000,\"paid_out\":0}]}]}",
            "bughunt-db1037: cash book spec parses");
        if (spec == null) return;
        var entity = spec.Entity("cash_book");
        var field = entity.Field("balance");
        double[] expected = { 10000, 7500, 500, 8500 };
        for (int i = 0; i < expected.Length; i++)
        {
            double value;
            Check(DatabaseCompiler.TryEvaluateFormula(spec, entity, field,
                      entity.Rows[i], out value) && value == expected[i],
                "bughunt-db1037: running balance row " + (i + 1),
                "expected " + expected[i] + " got " + value);
        }
        var plan = DatabaseCompiler.Compile(spec);
        var agg = plan.Stages.FirstOrDefault(
            s => s.Id == "db-aggregate-cash_book-balance");
        string formula = agg == null ? "" : (string)agg.Args["formula"];
        // Expanding range: absolute start, RELATIVE end row so fill-down
        // grows it row by row ($C$5:$C5 at the first data row).
        Check(formula.Contains("$C$5:$C5") && formula.Contains("$D$5:$D5"),
            "bughunt-db1037: running balance formula expands per row",
            formula);
    }

    private static void GenericUnitDimension()
    {
        // Generic expanded primitives summed qty with no unit dimension:
        // 7 سیر + 3 کیلو totalled as one meaningless 10. The unit choice
        // field lets totals/summary split per unit like currency.
        var json = CompositionPrimitives.ComposeSpecJson(
            "موجودی", "fa", new[] { "stock_movement" });
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, errors = new List<string>());
        Check(spec != null, "bughunt-db1037: stock_movement composes",
            string.Join("; ", errors));
        if (spec == null) return;
        var entity = spec.Entities.FirstOrDefault(
            e => e.Field("qty") != null);
        Check(entity != null, "bughunt-db1037: qty entity exists");
        if (entity == null) return;
        var unit = entity.Field("unit");
        Check(unit != null && unit.Choices != null &&
              unit.Choices.Contains("سیر") && unit.Choices.Contains("کیلو"),
            "bughunt-db1037: generic primitive has unit dimension",
            string.Join(",", entity.Fields.Select(f => f.Key)));
        Check(AccountingSemantics.UnitField(entity) != null,
            "bughunt-db1037: unit field recognised for split totals");
    }

    private static void WordAstralWholeWord()
    {
        // Astral letter (Deseret 𐐨 U+10428) before/after the match is
        // part of the word; surrogate halves read as boundaries, so
        // whole-word replace matched inside a word.
        var before = WordReview.SimulateFindReplace(
            "\U00010428cat cat", "cat", "dog", false, true);
        Check(before.MatchCount == 1,
            "bughunt-db1037: astral letter before blocks whole-word",
            before.MatchCount.ToString());
        var after = WordReview.SimulateFindReplace(
            "cat\U00010428 cat", "cat", "dog", false, true);
        Check(after.MatchCount == 1,
            "bughunt-db1037: astral letter after blocks whole-word",
            after.MatchCount.ToString());
    }

    private static void FontNameTab()
    {
        // Tab is legal Word text but never a font name; CleanField let
        // "Calibri\tX" through and Word silently kept the old font.
        Check(Throws(() => WordLane.PlanDirection(new JObject
            {
                ["language"] = "fa",
                ["fontName"] = "Calibri\tX"
            })),
            "bughunt-db1037: font name with tab rejected");
        Check(!Throws(() => WordLane.PlanDirection(new JObject
            {
                ["language"] = "fa",
                ["fontName"] = "B Nazanin"
            })),
            "bughunt-db1037: plain font name still accepted");
    }

    private static void RevisionKeySeparator()
    {
        // "|" join: author/type containing the separator collided two
        // different revisions onto one identity key.
        var a = new WordRevisionInfo
        {
            Type = "insert|ali", Author = "x", DateText = "1403",
            Story = "main", Start = 1, End = 5, Text = "سلام"
        };
        var b = new WordRevisionInfo
        {
            Type = "insert", Author = "ali|x", DateText = "1403",
            Story = "main", Start = 1, End = 5, Text = "سلام"
        };
        Check(WordReview.RevisionKey(a) != WordReview.RevisionKey(b),
            "bughunt-db1037: revision key separator cannot collide");
    }

    private static void LoneSurrogates()
    {
        // Unpaired surrogates are not plain text Office can store;
        // both validators accepted them.
        Check(Throws(() => WordLane.CleanField(
                "abc\uD83D", "text", 100, false)),
            "bughunt-db1037: word field rejects lone high surrogate");
        Check(Throws(() => WordLane.CleanField(
                "abc\uDE00", "text", 100, false)),
            "bughunt-db1037: word field rejects lone low surrogate");
        Check(!Throws(() => WordLane.CleanField(
                "abc\U0001F600", "text", 100, false)),
            "bughunt-db1037: valid surrogate pair accepted");
        Check(Throws(() => PowerPointFidelity.ValidatePlainText(
                "abc\uD83D", "text")),
            "bughunt-db1037: ppt text rejects lone surrogate");
    }

    private static void PptMapSafeAstral()
    {
        // Truncation at 120 cut an emoji in half, emitting a lone
        // high surrogate into the document map.
        string cut = PowerPointFidelity.MapSafe(
            new string('a', 119) + "\U0001F600x", 120);
        bool lone = false;
        for (int i = 0; i < cut.Length; i++)
        {
            if (char.IsHighSurrogate(cut[i]) &&
                (i + 1 >= cut.Length || !char.IsLowSurrogate(cut[i + 1])))
                lone = true;
            if (char.IsLowSurrogate(cut[i]) &&
                (i == 0 || !char.IsHighSurrogate(cut[i - 1])))
                lone = true;
        }
        Check(!lone && cut.Length <= 120,
            "bughunt-db1037: MapSafe never emits lone surrogate",
            "len=" + cut.Length);
    }
}
