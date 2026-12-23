using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;

// Word lane (v0.2): capabilities beyond the original 69 — Afghan letter /
// minutes templates, fa-RTL/en-LTR direction, single-revision/comment
// review, even-page header/footer, table delete, style modify, bookmark
// hyperlink, footnote/endnote delete, content-control text. Pure
// validation/planning + source contracts; COM apply/read-back/journal
// revert on real Word remains unproven here.
internal static class LaneWordTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool condition, string name,
        string detail = null)
    {
        _check(condition, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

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

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;

        // --- whitelist: exactly the 12 lane ids (review.accept_one/
        // reject_one live once in the engine, competitor lane) ---
        Eq(12, WordLane.Ids.Length, "wordlane: 12 lane capabilities");
        Eq(12, WordLane.Ids.Distinct().Count(),
            "wordlane: ids unique");
        foreach (string id in WordLane.Ids)
            Check(WordLane.IsLaneCapability(id) &&
                  WordLane.IsLaneCapability(id.ToUpperInvariant()),
                "wordlane: whitelisted " + id);
        Check(!WordLane.IsLaneCapability("document.delete_all") &&
              !WordLane.IsLaneCapability("macro.run") &&
              !WordLane.IsLaneCapability("") &&
              !WordLane.IsLaneCapability(null),
            "wordlane: non-whitelisted ids refused");
        Check(Throws(() => WordLane.PreviewText("macro.run", new JObject())),
            "wordlane: preview throws for unknown capability");

        // --- journal honesty per capability ---
        foreach (string id in new[]
            { "document.template_letter", "document.template_minutes",
              "header.even_page", "footer.even_page" })
            Check(WordLane.JournalReversible(id),
                "wordlane: journal-reversible " + id);
        foreach (string id in new[]
            { "review.accept_one", "review.reject_one", "comment.delete_one",
              "table.delete", "selection.direction", "style.modify",
              "footnote.delete", "endnote.delete",
              "content_control.set_text", "hyperlink.bookmark" })
            Check(!WordLane.JournalReversible(id),
                "wordlane: honestly not journal-reversible " + id);
        Check(!WordLane.IsLaneCapability("review.accept_one") &&
              !WordLane.IsLaneCapability("review.reject_one") &&
              Throws(() => WordLane.PreviewText("review.accept_one",
                  JObject.Parse("{\"index\":2}"))),
            "wordlane: accept_one/reject_one not duplicated in word lane");
        Check(WordLane.PreviewText("table.delete", new JObject())
                .Contains("cannot be journal-reverted"),
            "wordlane: table.delete preview discloses no journal revert");

        // --- Afghan official letter, fa RTL ---
        var letter = WordLane.PlanLetter(JObject.Parse(
            "{\"language\":\"fa\",\"organization\":\"ریاست معارف کابل\"," +
            "\"to\":\"مدیریت مکتب\",\"subject\":\"درخواست منظوری رخصتی\"," +
            "\"body\":\"با عرض سلام.\\nخواهشمندیم رخصتی تفریحی منظور گردد.\"," +
            "\"attachments\":[\"کاپی تذکره\"]}"));
        Check(letter.Persian, "wordlane: letter fa is RTL plan");
        Eq("ریاست معارف کابل", letter.Paragraphs[0].Text,
            "wordlane: letter سربرگ first");
        Eq("title", letter.Paragraphs[0].Role, "wordlane: letter title role");
        Check(letter.JoinedText.Contains("نمبر مکتوب: [نمبر مکتوب]"),
            "wordlane: letter number placeholder, never invented");
        Check(letter.JoinedText.Contains("تاریخ: [تاریخ جلالی]"),
            "wordlane: Jalali date placeholder");
        Check(letter.JoinedText.Contains("به: مدیریت مکتب"),
            "wordlane: مرسل‌الیه line");
        var subject = letter.Paragraphs.First(
            p => p.Text.StartsWith("موضوع:"));
        Check(subject.Bold && subject.Text.Contains("درخواست منظوری رخصتی"),
            "wordlane: موضوع bold one line");
        Check(letter.JoinedText.Contains("با احترام") &&
              letter.JoinedText.Contains("[امضا و مهر]") &&
              letter.JoinedText.Contains("ضمایم:") &&
              letter.JoinedText.Contains("۱. کاپی تذکره"),
            "wordlane: closing, signature placeholder, ضمایم numbered fa");
        Check(letter.Placeholders.Contains("[نمبر مکتوب]") &&
              letter.Placeholders.Contains("[تاریخ جلالی]") &&
              letter.Placeholders.Contains("[امضا و مهر]"),
            "wordlane: placeholders listed for the reply");
        Check(!letter.Placeholders.Contains("[نام اداره]"),
            "wordlane: supplied organization is not a placeholder");

        var fullLetter = WordLane.PlanLetter(JObject.Parse(
            "{\"organization\":\"Org\",\"letterNumber\":\"۱۲۳\"," +
            "\"date\":\"1404/09/30\",\"to\":\"ریاست\",\"subject\":\"موضوع\"," +
            "\"body\":\"متن\",\"from\":\"احمد، مدیر\"}"));
        Check(fullLetter.JoinedText.Contains("نمبر مکتوب: ۱۲۳") &&
              fullLetter.JoinedText.Contains("تاریخ: 1404/09/30") &&
              !fullLetter.JoinedText.Contains("[نمبر مکتوب]"),
            "wordlane: supplied number/date used verbatim");

        // English letter is LTR with English labels.
        var enLetter = WordLane.PlanLetter(JObject.Parse(
            "{\"language\":\"en\",\"subject\":\"Leave request\"," +
            "\"body\":\"Please approve.\"}"));
        Check(!enLetter.Persian &&
              enLetter.JoinedText.Contains("Subject: Leave request") &&
              enLetter.JoinedText.Contains("[Letter number]") &&
              enLetter.JoinedText.Contains("Respectfully,"),
            "wordlane: en letter LTR labels + placeholders");

        // Letter validation.
        Check(Throws(() => WordLane.PlanLetter(
                JObject.Parse("{\"body\":\"x\"}"))),
            "wordlane: letter without subject refused");
        Check(Throws(() => WordLane.PlanLetter(
                JObject.Parse("{\"subject\":\"x\"}"))),
            "wordlane: letter without body refused");
        Check(Throws(() => WordLane.PlanLetter(JObject.Parse(
                "{\"language\":\"ps\",\"subject\":\"x\",\"body\":\"y\"}"))),
            "wordlane: unsupported language refused, not guessed");
        Check(Throws(() => WordLane.PlanLetter(JObject.Parse(
                "{\"subject\":\"x\\u202Eevil\",\"body\":\"y\"}"))),
            "wordlane: bidi override in subject refused");
        Check(WordLane.PlanLetter(JObject.Parse(
                "{\"subject\":\"می‌شود\",\"body\":\"متن می‌شود\"}"))
                .JoinedText.Contains("می‌شود"),
            "wordlane: ZWNJ Dari text stays legal");

        // --- meeting minutes ---
        var minutes = WordLane.PlanMinutes(JObject.Parse(
            "{\"date\":\"1404/09/30\",\"time\":\"۹:۰۰\",\"place\":\"دفتر\"," +
            "\"attendees\":[\"احمد — مدیر\",\"سارا — معلم\"]," +
            "\"agenda\":[\"بودجه\"]," +
            "\"decisions\":[{\"text\":\"گزارش تهیه شود\",\"owner\":\"سارا\"," +
            "\"due\":\"1404/10/05\"},\"جلسه بعدی هفته آینده\"]," +
            "\"chair\":\"احمد\",\"recorder\":\"سارا\"}"));
        Check(minutes.Persian &&
              minutes.Paragraphs[0].Text == "صورت‌جلسه",
            "wordlane: minutes title صورت‌جلسه");
        Check(minutes.JoinedText.Contains("حاضرین:") &&
              minutes.JoinedText.Contains("۱. احمد — مدیر") &&
              minutes.JoinedText.Contains("اجندا:") &&
              minutes.JoinedText.Contains("فیصله‌ها:"),
            "wordlane: minutes sections with fa numbering");
        Check(minutes.JoinedText.Contains(
                "۱. گزارش تهیه شود مسئول: سارا. مهلت: 1404/10/05."),
            "wordlane: فیصله carries مسئول + مهلت");
        Check(minutes.JoinedText.Contains("رئیس جلسه: احمد") &&
              minutes.JoinedText.Contains("ثبت‌کننده: سارا"),
            "wordlane: chair/recorder signature lines");
        var sparse = WordLane.PlanMinutes(JObject.Parse(
            "{\"agenda\":[\"موضوع\"]}"));
        Check(sparse.JoinedText.Contains("[حاضرین]") &&
              sparse.Placeholders.Contains("[حاضرین]"),
            "wordlane: attendees placeholder, never invented");
        Check(Throws(() => WordLane.PlanMinutes(new JObject())),
            "wordlane: empty minutes refused (nothing invented)");
        Check(Throws(() => WordLane.PlanMinutes(JObject.Parse(
                "{\"decisions\":[{\"owner\":\"x\"}]}"))),
            "wordlane: decision without text refused");
        var enMinutes = WordLane.PlanMinutes(JObject.Parse(
            "{\"language\":\"en\",\"agenda\":[\"Budget\"]," +
            "\"decisions\":[{\"text\":\"Prepare report\",\"owner\":\"Sara\"," +
            "\"due\":\"2026-12-28\"}]}"));
        Check(!enMinutes.Persian &&
              enMinutes.JoinedText.Contains("Meeting minutes") &&
              enMinutes.JoinedText.Contains(
                "1. Prepare report Owner: Sara. Due: 2026-12-28."),
            "wordlane: en minutes LTR numbering/labels");

        // Template preview is concrete and lists placeholders.
        string letterPreview = WordLane.PreviewText(
            "document.template_letter",
            JObject.Parse("{\"subject\":\"موضوع\",\"body\":\"متن\"}"));
        Check(letterPreview.Contains("مکتوب رسمی") &&
              letterPreview.Contains("Placeholders left for you") &&
              letterPreview.Contains("[نمبر مکتوب]") &&
              letterPreview.Contains("Journal Reject can remove"),
            "wordlane: letter preview concrete + placeholders + journal");

        // --- direction fa RTL / en LTR ---
        var fa = WordLane.PlanDirection(
            JObject.Parse("{\"language\":\"fa\"}"));
        Check(fa.Persian && fa.LanguageId == 1065 &&
              fa.Alignment == "start" && fa.FontName == null,
            "wordlane: fa direction RTL + fa-IR proofing");
        var en = WordLane.PlanDirection(
            JObject.Parse("{\"direction\":\"ltr\",\"alignment\":\"justify\"," +
                          "\"fontName\":\"Calibri\"}"));
        Check(!en.Persian && en.LanguageId == 1033 &&
              en.Alignment == "justify" && en.FontName == "Calibri",
            "wordlane: ltr direction en-US + justify + font");
        Check(WordLane.PlanDirection(
                JObject.Parse("{\"direction\":\"rtl\"}")).Persian,
            "wordlane: rtl alone implies fa plan");
        Check(Throws(() => WordLane.PlanDirection(JObject.Parse(
                "{\"language\":\"fa\",\"direction\":\"ltr\"}"))),
            "wordlane: fa+ltr disagreement refused");
        Check(Throws(() => WordLane.PlanDirection(new JObject())),
            "wordlane: direction without language/direction refused");
        Check(Throws(() => WordLane.PlanDirection(JObject.Parse(
                "{\"language\":\"en\",\"alignment\":\"diagonal\"}"))),
            "wordlane: unknown alignment refused");
        Check(WordLane.PreviewText("selection.direction",
                JObject.Parse("{\"language\":\"fa\"}"))
                .Contains("right-to-left"),
            "wordlane: direction preview names RTL");

        // --- single revision / comment guards ---
        var revision = new WordRevisionInfo
        { Index = 2, Type = "insert", Author = "Ali", Text = "hello" };
        Check(!Throws(() => WordLane.CheckRevisionGuard(
                JObject.Parse("{\"index\":2,\"expectedAuthor\":\"ali\"," +
                              "\"expectedType\":\"insert\"," +
                              "\"expectedText\":\"hell\"}"), revision)),
            "wordlane: matching revision guard passes");
        Check(Throws(() => WordLane.CheckRevisionGuard(
                JObject.Parse("{\"expectedAuthor\":\"Sara\"}"), revision)),
            "wordlane: revision author mismatch refuses");
        Check(Throws(() => WordLane.CheckRevisionGuard(
                JObject.Parse("{\"expectedType\":\"delete\"}"), revision)),
            "wordlane: revision type mismatch refuses");
        Check(Throws(() => WordLane.CheckRevisionGuard(
                JObject.Parse("{\"expectedText\":\"bye\"}"), revision)),
            "wordlane: revision text mismatch refuses");
        Check(Throws(() => WordLane.CheckRevisionGuard(
                new JObject(), null)),
            "wordlane: vanished revision refuses");
        Eq(3, WordLane.GuardIndex(
            JObject.Parse("{\"index\":3}"), "index"),
            "wordlane: guard index parsed");
        Check(Throws(() => WordLane.GuardIndex(
                JObject.Parse("{\"index\":0}"), "index")) &&
              Throws(() => WordLane.GuardIndex(new JObject(), "index")),
            "wordlane: guard index bounds enforced");
        Check(!Throws(() => WordLane.CheckCommentGuard(
                JObject.Parse("{\"expectedAuthor\":\"Ali\"," +
                              "\"expectedText\":\"note\"}"),
                "Ali", "a note here")),
            "wordlane: matching comment guard passes");
        Check(Throws(() => WordLane.CheckCommentGuard(
                JObject.Parse("{\"expectedText\":\"other\"}"),
                "Ali", "a note here")),
            "wordlane: comment text mismatch refuses");

        // --- bookmark / style / even-page / content-control validation ---
        Eq("Chapter_1", WordLane.ValidateBookmarkName(" Chapter_1 "),
            "wordlane: bookmark name trimmed/valid");
        Check(Throws(() => WordLane.ValidateBookmarkName("1bad")) &&
              Throws(() => WordLane.ValidateBookmarkName("has space")) &&
              Throws(() => WordLane.ValidateBookmarkName(
                  new string('a', 41))),
            "wordlane: invalid bookmark names refused");
        Check(WordLane.PreviewText("hyperlink.bookmark",
                JObject.Parse("{\"bookmark\":\"Intro\"}"))
                .Contains("inside this document"),
            "wordlane: bookmark link preview is internal-only");
        Check(!Throws(() => WordLane.ValidateStyleChanges(
                JObject.Parse("{\"fontSize\":14,\"bold\":true," +
                              "\"color\":\"#1F4E79\"}"))),
            "wordlane: style changes valid");
        Check(Throws(() => WordLane.ValidateStyleChanges(new JObject())) &&
              Throws(() => WordLane.ValidateStyleChanges(
                  JObject.Parse("{\"color\":\"red\"}"))) &&
              Throws(() => WordLane.ValidateStyleChanges(
                  JObject.Parse("{\"fontSize\":200}"))),
            "wordlane: empty/invalid style changes refused");
        Eq("evenheader", WordReview.HeaderFooterStory("header.even_page"),
            "wordlane: even header story mapping");
        Eq("evenfooter", WordReview.HeaderFooterStory("footer.even_page"),
            "wordlane: even footer story mapping");
        Check(WordLane.PreviewText("header.even_page",
                JObject.Parse("{\"text\":\"سربرگ\"}"))
                .Contains("even-page header"),
            "wordlane: even header preview concrete");
        Check(Throws(() => WordLane.PreviewText("header.even_page",
                JObject.Parse("{\"text\":\"" + new string('x', 2001) +
                              "\"}"))),
            "wordlane: over-long even header refused pre-confirmation");
        Check(Throws(() => WordLane.PreviewText(
                "content_control.set_text",
                JObject.Parse("{\"text\":\"x\"}"))),
            "wordlane: content control without title/tag refused");

        // --- targeting labels name the real scope ---
        Eq("Document end (official letter template)",
            WriteTargeting.Derive("Word", "execute_office_capability",
                "{\"capability\":\"document.template_letter\",\"args\":{}}")
                .Label,
            "wordlane: letter targeting label");
        Eq("Header (current section)",
            WriteTargeting.Derive("Word", "execute_office_capability",
                "{\"capability\":\"header.even_page\",\"args\":{}}").Label,
            "wordlane: even header targeting label");
        Eq("Selection",
            WriteTargeting.Derive("Word", "execute_office_capability",
                "{\"capability\":\"selection.direction\",\"args\":{}}").Label,
            "wordlane: direction targeting label");
        Eq("Tracked change (single revision)",
            WriteTargeting.Derive("Word", "execute_office_capability",
                "{\"capability\":\"review.accept_one\",\"args\":{}}").Label,
            "wordlane: accept_one targeting label");

        // --- source contracts: registry/dispatch/preview/journal wiring ---
        string root = RepoRoot();
        Check(root != null, "wordlane: repo root located");
        if (root == null) return;
        string engine = Read(root,
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        string lane = Read(root,
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        string extensions = Read(root,
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        string adapter = Read(root,
            "src/OMNIX.Core/Context/WordHostAdapter.cs");
        string coreProj = Read(root, "src/OMNIX.Core/OMNIX.Core.csproj");
        foreach (string id in WordLane.Ids)
            Check(lane.Contains("\"" + id + "\""),
                "wordlane: descriptor/apply present " + id);
        Check(engine.Contains("OfficeCapabilityWordLane.Descriptors()"),
            "wordlane: descriptors registered in whitelist");
        Check(engine.Contains("OfficeCapabilityWordLane.DescribePreview"),
            "wordlane: live preview wired before confirmation");
        Check(engine.Contains("WordLane.PreviewText(id"),
            "wordlane: arguments validated before confirmation");
        Check(extensions.Contains("OfficeCapabilityWordLane.TryApplyWord"),
            "wordlane: apply dispatch wired");
        Check(adapter.Contains("document.template_letter") &&
              adapter.Contains("WordLane.PlanTemplate") &&
              adapter.Contains("JournalRevertKind.WordRangeText"),
            "wordlane: template journal snapshot wired");
        Check(lane.Contains("read-back verification failed"),
            "wordlane: COM read-back checks present");
        Check(lane.Contains("RequireCustomParagraphStyle") &&
              lane.Contains("style.BuiltIn"),
            "wordlane: built-in style modify refused in COM layer");
        Check(lane.Contains("NameBi"),
            "wordlane: complex-script font set for Dari");
        Check(coreProj.Contains("OfficeCapabilityWordLane.cs") &&
              coreProj.Contains("WordLane.cs"),
            "wordlane: new files in Core project");
        Check(!lane.Contains("ExecuteMso") && !lane.Contains("Shell(") &&
              !lane.Contains("Macros"),
            "wordlane: no macro/shell escape hatch");
        // Bug-hunt regressions (COM side pinned by source contract;
        // real Word remains unproven).
        Check(lane.Contains("Style color read-back verification failed") &&
              lane.Contains("Style space-after read-back verification failed"),
            "wordlane: style color/spaceAfter read back");
        Check(lane.Contains("link.SubAddress") &&
              !lane.Contains("Hyperlinks.Count <= before"),
            "wordlane: bookmark link verifies target, not count");
        Check(lane.Contains("for (int i = 1; i <= sel.Paragraphs.Count; i++)"),
            "wordlane: direction verified on every paragraph");
        Check(lane.Contains("WordLane.CleanField("),
            "wordlane: header/content apply uses preview-cleaned text");
        Check(adapter.Contains("NormalizeWordText") &&
              adapter.Contains("Rewrite read-back verification failed") &&
              adapter.Contains("RejectTextInjection"),
            "wordlane: rewrite strict text + normalized read-back");
        Check(adapter.Contains("Journal revert read-back verification failed"),
            "wordlane: journal revert read-back wired");
        Check(adapter.Contains("wdMainTextStory"),
            "wordlane: non-main-story rewrite offers no wrong revert");
    }
}
