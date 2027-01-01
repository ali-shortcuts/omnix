using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Cycle10 Word/PowerPoint lane: درخواست رخصتی
// (document.template_leave) and دعوت‌نامه
// (document.template_invitation) typed templates beyond cycle9
// عریضه/معرفی‌نامه, Dari/English/Pashto routing, and PowerPoint
// schema alias equivalence (every position/slide/notes respelling
// bounded pre-canonicalize) plus deck-compiler input bounds
// (slides need startIndex, visible title/body, field caps, and
// startIndex+slides must stay inside the 10000 slide cap).
internal static class Cycle10WordPptTests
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
            { "document.template_leave",
              "document.template_invitation" })
        {
            check(WordLane.IsLaneCapability(id) &&
                  WordLane.IsLaneCapability(id.ToUpperInvariant()),
                "cycle10 word whitelisted " + id);
            check(WordLane.JournalReversible(id),
                "cycle10 word journal-reversible " + id);
        }

        // --- درخواست رخصتی, fa RTL, دلیل from the user only ---
        var leave = WordLane.PlanLeave(JObject.Parse(
            "{\"language\":\"fa\",\"organization\":\"لیسه استقلال\"," +
            "\"to\":\"مقام محترم آمریت لیسه\",\"employee\":\"احمد احمدی\"," +
            "\"role\":\"معلم ریاضی\",\"leaveType\":\"مریضی\"," +
            "\"startDate\":\"1404/10/01\",\"endDate\":\"1404/10/03\"," +
            "\"days\":\"۳\",\"reason\":\"به علت مریضی نیاز به استراحت دارم.\"," +
            "\"substitute\":\"استاد محمد عمر\",\"phone\":\"0700123456\"," +
            "\"date\":\"1404/09/30\"}"));
        check(leave.Persian &&
              leave.CapabilityId == "document.template_leave",
            "cycle10 leave fa RTL plan");
        check(leave.Paragraphs[0].Text == "لیسه استقلال" &&
              leave.JoinedText.Contains("درخواست رخصتی") &&
              leave.JoinedText.Contains("نام: احمد احمدی") &&
              leave.JoinedText.Contains("وظیفه: معلم ریاضی") &&
              leave.JoinedText.Contains("نوع رخصتی: مریضی") &&
              leave.JoinedText.Contains(
                  "از تاریخ: 1404/10/01 تا تاریخ: 1404/10/03") &&
              leave.JoinedText.Contains("مدت رخصتی: ۳ روز") &&
              leave.JoinedText.Contains("نیاز به استراحت") &&
              leave.JoinedText.Contains("استاد محمد عمر"),
            "cycle10 leave structure + user text verbatim");
        check(leave.Placeholders.Contains("[منظوری و امضا]") &&
              leave.Placeholders.Contains("[امضا]") &&
              !leave.Placeholders.Contains("[نام کارمند]") &&
              !leave.Placeholders.Contains("[نوع رخصتی]") &&
              !leave.Placeholders.Contains("[تاریخ شروع رخصتی]"),
            "cycle10 leave placeholders, منظوری left for مقام");

        // Working-day مدت inside a longer calendar span is legal;
        // the inclusive span is never derived as the مدت.
        var workingDays = WordLane.PlanLeave(JObject.Parse(
            "{\"reason\":\"کار شخصی\",\"startDate\":\"1404/10/01\"," +
            "\"endDate\":\"1404/10/10\",\"days\":7}"));
        check(workingDays.JoinedText.Contains("مدت رخصتی: ۷ روز"),
            "cycle10 leave working days inside span passes");
        var noDays = WordLane.PlanLeave(JObject.Parse(
            "{\"reason\":\"کار شخصی\",\"startDate\":\"1404/10/01\"," +
            "\"endDate\":\"1404/10/10\"}"));
        check(!noDays.JoinedText.Contains("مدت رخصتی:"),
            "cycle10 leave مدت never derived from dates");

        var leaveEn = WordLane.PlanTemplate(
            "document.template_leave", JObject.Parse(
            "{\"language\":\"en\",\"employee\":\"Fatima Rahimi\"," +
            "\"reason\":\"Family matter.\",\"days\":2}"));
        check(!leaveEn.Persian &&
              leaveEn.JoinedText.Contains("Leave Request") &&
              leaveEn.JoinedText.Contains("Fatima Rahimi") &&
              leaveEn.JoinedText.Contains("[Leave type]") &&
              leaveEn.JoinedText.Contains("[Approval and signature]"),
            "cycle10 leave en LTR + placeholders");

        check(Throws(() => WordLane.PlanLeave(JObject.Parse(
                "{\"employee\":\"احمد\"}"))),
            "cycle10 leave with no دلیل refused");
        check(Throws(() => WordLane.PlanLeave(JObject.Parse(
                "{\"reason\":\"دلیل\",\"startDate\":\"1404/10/10\"," +
                "\"endDate\":\"1404/10/01\"}"))),
            "cycle10 leave endDate before startDate refused");
        check(Throws(() => WordLane.PlanLeave(JObject.Parse(
                "{\"reason\":\"دلیل\",\"startDate\":\"1404/10/01\"," +
                "\"endDate\":\"1404/10/03\",\"days\":5}"))),
            "cycle10 leave مدت longer than span refused");
        check(Throws(() => WordLane.PlanLeave(JObject.Parse(
                "{\"reason\":\"دلیل\",\"days\":0}"))),
            "cycle10 leave zero days refused");
        check(Throws(() => WordLane.PlanLeave(JObject.Parse(
                "{\"reason\":\"دلیل\",\"days\":\"یک هفته\"}"))),
            "cycle10 leave free-text days refused");
        check(Throws(() => WordLane.PlanLeave(JObject.Parse(
                "{\"reason\":\"دلیل\",\"subject\":\"موضوع\"}"))),
            "cycle10 leave unknown key refused (subject fixed)");
        check(Throws(() => WordLane.PlanLeave(JObject.Parse(
                "{\"reason\":\"دلیل\",\"phone\":\"123\"}"))),
            "cycle10 leave fake phone refused");

        string leavePreview = WordLane.PreviewText(
            "document.template_leave", JObject.Parse(
            "{\"reason\":\"دلیل رخصتی\"}"));
        check(leavePreview.Contains("leave request (درخواست رخصتی)") &&
              leavePreview.Contains("[منظوری و امضا]"),
            "cycle10 leave preview names kind + placeholders");

        // --- دعوت‌نامه, fa RTL, محفل from the user only ---
        var invite = WordLane.PlanInvitation(JObject.Parse(
            "{\"language\":\"fa\",\"host\":\"ریاست معارف شهر کابل\"," +
            "\"guest\":\"محترم استاد احمد احمدی\"," +
            "\"event\":\"محفل افتتاحیه مکتب جدید\"," +
            "\"date\":\"1404/11/01\",\"time\":\"09:00\"," +
            "\"venue\":\"تالار ریاست معارف\",\"rsvpBy\":\"1404/10/28\"," +
            "\"phone\":\"0700123456\",\"from\":\"محمد عمر — رئیس معارف\"}"));
        check(invite.Persian &&
              invite.CapabilityId ==
                  "document.template_invitation",
            "cycle10 invitation fa RTL plan");
        check(invite.Paragraphs[0].Text == "ریاست معارف شهر کابل" &&
              invite.JoinedText.Contains("دعوت‌نامه") &&
              invite.JoinedText.Contains(
                  "به: محترم استاد احمد احمدی") &&
              invite.JoinedText.Contains(
                  "محفل: محفل افتتاحیه مکتب جدید") &&
              invite.JoinedText.Contains(
                  "تاریخ: 1404/11/01، ساعت: 09:00") &&
              invite.JoinedText.Contains("مکان: تالار ریاست معارف") &&
              invite.JoinedText.Contains("الی 1404/10/28") &&
              invite.JoinedText.Contains("0700123456"),
            "cycle10 invitation structure + event verbatim");
        check(invite.Placeholders.Contains("[امضا و مهر]") &&
              !invite.Placeholders.Contains("[نام مهمان]") &&
              !invite.Placeholders.Contains("[تاریخ محفل]") &&
              !invite.Placeholders.Contains(
                  "[شماره تماس برای تأیید حضور]"),
            "cycle10 invitation placeholders listed exactly");

        var inviteEn = WordLane.PlanTemplate(
            "document.template_invitation", JObject.Parse(
            "{\"language\":\"en\",\"event\":\"School opening\"}"));
        check(!inviteEn.Persian &&
              inviteEn.JoinedText.Contains("Invitation") &&
              inviteEn.JoinedText.Contains("[Guest name]") &&
              inviteEn.JoinedText.Contains("[Event date]") &&
              inviteEn.JoinedText.Contains("[Venue]") &&
              inviteEn.JoinedText.Contains("[RSVP contact]"),
            "cycle10 invitation en LTR + placeholders");

        check(Throws(() => WordLane.PlanInvitation(JObject.Parse(
                "{\"guest\":\"احمد\"}"))),
            "cycle10 invitation with no محفل refused");
        check(Throws(() => WordLane.PlanInvitation(JObject.Parse(
                "{\"event\":\"محفل\",\"date\":\"1404/11/01\"," +
                "\"rsvpBy\":\"1404/11/05\"}"))),
            "cycle10 invitation RSVP after event refused");
        check(Throws(() => WordLane.PlanInvitation(JObject.Parse(
                "{\"event\":\"محفل\",\"time\":\"25:99\"}"))),
            "cycle10 invitation impossible time refused");
        check(Throws(() => WordLane.PlanInvitation(JObject.Parse(
                "{\"event\":\"محفل\",\"phone\":\"123\"}"))),
            "cycle10 invitation fake phone refused");
        check(Throws(() => WordLane.PlanInvitation(JObject.Parse(
                "{\"event\":\"محفل\",\"attachments\":[\"x\"]}"))),
            "cycle10 invitation unknown key refused");

        string invitePreview = WordLane.PreviewText(
            "document.template_invitation", JObject.Parse(
            "{\"event\":\"محفل افتتاحیه\"}"));
        check(invitePreview.Contains("invitation (دعوت‌نامه)") &&
              invitePreview.Contains("[نام مهمان]"),
            "cycle10 invitation preview names kind + placeholders");

        // --- routing: Dari / English / Pashto phrases ---
        var packs = new List<SkillPack>
        {
            new SkillPack { Id = "word-document",
                Host = SkillHost.Word, Version = "1.4" },
            new SkillPack { Id = "invitation-letter",
                Host = SkillHost.Word, Version = "1.0" },
            new SkillPack { Id = "powerpoint-deck",
                Host = SkillHost.PowerPoint, Version = "1.4" }
        };
        foreach (string phrase in new[]
            { "درخواست رخصتی بنویس",
              "فورم رخصتی مریضی را بساز",
              "د رخصتۍ غوښتنلیک جوړ کړه",
              "write a leave request for Ahmad" })
        {
            var routed = SkillSelector.Select(
                packs, SkillHost.Word, phrase);
            check(routed.Count > 0 && routed[0].Id == "word-document",
                "cycle10 routes word-document: " + phrase);
        }
        foreach (string phrase in new[]
            { "دعوت‌نامه محفل افتتاحیه بنویس",
              "کارت دعوت برای محفل بساز",
              "بلنلیک جوړ کړه",
              "invitation letter for the opening" })
        {
            var routed = SkillSelector.Select(
                packs, SkillHost.Word, phrase);
            check(routed.Count > 0 &&
                  routed[0].Id == "invitation-letter",
                "cycle10 routes invitation-letter: " + phrase);
        }
        check(DariLexicon.NormalizeHeading("درخواست رخصتی") ==
                  "درخواست رخصتی" &&
              DariLexicon.NormalizeHeading("دعوت‌نامه") ==
                  "دعوت‌نامه" &&
              DariLexicon.NormalizeHeading("بلنلیک") ==
                  "دعوت‌نامه",
            "cycle10 lexicon رخصتی/دعوت‌نامه canonical");

        // --- PowerPoint schema: alias equivalence ---
        string error;
        foreach (string args in new[]
            { "{\"insertAt\":0,\"title\":\"عنوان\"}",
              "{\"atIndex\":10001,\"title\":\"عنوان\"}",
              "{\"slide_number\":-1,\"title\":\"عنوان\"}",
              "{\"slideNumber\":0,\"title\":\"عنوان\"}" })
        {
            check(!ToolSchemas.ValidateArguments(
                    ToolNames.InsertSlide, args, out error) &&
                  error == "schema:out_of_range:index",
                "cycle10 insert_slide alias bound refused " + args);
        }
        check(ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"insertAt\":3,\"title\":\"عنوان\"}", out error),
            "cycle10 insert_slide insertAt in range passes");
        check(ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"heading\":\"عنوان\"}", out error),
            "cycle10 insert_slide heading alias is the title");
        check(ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"slideBody\":\"متن اسلاید\"}", out error),
            "cycle10 insert_slide slideBody alias is the body");
        check(!ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"heading\":\"" + new string('x', 501) + "\"}",
                out error) && error == "schema:too_long:title",
            "cycle10 insert_slide heading past cap refused");
        check(!ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"content\":\"" + new string('x', 20001) + "\"}",
                out error) && error == "schema:too_long:body",
            "cycle10 insert_slide content past cap refused");
        var slideNumberArgs = JObject.Parse(
            "{\"slideNumber\":4,\"title\":\"عنوان\"}");
        check(ToolSchemas.CanonicalizeArguments(
                  ToolNames.InsertSlide, slideNumberArgs) &&
              slideNumberArgs["index"] != null &&
              (int)slideNumberArgs["index"] == 4 &&
              slideNumberArgs["slideNumber"] == null,
            "cycle10 insert_slide slideNumber lands on index");

        check(!ToolSchemas.ValidateArguments(
                ToolNames.AddSpeakerNotes,
                "{\"slideNumber\":0,\"notes\":\"یادداشت\"}",
                out error) &&
              error == "schema:out_of_range:slide",
            "cycle10 notes slideNumber 0 refused");
        check(ToolSchemas.ValidateArguments(
                ToolNames.AddSpeakerNotes,
                "{\"slideNumber\":2,\"speakerNotes\":\"یادداشت\"}",
                out error),
            "cycle10 notes aliases satisfy required props");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.AddSpeakerNotes,
                "{\"slide\":2,\"speaker_notes\":\"‌\"}",
                out error) &&
              error == "schema:empty_required:notes",
            "cycle10 notes invisible alias notes refused");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.CaptureSlideAsImage,
                "{\"slide_number\":0}", out error) &&
              error == "schema:out_of_range:slide",
            "cycle10 capture slide_number 0 refused");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"slideNumber\":0,\"part\":\"notes\"}",
                out error) &&
              error == "schema:out_of_range:slide",
            "cycle10 section slideNumber 0 refused");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.ReadDocumentSection,
                "{\"slideIndex\":10001}", out error) &&
              error == "schema:out_of_range:slide",
            "cycle10 section slideIndex past cap refused");

        // --- PowerPoint schema: deck compiler inputs ---
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"start_slide\":0,\"slides\":[{\"title\":\"t\"}]}",
                out error) &&
              error == "schema:out_of_range:startIndex",
            "cycle10 deck start_slide alias bound refused");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"slides\":[{\"title\":\"t\"}]}", out error) &&
              error == "schema:missing_required:startIndex",
            "cycle10 deck slides without startIndex refused");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":1,\"slides\":[]}", out error) &&
              error == "schema:empty_required:slides",
            "cycle10 deck empty slides refused");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":9997,\"slides\":[{\"title\":\"a\"}," +
                "{\"title\":\"b\"},{\"title\":\"c\"}," +
                "{\"title\":\"d\"},{\"title\":\"e\"}]}",
                out error) &&
              error == "schema:out_of_range:startIndex",
            "cycle10 deck ending past slide 10000 refused");
        check(ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":9997,\"slides\":[{\"title\":\"a\"}," +
                "{\"body\":\"b\"},{\"title\":\"c\"}," +
                "{\"title\":\"d\"}]}", out error),
            "cycle10 deck ending at slide 10000 passes");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":1,\"slides\":[{}]}", out error) &&
              error == "schema:empty_required:slides",
            "cycle10 deck blank slide refused");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":1,\"slides\":[{\"title\":\"‌\"}]}",
                out error) &&
              error == "schema:empty_required:slides",
            "cycle10 deck invisible-title slide refused");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":1,\"slides\":[{\"title\":\"" +
                new string('x', 501) + "\"}]}", out error) &&
              error == "schema:too_long:slides",
            "cycle10 deck slide title past cap refused");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":1,\"slides\":[{\"body\":\"" +
                new string('x', 10001) + "\"}]}", out error) &&
              error == "schema:too_long:slides",
            "cycle10 deck slide body past compiler cap refused");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":1,\"slides\":[{\"title\":\"t\"," +
                "\"notes\":\"" + new string('x', 20001) +
                "\"}]}", out error) &&
              error == "schema:too_long:slides",
            "cycle10 deck slide notes past cap refused");

        check(!ToolSchemas.ValidateArguments(ToolNames.InsertSlide,
                "{\"slide\":3,\"position\":2,\"title\":\"عنوان\"}",
                out error) &&
              error == "schema:conflicting_alias:index",
            "cycle10 insert_slide two positions refused, not guessed");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":1,\"slides\":[{\"title\":2024}]}",
                out error) &&
              error == "schema:wrong_type:slides",
            "cycle10 deck numeric slide title refused by schema");
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":1,\"slides\":[{\"title\":\"a\"," +
                "\"Title\":\"b\"}]}", out error) &&
              error == "schema:duplicate_key",
            "cycle10 deck case-duplicate slide key refused");

        // --- source contracts: every wiring surface names both ids ---
        string root = RepoRoot();
        check(root != null, "cycle10 repo root found");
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
            check(text.Contains("document.template_leave") &&
                  text.Contains("document.template_invitation"),
                "cycle10 wired in " + relative);
        }
        check(Read(root, "skills/invitation-letter/SKILL.md")
                .Contains("document.template_invitation"),
            "cycle10 invitation skill names typed capability");
        check(Read(root, "skills/official-letter-advanced/SKILL.md")
                .Contains("document.template_leave"),
            "cycle10 official-letter skill names leave template");
        string gateway = Read(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(gateway.Contains("document.template_leave") &&
              gateway.Contains("document.template_invitation"),
            "cycle10 gateway playbook routes leave/invitation");
        check(Read(root,
                "src/OMNIX.Core/Agent/Playbooks/PowerPoint.md")
                .Contains("insertAt"),
            "cycle10 PowerPoint playbook names position aliases");
    }
}
