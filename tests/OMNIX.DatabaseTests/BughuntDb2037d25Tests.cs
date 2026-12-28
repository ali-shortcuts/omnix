using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;

// db2037d25 (2026-12-25 20:37 Kabul, database/Word/PPT lane):
// backlog — VES/KHR/LAK/MMK/MNT/BTN/MVR named no currency;
// fresh ISO remainder BDT/MOP/TOP/VUV/WST/ANG likewise (VUV
// is whole-unit, ISO exponent 0); more excluded-status
// noun/adjective forms entered totals; a compiled Word/deck
// plan over the 60000-char submit cap was refused whole by
// the playbook validator although smaller submit segments
// fit. COM unprovable here.
internal static class BughuntDb2037d25Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        BacklogCurrencies();
        FreshCurrencies();
        CanonicalAndDecimals();
        StatusForms();
        SegmentSteps();
    }

    private static string Codes(string label)
    {
        return string.Join(",", AccountingSemantics
            .CurrenciesNamedInLabel(label));
    }

    private static bool SameCodes(string label, params string[] codes)
    {
        var got = AccountingSemantics.CurrenciesNamedInLabel(label);
        return got.Length == codes.Length &&
               codes.All(c => got.Contains(c));
    }

    private static DbEntity ChoiceEntity(params string[] choices)
    {
        return new DbEntity
        {
            Key = "sales",
            Fields = new List<DbField>
            {
                new DbField
                {
                    Key = "pay_currency", Label = "نوع پرداخت",
                    Type = "choice",
                    Choices = new List<string>(choices)
                },
                new DbField
                {
                    Key = "amount", Label = "مبلغ", Type = "money"
                }
            }
        };
    }

    private static int? Decimals(string label)
    {
        var e = new DbEntity
        {
            Key = "ex",
            Fields = new List<DbField>
            {
                new DbField
                { Key = "qty", Label = "تعداد", Type = "number" },
                new DbField
                { Key = "rate", Label = "نرخ " + label, Type = "money" },
                new DbField
                {
                    Key = "total", Label = "مجموع " + label,
                    Type = "formula", Formula = "{qty}*{rate}"
                }
            }
        };
        return AccountingSemantics.MoneyDecimals(e, e.Field("total"));
    }

    private static void BacklogCurrencies()
    {
        Check(SameCodes("مبلغ (بولیوار ونزوئلا)", "VES") &&
              SameCodes("مبلغ (بولیوار)", "VES") &&
              SameCodes("Amount (Venezuelan bolivar)", "VES") &&
              SameCodes("Amount (bolívar)", "VES") &&
              SameCodes("مبلغ (VES)", "VES"),
            "db2037d25: VES bolivar", Codes("مبلغ (بولیوار)"));
        // Bare ریل is a rail and bare کیپ a cap: qualified
        // Dari only, like درام; English kip/riel qualified.
        Check(SameCodes("مبلغ (ریل کامبوج)", "KHR") &&
              SameCodes("Amount (Cambodian riel)", "KHR") &&
              SameCodes("مبلغ (KHR)", "KHR") &&
              SameCodes("مبلغ (ریل)") &&
              SameCodes("مبلغ (کیپ لائوس)", "LAK") &&
              SameCodes("مبلغ (کیپ لاوس)", "LAK") &&
              SameCodes("Amount (Lao kip)", "LAK") &&
              SameCodes("مبلغ (LAK)", "LAK") &&
              SameCodes("مبلغ (کیپ)"),
            "db2037d25: KHR/LAK, bare traps none",
            Codes("مبلغ (ریل کامبوج)"));
        Check(SameCodes("مبلغ (کیات میانمار)", "MMK") &&
              SameCodes("مبلغ (کیات)", "MMK") &&
              SameCodes("Amount (Myanmar kyat)", "MMK") &&
              SameCodes("مبلغ (MMK)", "MMK") &&
              SameCodes("مبلغ (توگریک مغولستان)", "MNT") &&
              SameCodes("مبلغ (توگریک)", "MNT") &&
              SameCodes("Amount (Mongolian tugrik)", "MNT") &&
              SameCodes("مبلغ (MNT)", "MNT"),
            "db2037d25: MMK/MNT", Codes("مبلغ (کیات)"));
        Check(SameCodes("مبلغ (نگولتروم بوتان)", "BTN") &&
              SameCodes("مبلغ (نگولتروم)", "BTN") &&
              SameCodes("Amount (Bhutanese ngultrum)", "BTN") &&
              SameCodes("مبلغ (BTN)", "BTN") &&
              SameCodes("مبلغ (روفیه مالدیو)", "MVR") &&
              SameCodes("مبلغ (روفیه)", "MVR") &&
              SameCodes("Amount (Maldivian rufiyaa)", "MVR") &&
              SameCodes("مبلغ (MVR)", "MVR"),
            "db2037d25: BTN/MVR", Codes("مبلغ (روفیه)"));
    }

    private static void FreshCurrencies()
    {
        Check(SameCodes("مبلغ (تاکا بنگلادش)", "BDT") &&
              SameCodes("مبلغ (تاکا)", "BDT") &&
              SameCodes("Amount (Bangladeshi taka)", "BDT") &&
              SameCodes("مبلغ (BDT)", "BDT") &&
              SameCodes("مبلغ (پاتاکا ماکائو)", "MOP") &&
              SameCodes("مبلغ (پاتاکا)", "MOP") &&
              SameCodes("Amount (Macanese pataca)", "MOP") &&
              SameCodes("مبلغ (MOP)", "MOP"),
            "db2037d25: BDT/MOP", Codes("مبلغ (تاکا)"));
        // Bare گیلدر/guilder is the historical Dutch unit:
        // ANG needs the Antillean qualifier.
        Check(SameCodes("مبلغ (پانگا تونگا)", "TOP") &&
              SameCodes("مبلغ (پانگا)", "TOP") &&
              SameCodes("Amount (Tongan paanga)", "TOP") &&
              SameCodes("مبلغ (TOP)", "TOP") &&
              SameCodes("مبلغ (واتو وانواتو)", "VUV") &&
              SameCodes("Amount (Vanuatu vatu)", "VUV") &&
              SameCodes("مبلغ (VUV)", "VUV") &&
              SameCodes("مبلغ (تالا ساموا)", "WST") &&
              SameCodes("مبلغ (تالا)", "WST") &&
              SameCodes("Amount (Samoan tala)", "WST") &&
              SameCodes("مبلغ (WST)", "WST") &&
              SameCodes("مبلغ (گیلدر آنتیل)", "ANG") &&
              SameCodes("Amount (Netherlands Antillean guilder)",
                  "ANG") &&
              SameCodes("مبلغ (ANG)", "ANG") &&
              SameCodes("مبلغ (گیلدر)"),
            "db2037d25: TOP/VUV/WST/ANG",
            Codes("مبلغ (واتو وانواتو)"));
    }

    private static void CanonicalAndDecimals()
    {
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "بولیوار ونزوئلا") == "cur:VES" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "بولیوار") == "cur:VES" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "ves") == "cur:VES" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "ریل کامبوج") == "cur:KHR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "khr") == "cur:KHR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "ریل") == null &&
              AccountingSemantics.CanonicalDimensionChoice(
                "کیپ لائوس") == "cur:LAK" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "lak") == "cur:LAK" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "کیپ") == null &&
              AccountingSemantics.CanonicalDimensionChoice(
                "کیات میانمار") == "cur:MMK" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "mmk") == "cur:MMK" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "توگریک مغولستان") == "cur:MNT" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "mnt") == "cur:MNT" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "نگولتروم بوتان") == "cur:BTN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "btn") == "cur:BTN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "روفیه مالدیو") == "cur:MVR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "mvr") == "cur:MVR",
            "db2037d25: backlog canonical labels");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "تاکا بنگلادش") == "cur:BDT" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "bdt") == "cur:BDT" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "پاتاکا ماکائو") == "cur:MOP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "mop") == "cur:MOP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "پانگا تونگا") == "cur:TOP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "top") == "cur:TOP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "واتو وانواتو") == "cur:VUV" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "vuv") == "cur:VUV" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "تالا ساموا") == "cur:WST" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "wst") == "cur:WST" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "گیلدر آنتیل") == "cur:ANG" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "ang") == "cur:ANG" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "گیلدر") == null,
            "db2037d25: fresh canonical labels");
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "بولیوار ونزوئلا")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "ریل کامبوج")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "واتو وانواتو")) != null &&
              AccountingSemantics.IsCurrencyChoice("ves") &&
              AccountingSemantics.IsCurrencyChoice("khr") &&
              AccountingSemantics.IsCurrencyChoice("lak") &&
              AccountingSemantics.IsCurrencyChoice("mmk") &&
              AccountingSemantics.IsCurrencyChoice("mnt") &&
              AccountingSemantics.IsCurrencyChoice("btn") &&
              AccountingSemantics.IsCurrencyChoice("mvr") &&
              AccountingSemantics.IsCurrencyChoice("bdt") &&
              AccountingSemantics.IsCurrencyChoice("vuv") &&
              AccountingSemantics.IsCurrencyChoice("ang"),
            "db2037d25: backlog/fresh choice splits");
        // VUV minor unit is 0; the rest keep cents.
        Check(Decimals("(بولیوار)") == 2 &&
              Decimals("(ریل کامبوج)") == 2 &&
              Decimals("(کیپ لائوس)") == 2 &&
              Decimals("(کیات)") == 2 &&
              Decimals("(توگریک)") == 2 &&
              Decimals("(نگولتروم)") == 2 &&
              Decimals("(روفیه)") == 2 &&
              Decimals("(تاکا)") == 2 &&
              Decimals("(پاتاکا)") == 2 &&
              Decimals("(پانگا)") == 2 &&
              Decimals("(واتو وانواتو)") == 0 &&
              Decimals("(تالا)") == 2 &&
              Decimals("(گیلدر آنتیل)") == 2 &&
              AccountingSemantics.IsWholeUnitCurrency("VUV"),
            "db2037d25: cents, VUV whole-unit",
            Convert.ToString(Decimals("(واتو وانواتو)")));
    }

    private static void StatusForms()
    {
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "انفصال", "عزل", "منع", "تعطیلی",
                "رکود", "انجماد", "توقف",
                "banned", "barred", "disqualified", "excluded",
                "evicted", "forfeited", "forfeiture",
                "insolvency", "liquidation", "quarantined",
                "sanctioned", "impoundment", "debarred"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(field.Choices.Skip(1)
                  .All(c => excluded.Contains(c)) &&
              !excluded.Contains("فعال"),
            "db2037d25: excluded-status noun/adjective forms",
            string.Join(",", excluded));
    }

    private static string Source(params string[] parts)
    {
        string cwd = System.IO.Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            string path = cwd;
            foreach (string part in parts)
                path = System.IO.Path.Combine(path, part);
            if (System.IO.File.Exists(path))
                return System.IO.File.ReadAllText(path);
            cwd = System.IO.Directory.GetParent(cwd) == null
                ? null : System.IO.Directory.GetParent(cwd).FullName;
        }
        return "";
    }

    private static void SegmentSteps()
    {
        // Small plans keep the full 12-step segment.
        var small = new JArray();
        for (int i = 0; i < 12; i++)
            small.Add(new JObject
                { ["title"] = "s" + i, ["body"] = "b" + i });
        Check(DocumentCompiler.SegmentSteps(
                DocumentCompiler.CompileDeck(small, 1)) == 12,
            "db2037d25: small deck segment is 12");

        // 12 slides x 9000-char bodies: each step carries the
        // body twice (args + exact check), so a 12-step submit
        // is ~216k chars, past the 60000 cap; the segment
        // must shrink so every segment fits the cap.
        var big = new JArray();
        for (int i = 0; i < 12; i++)
            big.Add(new JObject
            {
                ["title"] = "s" + i,
                ["body"] = new string('x', 9000)
            });
        var bigSteps = DocumentCompiler.CompileDeck(big, 1);
        int segment = DocumentCompiler.SegmentSteps(bigSteps);
        bool fits = segment >= 1 && segment < 12;
        for (int at = 0; fits && at < bigSteps.Count; at += segment)
        {
            var chunk = new JArray();
            for (int i = at;
                 i < Math.Min(at + segment, bigSteps.Count); i++)
                chunk.Add(bigSteps[i].DeepClone());
            fits = new JObject { ["steps"] = chunk }
                .ToString(Newtonsoft.Json.Formatting.None)
                .Length <= 60000;
        }
        Check(fits, "db2037d25: big deck segment fits char cap",
            "segment=" + segment);

        // Word paragraphs likewise (4000 chars, duplicated).
        var paras = new JArray();
        for (int i = 0; i < 12; i++)
            paras.Add(new JObject
            {
                ["text"] = new string('y', 4000),
                ["role"] = "body"
            });
        int wordSegment = DocumentCompiler.SegmentSteps(
            DocumentCompiler.CompileWordParagraphs(paras, false));
        Check(wordSegment >= 1 && wordSegment < 12,
            "db2037d25: big Word segment shrinks",
            "segment=" + wordSegment);

        // The playbook validator must use the segment size
        // instead of refusing an over-cap plan whole
        // (OfficePlaybooks is not compiled into this harness).
        string playbooks = Source("src", "OMNIX.Core", "Agent",
            "OfficePlaybooks.cs");
        Check(playbooks.Contains("SegmentSteps") &&
              playbooks.Contains("MaxModelPlanChars"),
            "db2037d25: playbook segments by char cap");
    }
}
