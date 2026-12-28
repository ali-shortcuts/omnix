using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;

// db0307d26 (2026-12-26 03:07 Kabul, database/Word/PPT lane):
// pre-euro ESP/NLG/BEF/ATS/PTE/GRD named none or collapsed
// into CHF/SHILLING/CVE; HRK/XDR named none; more fa
// adjective canonical forms split from their codes; more
// excluded-status nouns entered totals (traps pinned).
// Fresh: PowerPoint playbook told the model to send rtl:true
// which Template rejects; Template error routing for
// non-array/non-string/null options; duplicate summary
// metric labels; capacity "$200"/"(200)" coerced by
// NumberStyles.Any. COM unprovable here.
internal static class BughuntDb0307d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        PreEuroCurrencies();
        PreEuroCurrencies2();
        KunaAndSdr();
        CanonicalHistorical();
        ChoiceAndDecimals();
        FaAdjectiveCanonical();
        FaAdjectiveCanonical2();
        StatusForms();
        TemplateGuidance();
        TemplateErrorRouting();
        SpecValidation();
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

    private static string Canon(string choice)
    {
        return AccountingSemantics.CanonicalDimensionChoice(choice);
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

    private static void PreEuroCurrencies()
    {
        // ESP (Spanish peseta) named no currency; bare
        // پزتا/peseta is Spain only.
        Check(SameCodes("مبلغ (پزتا اسپانیا)", "ESP") &&
              SameCodes("مبلغ (پزتای اسپانیایی)", "ESP") &&
              SameCodes("Amount (Spanish peseta)", "ESP") &&
              SameCodes("مبلغ (پزتا)", "ESP") &&
              SameCodes("مبلغ (ESP)", "ESP"),
            "db0307d26: ESP Spanish peseta",
            Codes("مبلغ (پزتا اسپانیا)"));
        // NLG (Dutch guilder) named none; bare گیلدر
        // stays a trap (ANG/XCG qualified forms exist).
        Check(SameCodes("مبلغ (گیلدر هالند)", "NLG") &&
              SameCodes("مبلغ (گیلدر هالندی)", "NLG") &&
              SameCodes("مبلغ (فلورین هالند)", "NLG") &&
              SameCodes("Amount (Dutch guilder)", "NLG") &&
              SameCodes("Amount (Netherlands guilder)", "NLG") &&
              SameCodes("مبلغ (NLG)", "NLG") &&
              SameCodes("مبلغ (گیلدر)") &&
              SameCodes("مبلغ (گیلدر هالند و گیلدر انتیل)",
                  "NLG", "ANG"),
            "db0307d26: NLG Dutch guilder, bare trap",
            Codes("مبلغ (گیلدر هالند)"));
        // BEF (Belgian franc) collapsed into CHF.
        Check(SameCodes("مبلغ (فرانک بلژیک)", "BEF") &&
              SameCodes("مبلغ (فرانک بلژیکی)", "BEF") &&
              SameCodes("Amount (Belgian franc)", "BEF") &&
              SameCodes("مبلغ (BEF)", "BEF") &&
              SameCodes("مبلغ (فرانک)", "CHF") &&
              SameCodes("مبلغ (فرانک بلژیک و فرانک)",
                  "BEF", "CHF"),
            "db0307d26: BEF Belgian franc, not CHF",
            Codes("مبلغ (فرانک بلژیک)"));
    }

    private static void PreEuroCurrencies2()
    {
        // ATS (Austrian schilling) collapsed into the
        // ambiguous SHILLING bucket.
        Check(SameCodes("مبلغ (شیلینگ اتریش)", "ATS") &&
              SameCodes("مبلغ (شیلینگ اتریشی)", "ATS") &&
              SameCodes("Amount (Austrian schilling)", "ATS") &&
              SameCodes("مبلغ (ATS)", "ATS") &&
              SameCodes("مبلغ (شیلینگ)", "SHILLING") &&
              SameCodes("مبلغ (شیلینگ اتریش و شیلینگ)",
                  "ATS", "SHILLING"),
            "db0307d26: ATS Austrian schilling",
            Codes("مبلغ (شیلینگ اتریش)") + "/" +
            Codes("مبلغ (شیلینگ اتریشی)") + "/" +
            Codes("Amount (Austrian schilling)") + "/" +
            Codes("مبلغ (شیلینگ)") + "/" +
            Codes("مبلغ (شیلینگ اتریش و شیلینگ)"));
        // PTE (Portuguese escudo) collapsed into CVE
        // (Cabo Verde escudo): bare اسکودو stays CVE.
        Check(SameCodes("مبلغ (اسکودو پرتغال)", "PTE") &&
              SameCodes("مبلغ (اسکودوی پرتغالی)", "PTE") &&
              SameCodes("Amount (Portuguese escudo)", "PTE") &&
              SameCodes("مبلغ (PTE)", "PTE") &&
              SameCodes("مبلغ (اسکودو)", "CVE") &&
              SameCodes("مبلغ (اسکودو پرتغال و اسکودو)",
                  "PTE", "CVE"),
            "db0307d26: PTE Portuguese escudo, not CVE",
            Codes("مبلغ (اسکودو پرتغال)"));
        // GRD (Greek drachma) named no currency; bare
        // دراخما/drachma is Greece only (درهم is AED).
        Check(SameCodes("مبلغ (دراخما یونان)", "GRD") &&
              SameCodes("مبلغ (دراخمای یونانی)", "GRD") &&
              SameCodes("Amount (Greek drachma)", "GRD") &&
              SameCodes("مبلغ (دراخما)", "GRD") &&
              SameCodes("مبلغ (GRD)", "GRD") &&
              SameCodes("مبلغ (درهم)", "AED"),
            "db0307d26: GRD Greek drachma",
            Codes("مبلغ (دراخما یونان)"));
    }

    private static void KunaAndSdr()
    {
        // HRK (Croatian kuna, euro since 2023) named none.
        Check(SameCodes("مبلغ (کونا کرواسی)", "HRK") &&
              SameCodes("مبلغ (کونای کرواسیایی)", "HRK") &&
              SameCodes("Amount (Croatian kuna)", "HRK") &&
              SameCodes("مبلغ (کونا)", "HRK") &&
              SameCodes("مبلغ (HRK)", "HRK"),
            "db0307d26: HRK Croatian kuna",
            Codes("مبلغ (کونا کرواسی)"));
        // XDR (IMF special drawing right) named none;
        // bare ویژه is just "special", never a currency.
        Check(SameCodes("مبلغ (حق برداشت ویژه)", "XDR") &&
              SameCodes("Amount (special drawing rights)",
                  "XDR") &&
              SameCodes("Amount (special drawing right)",
                  "XDR") &&
              SameCodes("مبلغ (XDR)", "XDR") &&
              SameCodes("مبلغ (SDR)", "XDR") &&
              SameCodes("مبلغ ویژه"),
            "db0307d26: XDR special drawing right",
            Codes("مبلغ (حق برداشت ویژه)"));
    }

    private static void CanonicalHistorical()
    {
        Check(Canon("پزتا اسپانیا") == "cur:ESP" &&
              Canon("پزتای اسپانیایی") == "cur:ESP" &&
              Canon("پزتا") == "cur:ESP" &&
              Canon("spanish peseta") == "cur:ESP" &&
              Canon("peseta") == "cur:ESP" &&
              Canon("esp") == "cur:ESP" &&
              Canon("گیلدر هالند") == "cur:NLG" &&
              Canon("گیلدر هالندی") == "cur:NLG" &&
              Canon("فلورین هالند") == "cur:NLG" &&
              Canon("dutch guilder") == "cur:NLG" &&
              Canon("nlg") == "cur:NLG" &&
              Canon("گیلدر") == null &&
              Canon("فرانک بلژیک") == "cur:BEF" &&
              Canon("فرانک بلژیکی") == "cur:BEF" &&
              Canon("belgian franc") == "cur:BEF" &&
              Canon("bef") == "cur:BEF" &&
              Canon("شیلینگ اتریش") == "cur:ATS" &&
              Canon("شیلینگ اتریشی") == "cur:ATS" &&
              Canon("austrian schilling") == "cur:ATS" &&
              Canon("ats") == "cur:ATS" &&
              Canon("اسکودو پرتغال") == "cur:PTE" &&
              Canon("اسکودوی پرتغالی") == "cur:PTE" &&
              Canon("portuguese escudo") == "cur:PTE" &&
              Canon("pte") == "cur:PTE" &&
              Canon("اسکودو") == "cur:CVE" &&
              Canon("دراخما یونان") == "cur:GRD" &&
              Canon("دراخما") == "cur:GRD" &&
              Canon("greek drachma") == "cur:GRD" &&
              Canon("drachma") == "cur:GRD" &&
              Canon("grd") == "cur:GRD" &&
              Canon("کونا کرواسی") == "cur:HRK" &&
              Canon("کونا") == "cur:HRK" &&
              Canon("croatian kuna") == "cur:HRK" &&
              Canon("kuna") == "cur:HRK" &&
              Canon("hrk") == "cur:HRK" &&
              Canon("حق برداشت ویژه") == "cur:XDR" &&
              Canon("special drawing rights") == "cur:XDR" &&
              Canon("xdr") == "cur:XDR" &&
              Canon("sdr") == "cur:XDR" &&
              Canon("ویژه") == null,
            "db0307d26: historical/XDR canonical labels",
            string.Join(",", new[]
            {
                Canon("پزتا اسپانیا"), Canon("گیلدر هالند"),
                Canon("فرانک بلژیک"), Canon("حق برداشت ویژه")
            }));
    }

    private static void ChoiceAndDecimals()
    {
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "یورو", "پزتا اسپانیا")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "فرانک", "فرانک بلژیک")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "اسکودو", "اسکودو پرتغال")) != null &&
              AccountingSemantics.IsCurrencyChoice("esp") &&
              AccountingSemantics.IsCurrencyChoice("nlg") &&
              AccountingSemantics.IsCurrencyChoice("bef") &&
              AccountingSemantics.IsCurrencyChoice("ats") &&
              AccountingSemantics.IsCurrencyChoice("pte") &&
              AccountingSemantics.IsCurrencyChoice("grd") &&
              AccountingSemantics.IsCurrencyChoice("hrk") &&
              AccountingSemantics.IsCurrencyChoice("xdr") &&
              AccountingSemantics.IsCurrencyChoice(
                  "special drawing rights") &&
              AccountingSemantics.IsCurrencyChoice("پزتا"),
            "db0307d26: historical/XDR choice splits");
        // ISO minor unit 0: ESP/BEF/PTE/GRD whole units;
        // NLG/ATS/HRK/XDR keep cents.
        Check(Decimals("(پزتا اسپانیا)") == 0 &&
              Decimals("(فرانک بلژیک)") == 0 &&
              Decimals("(اسکودو پرتغال)") == 0 &&
              Decimals("(دراخما یونان)") == 0 &&
              Decimals("(گیلدر هالند)") == 2 &&
              Decimals("(شیلینگ اتریش)") == 2 &&
              Decimals("(کونا کرواسی)") == 2 &&
              Decimals("(حق برداشت ویژه)") == 2 &&
              AccountingSemantics.IsWholeUnitCurrency("ESP") &&
              AccountingSemantics.IsWholeUnitCurrency("BEF") &&
              AccountingSemantics.IsWholeUnitCurrency("PTE") &&
              AccountingSemantics.IsWholeUnitCurrency("GRD"),
            "db0307d26: historical decimals by ISO exponent",
            Convert.ToString(Decimals("(پزتا اسپانیا)")) + "/" +
            Convert.ToString(Decimals("(گیلدر هالند)")));
    }

    private static void FaAdjectiveCanonical()
    {
        // More Dari adjective forms canonicalised to
        // nothing, splitting دالر امریکایی from USD etc.
        Check(Canon("دالر امریکایی") == "cur:USD" &&
              Canon("دالر آمریکایی") == "cur:USD" &&
              Canon("پوند انگلیسی") == "cur:GBP" &&
              Canon("دالر فیجیایی") == "cur:FJD" &&
              Canon("دالر باهامایی") == "cur:BSD" &&
              Canon("دالر بلیزی") == "cur:BZD" &&
              Canon("روپیه موریسی") == "cur:MUR" &&
              Canon("روپیه سیشلی") == "cur:SCR" &&
              Canon("پوند فالکلندی") == "cur:FKP" &&
              Canon("کولون کاستاریکایی") == "cur:CRC" &&
              Canon("فلورین اروبایی") == "cur:AWG" &&
              Canon("لک آلبانیایی") == "cur:ALL",
            "db0307d26: fa adjective canonical batch 1",
            string.Join(",", new[]
            {
                Canon("دالر امریکایی"), Canon("پوند انگلیسی"),
                Canon("دالر فیجیایی"), Canon("لک آلبانیایی")
            }));
    }

    private static void FaAdjectiveCanonical2()
    {
        Check(Canon("تاکا بنگلادشی") == "cur:BDT" &&
              Canon("کیات میانماری") == "cur:MMK" &&
              Canon("بولیوار ونزوئلایی") == "cur:VES" &&
              Canon("بات تایلندی") == "cur:THB" &&
              Canon("دونگ ویتنامی") == "cur:VND" &&
              Canon("زلوتی لهستانی") == "cur:PLN" &&
              Canon("لف بلغاری") == "cur:BGN" &&
              Canon("رینگیت مالیزیایی") == "cur:MYR" &&
              Canon("گریونای اوکراینی") == "cur:UAH" &&
              Canon("فورینت مجستانی") == "cur:HUF",
            "db0307d26: fa adjective canonical batch 2",
            string.Join(",", new[]
            {
                Canon("تاکا بنگلادشی"), Canon("کیات میانماری"),
                Canon("بولیوار ونزوئلایی"), Canon("بات تایلندی")
            }));
        Check(SameCodes("مبلغ (دالر فیجیایی)", "FJD") &&
              SameCodes("مبلغ (روپیه موریسی)", "MUR") &&
              SameCodes("مبلغ (پوند فالکلندی)", "FKP") &&
              SameCodes("مبلغ (کولون کاستاریکایی)", "CRC") &&
              SameCodes("مبلغ (فلورین اروبایی)", "AWG") &&
              SameCodes("مبلغ (لک آلبانیایی)", "ALL") &&
              SameCodes("مبلغ (تاکا بنگلادشی)", "BDT") &&
              SameCodes("مبلغ (کیات میانماری)", "MMK") &&
              SameCodes("مبلغ (بولیوار ونزوئلایی)", "VES"),
            "db0307d26: fa adjective labels",
            Codes("مبلغ (دالر فیجیایی)") + "/" +
            Codes("مبلغ (بولیوار ونزوئلایی)"));
    }

    private static void StatusForms()
    {
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال",
                "پارگی", "نشتی", "کپک", "فرسودگی",
                "استهلاک", "تخریب", "آتش‌سوزی", "گمشدگی",
                "مسدودیت", "سوراخ", "ذوب", "یخ‌زده",
                "خشکیده", "پژمرده", "کرم‌خورده", "آفت‌زده",
                "ترشیده",
                "moldy", "mouldy", "leakage", "torn",
                "punctured", "infested", "demolished",
                "melted", "wilted", "unsubscribed", "churned"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(field.Choices.Skip(1)
                  .All(c => excluded.Contains(c)) &&
              !excluded.Contains("فعال"),
            "db0307d26: excluded-status noun forms fa/en",
            string.Join(",", field.Choices.Skip(1)
                .Where(c => !excluded.Contains(c))));
        // Traps stay counted: insured/warrantied/discounted
        // goods still sell, installment/rental rows still
        // owe, repairable goods still have value.
        var traps = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "بیمه‌شده", "گارانتی‌دار", "تخفیف‌دار",
                "حراجی", "قسطی", "کرایی", "قابل تعمیر",
                "دست‌اول", "آکبند",
                "insured", "warrantied", "discounted",
                "clearance", "installment", "rental",
                "consignment", "repairable"
            }
        };
        var trapExcluded =
            AccountingSemantics.ExcludedValuesFor(traps);
        Check(trapExcluded.Length == 0,
            "db0307d26: status traps stay counted",
            string.Join(",", trapExcluded));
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

    private static void TemplateGuidance()
    {
        // The PowerPoint playbook's canned example sent
        // rtl:true, which Template rejects as an unknown
        // PowerPoint option — the model following the
        // playbook exactly burned a round on a refusal.
        // (OfficePlaybooks needs Excel interop via
        // ExcelTableBuilder, so this lane source-checks
        // it like the prior plan-cap guidance checks.)
        string ppt = Source("src", "OMNIX.Core", "Agent",
            "Playbooks", "PowerPoint.md");
        string word = Source("src", "OMNIX.Core", "Agent",
            "Playbooks", "Word.md");
        Check(ppt.Length > 0 && !ppt.Contains("rtl:true") &&
              ppt.Contains("startIndex:1") &&
              word.Contains("rtl:true"),
            "db0307d26: PPT playbook canned example is legal");
    }

    private static void TemplateErrorRouting()
    {
        // Non-array content fell through to the canned
        // template list; non-string name/title/sheet and
        // a huge startIndex threw cast/overflow errors
        // instead of a repair hint naming the field; null
        // content counted as content beside a name.
        string src = Source("src", "OMNIX.Core", "Agent",
            "OfficePlaybooks.cs");
        Check(src.Contains("must be an array") &&
              src.Contains("\"paragraphs\",\"sections\",\"slides\"") &&
              src.Contains("must be text") &&
              src.Contains("TextOption(options,\"name\")") &&
              src.Contains("TextOption(options,\"title\")") &&
              src.Contains("TextOption(options,\"sheet\")") &&
              src.Contains("startIndex must be an integer"),
            "db0307d26: template errors name the field");
        Check(src.Contains("HasContent") &&
              src.Contains("JTokenType.Null"),
            "db0307d26: null template content means absent");
    }

    private static string SpecJson(string capacity, string metrics)
    {
        return "{\"title\":\"آزمایش\",\"language\":\"fa\"," +
            "\"capacity\":" + capacity + "," +
            "\"entities\":[{\"key\":\"items\"," +
            "\"sheet\":\"اجناس\",\"title\":\"اجناس\"," +
            "\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغانی)\"," +
            "\"type\":\"money\",\"total\":true}]," +
            "\"rows\":[{\"name\":\"الف\",\"amount\":100}]}]," +
            "\"summary\":{\"metrics\":[" + metrics + "]}}";
    }

    private static void SpecValidation()
    {
        // Two summary metrics with one label write two
        // indistinguishable گزارش rows; entity field
        // labels already refuse duplicates for the same
        // reason.
        List<string> errors;
        var dup = DatabaseSpecParser.Parse(SpecJson("200",
            "{\"label\":\"مجموع\",\"entity\":\"items\"," +
            "\"aggregate\":\"count\"}," +
            "{\"label\":\"مجموع\",\"entity\":\"items\"," +
            "\"field\":\"amount\",\"aggregate\":\"sum\"}"),
            out errors);
        Check(dup == null &&
              errors.Any(e => e.Contains("duplicate")),
            "db0307d26: duplicate summary metric label refused",
            string.Join("; ", errors));
        // NumberStyles.Any read capacity "200-" as 200
        // (trailing sign) and "(200)" as -200: neither
        // is an integer capacity a model meant to send.
        var money = DatabaseSpecParser.Parse(
            SpecJson("\"200-\"", ""), out errors);
        bool moneyRefused = money == null &&
            errors.Any(e => e.Contains("capacity"));
        var paren = DatabaseSpecParser.Parse(
            SpecJson("\"(200)\"", ""), out errors);
        bool parenRefused = paren == null &&
            errors.Any(e => e.Contains("capacity"));
        var faDigits = DatabaseSpecParser.Parse(
            SpecJson("\"۲۰۰\"", ""), out errors);
        Check(moneyRefused && parenRefused && faDigits != null,
            "db0307d26: capacity coercion bounds",
            string.Join("; ", errors));
    }
}
