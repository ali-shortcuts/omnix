using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Cycle8 Word/PowerPoint lane: تقدیرنامه (document.template_certificate)
// and قرارداد (document.template_contract) typed templates beyond
// cycle7 استعلام/پیشنهاد (مکتوب رسمی/صورت‌جلسه already existed as
// template_letter/template_minutes), Dari/English/Pashto routing, and
// insert_slide/add_speaker_notes schema bounds matching the adapter.
internal static class Cycle8WordPptTests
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
        // --- whitelist / journal / dispatch ---
        foreach (string id in new[]
            { "document.template_certificate",
              "document.template_contract" })
        {
            check(WordLane.IsLaneCapability(id) &&
                  WordLane.IsLaneCapability(id.ToUpperInvariant()),
                "cycle8 word whitelisted " + id);
            check(WordLane.JournalReversible(id),
                "cycle8 word journal-reversible " + id);
        }

        // --- تقدیرنامه, fa RTL, achievement from the user only ---
        var cert = WordLane.PlanCertificate(JObject.Parse(
            "{\"language\":\"fa\",\"organization\":\"ریاست معارف کابل\"," +
            "\"recipient\":\"استاد احمد احمدی\"," +
            "\"achievement\":\"به پاس تدریس صادقانه و نتایج عالی شاگردان در سال تعلیمی ۱۴۰۴.\"," +
            "\"from\":\"محمد عمر — رئیس معارف\"}"));
        check(cert.Persian &&
              cert.CapabilityId == "document.template_certificate",
            "cycle8 cert fa RTL plan");
        check(cert.Paragraphs[0].Text == "ریاست معارف کابل" &&
              cert.Paragraphs[1].Text == "تقدیرنامه",
            "cycle8 cert سربرگ + تقدیرنامه heading");
        check(cert.JoinedText.Contains("نمبر: [نمبر تقدیرنامه]") &&
              cert.JoinedText.Contains("تاریخ: [تاریخ جلالی]") &&
              cert.JoinedText.Contains("به: استاد احمد احمدی") &&
              cert.JoinedText.Contains("تدریس صادقانه"),
            "cycle8 cert placeholders, achievement verbatim");
        check(cert.Placeholders.Contains("[نمبر تقدیرنامه]") &&
              cert.Placeholders.Contains("[تاریخ جلالی]") &&
              cert.Placeholders.Contains("[امضا و مهر]") &&
              !cert.Placeholders.Contains("[نام گیرنده]") &&
              !cert.Placeholders.Contains(
                  "[نام و وظیفهٔ اعطاکننده]"),
            "cycle8 cert placeholders listed exactly");

        // تصدیق‌نامه title override + English LTR.
        var certEn = WordLane.PlanTemplate(
            "document.template_certificate", JObject.Parse(
            "{\"language\":\"en\",\"title\":\"Course Certificate\"," +
            "\"recipient\":\"Fatima Rahimi\"," +
            "\"achievement\":\"Completed the Excel course.\"," +
            "\"date\":\"2027-01-10\"}"));
        check(!certEn.Persian &&
              certEn.JoinedText.Contains("Course Certificate") &&
              certEn.JoinedText.Contains(
                  "Awarded to: Fatima Rahimi") &&
              certEn.JoinedText.Contains("Date: 2027-01-10") &&
              certEn.JoinedText.Contains("[Certificate number]"),
            "cycle8 cert en LTR + title override");

        // Cert refusals: no achievement, unknown key, bad date.
        check(Throws(() => WordLane.PlanCertificate(JObject.Parse(
                "{\"recipient\":\"احمد\"}"))),
            "cycle8 cert with no achievement refused");
        check(Throws(() => WordLane.PlanCertificate(JObject.Parse(
                "{\"achievement\":\"x\",\"body\":\"y\"}"))),
            "cycle8 cert unknown key refused (achievement, not body)");
        check(Throws(() => WordLane.PlanCertificate(JObject.Parse(
                "{\"achievement\":\"x\",\"date\":\"1404/13/40\"}"))),
            "cycle8 cert impossible date refused");

        // --- قرارداد کرایه, fa RTL, terms + witnesses ---
        var contract = WordLane.PlanContract(JObject.Parse(
            "{\"language\":\"fa\",\"title\":\"قرارداد کرایه خانه\"," +
            "\"place\":\"کابل\",\"partyOne\":\"احمد ولد محمد\"," +
            "\"partyTwo\":\"محمود ولد علی\"," +
            "\"subject\":\"کرایه یک باب خانه در ناحیه چهارم\"," +
            "\"amount\":\"۱۵٬۰۰۰ افغانی در ماه\",\"duration\":\"یک سال\"," +
            "\"startDate\":\"1404/10/01\",\"endDate\":\"1405/09/30\"," +
            "\"terms\":[\"کرایه در اول هر ماه پرداخت می‌شود.\"," +
            "\"مستأجر خانه را سالم تسلیم می‌دهد.\"]," +
            "\"witnesses\":[\"حاجی نذیر\"]}"));
        check(contract.Persian &&
              contract.CapabilityId == "document.template_contract",
            "cycle8 contract fa RTL plan");
        check(contract.Paragraphs[0].Text == "قرارداد کرایه خانه" &&
              contract.JoinedText.Contains(
                  "نمبر قرارداد: [نمبر قرارداد]") &&
              contract.JoinedText.Contains("طرف اول: احمد ولد محمد") &&
              contract.JoinedText.Contains("طرف دوم: محمود ولد علی"),
            "cycle8 contract title + parties verbatim");
        check(contract.JoinedText.Contains(
                  "موضوع قرارداد: کرایه یک باب خانه") &&
              contract.JoinedText.Contains(
                  "مبلغ قرارداد: ۱۵٬۰۰۰ افغانی در ماه") &&
              contract.JoinedText.Contains("مدت قرارداد: یک سال") &&
              contract.JoinedText.Contains(
                  "تاریخ شروع: 1404/10/01") &&
              contract.JoinedText.Contains("تاریخ ختم: 1405/09/30"),
            "cycle8 contract subject/amount/duration/dates");
        check(contract.JoinedText.Contains("شرایط و تعهدات:") &&
              contract.JoinedText.Contains(
                  "۱. کرایه در اول هر ماه") &&
              contract.JoinedText.Contains("۲. مستأجر خانه را") &&
              contract.JoinedText.Contains("امضای طرف اول: [امضا]") &&
              contract.JoinedText.Contains("امضای طرف دوم: [امضا]") &&
              contract.JoinedText.Contains("۱. حاجی نذیر — امضا: [امضا]"),
            "cycle8 contract numbered terms + signatures + witness");
        check(contract.Placeholders.Contains("[نمبر قرارداد]") &&
              contract.Placeholders.Contains("[امضا]") &&
              !contract.Placeholders.Contains("[نام شاهدان]") &&
              !contract.Placeholders.Contains("[شرایط قرارداد]"),
            "cycle8 contract placeholders listed exactly");

        // Subject-only English contract: amount/terms/witnesses
        // stay placeholders, never invented.
        var contractEn = WordLane.PlanTemplate(
            "document.template_contract", JObject.Parse(
            "{\"language\":\"en\",\"subject\":\"House rental\"}"));
        check(!contractEn.Persian &&
              contractEn.JoinedText.Contains("Contract") &&
              contractEn.JoinedText.Contains(
                  "First party: [First party name and details]") &&
              contractEn.JoinedText.Contains("[Contract terms]") &&
              contractEn.JoinedText.Contains("[Witness names]") &&
              !contractEn.JoinedText.Contains("Contract amount"),
            "cycle8 contract en LTR, amount/clauses never invented");

        // Contract refusals: nothing agreed, backwards dates,
        // unknown key.
        check(Throws(() => WordLane.PlanContract(JObject.Parse(
                "{\"partyOne\":\"احمد\"}"))),
            "cycle8 contract with no subject/terms refused");
        check(Throws(() => WordLane.PlanContract(JObject.Parse(
                "{\"subject\":\"x\",\"startDate\":\"1404/10/01\"," +
                "\"endDate\":\"1404/09/01\"}"))),
            "cycle8 contract end before start refused");
        check(Throws(() => WordLane.PlanContract(JObject.Parse(
                "{\"subject\":\"x\",\"price\":\"100\"}"))),
            "cycle8 contract unknown key refused (amount, not price)");

        // --- preview naming + placeholder disclosure ---
        string certPreview = WordLane.PreviewText(
            "document.template_certificate", JObject.Parse(
            "{\"recipient\":\"احمد\",\"achievement\":\"خدمات شایسته\"}"));
        check(certPreview.Contains(
                  "certificate of appreciation (تقدیرنامه)") &&
              certPreview.Contains("[نمبر تقدیرنامه]") &&
              certPreview.Contains("Journal Reject"),
            "cycle8 cert preview names kind + placeholders");
        string contractPreview = WordLane.PreviewText(
            "DOCUMENT.TEMPLATE_CONTRACT", JObject.Parse(
            "{\"subject\":\"کرایه دکان\"}"));
        check(contractPreview.Contains("contract (قرارداد)") &&
              contractPreview.Contains("[نام شاهدان]"),
            "cycle8 contract preview names kind + placeholders");

        // --- routing: Dari / English / Pashto phrases ---
        var packs = new List<SkillPack>
        {
            new SkillPack { Id = "word-document",
                Host = SkillHost.Word, Version = "1.4" },
            new SkillPack { Id = "powerpoint-deck",
                Host = SkillHost.PowerPoint, Version = "1.4" },
            new SkillPack { Id = "contract-drafting",
                Host = SkillHost.Word, Version = "1.0" }
        };
        foreach (string phrase in new[]
            { "تقدیرنامه برای استاد بنویس",
              "تصدیق‌نامه فراغت کورس بساز",
              "ستاینلیک جوړ کړه",
              "appreciation certificate for the teacher",
              "قرارداد کرایه خانه بنویس",
              "یک توافق‌نامه کاری بنویس",
              "تړون جوړ کړه",
              "rental contract for the shop" })
        {
            var routed = SkillSelector.Select(
                packs, SkillHost.Word, phrase);
            check(routed.Count > 0 && routed[0].Id == "word-document",
                "cycle8 routes word-document: " + phrase);
        }
        foreach (string phrase in new[]
            { "یادداشت سخنران برای اسلایدها بنویس",
              "پریزنتیشن آموزشی بساز",
              "speaker notes for this deck",
              "make a slide deck about the school" })
        {
            var routed = SkillSelector.Select(
                packs, SkillHost.PowerPoint, phrase);
            check(routed.Count > 0 &&
                  routed[0].Id == "powerpoint-deck",
                "cycle8 routes powerpoint-deck: " + phrase);
        }
        check(DariLexicon.NormalizeHeading("تقدیرنامه") ==
                  "تقدیرنامه" &&
              DariLexicon.NormalizeHeading("ستاینلیک") ==
                  "تقدیرنامه" &&
              DariLexicon.NormalizeHeading("تړون") == "قرارداد",
            "cycle8 lexicon تقدیرنامه/قرارداد canonical");

        // --- quick-action chips, fa + en ---
        check(QuickActions.For(QuickActionHost.Word, false, true)
                .Any(a => a.Id == "write-certificate" &&
                     a.Label.Contains("تقدیرنامه")) &&
              QuickActions.For(QuickActionHost.Word, false, true)
                .Any(a => a.Id == "make-contract" &&
                     a.Prompt.Contains("طرفین")),
            "cycle8 Word chips offer تقدیرنامه/قرارداد (fa)");
        check(QuickActions.For(QuickActionHost.Word, false, false)
                .Any(a => a.Id == "write-certificate"),
            "cycle8 Word chips offer certificate (en)");

        // --- PowerPoint slide schema bounds (adapter parity) ---
        string error;
        check(ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"index\":2,\"title\":\"عنوان\",\"body\":\"متن\"}",
                out error),
            "cycle8 insert_slide in-range passes schema");
        check(ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"index\":\"۲\",\"title\":\"عنوان\"}", out error),
            "cycle8 insert_slide Dari-digit index passes schema");
        check(!ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"index\":0,\"title\":\"عنوان\"}", out error) &&
              error == "schema:out_of_range:index",
            "cycle8 insert_slide index 0 refused by schema");
        check(!ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"index\":-3,\"title\":\"عنوان\"}", out error) &&
              error == "schema:out_of_range:index",
            "cycle8 insert_slide negative index refused by schema");
        check(!ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"index\":10001,\"title\":\"عنوان\"}", out error) &&
              error == "schema:out_of_range:index",
            "cycle8 insert_slide index past cap refused by schema");
        check(!ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"title\":\"" + new string('a', 501) + "\"}",
                out error) && error == "schema:too_long:title",
            "cycle8 insert_slide title over 500 refused by schema");
        check(ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"title\":\"" + new string('a', 500) + "\"}",
                out error),
            "cycle8 insert_slide title at 500 passes schema");
        check(!ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"body\":\"" + new string('b', 20001) + "\"}",
                out error) && error == "schema:too_long:body",
            "cycle8 insert_slide body over 20000 refused by schema");
        check(ToolSchemas.ValidateArguments(
                ToolNames.AddSpeakerNotes,
                "{\"slide\":1,\"notes\":\"یادداشت\"}", out error),
            "cycle8 add_speaker_notes in-range passes schema");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.AddSpeakerNotes,
                "{\"slide\":0,\"notes\":\"یادداشت\"}", out error) &&
              error == "schema:out_of_range:slide",
            "cycle8 add_speaker_notes slide 0 refused by schema");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.AddSpeakerNotes,
                "{\"slide\":1,\"notes\":\"\\u200c\"}", out error) &&
              error == "schema:empty_required:notes",
            "cycle8 invisible-only notes refused (would erase notes)");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.AddSpeakerNotes,
                "{\"slide\":1,\"notes\":\"" +
                    new string('n', 20001) + "\"}", out error) &&
              error == "schema:too_long:notes",
            "cycle8 notes over 20000 refused by schema");
        // Wrong-typed index still reports wrong_type, not range.
        check(!ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"index\":true,\"title\":\"عنوان\"}", out error) &&
              error == "schema:wrong_type:index:expected_integer",
            "cycle8 insert_slide bool index stays wrong_type");

        // --- source contracts: every wiring surface names both ids ---
        string root = RepoRoot();
        check(root != null, "cycle8 repo root found");
        if (root == null) return;
        foreach (string relative in new[]
            { "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs",
              "src/OMNIX.Core/Context/WordHostAdapter.cs",
              "src/OMNIX.Core/Context/OfficeRibbonMap.cs",
              "src/OMNIX.Core/Tools/ChangeJournal.cs",
              "src/OMNIX.Core/Agent/Playbooks/Word.md",
              "skills/word-document/SKILL.md" })
        {
            string text = Read(root, relative);
            check(text.Contains("document.template_certificate") &&
                  text.Contains("document.template_contract"),
                "cycle8 wired in " + relative);
        }
        string gateway = Read(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(gateway.Contains("document.template_certificate") &&
              gateway.Contains("document.template_contract"),
            "cycle8 gateway playbook routes cert/contract");
        check(Read(root, "skills/contract-drafting/SKILL.md")
                .Contains("document.template_contract") &&
              Read(root, "skills/certificate-design/SKILL.md")
                .Contains("document.template_certificate"),
            "cycle8 contract/certificate skills use typed templates");
        check(Read(root,
                "src/OMNIX.Core/Agent/Playbooks/PowerPoint.md")
                .Contains("notes.append"),
            "cycle8 PowerPoint playbook names notes.append route");
    }
}
