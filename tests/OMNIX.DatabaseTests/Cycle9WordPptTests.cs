using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Cycle9 Word/PowerPoint lane: عریضه (document.template_petition) and
// معرفی‌نامه (document.template_introduction) typed templates beyond
// cycle8 تقدیرنامه/قرارداد, Dari/English/Pashto routing, and
// PowerPoint schema bounds for capture/section-read/compiler inputs
// plus insert_slide position aliases.
internal static class Cycle9WordPptTests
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
            { "document.template_petition",
              "document.template_introduction" })
        {
            check(WordLane.IsLaneCapability(id) &&
                  WordLane.IsLaneCapability(id.ToUpperInvariant()),
                "cycle9 word whitelisted " + id);
            check(WordLane.JournalReversible(id),
                "cycle9 word journal-reversible " + id);
        }

        // --- عریضه, fa RTL, شرح/درخواست from the user only ---
        var petition = WordLane.PlanPetition(JObject.Parse(
            "{\"language\":\"fa\",\"to\":\"مقام محترم ولسوالی پغمان\"," +
            "\"subject\":\"درخواست حفر چاه آب آشامیدنی\"," +
            "\"body\":\"قریه ما از آب آشامیدنی صحی محروم است.\"," +
            "\"request\":\"خواهشمندیم یک حلقه چاه در قریه حفر گردد.\"," +
            "\"petitioner\":\"محمد نذیر\",\"fatherName\":\"حاجی عبدالله\"," +
            "\"residence\":\"قریه قلعه حیدر\",\"phone\":\"0700123456\"}"));
        check(petition.Persian &&
              petition.CapabilityId == "document.template_petition",
            "cycle9 petition fa RTL plan");
        check(petition.Paragraphs[0].Text == "عریضه" &&
              petition.JoinedText.Contains(
                  "به مقام: مقام محترم ولسوالی پغمان") &&
              petition.JoinedText.Contains(
                  "موضوع: درخواست حفر چاه آب آشامیدنی") &&
              petition.JoinedText.Contains("نام: محمد نذیر") &&
              petition.JoinedText.Contains("ولد: حاجی عبدالله") &&
              petition.JoinedText.Contains("سکونت: قریه قلعه حیدر") &&
              petition.JoinedText.Contains("تلفون: 0700123456") &&
              petition.JoinedText.Contains("محروم است") &&
              petition.JoinedText.Contains("حفر گردد"),
            "cycle9 petition structure + user text verbatim");
        check(petition.Placeholders.Contains("[تاریخ جلالی]") &&
              petition.Placeholders.Contains("[امضا]") &&
              petition.Placeholders.Contains("[اجراات اداره]") &&
              !petition.Placeholders.Contains("[نام عریضه‌دهنده]") &&
              !petition.Placeholders.Contains("[نمبر تلفون]") &&
              !petition.JoinedText.Contains("نمبر مکتوب"),
            "cycle9 petition placeholders, no office letter number");

        // English petition, request-only (no شرح), gaps listed.
        var petitionEn = WordLane.PlanTemplate(
            "document.template_petition", JObject.Parse(
            "{\"language\":\"en\",\"subject\":\"Road repair\"," +
            "\"request\":\"Please repair the village road.\"," +
            "\"date\":\"2027-01-10\"}"));
        check(!petitionEn.Persian &&
              petitionEn.JoinedText.Contains("Petition") &&
              petitionEn.JoinedText.Contains("[Authority addressed]") &&
              petitionEn.JoinedText.Contains("[Petitioner name]") &&
              petitionEn.JoinedText.Contains("[Phone]") &&
              petitionEn.JoinedText.Contains("[Office action]") &&
              petitionEn.JoinedText.Contains("2027-01-10"),
            "cycle9 petition en LTR + placeholders");

        // Body-only petition keeps a listed request gap.
        var bodyOnly = WordLane.PlanPetition(JObject.Parse(
            "{\"subject\":\"مشکل آب\",\"body\":\"شرح مشکل این است.\"}"));
        check(bodyOnly.JoinedText.Contains("[درخواست مشخص]") &&
              bodyOnly.Placeholders.Contains("[درخواست مشخص]"),
            "cycle9 petition body-only lists request placeholder");

        check(Throws(() => WordLane.PlanPetition(JObject.Parse(
                "{\"subject\":\"موضوع\"}"))),
            "cycle9 petition with no شرح/درخواست refused");
        check(Throws(() => WordLane.PlanPetition(JObject.Parse(
                "{\"body\":\"شرح\",\"request\":\"درخواست\"}"))),
            "cycle9 petition with no subject refused");
        check(Throws(() => WordLane.PlanPetition(JObject.Parse(
                "{\"subject\":\"x\",\"request\":\"y\"," +
                "\"organization\":\"اداره\"}"))),
            "cycle9 petition unknown key refused (no سربرگ)");
        check(Throws(() => WordLane.PlanPetition(JObject.Parse(
                "{\"subject\":\"x\",\"request\":\"y\"," +
                "\"phone\":\"123\"}"))),
            "cycle9 petition fake phone refused");
        check(Throws(() => WordLane.PlanPetition(JObject.Parse(
                "{\"subject\":\"x\",\"request\":\"y\"," +
                "\"date\":\"1404/13/40\"}"))),
            "cycle9 petition impossible date refused");

        string petitionPreview = WordLane.PreviewText(
            "document.template_petition", JObject.Parse(
            "{\"subject\":\"درخواست\",\"request\":\"متن درخواست\"}"));
        check(petitionPreview.Contains("petition (عریضه)") &&
              petitionPreview.Contains("[اجراات اداره]"),
            "cycle9 petition preview names kind + placeholders");

        // --- معرفی‌نامه, fa RTL, هدف from the user only ---
        var intro = WordLane.PlanIntroduction(JObject.Parse(
            "{\"language\":\"fa\",\"organization\":\"مکتب لیسه استقلال\"," +
            "\"to\":\"ریاست معارف شهر کابل\",\"person\":\"احمد احمدی\"," +
            "\"role\":\"معلم ریاضی\"," +
            "\"purpose\":\"جهت اخذ کارت هویت وظیفوی مراجعه می‌نماید.\"," +
            "\"date\":\"1404/10/15\",\"validFrom\":\"1404/10/15\"," +
            "\"validUntil\":\"1404/11/15\"," +
            "\"from\":\"محمد عمر — آمر مکتب\"}"));
        check(intro.Persian &&
              intro.CapabilityId ==
                  "document.template_introduction",
            "cycle9 intro fa RTL plan");
        check(intro.Paragraphs[0].Text == "مکتب لیسه استقلال" &&
              intro.JoinedText.Contains("معرفی‌نامه") &&
              intro.JoinedText.Contains(
                  "به: ریاست معارف شهر کابل") &&
              intro.JoinedText.Contains("احمد احمدی") &&
              intro.JoinedText.Contains("معلم ریاضی") &&
              intro.JoinedText.Contains("کارت هویت وظیفوی") &&
              intro.JoinedText.Contains(
                  "مدت اعتبار: از 1404/10/15 تا 1404/11/15"),
            "cycle9 intro structure + purpose verbatim");
        check(intro.Placeholders.Contains("[نمبر مکتوب]") &&
              intro.Placeholders.Contains("[امضا و مهر]") &&
              !intro.Placeholders.Contains("[نام معرفی‌شونده]") &&
              !intro.Placeholders.Contains("[تاریخ ختم اعتبار]"),
            "cycle9 intro placeholders listed exactly");

        var introEn = WordLane.PlanTemplate(
            "document.template_introduction", JObject.Parse(
            "{\"language\":\"en\",\"person\":\"Fatima Rahimi\"," +
            "\"purpose\":\"Collecting her diploma.\"," +
            "\"date\":\"2027-01-10\"}"));
        check(!introEn.Persian &&
              introEn.JoinedText.Contains("Introduction Letter") &&
              introEn.JoinedText.Contains("Fatima Rahimi") &&
              introEn.JoinedText.Contains("[Valid until]") &&
              introEn.JoinedText.Contains("[Destination office]"),
            "cycle9 intro en LTR + placeholders");

        check(Throws(() => WordLane.PlanIntroduction(JObject.Parse(
                "{\"person\":\"احمد\"}"))),
            "cycle9 intro with no purpose refused");
        check(Throws(() => WordLane.PlanIntroduction(JObject.Parse(
                "{\"purpose\":\"هدف\",\"validFrom\":\"1404/11/01\"," +
                "\"validUntil\":\"1404/10/01\"}"))),
            "cycle9 intro validUntil before validFrom refused");
        check(Throws(() => WordLane.PlanIntroduction(JObject.Parse(
                "{\"purpose\":\"هدف\",\"date\":\"1404/11/01\"," +
                "\"validUntil\":\"1404/10/01\"}"))),
            "cycle9 intro already-expired validity refused");
        check(Throws(() => WordLane.PlanIntroduction(JObject.Parse(
                "{\"purpose\":\"هدف\",\"subject\":\"موضوع\"}"))),
            "cycle9 intro unknown key refused (purpose, not subject)");

        string introPreview = WordLane.PreviewText(
            "document.template_introduction", JObject.Parse(
            "{\"purpose\":\"هدف مراجعه\"}"));
        check(introPreview.Contains(
                  "introduction letter (معرفی‌نامه)") &&
              introPreview.Contains("[نام معرفی‌شونده]"),
            "cycle9 intro preview names kind + placeholders");

        // --- routing: Dari / English / Pashto phrases ---
        var packs = new List<SkillPack>
        {
            new SkillPack { Id = "word-document",
                Host = SkillHost.Word, Version = "1.4" },
            new SkillPack { Id = "powerpoint-deck",
                Host = SkillHost.PowerPoint, Version = "1.4" }
        };
        foreach (string phrase in new[]
            { "عریضه به ولسوالی بنویس",
              "یک عریضه رسمی برایم بساز",
              "write a petition to the district office",
              "معرفی‌نامه برای احمد بنویس",
              "معرفی نامه به ریاست معارف بساز",
              "پېژندلیک جوړ کړه",
              "introduction letter for Ahmad" })
        {
            var routed = SkillSelector.Select(
                packs, SkillHost.Word, phrase);
            check(routed.Count > 0 && routed[0].Id == "word-document",
                "cycle9 routes word-document: " + phrase);
        }
        foreach (string phrase in new[]
            { "اسلاید جدید بساز",
              "سلایدهای درس را آماده کن",
              "make presentation slides about water" })
        {
            var routed = SkillSelector.Select(
                packs, SkillHost.PowerPoint, phrase);
            check(routed.Count > 0 &&
                  routed[0].Id == "powerpoint-deck",
                "cycle9 routes powerpoint-deck: " + phrase);
        }
        check(DariLexicon.NormalizeHeading("معرفی‌نامه") ==
                  "معرفی‌نامه" &&
              DariLexicon.NormalizeHeading("پېژندلیک") ==
                  "معرفی‌نامه" &&
              DariLexicon.NormalizeHeading("عریضه") == "عریضه",
            "cycle9 lexicon معرفی‌نامه/عریضه canonical");

        // --- PowerPoint schema bounds ---
        string error;
        check(ToolSchemas.ValidateArguments(
                ToolNames.CaptureSlideAsImage, "{}", out error),
            "cycle9 capture omit slide = current passes");
        check(ToolSchemas.ValidateArguments(
                ToolNames.CaptureSlideAsImage,
                "{\"slide\":3}", out error),
            "cycle9 capture in-range slide passes");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.CaptureSlideAsImage,
                "{\"slide\":0}", out error) &&
              error == "schema:out_of_range:slide",
            "cycle9 capture slide 0 refused (no silent active slide)");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.CaptureSlideAsImage,
                "{\"slide\":-2}", out error) &&
              error == "schema:out_of_range:slide",
            "cycle9 capture negative slide refused");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.CaptureSlideAsImage,
                "{\"slideNumber\":10001}", out error) &&
              error == "schema:out_of_range:slide",
            "cycle9 capture slide past cap refused via alias");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"slide\":0,\"part\":\"notes\"}", out error) &&
              error == "schema:out_of_range:slide",
            "cycle9 section read slide 0 refused by schema");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"slide\":1,\"shape\":-1}", out error) &&
              error == "schema:out_of_range:shape",
            "cycle9 section read shape -1 refused by schema");
        check(ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"slide\":2,\"shape\":1}", out error),
            "cycle9 section read in-range passes");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":0,\"slides\":[{\"title\":\"t\"}]}",
                out error) &&
              error == "schema:out_of_range:startIndex",
            "cycle9 deck startIndex 0 refused by schema");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":9998,\"slides\":[{\"title\":\"t\"}]}",
                out error) &&
              error == "schema:out_of_range:startIndex",
            "cycle9 deck startIndex past compiler cap refused");
        check(ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":\"۲\",\"slides\":[{\"title\":\"t\"}]}",
                out error),
            "cycle9 deck Dari-digit startIndex passes schema");

        // insert_slide position aliases land on index, never append.
        var aliasArgs = JObject.Parse(
            "{\"slide\":3,\"title\":\"عنوان\"}");
        check(ToolSchemas.CanonicalizeArguments(
                  ToolNames.InsertSlide, aliasArgs) &&
              aliasArgs["index"] != null &&
              (int)aliasArgs["index"] == 3 &&
              aliasArgs["slide"] == null,
            "cycle9 insert_slide slide alias lands on index");
        var positionArgs = JObject.Parse(
            "{\"position\":2,\"title\":\"عنوان\"}");
        check(ToolSchemas.CanonicalizeArguments(
                  ToolNames.InsertSlide, positionArgs) &&
              (int)positionArgs["index"] == 2,
            "cycle9 insert_slide position alias lands on index");
        check(!ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"slide\":0,\"title\":\"عنوان\"}", out error) &&
              error == "schema:out_of_range:index",
            "cycle9 insert_slide alias slide 0 refused pre-canonicalize");
        // Exact index wins over an alias beside it.
        var bothArgs = JObject.Parse(
            "{\"index\":5,\"slide\":3,\"title\":\"عنوان\"}");
        ToolSchemas.CanonicalizeArguments(
            ToolNames.InsertSlide, bothArgs);
        check((int)bothArgs["index"] == 5,
            "cycle9 insert_slide exact index wins over alias");

        // --- source contracts: every wiring surface names both ids ---
        string root = RepoRoot();
        check(root != null, "cycle9 repo root found");
        if (root == null) return;
        foreach (string relative in new[]
            { "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs",
              "src/OMNIX.Core/Context/WordHostAdapter.cs",
              "src/OMNIX.Core/Context/OfficeRibbonMap.cs",
              "src/OMNIX.Core/Tools/ChangeJournal.cs",
              "src/OMNIX.Core/Agent/Playbooks/Word.md",
              "skills/word-document/SKILL.md",
              "skills/official-letter-advanced/SKILL.md" })
        {
            string text = Read(root, relative);
            check(text.Contains("document.template_petition") &&
                  text.Contains("document.template_introduction"),
                "cycle9 wired in " + relative);
        }
        string gateway = Read(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(gateway.Contains("document.template_petition") &&
              gateway.Contains("document.template_introduction"),
            "cycle9 gateway playbook routes petition/introduction");
        check(Read(root,
                "src/OMNIX.Core/Agent/OfficePlaybooks.cs")
                .Contains("LocalizedNumber.TryParseInteger"),
            "cycle9 deck compiler accepts localized startIndex");
        check(Read(root,
                "src/OMNIX.Core/Agent/Playbooks/PowerPoint.md")
                .Contains("capture_slide_as_image"),
            "cycle9 PowerPoint playbook names capture bounds");
    }
}
