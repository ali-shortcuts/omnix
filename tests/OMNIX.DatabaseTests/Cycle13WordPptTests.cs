using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Cycle13 Word/PowerPoint lane: رسید پول
// (document.template_receipt) and ضمانت‌نامه
// (document.template_guarantee) typed templates beyond cycle12
// درخواست وظیفه/تعهدنامه — the Excel receipt-design skill had
// no Word counterpart and no guarantee letter existed at all —
// Dari/English/Pashto routing, and get_office_template schema
// bounds: a template call with neither name nor content,
// unknown canned names, host-foreign keys beside a canned
// name, Excel/PowerPoint canned names missing their required
// sheet/startIndex, canned-title bounds, and control/bidi/
// surrogate compiler text the compiler throws on.
internal static class Cycle13WordPptTests
{
    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
        catch (InvalidOperationException) { return true; }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        foreach (string id in new[]
            { "document.template_receipt",
              "document.template_guarantee" })
        {
            check(WordLane.IsLaneCapability(id) &&
                  WordLane.IsLaneCapability(id.ToUpperInvariant()),
                "cycle13 word whitelisted " + id);
            check(WordLane.JournalReversible(id),
                "cycle13 word journal-reversible " + id);
        }

        // --- رسید پول, fa RTL, مبلغ/واحد/بابت from user only ---
        var receipt = WordLane.PlanReceipt(JObject.Parse(
            "{\"language\":\"fa\",\"organization\":\"دکان احمدی\"," +
            "\"receiptNumber\":\"101\",\"date\":\"1404/10/01\"," +
            "\"receivedFrom\":\"محمد عمر\",\"amount\":\"۱۲٬۵۰۰\"," +
            "\"currency\":\"افغانی\",\"purpose\":\"کرایه دکان ماه جدی\"," +
            "\"paymentMethod\":\"نقد\",\"balance\":0," +
            "\"receivedBy\":\"احمد احمدی\",\"phone\":\"0700123456\"}"));
        check(receipt.Persian &&
              receipt.CapabilityId == "document.template_receipt",
            "cycle13 receipt fa RTL plan");
        check(receipt.Paragraphs[0].Text == "دکان احمدی" &&
              receipt.JoinedText.Contains("رسید پول") &&
              receipt.JoinedText.Contains("نمبر رسید: 101") &&
              receipt.JoinedText.Contains("از: محمد عمر") &&
              receipt.JoinedText.Contains(
                  "مبلغ: 12,500 افغانی (AFN)") &&
              receipt.JoinedText.Contains(
                  "مبلغ به حروف: دوازده هزار و پنج‌صد افغانی") &&
              receipt.JoinedText.Contains(
                  "بابت: کرایه دکان ماه جدی") &&
              receipt.JoinedText.Contains("طریقهٔ پرداخت: نقد") &&
              receipt.JoinedText.Contains(
                  "باقی‌مانده: 0 افغانی (AFN)") &&
              receipt.JoinedText.Contains("گیرنده: احمد احمدی"),
            "cycle13 receipt structure, Dari digits, words=figures");
        check(receipt.Placeholders.Contains("[امضا و مهر]") &&
              !receipt.Placeholders.Contains("[نمبر رسید]") &&
              !receipt.Placeholders.Contains(
                  "[نام پرداخت‌کننده]"),
            "cycle13 receipt placeholders, supplied gaps closed");

        var receiptEn = WordLane.PlanTemplate(
            "document.template_receipt", JObject.Parse(
            "{\"language\":\"en\",\"amount\":12.34," +
            "\"currency\":\"USD\",\"purpose\":\"Book fee\"}"));
        check(!receiptEn.Persian &&
              receiptEn.JoinedText.Contains("Money Receipt") &&
              receiptEn.JoinedText.Contains("Amount: 12.34 USD") &&
              receiptEn.JoinedText.Contains(
                  "Amount in words: twelve dollars and " +
                  "thirty-four cents") &&
              receiptEn.JoinedText.Contains("[Receipt number]") &&
              receiptEn.JoinedText.Contains("[Received from]") &&
              receiptEn.JoinedText.Contains("[Received by]"),
            "cycle13 receipt en USD cents + placeholders");

        check(Throws(() => WordLane.PlanReceipt(JObject.Parse(
                "{\"currency\":\"AFN\",\"purpose\":\"کرایه\"}"))),
            "cycle13 receipt with no مبلغ refused");
        check(Throws(() => WordLane.PlanReceipt(JObject.Parse(
                "{\"amount\":5000,\"purpose\":\"کرایه\"}"))),
            "cycle13 receipt bare amount, no currency refused");
        check(Throws(() => WordLane.PlanReceipt(JObject.Parse(
                "{\"amount\":5000,\"currency\":\"AFN\"}"))),
            "cycle13 receipt with no بابت refused");
        check(Throws(() => WordLane.PlanReceipt(JObject.Parse(
                "{\"amount\":0,\"currency\":\"AFN\"," +
                "\"purpose\":\"کرایه\"}"))),
            "cycle13 receipt zero amount refused");
        check(Throws(() => WordLane.PlanReceipt(JObject.Parse(
                "{\"amount\":-500,\"currency\":\"AFN\"," +
                "\"purpose\":\"کرایه\"}"))),
            "cycle13 receipt negative amount refused");
        check(Throws(() => WordLane.PlanReceipt(JObject.Parse(
                "{\"amount\":5000.5,\"currency\":\"AFN\"," +
                "\"purpose\":\"کرایه\"}"))),
            "cycle13 receipt AFN fraction refused");
        check(Throws(() => WordLane.PlanReceipt(JObject.Parse(
                "{\"amount\":12.345,\"currency\":\"USD\"," +
                "\"purpose\":\"fee\"}"))),
            "cycle13 receipt USD sub-cent refused");
        check(Throws(() => WordLane.PlanReceipt(JObject.Parse(
                "{\"amount\":\"پنج هزار\",\"currency\":\"AFN\"," +
                "\"purpose\":\"کرایه\"}"))),
            "cycle13 receipt amount in words refused");
        check(Throws(() => WordLane.PlanReceipt(JObject.Parse(
                "{\"amount\":5000,\"currency\":\"EUR\"," +
                "\"purpose\":\"کرایه\"}"))),
            "cycle13 receipt unknown currency refused");
        check(Throws(() => WordLane.PlanReceipt(JObject.Parse(
                "{\"amount\":5000,\"currency\":\"AFN\"," +
                "\"purpose\":\"کرایه\",\"phone\":\"123\"}"))),
            "cycle13 receipt fake phone refused");
        check(Throws(() => WordLane.PlanReceipt(JObject.Parse(
                "{\"amount\":5000,\"currency\":\"AFN\"," +
                "\"purpose\":\"کرایه\",\"discount\":100}"))),
            "cycle13 receipt unknown key refused");

        string receiptPreview = WordLane.PreviewText(
            "document.template_receipt", JObject.Parse(
            "{\"amount\":5000,\"currency\":\"AFN\"," +
            "\"purpose\":\"کرایه\"}"));
        check(receiptPreview.Contains(
                  "money receipt (رسید پول)") &&
              receiptPreview.Contains("[نمبر رسید]"),
            "cycle13 receipt preview names kind + placeholders");

        // --- ضمانت‌نامه, fa RTL, متن ضمانت from user only ---
        var guarantee = WordLane.PlanGuarantee(JObject.Parse(
            "{\"language\":\"fa\",\"organization\":\"لیسه استقلال\"," +
            "\"to\":\"مقام محترم آمریت لیسه\"," +
            "\"guarantor\":\"محمد عمر\",\"guarantorFather\":\"عبدالله\"," +
            "\"person\":\"احمد احمدی\",\"personFather\":\"محمد عمر\"," +
            "\"subject\":\"ضمانت وظیفه خزانه‌دار\"," +
            "\"obligation\":\"در صورت کسری صندوق، مبلغ کسری را " +
            "جبران می‌نمایم.\",\"amount\":50000,\"currency\":\"AFN\"," +
            "\"date\":\"1404/10/01\",\"validUntil\":\"1405/10/01\"," +
            "\"phone\":\"0700123456\"," +
            "\"witnesses\":[\"استاد کریمی\"]}"));
        check(guarantee.Persian &&
              guarantee.CapabilityId ==
                  "document.template_guarantee",
            "cycle13 guarantee fa RTL plan");
        check(guarantee.Paragraphs[0].Text == "لیسه استقلال" &&
              guarantee.JoinedText.Contains("ضمانت‌نامه") &&
              guarantee.JoinedText.Contains(
                  "موضوع: ضمانت وظیفه خزانه‌دار") &&
              guarantee.JoinedText.Contains("نام ضامن: محمد عمر") &&
              guarantee.JoinedText.Contains("نام: احمد احمدی") &&
              guarantee.JoinedText.Contains(
                  "اینجانب محمد عمر ضمانت می‌نمایم که: " +
                  "در صورت کسری صندوق") &&
              guarantee.JoinedText.Contains(
                  "مبلغ ضمانت: 50,000 افغانی (AFN)") &&
              guarantee.JoinedText.Contains(
                  "مبلغ به حروف: پنجاه هزار افغانی") &&
              guarantee.JoinedText.Contains(
                  "مدت اعتبار ضمانت تا: 1405/10/01") &&
              guarantee.JoinedText.Contains("استاد کریمی"),
            "cycle13 guarantee structure + user text verbatim");
        check(guarantee.Placeholders.Contains(
                  "[امضا و اثر انگشت]") &&
              !guarantee.Placeholders.Contains("[نام ضامن]") &&
              !guarantee.Placeholders.Contains(
                  "[نام و امضای شاهدان]"),
            "cycle13 guarantee placeholders");

        var guaranteeEn = WordLane.PlanTemplate(
            "document.template_guarantee", JObject.Parse(
            "{\"language\":\"en\",\"guarantor\":\"Fatima Rahimi\"," +
            "\"obligation\":\"I will cover any cash shortage.\"}"));
        check(!guaranteeEn.Persian &&
              guaranteeEn.JoinedText.Contains("Guarantee Letter") &&
              guaranteeEn.JoinedText.Contains(
                  "I, Fatima Rahimi, guarantee as follows: " +
                  "I will cover any cash shortage.") &&
              guaranteeEn.JoinedText.Contains(
                  "[Person guaranteed]") &&
              guaranteeEn.JoinedText.Contains("[Valid until]") &&
              guaranteeEn.JoinedText.Contains(
                  "[Witness names and signatures]") &&
              !guaranteeEn.JoinedText.Contains(
                  "Guaranteed amount"),
            "cycle13 guarantee en, no amount invented");

        check(Throws(() => WordLane.PlanGuarantee(JObject.Parse(
                "{\"guarantor\":\"احمد\"}"))),
            "cycle13 guarantee with no متن ضمانت refused");
        check(Throws(() => WordLane.PlanGuarantee(JObject.Parse(
                "{\"obligation\":\"جبران می‌کنم\"," +
                "\"amount\":50000}"))),
            "cycle13 guarantee amount, no currency refused");
        check(Throws(() => WordLane.PlanGuarantee(JObject.Parse(
                "{\"obligation\":\"جبران می‌کنم\"," +
                "\"currency\":\"AFN\"}"))),
            "cycle13 guarantee currency, no amount refused");
        check(Throws(() => WordLane.PlanGuarantee(JObject.Parse(
                "{\"obligation\":\"جبران می‌کنم\"," +
                "\"date\":\"1404/10/10\"," +
                "\"validUntil\":\"1404/10/01\"}"))),
            "cycle13 guarantee ختم اعتبار before نامه refused");
        check(Throws(() => WordLane.PlanGuarantee(JObject.Parse(
                "{\"obligation\":\"جبران می‌کنم\"," +
                "\"phone\":\"123\"}"))),
            "cycle13 guarantee fake phone refused");
        check(Throws(() => WordLane.PlanGuarantee(JObject.Parse(
                "{\"obligation\":\"جبران می‌کنم\"," +
                "\"penalty\":\"جریمه\"}"))),
            "cycle13 guarantee unknown key refused");
        var sameDay = WordLane.PlanGuarantee(JObject.Parse(
            "{\"obligation\":\"جبران می‌کنم\"," +
            "\"date\":\"1404/10/01\",\"validUntil\":\"1404/10/01\"}"));
        check(sameDay.JoinedText.Contains(
                "مدت اعتبار ضمانت تا: 1404/10/01"),
            "cycle13 guarantee same-day validity passes");

        string guaranteePreview = WordLane.PreviewText(
            "document.template_guarantee", JObject.Parse(
            "{\"obligation\":\"جبران می‌کنم\"}"));
        check(guaranteePreview.Contains(
                  "guarantee letter (ضمانت‌نامه)") &&
              guaranteePreview.Contains("[نام ضامن]"),
            "cycle13 guarantee preview names kind + placeholders");

        // --- routing: Dari / English / Pashto phrases ---
        var packs = new List<SkillPack>
        {
            new SkillPack { Id = "word-document",
                Host = SkillHost.Word, Version = "1.4" },
            new SkillPack { Id = "receipt-design",
                Host = SkillHost.Excel, Version = "1.0",
                Triggers = new[] { "رسید پول", "receipt design" } },
            new SkillPack { Id = "powerpoint-deck",
                Host = SkillHost.PowerPoint, Version = "1.4" }
        };
        foreach (string phrase in new[]
            { "رسید پول برای کرایه بنویس",
              "رسید پرداخت معاش بنویس",
              "د پیسو رسید جوړ کړه",
              "write a money receipt",
              "ضمانت‌نامه برای کارمند بنویس",
              "ضمانت‌لیک جوړ کړه",
              "guarantee letter for the employee" })
        {
            var routed = SkillSelector.Select(
                packs, SkillHost.Word, phrase);
            check(routed.Count > 0 &&
                  routed[0].Id == "word-document",
                "cycle13 routes word-document: " + phrase);
        }
        // In Excel the same رسید پول phrase still lands on
        // the receipt register/design skill, not Word.
        var excelReceipt = SkillSelector.Select(
            packs, SkillHost.Excel, "رسید پول بساز");
        check(excelReceipt.Count > 0 &&
              excelReceipt[0].Id == "receipt-design",
            "cycle13 Excel رسید پول still receipt-design");
        check(DariLexicon.NormalizeHeading("ضمانت‌نامه") ==
                  "ضمانت‌نامه" &&
              DariLexicon.NormalizeHeading("ضمانت‌لیک") ==
                  "ضمانت‌نامه" &&
              DariLexicon.NormalizeHeading("رسید پول") == "رسید",
            "cycle13 lexicon ضمانت‌نامه/رسید canonical");

        // --- schema: canned template shape ---
        string error;
        foreach (var pair in new[]
            {
                new[] { "{}", "schema:missing_required:name" },
                new[] { "{\"title\":\"t\"}",
                    "schema:missing_required:name" },
                new[] { "{\"rtl\":true}",
                    "schema:missing_required:name" },
                new[] { "{\"startIndex\":1}",
                    "schema:missing_required:name" },
                new[] { "{\"sheet\":\"S\"}",
                    "schema:missing_required:name" },
                new[] { "{\"name\":\"xyz\"}",
                    "schema:bad_enum:name" },
                new[] { "{\"name\":\"  \"}",
                    "schema:bad_enum:name" },
                new[] { "{\"name\":\"report\",\"startIndex\":1}",
                    "schema:conflicting_key:startIndex" },
                new[] { "{\"name\":\"letter\",\"sheet\":\"S\"}",
                    "schema:conflicting_key:sheet" },
                new[] { "{\"name\":\"briefing\",\"rtl\":true," +
                        "\"startIndex\":1}",
                    "schema:conflicting_key:rtl" },
                new[] { "{\"name\":\"sales\",\"sheet\":\"S\"," +
                        "\"startIndex\":1}",
                    "schema:conflicting_key:sheet" },
                new[] { "{\"name\":\"gold\",\"title\":\"t\"," +
                        "\"sheet\":\"S\"}",
                    "schema:conflicting_key:title" },
                new[] { "{\"name\":\"invoice\",\"rtl\":true," +
                        "\"sheet\":\"S\"}",
                    "schema:conflicting_key:rtl" },
                new[] { "{\"name\":\"gold_shop\"," +
                        "\"startIndex\":1,\"sheet\":\"S\"}",
                    "schema:conflicting_key:startIndex" },
                new[] { "{\"name\":\"gold\"}",
                    "schema:missing_required:sheet" },
                new[] { "{\"name\":\"briefing\",\"title\":\"t\"}",
                    "schema:missing_required:startIndex" },
                new[] { "{\"name\":\"report\",\"title\":\"" +
                        new string('x', 201) + "\"}",
                    "schema:too_long:title" },
            })
        {
            check(!ToolSchemas.ValidateArguments(
                    ToolNames.GetOfficeTemplate, pair[0], out error) &&
                  error == pair[1],
                "cycle13 canned shape refused " + pair[1] +
                " for " + pair[0]);
        }
        foreach (string args in new[]
            { "{\"name\":\"report\"}",
              "{\"name\":\"letter\",\"title\":\"t\",\"rtl\":true}",
              "{\"name\":\"meeting\",\"rtl\":false}",
              "{\"name\":\"briefing\",\"title\":\"t\"," +
                  "\"startIndex\":1}",
              "{\"name\":\"training\",\"startIndex\":2}",
              "{\"name\":\"gold\",\"sheet\":\"S\"}",
              "{\"name\":\"invoice\",\"sheet\":\"S\"}" })
        {
            check(ToolSchemas.ValidateArguments(
                    ToolNames.GetOfficeTemplate, args, out error),
                "cycle13 legal canned shape passes " + args);
        }

        // --- schema: control/bidi compiler text ---
        foreach (var pair in new[]
            {
                new[] { "{\"startIndex\":1,\"slides\":[" +
                        "{\"title\":\"a\\u202eb\"}]}",
                    "schema:wrong_type:slides" },
                new[] { "{\"startIndex\":1,\"slides\":[" +
                        "{\"title\":\"t\",\"body\":\"a\\u0001b\"}]}",
                    "schema:wrong_type:slides" },
                new[] { "{\"startIndex\":1,\"slides\":[" +
                        "{\"title\":\"t\",\"notes\":\"a\\u200fb\"}]}",
                    "schema:wrong_type:slides" },
                new[] { "{\"title\":\"t\",\"sections\":[" +
                        "{\"heading\":\"a\\nb\",\"body\":\"b\"}]}",
                    "schema:wrong_type:sections" },
                new[] { "{\"title\":\"a\\tb\",\"sections\":[" +
                        "{\"heading\":\"h\",\"body\":\"b\"}]}",
                    "schema:wrong_type:title" },
                new[] { "{\"paragraphs\":[{\"text\":\"a\\u200fb\"," +
                        "\"role\":\"body\"}]}",
                    "schema:wrong_type:paragraphs" },
                new[] { "{\"name\":\"report\"," +
                        "\"title\":\"a\\u202eb\"}",
                    "schema:wrong_type:title" },
            })
        {
            check(!ToolSchemas.ValidateArguments(
                    ToolNames.GetOfficeTemplate, pair[0], out error) &&
                  error == pair[1],
                "cycle13 control/bidi text refused " + pair[1]);
        }
        // Slide body newlines and paragraph tabs stay legal.
        foreach (string args in new[]
            { "{\"startIndex\":1,\"slides\":[{\"title\":\"t\"," +
                  "\"body\":\"a\\nb\",\"notes\":\"x\\ny\"}]}",
              "{\"paragraphs\":[{\"text\":\"a\\tb\"," +
                  "\"role\":\"body\"}]}",
              "{\"title\":\"t\",\"sections\":[{\"heading\":\"h\"," +
                  "\"body\":\"a\\tb\"}]}" })
        {
            check(ToolSchemas.ValidateArguments(
                    ToolNames.GetOfficeTemplate, args, out error),
                "cycle13 legal compiler text passes " + args);
        }
        // Unpaired surrogate in slide text (built as an
        // object: JSON text cannot carry it faithfully).
        var surrogate = new JObject
        {
            ["startIndex"] = 1,
            ["slides"] = new JArray(new JObject
                { ["title"] = "a\uD800b" })
        };
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                surrogate.ToString(
                    Newtonsoft.Json.Formatting.None), out error) &&
              error == "schema:wrong_type:slides",
            "cycle13 unpaired surrogate refused");

        // --- source contracts: every wiring surface names both ids ---
        string root = RepoRoot();
        check(root != null, "cycle13 repo root found");
        if (root == null) return;
        foreach (string relative in new[]
            { "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs",
              "src/OMNIX.Core/Context/WordHostAdapter.cs",
              "src/OMNIX.Core/Context/OfficeRibbonMap.cs",
              "src/OMNIX.Core/Tools/ChangeJournal.cs",
              "src/OMNIX.Core/Agent/Playbooks/Word.md",
              "skills/word-document/SKILL.md",
              "docs/CAPABILITY-COVERAGE.md" })
        {
            string text = Read(root, relative);
            check(text.Contains("document.template_receipt") &&
                  text.Contains("document.template_guarantee"),
                "cycle13 wired in " + relative);
        }
        check(Read(root, "skills/receipt-design/SKILL.md")
                .Contains("document.template_receipt"),
            "cycle13 receipt skill names Word receipt");
        check(Read(root,
                "skills/official-letter-advanced/SKILL.md")
                .Contains("document.template_guarantee"),
            "cycle13 official-letter skill names guarantee");
        string gateway = Read(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(gateway.Contains("document.template_receipt") &&
              gateway.Contains("document.template_guarantee"),
            "cycle13 gateway playbook routes receipt/guarantee");
        check(Read(root,
                "src/OMNIX.Core/Agent/Playbooks/PowerPoint.md")
                .Contains("startIndex required"),
            "cycle13 PowerPoint playbook names canned startIndex");
    }
}
