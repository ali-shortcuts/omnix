using System;
using System.IO;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Context;
using OMNIX.Core.Localization;
using OMNIX.Core.Logging;
using OMNIX.Core.Security;
using OMNIX.Core.Tools;

// Word/PowerPoint/installer bug hunt 11:07: pure-logic particles.
// COM behaviour itself needs real Word/PowerPoint/Windows (unproven here).
internal static class BughuntWordPpt1107Tests
{
    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    public static void Run(Action<bool, string> check)
    {
        // PreviewText normalizes the id for dispatch; the rendered text
        // must use the same normalized id, or a padded/upper-case id
        // previews a letter as minutes, a header as a footer and a
        // footnote as an endnote (the user approves the wrong thing).
        string letter = WordLane.PreviewText(" DOCUMENT.TEMPLATE_LETTER ",
            JObject.Parse("{\"subject\":\"s\",\"body\":\"b\"}"));
        check(letter.IndexOf("official letter", StringComparison.Ordinal) >= 0,
            "wp1107: padded upper-case letter id previews as letter");
        string header = WordLane.PreviewText("Header.Even_Page",
            JObject.Parse("{\"text\":\"h\"}"));
        check(header.IndexOf("even-page header", StringComparison.Ordinal) >= 0,
            "wp1107: mixed-case header id previews as header");
        string footnote = WordLane.PreviewText("FOOTNOTE.DELETE",
            new JObject());
        check(footnote.IndexOf("first footnote", StringComparison.Ordinal) >= 0,
            "wp1107: upper-case footnote id previews as footnote");

        // Bidi spoofing beyond U+202A-202E/U+2066-2069: ALM (U+061C),
        // BOM/ZWNBSP (U+FEFF) and unpaired surrogates must not reach a
        // compiled Word paragraph or deck slide (WordLane.CleanField and
        // PowerPointFidelity.ValidatePlainText already refuse them).
        check(Throws(() => DocumentCompiler.CompileWordParagraphs(
            JArray.Parse("[{\"text\":\"a\\u061Cb\",\"role\":\"body\"}]"), true)),
            "wp1107: word paragraph ALM rejected");
        check(Throws(() => DocumentCompiler.CompileWordParagraphs(
            JArray.Parse("[{\"text\":\"a\\uFEFFb\",\"role\":\"body\"}]"), true)),
            "wp1107: word paragraph BOM rejected");
        check(Throws(() => DocumentCompiler.CompileDeck(
            JArray.Parse("[{\"title\":\"a\\u061Cb\"}]"), 1)),
            "wp1107: deck title ALM rejected");
        check(Throws(() => DocumentCompiler.CompileDeck(
            JArray.Parse("[{\"title\":\"ok\",\"notes\":\"a\\uFEFFb\"}]"), 1)),
            "wp1107: deck notes BOM rejected");
        check(Throws(() => WordParagraphWriter.Validate(JObject.Parse(
            "{\"paragraph\":1,\"text\":\"a\\u061Cb\",\"expectedBefore\":\"\",\"role\":\"body\"}"))),
            "wp1107: paragraph.write ALM rejected at apply guard");
        var lone = new JObject
        {
            ["paragraph"] = 1,
            ["text"] = "a\uD800b",
            ["expectedBefore"] = "",
            ["role"] = "body"
        };
        check(Throws(() => WordParagraphWriter.Validate(lone)),
            "wp1107: paragraph.write unpaired surrogate rejected");
        var loneSlide = new JArray(new JObject { ["title"] = "a\uD800b" });
        check(Throws(() => DocumentCompiler.CompileDeck(loneSlide, 1)),
            "wp1107: deck unpaired surrogate rejected");

        // A quoted AppData environment value is rooted, but the quotes
        // must not survive into the resolved path (a path containing
        // literal quote characters cannot be created, so settings/logs
        // would fail or land elsewhere and survive uninstall).
        check(OmnixDataPaths.ResolveAppData("", "\"C:\\Users\\Ali\\AppData\\Local\"",
                "", "Local", null) == @"C:\Users\Ali\AppData\Local",
            "wp1107: quoted LOCALAPPDATA resolves without quotes");
        check(OmnixDataPaths.ResolveAppData("\"C:\\Users\\Ali\\AppData\\Local\"",
                "", "", "Local", null) == @"C:\Users\Ali\AppData\Local",
            "wp1107: quoted special-folder resolves without quotes");
        // Lane document-wide/overwrite ops must confirm even in Edit
        // mode, like header.set/style siblings already do.
        foreach (string cap in new[] { "header.even_page",
            "footer.even_page", "style.modify",
            "content_control.set_text", "selection.direction" })
            check(AgentModePolicy.IsHighRisk("execute_office_capability",
                "{\"capability\":\"" + cap + "\",\"args\":{}}"),
                "wp1107: high-risk confirms in Edit: " + cap);

        // Find/replace simulation must not materialize a multi-GB
        // after-text in preview: count exactly, refuse journal, and
        // keep AfterText bounded.
        var big = WordReview.SimulateFindReplace(
            new string('a', 100000), "a", new string('x', 20000),
            false, false);
        check(big.MatchCount == 100000 && !big.Reversible &&
            big.AfterText.Length <= 100000,
            "wp1107: find/replace huge expansion counted, not built");
        check(Throws(() => OfficeWriteSafety.ValidateWordFindReplace(
            "total", "x\reval")),
            "wp1107: find/replace literal paragraph mark rejected");
        check(Throws(() => OfficeWriteSafety.ValidateWordFindReplace(
            "total", "x\u202Eevil")),
            "wp1107: find/replace bidi override rejected");
        check(Throws(() => OfficeWriteSafety.ValidateWordFindReplace(
            "a", new string('x', 20001))),
            "wp1107: find/replace replacement length capped");
        check(!Throws(() => OfficeWriteSafety.ValidateWordFindReplace(
            "a\tb", "c\td")),
            "wp1107: find/replace tab stays legal");

        // Caller-supplied bracket gaps are placeholders too.
        var letterPlan = WordLane.PlanLetter(JObject.Parse(
            "{\"organization\":\"[نام اداره]\",\"subject\":\"s\",\"body\":\"b [تاریخ]\"}"));
        check(letterPlan.Placeholders.Contains("[نام اداره]") &&
            letterPlan.Placeholders.Contains("[تاریخ]"),
            "wp1107: supplied bracket gaps listed as placeholders");

        // Style preview must show the NEW values being approved.
        string stylePreview = WordLane.PreviewText("style.modify",
            JObject.Parse("{\"name\":\"MyStyle\",\"fontName\":\"Arial\",\"fontSize\":72,\"color\":\" #FF0000 \"}"));
        check(stylePreview.IndexOf("Arial", StringComparison.Ordinal) >= 0 &&
            stylePreview.IndexOf("72", StringComparison.Ordinal) >= 0 &&
            stylePreview.IndexOf("#FF0000", StringComparison.Ordinal) >= 0,
            "wp1107: style.modify preview shows new values");

        // Template too large for the journal snapshot must not promise
        // Journal Reject in preview.
        string bigLetter = WordLane.PreviewText("document.template_letter",
            new JObject { ["subject"] = new string('s', 500),
                ["organization"] = new string('o', 500),
                ["to"] = new string('t', 500),
                ["from"] = new string('f', 500),
                ["body"] = string.Join("\n",
                    new string('b', 3900), new string('b', 3900),
                    new string('b', 3900), new string('b', 3900),
                    new string('b', 3900)) });
        check(bigLetter.IndexOf("Journal Reject can remove",
                StringComparison.Ordinal) < 0,
            "wp1107: oversize template preview does not promise reject");

        // Bidi isolation: comma/period inside a phrase must not split
        // it into isolates that lay out in reverse order.
        string iso = BidiText.IsolateLtr("مدل Hello, world است");
        check(iso.IndexOf("Hello, world", StringComparison.Ordinal) >= 0 &&
            iso.Split('\u2066').Length == 2,
            "wp1107: LTR phrase with comma is one isolate");
        string isoFa = BidiText.IsolateRtl("He said سلام, دنیا today");
        check(isoFa.Split('\u2067').Length == 2,
            "wp1107: RTL phrase with ASCII comma is one isolate");

        // PowerPoint expected-after parsers must agree with apply:
        // Persian digits and 0/1 booleans.
        var before = new JournalPptShapeState { Visible = 1, Left = 0 };
        var afterVisible = PowerPointFidelity.ExpectedShapeAfter(before,
            "shape.visible", JObject.Parse("{\"visible\":0}"));
        check(afterVisible.Visible == 0,
            "wp1107: expected shape.visible 0 means hidden");
        var afterPos = PowerPointFidelity.ExpectedShapeAfter(before,
            "shape.position", JObject.Parse("{\"left\":\"۱۲۳\"}"));
        check(Math.Abs(afterPos.Left - 123) < 0.001,
            "wp1107: expected shape.position Persian digits");
        check(!Throws(() => PowerPointFidelity.ValidateBandingArgs(
            JObject.Parse("{\"horizontal\":1}"))),
            "wp1107: banding accepts 1 like other booleans");
        check(!Throws(() => PowerPointFidelity.ValidateCropArgs(
            JObject.Parse("{\"left\":\"۱۲\"}"))),
            "wp1107: crop accepts Persian digits like apply");

        // Compiler step budget is checked before building steps:
        // 100k sections reject on count, not after compiling them.
        var many = new JArray();
        for (int i = 0; i < 100000; i++)
            many.Add(new JObject { ["heading"] = "h", ["body"] = "b" });
        bool budgetThrew = false;
        try { DocumentCompiler.CompileWordSections("t", many, true); }
        catch (ArgumentException ex)
        {
            budgetThrew = ex.Message.IndexOf("steps",
                StringComparison.Ordinal) >= 0;
        }
        check(budgetThrew, "wp1107: compiler budget rejects oversize input");
        // Explicit JSON null is absent everywhere (preview already
        // treated it so): {"bold":null} must not unbold a style and
        // {"fontSize":null} must not reset its size at apply. The
        // apply files are COM-bound and not compiled into this suite,
        // so pin the source contract: no bare presence check remains
        // in the Word/PowerPoint capability files, and Has itself
        // treats a Null token as absent.
        string root = null;
        for (var dir = new DirectoryInfo(
                AppDomain.CurrentDomain.BaseDirectory);
             dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            { root = dir.FullName; break; }
        check(root != null, "wp1107: repo root found for source pins");
        if (root != null)
        {
            var bare = new Regex(
                @"a\[""[A-Za-z]+""\]\s*[!=]=\s*null");
            foreach (string rel in new[] {
                "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs",
                "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs",
                "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs",
                "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs",
                "src/OMNIX.Core/Context/OfficeCapabilityMedia.cs" })
            {
                string src = File.ReadAllText(Path.Combine(root,
                    rel.Replace('/', Path.DirectorySeparatorChar)));
                check(!bare.IsMatch(src),
                    "wp1107: no bare null-presence check in " +
                    Path.GetFileName(rel));
            }
            string engine = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs"
                    .Replace('/', Path.DirectorySeparatorChar)));
            check(engine.IndexOf("t.Type!=JTokenType.Null",
                    StringComparison.Ordinal) >= 0 &&
                engine.IndexOf("args must be an object",
                    StringComparison.Ordinal) >= 0,
                "wp1107: Has treats null as absent; non-object args " +
                "fail closed");
        }
        string nullStyle = WordLane.PreviewText("style.modify",
            JObject.Parse("{\"name\":\"MyStyle\",\"fontName\":\"Arial\"," +
                "\"fontSize\":null,\"bold\":null}"));
        check(nullStyle.IndexOf("size=", StringComparison.Ordinal) < 0 &&
            nullStyle.IndexOf("bold=", StringComparison.Ordinal) < 0,
            "wp1107: style preview omits null changes apply also skips");

        // 17:37 fresh particles: preview/apply must agree on bold
        // 1/0, section-name bidi validation, and Persian-digit
        // paragraph/shape indices in the COM snapshot resolvers.
        string boldOne = WordLane.PreviewText("style.modify",
            JObject.Parse("{\"name\":\"MyStyle\",\"bold\":1}"));
        check(boldOne.IndexOf("bold=1", StringComparison.Ordinal) >= 0,
            "wp1107: style preview accepts bold=1 like apply");
        if (root != null)
        {
            string media = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/Context/OfficeCapabilityMedia.cs"
                    .Replace('/', Path.DirectorySeparatorChar)));
            check(Regex.Matches(media,
                    "ValidateBoundedName\\(\\s*CapabilityArgs\\.S\\(a, \"name\"")
                    .Count >= 2,
                "wp1107: section.add preview and apply share name guard");
            string wordAdapter = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/Context/WordHostAdapter.cs"
                    .Replace('/', Path.DirectorySeparatorChar)));
            string pptAdapter = File.ReadAllText(Path.Combine(root,
                "src/OMNIX.Core/Context/PowerPointHostAdapter.cs"
                    .Replace('/', Path.DirectorySeparatorChar)));
            check(wordAdapter.IndexOf(
                    "TryParseIntArg(args.Get(\"paragraph\"",
                    StringComparison.Ordinal) >= 0 &&
                pptAdapter.IndexOf("TryParseIntArg(raw.Trim(), out v)",
                    StringComparison.Ordinal) >= 0,
                "wp1107: paragraph/shape resolvers accept Persian digits");
        }

    }
}