using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Cycle11 Word/PowerPoint lane: اطلاعیه/اعلان
// (document.template_notice) and استعفانامه
// (document.template_resignation) typed templates beyond cycle10
// درخواست رخصتی/دعوت‌نامه, Dari/English/Pashto routing, and
// compiler-input schema bounds: deck slides refuse non-object
// items and unknown fields, and the Word sections/paragraphs
// compiler inputs are schema-judged like slides already were
// (non-empty, object items, known keys only, visible text,
// field caps, role enum, compiled-step count cap).
internal static class Cycle11WordPptTests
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
            { "document.template_notice",
              "document.template_resignation" })
        {
            check(WordLane.IsLaneCapability(id) &&
                  WordLane.IsLaneCapability(id.ToUpperInvariant()),
                "cycle11 word whitelisted " + id);
            check(WordLane.JournalReversible(id),
                "cycle11 word journal-reversible " + id);
        }

        // --- اطلاعیه, fa RTL, عنوان/متن from the user only ---
        var notice = WordLane.PlanNotice(JObject.Parse(
            "{\"language\":\"fa\",\"organization\":\"لیسه استقلال\"," +
            "\"noticeNumber\":\"۱۲\",\"date\":\"1404/10/01\"," +
            "\"title\":\"تعطیلی مکتب\",\"audience\":\"تمام شاگردان و استادان\"," +
            "\"body\":\"به اطلاع رسانیده می‌شود که مکتب فردا تعطیل است.\"," +
            "\"effectiveDate\":\"1404/10/02\",\"deadline\":\"1404/10/05\"," +
            "\"phone\":\"0700123456\",\"from\":\"آمریت لیسه\"}"));
        check(notice.Persian &&
              notice.CapabilityId == "document.template_notice",
            "cycle11 notice fa RTL plan");
        check(notice.Paragraphs[0].Text == "لیسه استقلال" &&
              notice.JoinedText.Contains("اطلاعیه") &&
              notice.JoinedText.Contains("نمبر اطلاعیه: ۱۲") &&
              notice.JoinedText.Contains("تاریخ نشر: 1404/10/01") &&
              notice.JoinedText.Contains("عنوان: تعطیلی مکتب") &&
              notice.JoinedText.Contains(
                  "مخاطبین: تمام شاگردان و استادان") &&
              notice.JoinedText.Contains("مکتب فردا تعطیل است") &&
              notice.JoinedText.Contains("تاریخ تطبیق: 1404/10/02") &&
              notice.JoinedText.Contains(
                  "مهلت / ختم اعتبار: 1404/10/05") &&
              notice.JoinedText.Contains("آمریت لیسه"),
            "cycle11 notice structure + user text verbatim");
        check(notice.Placeholders.Contains("[امضا و مهر]") &&
              !notice.Placeholders.Contains("[نمبر اطلاعیه]") &&
              !notice.Placeholders.Contains("[مخاطبین]") &&
              !notice.Placeholders.Contains("[شماره تماس]"),
            "cycle11 notice placeholders, امضا و مهر left");

        var noticeEn = WordLane.PlanTemplate(
            "document.template_notice", JObject.Parse(
            "{\"language\":\"en\",\"title\":\"Office closed\"," +
            "\"body\":\"The office is closed on Friday.\"}"));
        check(!noticeEn.Persian &&
              noticeEn.JoinedText.Contains("Notice") &&
              noticeEn.JoinedText.Contains("Office closed") &&
              noticeEn.JoinedText.Contains("[Notice number]") &&
              noticeEn.JoinedText.Contains("[Audience]") &&
              noticeEn.JoinedText.Contains(
                  "[Deadline or expiry date]") &&
              noticeEn.JoinedText.Contains("[Phone]"),
            "cycle11 notice en LTR + placeholders");

        check(Throws(() => WordLane.PlanNotice(JObject.Parse(
                "{\"body\":\"متن\"}"))),
            "cycle11 notice with no عنوان refused");
        check(Throws(() => WordLane.PlanNotice(JObject.Parse(
                "{\"title\":\"تعطیلی\"}"))),
            "cycle11 notice with no متن refused");
        check(Throws(() => WordLane.PlanNotice(JObject.Parse(
                "{\"title\":\"تعطیلی\",\"body\":\"متن\"," +
                "\"date\":\"1404/10/10\",\"deadline\":\"1404/10/01\"}"))),
            "cycle11 notice مهلت before نشر refused");
        check(Throws(() => WordLane.PlanNotice(JObject.Parse(
                "{\"title\":\"تعطیلی\",\"body\":\"متن\"," +
                "\"date\":\"1404/10/10\"," +
                "\"effectiveDate\":\"1404/10/01\"}"))),
            "cycle11 notice تطبیق before نشر refused");
        check(Throws(() => WordLane.PlanNotice(JObject.Parse(
                "{\"title\":\"تعطیلی\",\"body\":\"متن\"," +
                "\"date\":\"1404/10/01\"," +
                "\"effectiveDate\":\"1404/10/10\"," +
                "\"deadline\":\"1404/10/05\"}"))),
            "cycle11 notice مهلت before تطبیق refused");
        check(Throws(() => WordLane.PlanNotice(JObject.Parse(
                "{\"title\":\"تعطیلی\",\"body\":\"متن\"," +
                "\"phone\":\"123\"}"))),
            "cycle11 notice fake phone refused");
        check(Throws(() => WordLane.PlanNotice(JObject.Parse(
                "{\"title\":\"تعطیلی\",\"body\":\"متن\"," +
                "\"venue\":\"حیاط\"}"))),
            "cycle11 notice unknown key refused");
        // Same-day مهلت/تطبیق is legal (span zero, not negative).
        var sameDay = WordLane.PlanNotice(JObject.Parse(
            "{\"title\":\"جلسه\",\"body\":\"جلسه امروز برگزار می‌شود.\"," +
            "\"date\":\"1404/10/01\",\"effectiveDate\":\"1404/10/01\"," +
            "\"deadline\":\"1404/10/01\"}"));
        check(sameDay.JoinedText.Contains("مهلت / ختم اعتبار: 1404/10/01"),
            "cycle11 notice same-day مهلت passes");

        string noticePreview = WordLane.PreviewText(
            "document.template_notice", JObject.Parse(
            "{\"title\":\"تعطیلی\",\"body\":\"متن اطلاعیه\"}"));
        check(noticePreview.Contains("official notice (اطلاعیه)") &&
              noticePreview.Contains("[نمبر اطلاعیه]"),
            "cycle11 notice preview names kind + placeholders");

        // --- استعفانامه, fa RTL, دلیل from the user only ---
        var resign = WordLane.PlanResignation(JObject.Parse(
            "{\"language\":\"fa\",\"organization\":\"لیسه استقلال\"," +
            "\"to\":\"مقام محترم آمریت لیسه\",\"employee\":\"احمد احمدی\"," +
            "\"role\":\"معلم ریاضی\"," +
            "\"reason\":\"به علت مشکلات خانوادگی از وظیفه استعفا می‌دهم.\"," +
            "\"body\":\"از همکاری اداره سپاسگزارم.\"," +
            "\"date\":\"1404/10/01\",\"effectiveDate\":\"1404/10/15\"," +
            "\"handover\":\"اسناد صنف به استاد محمد عمر تسلیم می‌شود.\"," +
            "\"phone\":\"0700123456\"}"));
        check(resign.Persian &&
              resign.CapabilityId ==
                  "document.template_resignation",
            "cycle11 resignation fa RTL plan");
        check(resign.Paragraphs[0].Text == "لیسه استقلال" &&
              resign.JoinedText.Contains("استعفانامه") &&
              resign.JoinedText.Contains("نام: احمد احمدی") &&
              resign.JoinedText.Contains("وظیفه: معلم ریاضی") &&
              resign.JoinedText.Contains("مشکلات خانوادگی") &&
              resign.JoinedText.Contains("سپاسگزارم") &&
              resign.JoinedText.Contains(
                  "تاریخ آخرین روز کاری: 1404/10/15") &&
              resign.JoinedText.Contains("تسلیم وظایف و اسناد:"),
            "cycle11 resignation structure + user text verbatim");
        check(resign.Placeholders.Contains("[منظوری و امضا]") &&
              resign.Placeholders.Contains("[امضا]") &&
              !resign.Placeholders.Contains("[نام کارمند]") &&
              !resign.Placeholders.Contains("[وظیفه]") &&
              !resign.Placeholders.Contains(
                  "[تاریخ آخرین روز کاری]"),
            "cycle11 resignation placeholders, منظوری left");

        var resignEn = WordLane.PlanTemplate(
            "document.template_resignation", JObject.Parse(
            "{\"language\":\"en\",\"employee\":\"Fatima Rahimi\"," +
            "\"reason\":\"Family reasons.\"}"));
        check(!resignEn.Persian &&
              resignEn.JoinedText.Contains("Resignation Letter") &&
              resignEn.JoinedText.Contains("Fatima Rahimi") &&
              resignEn.JoinedText.Contains("[Role]") &&
              resignEn.JoinedText.Contains("[Last working day]") &&
              resignEn.JoinedText.Contains(
                  "[Approval and signature]"),
            "cycle11 resignation en LTR + placeholders");

        check(Throws(() => WordLane.PlanResignation(JObject.Parse(
                "{\"employee\":\"احمد\"}"))),
            "cycle11 resignation with no دلیل refused");
        check(Throws(() => WordLane.PlanResignation(JObject.Parse(
                "{\"reason\":\"دلیل\",\"date\":\"1404/10/10\"," +
                "\"effectiveDate\":\"1404/10/01\"}"))),
            "cycle11 resignation last day before نامه refused");
        check(Throws(() => WordLane.PlanResignation(JObject.Parse(
                "{\"reason\":\"دلیل\",\"phone\":\"123\"}"))),
            "cycle11 resignation fake phone refused");
        check(Throws(() => WordLane.PlanResignation(JObject.Parse(
                "{\"reason\":\"دلیل\",\"from\":\"احمد\"}"))),
            "cycle11 resignation unknown key refused");
        // Same-day last working day is legal.
        var sameDayResign = WordLane.PlanResignation(JObject.Parse(
            "{\"reason\":\"دلیل\",\"date\":\"1404/10/01\"," +
            "\"effectiveDate\":\"1404/10/01\"}"));
        check(sameDayResign.JoinedText.Contains(
                "تاریخ آخرین روز کاری: 1404/10/01"),
            "cycle11 resignation same-day last day passes");

        string resignPreview = WordLane.PreviewText(
            "document.template_resignation", JObject.Parse(
            "{\"reason\":\"مشکلات شخصی\"}"));
        check(resignPreview.Contains(
                  "resignation letter (استعفانامه)") &&
              resignPreview.Contains("[نام کارمند]"),
            "cycle11 resignation preview names kind + placeholders");

        // --- routing: Dari / English / Pashto phrases ---
        var packs = new List<SkillPack>
        {
            new SkillPack { Id = "word-document",
                Host = SkillHost.Word, Version = "1.4" },
            new SkillPack { Id = "notice-announcement",
                Host = SkillHost.Word, Version = "1.0" },
            new SkillPack { Id = "powerpoint-deck",
                Host = SkillHost.PowerPoint, Version = "1.4" }
        };
        foreach (string phrase in new[]
            { "اطلاعیه تعطیلی مکتب بنویس",
              "اعلان رسمی برای دفتر بساز",
              "خبرتیا جوړه کړه",
              "write an official notice for the office" })
        {
            var routed = SkillSelector.Select(
                packs, SkillHost.Word, phrase);
            check(routed.Count > 0 &&
                  routed[0].Id == "notice-announcement",
                "cycle11 routes notice-announcement: " + phrase);
        }
        foreach (string phrase in new[]
            { "استعفانامه بنویس",
              "د استعفا لیک جوړ کړه",
              "resignation letter for Ahmad" })
        {
            var routed = SkillSelector.Select(
                packs, SkillHost.Word, phrase);
            check(routed.Count > 0 && routed[0].Id == "word-document",
                "cycle11 routes word-document: " + phrase);
        }
        check(DariLexicon.NormalizeHeading("اطلاعیه") == "اطلاعیه" &&
              DariLexicon.NormalizeHeading("خبرتیا") == "اطلاعیه" &&
              DariLexicon.NormalizeHeading("استعفانامه") ==
                  "استعفانامه" &&
              DariLexicon.NormalizeHeading("د استعفا لیک") ==
                  "استعفانامه",
            "cycle11 lexicon اطلاعیه/استعفانامه canonical");

        // --- PowerPoint schema: deck item shape/keys ---
        string error;
        foreach (string args in new[]
            { "{\"startIndex\":1,\"slides\":[\"عنوان\"]}",
              "{\"startIndex\":1,\"slides\":[42]}",
              "{\"startIndex\":1,\"slides\":[null]}" })
        {
            check(!ToolSchemas.ValidateArguments(
                    ToolNames.GetOfficeTemplate, args, out error) &&
                  error == "schema:wrong_type:slides",
                "cycle11 deck non-object slide refused " + args);
        }
        foreach (string args in new[]
            { "{\"startIndex\":1,\"slides\":[{\"title\":\"t\"," +
                  "\"note\":\"یادداشت\"}]}",
              "{\"startIndex\":1,\"slides\":[{\"title\":\"t\"," +
                  "\"layout\":\"title\"}]}",
              "{\"startIndex\":1,\"slides\":[{\"heading\":\"t\"}]}",
              "{\"startIndex\":1,\"slides\":[{\"title\":\"t\"," +
                  "\"note\":null}]}" })
        {
            check(!ToolSchemas.ValidateArguments(
                    ToolNames.GetOfficeTemplate, args, out error) &&
                  error == "schema:unknown_key:slides",
                "cycle11 deck unknown slide key refused " + args);
        }
        check(ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"startIndex\":1,\"slides\":[{\"title\":\"t\"," +
                "\"body\":\"b\",\"notes\":\"n\"}]}", out error),
            "cycle11 deck known slide keys pass");

        // --- Word schema: sections compiler input ---
        check(ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"title\":\"گزارش\",\"sections\":[{\"heading\":\"مقدمه\"," +
                "\"body\":\"متن گزارش\"}]}", out error),
            "cycle11 sections valid input passes");
        foreach (var pair in new[]
            {
                new[] { "{\"title\":\"گزارش\",\"sections\":[]}",
                    "schema:empty_required:sections" },
                new[] { "{\"sections\":[{\"heading\":\"h\"," +
                        "\"body\":\"b\"}]}",
                    "schema:missing_required:title" },
                new[] { "{\"title\":\"‌\",\"sections\":[{\"heading\":\"h\"," +
                        "\"body\":\"b\"}]}",
                    "schema:missing_required:title" },
                new[] { "{\"title\":\"" + new string('x', 201) +
                        "\",\"sections\":[{\"heading\":\"h\"," +
                        "\"body\":\"b\"}]}",
                    "schema:too_long:title" },
                new[] { "{\"title\":\"t\",\"sections\":[\"x\"]}",
                    "schema:wrong_type:sections" },
                new[] { "{\"title\":\"t\",\"sections\":[{\"heading\":\"h\"," +
                        "\"body\":\"b\",\"extra\":\"x\"}]}",
                    "schema:unknown_key:sections" },
                new[] { "{\"title\":\"t\",\"sections\":[{\"heading\":\"h\"," +
                        "\"Heading\":\"h2\",\"body\":\"b\"}]}",
                    "schema:duplicate_key" },
                new[] { "{\"title\":\"t\",\"sections\":[{\"heading\":2024," +
                        "\"body\":\"b\"}]}",
                    "schema:wrong_type:sections" },
                new[] { "{\"title\":\"t\",\"sections\":[{\"heading\":\"h\"}]}",
                    "schema:empty_required:sections" },
                new[] { "{\"title\":\"t\",\"sections\":[{\"heading\":\"‌\"," +
                        "\"body\":\"b\"}]}",
                    "schema:empty_required:sections" },
                new[] { "{\"title\":\"t\",\"sections\":[{\"heading\":\"h\"," +
                        "\"body\":\"" + new string('x', 4001) + "\"}]}",
                    "schema:too_long:sections" },
            })
        {
            check(!ToolSchemas.ValidateArguments(
                    ToolNames.GetOfficeTemplate, pair[0], out error) &&
                  error == pair[1],
                "cycle11 sections refused " + pair[1]);
        }
        var manySections = new JArray();
        for (int i = 0; i < 120; i++)
            manySections.Add(new JObject
                { ["heading"] = "h", ["body"] = "b" });
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                new JObject { ["title"] = "t",
                    ["sections"] = manySections }.ToString(),
                out error) &&
              error == "schema:out_of_range:sections",
            "cycle11 sections past compiled-step cap refused");
        manySections.RemoveAt(0);
        manySections.RemoveAt(0);
        check(ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                new JObject { ["title"] = "t",
                    ["sections"] = manySections }.ToString(),
                out error),
            "cycle11 sections at compiled-step cap pass");

        // --- Word schema: paragraphs compiler input ---
        check(ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                "{\"paragraphs\":[{\"text\":\"عنوان\",\"role\":\" Title \"}," +
                "{\"text\":\"متن\",\"role\":\"body\"}]}", out error),
            "cycle11 paragraphs valid input passes");
        foreach (var pair in new[]
            {
                new[] { "{\"paragraphs\":[]}",
                    "schema:empty_required:paragraphs" },
                new[] { "{\"paragraphs\":[\"x\"]}",
                    "schema:wrong_type:paragraphs" },
                new[] { "{\"paragraphs\":[{\"text\":\"t\"," +
                        "\"role\":\"body\",\"extra\":\"x\"}]}",
                    "schema:unknown_key:paragraphs" },
                new[] { "{\"paragraphs\":[{\"text\":\"t\"," +
                        "\"Text\":\"t2\",\"role\":\"body\"}]}",
                    "schema:duplicate_key" },
                new[] { "{\"paragraphs\":[{\"text\":2024," +
                        "\"role\":\"body\"}]}",
                    "schema:wrong_type:paragraphs" },
                new[] { "{\"paragraphs\":[{\"role\":\"body\"}]}",
                    "schema:empty_required:paragraphs" },
                new[] { "{\"paragraphs\":[{\"text\":\"‌\"," +
                        "\"role\":\"body\"}]}",
                    "schema:empty_required:paragraphs" },
                new[] { "{\"paragraphs\":[{\"text\":\"" +
                        new string('x', 4001) +
                        "\",\"role\":\"body\"}]}",
                    "schema:too_long:paragraphs" },
                new[] { "{\"paragraphs\":[{\"text\":\"t\"}]}",
                    "schema:bad_enum:paragraphs" },
                new[] { "{\"paragraphs\":[{\"text\":\"t\"," +
                        "\"role\":\"quote\"}]}",
                    "schema:bad_enum:paragraphs" },
            })
        {
            check(!ToolSchemas.ValidateArguments(
                    ToolNames.GetOfficeTemplate, pair[0], out error) &&
                  error == pair[1],
                "cycle11 paragraphs refused " + pair[1]);
        }
        var manyParagraphs = new JArray();
        for (int i = 0; i < 241; i++)
            manyParagraphs.Add(new JObject
                { ["text"] = "t", ["role"] = "body" });
        check(!ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                new JObject { ["paragraphs"] = manyParagraphs }
                    .ToString(),
                out error) &&
              error == "schema:out_of_range:paragraphs",
            "cycle11 paragraphs past compiled-step cap refused");
        manyParagraphs.RemoveAt(0);
        check(ToolSchemas.ValidateArguments(
                ToolNames.GetOfficeTemplate,
                new JObject { ["paragraphs"] = manyParagraphs }
                    .ToString(),
                out error),
            "cycle11 paragraphs at compiled-step cap pass");

        // --- source contracts: every wiring surface names both ids ---
        string root = RepoRoot();
        check(root != null, "cycle11 repo root found");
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
            check(text.Contains("document.template_notice") &&
                  text.Contains("document.template_resignation"),
                "cycle11 wired in " + relative);
        }
        check(Read(root, "skills/notice-announcement/SKILL.md")
                .Contains("document.template_notice"),
            "cycle11 notice skill names typed capability");
        check(Read(root, "skills/official-letter-advanced/SKILL.md")
                .Contains("document.template_resignation"),
            "cycle11 official-letter skill names resignation");
        string gateway = Read(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(gateway.Contains("document.template_notice") &&
              gateway.Contains("document.template_resignation"),
            "cycle11 gateway playbook routes notice/resignation");
        check(Read(root,
                "src/OMNIX.Core/Agent/Playbooks/PowerPoint.md")
                .Contains("unknown keys"),
            "cycle11 PowerPoint playbook names slide key rule");
    }
}
