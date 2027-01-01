using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Cycle12 Word/PowerPoint lane: درخواست وظیفه / عریضه استخدام
// (document.template_job_application) and تعهدنامه
// (document.template_commitment) typed templates beyond cycle11
// اطلاعیه/استعفانامه — the cover-letter and job-application
// skills existed with no typed capability or routing concept —
// Dari/English/Pashto routing, and compiler-input schema
// bounds: conflicting get_office_template keys (name+content,
// paragraphs+sections, title+paragraphs/slides, Word content
// beside slides, host-foreign rtl/startIndex/sheet beside
// compiler content), rtl:"true" and startIndex:2.0 shapes the
// compiler throws on, and the deck compiled-step cap
// (slides + visible-notes steps <= 240).
internal static class Cycle12WordPptTests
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
            { "document.template_job_application",
              "document.template_commitment" })
        {
            check(WordLane.IsLaneCapability(id) &&
                  WordLane.IsLaneCapability(id.ToUpperInvariant()),
                "cycle12 word whitelisted " + id);
            check(WordLane.JournalReversible(id),
                "cycle12 word journal-reversible " + id);
        }

        // --- درخواست وظیفه, fa RTL, بست from the user only ---
        var job = WordLane.PlanJobApplication(JObject.Parse(
            "{\"language\":\"fa\",\"organization\":\"لیسه استقلال\"," +
            "\"to\":\"مقام محترم آمریت لیسه\",\"position\":\"معلم ریاضی\"," +
            "\"applicant\":\"احمد احمدی\",\"fatherName\":\"محمد عمر\"," +
            "\"education\":\"لیسانس ریاضی، پوهنتون کابل\"," +
            "\"body\":\"پنج سال تجربهٔ تدریس ریاضی دارم.\"," +
            "\"phone\":\"0700123456\",\"email\":\"ahmad@example.com\"," +
            "\"date\":\"1404/10/01\",\"deadline\":\"1404/10/15\"," +
            "\"attachments\":[\"خلص سوانح\",\"کاپی تذکره\"]}"));
        check(job.Persian &&
              job.CapabilityId ==
                  "document.template_job_application",
            "cycle12 job fa RTL plan");
        check(job.Paragraphs[0].Text == "درخواست وظیفه" &&
              job.JoinedText.Contains("اداره: لیسه استقلال") &&
              job.JoinedText.Contains(
                  "موضوع: درخواست احراز بست «معلم ریاضی»") &&
              job.JoinedText.Contains("نام: احمد احمدی") &&
              job.JoinedText.Contains("ولد: محمد عمر") &&
              job.JoinedText.Contains("لیسانس ریاضی") &&
              job.JoinedText.Contains("پنج سال تجربه") &&
              job.JoinedText.Contains(
                  "مهلت تسلیم درخواست: 1404/10/15") &&
              job.JoinedText.Contains("خلص سوانح"),
            "cycle12 job structure + user text verbatim");
        check(job.Placeholders.Contains("[اجراات اداره]") &&
              job.Placeholders.Contains("[امضا]") &&
              !job.Placeholders.Contains("[نام درخواست‌دهنده]") &&
              !job.Placeholders.Contains("[تحصیلات]") &&
              !job.Placeholders.Contains("[مهلت تسلیم درخواست]") &&
              !job.Placeholders.Contains(
                  "[ضمایم — خلص سوانح و اسناد]"),
            "cycle12 job placeholders, اجراات left");

        var jobEn = WordLane.PlanTemplate(
            "document.template_job_application", JObject.Parse(
            "{\"language\":\"en\",\"position\":\"Math teacher\"," +
            "\"applicant\":\"Fatima Rahimi\"}"));
        check(!jobEn.Persian &&
              jobEn.JoinedText.Contains("Job Application") &&
              jobEn.JoinedText.Contains(
                  "Application for the position of Math teacher") &&
              jobEn.JoinedText.Contains("Fatima Rahimi") &&
              jobEn.JoinedText.Contains("[Education]") &&
              jobEn.JoinedText.Contains("[Application deadline]") &&
              jobEn.JoinedText.Contains(
                  "[Attachments — CV and documents]"),
            "cycle12 job en LTR + placeholders");
        // No body: formulaic request only, no invented claim.
        check(jobEn.JoinedText.Contains(
                  "I respectfully apply for the position of"),
            "cycle12 job formulaic request, no invented evidence");

        check(Throws(() => WordLane.PlanJobApplication(
                JObject.Parse("{\"applicant\":\"احمد\"}"))),
            "cycle12 job with no بست refused");
        check(Throws(() => WordLane.PlanJobApplication(
                JObject.Parse(
                "{\"position\":\"معلم\",\"date\":\"1404/10/10\"," +
                "\"deadline\":\"1404/10/01\"}"))),
            "cycle12 job مهلت before نامه refused");
        check(Throws(() => WordLane.PlanJobApplication(
                JObject.Parse(
                "{\"position\":\"معلم\",\"phone\":\"123\"}"))),
            "cycle12 job fake phone refused");
        check(Throws(() => WordLane.PlanJobApplication(
                JObject.Parse(
                "{\"position\":\"معلم\",\"email\":\"ahmad@\"}"))),
            "cycle12 job fake email refused");
        check(Throws(() => WordLane.PlanJobApplication(
                JObject.Parse(
                "{\"position\":\"معلم\",\"salary\":\"50000\"}"))),
            "cycle12 job unknown key refused");
        // Same-day مهلت is legal (span zero, not negative).
        var sameDayJob = WordLane.PlanJobApplication(JObject.Parse(
            "{\"position\":\"معلم\",\"date\":\"1404/10/01\"," +
            "\"deadline\":\"1404/10/01\"}"));
        check(sameDayJob.JoinedText.Contains(
                "مهلت تسلیم درخواست: 1404/10/01"),
            "cycle12 job same-day مهلت passes");

        string jobPreview = WordLane.PreviewText(
            "document.template_job_application", JObject.Parse(
            "{\"position\":\"معلم ریاضی\"}"));
        check(jobPreview.Contains(
                  "job application (درخواست وظیفه)") &&
              jobPreview.Contains("[نام درخواست‌دهنده]"),
            "cycle12 job preview names kind + placeholders");

        // --- تعهدنامه, fa RTL, تعهدات from the user only ---
        var commit = WordLane.PlanCommitment(JObject.Parse(
            "{\"language\":\"fa\",\"organization\":\"لیسه استقلال\"," +
            "\"person\":\"احمد احمدی\",\"fatherName\":\"محمد عمر\"," +
            "\"role\":\"شاگرد صنف دهم\",\"subject\":\"حاضری و نظم\"," +
            "\"commitments\":[\"هر روز به وقت حاضر می‌شوم.\"," +
            "\"قوانین مکتب را رعایت می‌کنم.\"]," +
            "\"date\":\"1404/10/01\",\"validUntil\":\"1405/03/31\"," +
            "\"phone\":\"0700123456\"," +
            "\"witnesses\":[\"استاد محمد عمر\"]}"));
        check(commit.Persian &&
              commit.CapabilityId == "document.template_commitment",
            "cycle12 commitment fa RTL plan");
        check(commit.Paragraphs[0].Text == "لیسه استقلال" &&
              commit.JoinedText.Contains("تعهدنامه") &&
              commit.JoinedText.Contains("موضوع: حاضری و نظم") &&
              commit.JoinedText.Contains("نام: احمد احمدی") &&
              commit.JoinedText.Contains("وظیفه/صنف: شاگرد صنف دهم") &&
              commit.JoinedText.Contains("تعهد می‌نمایم که:") &&
              commit.JoinedText.Contains("۱. هر روز به وقت") &&
              commit.JoinedText.Contains("۲. قوانین مکتب") &&
              commit.JoinedText.Contains(
                  "مدت اعتبار تعهد تا: 1405/03/31") &&
              commit.JoinedText.Contains("استاد محمد عمر"),
            "cycle12 commitment structure + user text verbatim");
        check(commit.Placeholders.Contains(
                  "[امضا و اثر انگشت]") &&
              !commit.Placeholders.Contains("[نام تعهددهنده]") &&
              !commit.Placeholders.Contains("[موضوع تعهد]") &&
              !commit.Placeholders.Contains(
                  "[نام و امضای شاهدان]") &&
              !commit.JoinedText.Contains("در صورت تخلف"),
            "cycle12 commitment placeholders, no invented penalty");

        var commitEn = WordLane.PlanTemplate(
            "document.template_commitment", JObject.Parse(
            "{\"language\":\"en\",\"person\":\"Fatima Rahimi\"," +
            "\"commitments\":[\"I will attend on time.\"]}"));
        check(!commitEn.Persian &&
              commitEn.JoinedText.Contains("Commitment Letter") &&
              commitEn.JoinedText.Contains(
                  "I, Fatima Rahimi, undertake as follows:") &&
              commitEn.JoinedText.Contains("[Organization]") &&
              commitEn.JoinedText.Contains("[Valid until]") &&
              commitEn.JoinedText.Contains(
                  "[Witness names and signatures]"),
            "cycle12 commitment en LTR + placeholders");

        check(Throws(() => WordLane.PlanCommitment(JObject.Parse(
                "{\"person\":\"احمد\"}"))),
            "cycle12 commitment with no تعهدات refused");
        check(Throws(() => WordLane.PlanCommitment(JObject.Parse(
                "{\"commitments\":[],\"person\":\"احمد\"}"))),
            "cycle12 commitment empty تعهدات refused");
        check(Throws(() => WordLane.PlanCommitment(JObject.Parse(
                "{\"commitments\":[\"حاضر می‌شوم\"]," +
                "\"date\":\"1404/10/10\"," +
                "\"validUntil\":\"1404/10/01\"}"))),
            "cycle12 commitment ختم اعتبار before نامه refused");
        check(Throws(() => WordLane.PlanCommitment(JObject.Parse(
                "{\"commitments\":[\"حاضر می‌شوم\"]," +
                "\"phone\":\"123\"}"))),
            "cycle12 commitment fake phone refused");
        check(Throws(() => WordLane.PlanCommitment(JObject.Parse(
                "{\"commitments\":[\"حاضر می‌شوم\"]," +
                "\"penalty\":\"جریمه\"}"))),
            "cycle12 commitment unknown key refused");
        // User-stated consequence lands verbatim; same-day
        // validity is legal.
        var commitCons = WordLane.PlanCommitment(JObject.Parse(
            "{\"commitments\":[\"حاضر می‌شوم\"]," +
            "\"consequence\":\"به ولی‌ام اطلاع داده شود.\"," +
            "\"date\":\"1404/10/01\",\"validUntil\":\"1404/10/01\"}"));
        check(commitCons.JoinedText.Contains(
                  "در صورت تخلف: به ولی‌ام اطلاع داده شود.") &&
              commitCons.JoinedText.Contains(
                  "مدت اعتبار تعهد تا: 1404/10/01"),
            "cycle12 commitment user consequence + same-day passes");

        string commitPreview = WordLane.PreviewText(
            "document.template_commitment", JObject.Parse(
            "{\"commitments\":[\"حاضر می‌شوم\"]}"));
        check(commitPreview.Contains(
                  "commitment letter (تعهدنامه)") &&
              commitPreview.Contains("[نام تعهددهنده]"),
            "cycle12 commitment preview names kind + placeholders");

        // --- routing: Dari / English / Pashto phrases ---
        var packs = new List<SkillPack>
        {
            new SkillPack { Id = "word-document",
                Host = SkillHost.Word, Version = "1.4" },
            new SkillPack { Id = "cover-letter",
                Host = SkillHost.Word, Version = "1.0" },
            new SkillPack { Id = "job-application",
                Host = SkillHost.Word, Version = "1.0" },
            new SkillPack { Id = "powerpoint-deck",
                Host = SkillHost.PowerPoint, Version = "1.4" }
        };
        foreach (string phrase in new[]
            { "عریضه استخدام برای بست معلم بنویس",
              "درخواست بست معلم بنویس",
              "د دندې غوښتنلیک جوړ کړه",
              "write a job application petition" })
        {
            var routed = SkillSelector.Select(
                packs, SkillHost.Word, phrase);
            check(routed.Count > 0 &&
                  routed[0].Id == "job-application",
                "cycle12 routes job-application: " + phrase);
        }
        foreach (string phrase in new[]
            { "درخواست وظیفه بنویس",
              "نامه درخواست کار برای این وظیفه بنویس",
              "write a cover letter for this job" })
        {
            var routed = SkillSelector.Select(
                packs, SkillHost.Word, phrase);
            check(routed.Count > 0 && routed[0].Id == "cover-letter",
                "cycle12 routes cover-letter: " + phrase);
        }
        foreach (string phrase in new[]
            { "تعهدنامه برای شاگرد بنویس",
              "ژمنلیک جوړ کړه",
              "commitment letter for the student" })
        {
            var routed = SkillSelector.Select(
                packs, SkillHost.Word, phrase);
            check(routed.Count > 0 && routed[0].Id == "word-document",
                "cycle12 routes word-document: " + phrase);
        }
        // Plain عریضه still routes as a petition, not a job.
        var petition = SkillSelector.Select(
            packs, SkillHost.Word, "عریضه به ولسوالی بنویس");
        check(petition.Count > 0 &&
              petition[0].Id == "word-document",
            "cycle12 plain عریضه still word-document");
        check(DariLexicon.NormalizeHeading("درخواست وظیفه") ==
                  "درخواست وظیفه" &&
              DariLexicon.NormalizeHeading("عریضه استخدام") ==
                  "درخواست وظیفه" &&
              DariLexicon.NormalizeHeading("تعهدنامه") ==
                  "تعهدنامه" &&
              DariLexicon.NormalizeHeading("ژمنلیک") == "تعهدنامه",
            "cycle12 lexicon درخواست وظیفه/تعهدنامه canonical");

        // --- schema: conflicting compiler inputs ---
        string error;
        foreach (var pair in new[]
            {
                new[] { "{\"name\":\"report\",\"sections\":[" +
                        "{\"heading\":\"h\",\"body\":\"b\"}]," +
                        "\"title\":\"t\"}",
                    "schema:conflicting_key:name" },
                new[] { "{\"name\":\"briefing\",\"startIndex\":1," +
                        "\"slides\":[{\"title\":\"t\"}]}",
                    "schema:conflicting_key:name" },
                new[] { "{\"title\":\"t\",\"sections\":[" +
                        "{\"heading\":\"h\",\"body\":\"b\"}]," +
                        "\"paragraphs\":[{\"text\":\"x\"," +
                        "\"role\":\"body\"}]}",
                    "schema:conflicting_key:sections" },
                new[] { "{\"title\":\"t\",\"paragraphs\":[" +
                        "{\"text\":\"x\",\"role\":\"body\"}]}",
                    "schema:conflicting_key:title" },
                new[] { "{\"title\":\"t\",\"startIndex\":1," +
                        "\"slides\":[{\"title\":\"s\"}]}",
                    "schema:conflicting_key:title" },
                new[] { "{\"startIndex\":1,\"slides\":[" +
                        "{\"title\":\"s\"}],\"sections\":[" +
                        "{\"heading\":\"h\",\"body\":\"b\"}]}",
                    "schema:conflicting_key:sections" },
                new[] { "{\"startIndex\":1,\"slides\":[" +
                        "{\"title\":\"s\"}],\"paragraphs\":[" +
                        "{\"text\":\"x\",\"role\":\"body\"}]}",
                    "schema:conflicting_key:paragraphs" },
                new[] { "{\"startIndex\":1,\"rtl\":true," +
                        "\"slides\":[{\"title\":\"s\"}]}",
                    "schema:conflicting_key:rtl" },
                new[] { "{\"title\":\"t\",\"startIndex\":1," +
                        "\"sections\":[{\"heading\":\"h\"," +
                        "\"body\":\"b\"}]}",
                    "schema:conflicting_key:startIndex" },
                new[] { "{\"sheet\":\"S\",\"paragraphs\":[" +
                        "{\"text\":\"x\",\"role\":\"body\"}]}",
                    "schema:conflicting_key:sheet" },
            })
        {
            check(!ToolSchemas.ValidateArguments(
                    ToolNames.GetOfficeTemplate, pair[0], out error) &&
                  error == pair[1],
                "cycle12 conflicting keys refused " + pair[1]);
        }
        // Null means absent: canned name + null content and
        // title + null paragraphs stay legal, as do the
        // documented compiler shapes.
        foreach (string args in new[]
            { "{\"name\":\"report\",\"sections\":null}",
              "{\"name\":\"briefing\",\"title\":\"t\"," +
                  "\"startIndex\":1}",
              "{\"title\":\"t\",\"sections\":[{\"heading\":\"h\"," +
                  "\"body\":\"b\"}],\"rtl\":true}",
              "{\"paragraphs\":[{\"text\":\"x\"," +
                  "\"role\":\"body\"}],\"rtl\":false}",
              "{\"startIndex\":1,\"slides\":[{\"title\":\"s\"}]}" })
        {
            check(ToolSchemas.ValidateArguments(
                    ToolNames.GetOfficeTemplate, args, out error),
                "cycle12 legal template shape passes " + args);
        }

        // --- schema: rtl/startIndex shapes compiler throws on ---
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"title\":\"t\",\"rtl\":\"true\",\"sections\":[" +
                "{\"heading\":\"h\",\"body\":\"b\"}]}", out error) &&
              error == "schema:wrong_type:rtl",
            "cycle12 rtl true-string refused");
        // rtl:"yes" is canonicalized to a real boolean before
        // validation in the live path; mirror that order here.
        var rtlYes = JObject.Parse(
            "{\"title\":\"t\",\"rtl\":\"yes\",\"sections\":[" +
            "{\"heading\":\"h\",\"body\":\"b\"}]}");
        ToolSchemas.CanonicalizeArguments(
            ToolNames.GetOfficeTemplate, rtlYes);
        check(ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                rtlYes.ToString(Newtonsoft.Json.Formatting.None),
                out error),
            "cycle12 rtl yes-shape canonicalizes, passes");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":2.0,\"slides\":[{\"title\":\"s\"}]}",
                out error) &&
              error == "schema:wrong_type:startIndex",
            "cycle12 startIndex float refused");
        check(ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":\"۲\",\"slides\":[{\"title\":\"s\"}]}",
                out error),
            "cycle12 startIndex Dari digit string passes");

        // --- schema: deck compiled-step cap ---
        var manySlides = new JArray();
        for (int i = 0; i < 241; i++)
            manySlides.Add(new JObject { ["title"] = "t" });
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                new JObject { ["startIndex"] = 1,
                    ["slides"] = manySlides }.ToString(),
                out error) &&
              error == "schema:out_of_range:slides",
            "cycle12 deck past compiled-step cap refused");
        manySlides.RemoveAt(0);
        check(ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                new JObject { ["startIndex"] = 1,
                    ["slides"] = manySlides }.ToString(),
                out error),
            "cycle12 deck at compiled-step cap passes");
        // Visible notes add a step each: 121 slides all noted
        // compile 242 steps; whitespace notes add none.
        var notedSlides = new JArray();
        for (int i = 0; i < 121; i++)
            notedSlides.Add(new JObject
                { ["title"] = "t", ["notes"] = "n" });
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                new JObject { ["startIndex"] = 1,
                    ["slides"] = notedSlides }.ToString(),
                out error) &&
              error == "schema:out_of_range:slides",
            "cycle12 noted deck past compiled-step cap refused");
        notedSlides.RemoveAt(0);
        check(ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                new JObject { ["startIndex"] = 1,
                    ["slides"] = notedSlides }.ToString(),
                out error),
            "cycle12 noted deck at compiled-step cap passes");
        var blankNotes = new JArray();
        for (int i = 0; i < 240; i++)
            blankNotes.Add(new JObject
                { ["title"] = "t", ["notes"] = "  " });
        check(ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                new JObject { ["startIndex"] = 1,
                    ["slides"] = blankNotes }.ToString(),
                out error),
            "cycle12 whitespace notes add no compiled step");

        // --- source contracts: every wiring surface names both ids ---
        string root = RepoRoot();
        check(root != null, "cycle12 repo root found");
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
            check(text.Contains(
                      "document.template_job_application") &&
                  text.Contains("document.template_commitment"),
                "cycle12 wired in " + relative);
        }
        check(Read(root, "skills/cover-letter/SKILL.md")
                .Contains("document.template_job_application") &&
              Read(root, "skills/job-application/SKILL.md")
                .Contains("document.template_job_application"),
            "cycle12 cover/job skills name typed capability");
        check(Read(root,
                "skills/official-letter-advanced/SKILL.md")
                .Contains("document.template_commitment"),
            "cycle12 official-letter skill names commitment");
        string gateway = Read(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(gateway.Contains(
                  "document.template_job_application") &&
              gateway.Contains("document.template_commitment"),
            "cycle12 gateway playbook routes job/commitment");
        check(Read(root,
                "src/OMNIX.Core/Agent/Playbooks/PowerPoint.md")
                .Contains("≤240"),
            "cycle12 PowerPoint playbook names deck step cap");
    }
}
